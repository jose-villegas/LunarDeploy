using LunarDeploy.Combat;
using LunarDeploy.Player;
using LunarDeploy.Rules;
using LunarDeploy.Simulation;
using LunarDeploy.Weapons;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace LunarDeploy.Pickups
{
    /// <summary>
    /// Rolls each killed enemy's <see cref="Drop"/> before <see cref="DeathSystem"/> destroys it.
    /// A kill leaves health at or below zero; an enemy that just flew off still has health, so it
    /// drops nothing. Health drops are capped: none while <see cref="WinRules.MaxHealthPickups"/> are
    /// on the board (counted by a small job first). Power drops are paced: after one, none for <see cref="WinRules.PowerDropCooldown"/>
    /// seconds of play. That shared gate makes this one small single-threaded job (a few kills a step).
    /// </summary>
    [BurstCompile]
    [RequireMatchingQueriesForUpdate]
    [UpdateInGroup(typeof(GameplaySystemGroup))]
    [UpdateAfter(typeof(CollisionSystem))]
    public partial struct DropSystem : ISystem
    {
        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<GameState>();
            state.RequireForUpdate<EndFixedStepSimulationEntityCommandBufferSystem.Singleton>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            SystemAPI.TryGetSingleton<WinRules>(out var rules);
            var healthOnBoard = new NativeReference<int>(state.WorldUpdateAllocator);
            state.Dependency = new CountHealthJob { Count = healthOnBoard }.Schedule(state.Dependency);
            state.Dependency = new DropJob
            {
                Commands = SystemAPI.GetSingleton<EndFixedStepSimulationEntityCommandBufferSystem.Singleton>()
                    .CreateCommandBuffer(state.WorldUnmanaged),
                PrefabTransforms = SystemAPI.GetComponentLookup<LocalTransform>(true),
                GameState = SystemAPI.GetComponentLookup<GameState>(),
                GameStateEntity = SystemAPI.GetSingletonEntity<GameState>(),
                PowerCooldown = rules.PowerDropCooldown,
                HealthOnBoard = healthOnBoard,
                MaxHealthPickups = rules.MaxHealthPickups,
                Rules = rules,
                Player = SystemAPI.TryGetSingletonEntity<PlayerTag>(out var player) ? player : Entity.Null,
                Healths = SystemAPI.GetComponentLookup<Health>(true),
                Levels = SystemAPI.GetComponentLookup<WeaponLevel>(true),
                LevelStats = SystemAPI.GetBufferLookup<WeaponLevelStats>(true),
                Seed = state.GlobalSystemVersion,
            }.Schedule(state.Dependency);
        }

        /// <summary>Which pickup a roll in [0, 1) picks: health first, then power, else none.</summary>
        internal static Entity Pick(in Drop drop, float roll)
        {
            if (roll < drop.HealthChance)
            {
                return drop.HealthPrefab;
            }

            return roll < drop.HealthChance + drop.PowerChance ? drop.PowerPrefab : Entity.Null;
        }

        // Health pickups still on the board (one being collected or expiring this step is already gone).
        [BurstCompile]
        [WithPresent(typeof(Dead))]
        private partial struct CountHealthJob : IJobEntity
        {
            public NativeReference<int> Count;

            private void Execute(in Pickup pickup, EnabledRefRO<Dead> dead)
            {
                if (pickup.Kind == PickupKind.Health && !dead.ValueRO)
                {
                    Count.Value++;
                }
            }
        }

        [BurstCompile]
        [WithAll(typeof(EnemyTag), typeof(Dead))]
        private partial struct DropJob : IJobEntity
        {
            public EntityCommandBuffer Commands;
            [ReadOnly] public ComponentLookup<LocalTransform> PrefabTransforms;
            public ComponentLookup<GameState> GameState;
            public Entity GameStateEntity;
            public float PowerCooldown;
            public NativeReference<int> HealthOnBoard;
            public int MaxHealthPickups;
            public WinRules Rules;
            public Entity Player;
            [ReadOnly] public ComponentLookup<Health> Healths;
            [ReadOnly] public ComponentLookup<WeaponLevel> Levels;
            [ReadOnly] public BufferLookup<WeaponLevelStats> LevelStats;
            public uint Seed;

            private void Execute(Entity entity, in Health health, in LocalTransform transform, in Drop drop)
            {
                if (health.Value > 0)
                {
                    return;
                }

                var random = Random.CreateFromIndex(math.hash(new uint2(Seed, (uint)entity.Index)));
                var prefab = Pick(WithPity(drop), random.NextFloat());
                if (prefab == Entity.Null || (prefab == drop.PowerPrefab && !TakePowerDrop()) || (prefab == drop.HealthPrefab && !TakeHealthDrop()))
                {
                    return;
                }

                var pickupTransform = PrefabTransforms[prefab];
                pickupTransform.Position.xy = transform.Position.xy;
                var pickup = Commands.Instantiate(prefab);
                Commands.SetComponent(pickup, pickupTransform);
            }

            // The drop's chances raised for a struggling player: health by the health missing, power
            // by how far the gun trails the rounds' pace. Health keeps first claim on the roll.
            private Drop WithPity(Drop drop)
            {
                var state = GameState[GameStateEntity];
                if (Healths.HasComponent(Player))
                {
                    var health = Healths[Player];
                    var need = DropPity.HealthNeed(health.Value, health.Max, state.Lives, state.MaxLives);
                    drop.HealthChance = DropPity.Boost(drop.HealthChance, need, Rules.HealthPity);
                }

                if (Levels.HasComponent(Player) && LevelStats.HasBuffer(Player))
                {
                    var deficit = DropPity.PowerDeficit(state.RoundsCleared, Rules.PowerPaceRounds, Levels[Player].Level, LevelStats[Player].Length - 1);
                    drop.PowerChance = DropPity.Boost(drop.PowerChance, deficit, Rules.PowerPity);
                }

                drop.PowerChance = math.min(drop.PowerChance, 1f - drop.HealthChance);
                return drop;
            }

            // False while the board holds the most health pickups allowed (0 = no cap, as a 0
            // cooldown allows every power drop); otherwise counts this one.
            private bool TakeHealthDrop()
            {
                if (MaxHealthPickups > 0 && HealthOnBoard.Value >= MaxHealthPickups)
                {
                    return false;
                }

                HealthOnBoard.Value++;
                return true;
            }

            // False while the cooldown runs; otherwise starts it and allows this drop.
            private bool TakePowerDrop()
            {
                var gameState = GameState.GetRefRW(GameStateEntity);
                if (gameState.ValueRO.ElapsedSeconds < gameState.ValueRO.NextPowerDropAt)
                {
                    return false;
                }

                gameState.ValueRW.NextPowerDropAt = gameState.ValueRO.ElapsedSeconds + PowerCooldown;
                return true;
            }
        }
    }
}
