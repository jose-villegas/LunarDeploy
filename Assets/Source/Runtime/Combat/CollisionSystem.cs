using LunarDeploy.Effects;
using LunarDeploy.Player;
using LunarDeploy.Rules;
using LunarDeploy.Simulation;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

namespace LunarDeploy.Combat
{
    /// <summary>
    /// Circle-vs-circle collision on a uniform spatial hash. Targets (enemies, a few dozen) are hashed;
    /// bullets (thousands) each read the 3x3 cells around them in parallel. Hits are queued and applied
    /// by one job, so no two threads ever write the same entity and every kill scores exactly once.
    /// </summary>
    [BurstCompile]
    [UpdateInGroup(typeof(GameplaySystemGroup))]
    [UpdateAfter(typeof(MovementSystem))]
    public partial struct CollisionSystem : ISystem
    {
        // At least twice the largest hitbox radius, so any overlap lies within the 3x3 neighbourhood.
        internal const float CellSize = 2f;

        // Ramming kills any enemy outright.
        private const int RamDamage = 1_000_000;

        private EntityQuery enemyQuery;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            enemyQuery = SystemAPI.QueryBuilder()
                .WithAll<EnemyTag, LocalTransform, CircleCollider>()
                .WithDisabled<Dead>()
                .Build();
            state.RequireForUpdate<GameState>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            // Unfiltered count: an upper bound for capacity that needs no sync on the Dead bits.
            var capacity = math.max(1, enemyQuery.CalculateEntityCountWithoutFiltering());
            var grid = new NativeParallelMultiHashMap<int, Target>(capacity, state.WorldUpdateAllocator);
            var hits = new NativeQueue<Hit>(state.WorldUpdateAllocator);

            SystemAPI.TryGetSingletonEntity<PlayerTag>(out var player);
            var transforms = SystemAPI.GetComponentLookup<LocalTransform>(true);
            var colliders = SystemAPI.GetComponentLookup<CircleCollider>(true);
            var invulnerability = SystemAPI.GetComponentLookup<Invulnerability>(true);

            var hashed = new HashTargetsJob { Grid = grid.AsParallelWriter() }
                .ScheduleParallel(enemyQuery, state.Dependency);

            var playerBullets = new PlayerBulletsJob { Grid = grid, Hits = hits.AsParallelWriter() }
                .ScheduleParallel(hashed);

            // The player is read once per step here, not once per enemy bullet in the jobs below.
            var playerSnapshot = new NativeReference<PlayerSnapshot>(state.WorldUpdateAllocator);
            var resolved = new ResolvePlayerJob
            {
                Player = player,
                Transforms = transforms,
                Colliders = colliders,
                Invulnerability = invulnerability,
                Snapshot = playerSnapshot,
            }.Schedule(state.Dependency);

            // Chained, not concurrent: both bullet jobs write Dead bits, and job safety is per component type.
            var enemyBullets = new EnemyBulletsJob { Player = playerSnapshot, Hits = hits.AsParallelWriter() }
                .ScheduleParallel(JobHandle.CombineDependencies(playerBullets, resolved));

            var rams = new EnemyRamJob { Player = playerSnapshot, Hits = hits.AsParallelWriter() }
                .ScheduleParallel(enemyBullets);

            SystemAPI.TryGetSingleton<Stress>(out var stress);
            SystemAPI.TryGetSingleton<WinRules>(out var rules);
            state.Dependency = new ApplyHitsJob
            {
                ScoreBonusPerRound = rules.ScoreBonusPerRound,
                ScoreStep = rules.ScoreStep,
                Hits = hits,
                ResolveDamage = !stress.IsActive,
                Health = SystemAPI.GetComponentLookup<Health>(),
                Dead = SystemAPI.GetComponentLookup<Dead>(),
                Scores = SystemAPI.GetComponentLookup<ScoreValue>(true),
                Invulnerability = SystemAPI.GetComponentLookup<Invulnerability>(),
                GameState = SystemAPI.GetComponentLookup<GameState>(),
                GameStateEntity = SystemAPI.GetSingletonEntity<GameState>(),
                Explosions = SystemAPI.GetComponentLookup<Explosion>(true),
                Transforms = transforms,
                Events = SystemAPI.GetBufferLookup<ExplosionEvent>(),
                Popups = SystemAPI.GetBufferLookup<ScorePopup>(),
                Scars = SystemAPI.GetComponentLookup<DeathScar>(true),
                ScarMarks = SystemAPI.GetBufferLookup<ScarMark>(),
                Effects = SystemAPI.TryGetSingletonEntity<ScreenShake>(out var effects) ? effects : Entity.Null,
            }.Schedule(rams);
        }

        internal static int CellKey(int2 cell)
        {
            return (int)math.hash(cell);
        }

        internal static int2 CellOf(float2 position)
        {
            return (int2)math.floor(position / CellSize);
        }

        private struct Target
        {
            public Entity Entity;
            public float2 Position;
            public float Radius;
        }

        /// <summary>The player as this step's collision target; <see cref="Valid"/> is false when absent or invulnerable.</summary>
        private struct PlayerSnapshot
        {
            public bool Valid;
            public Target Target;
        }

        /// <summary>Reads the player through lookups inside a job, so nothing waits on the main thread.</summary>
        [BurstCompile]
        private struct ResolvePlayerJob : IJob
        {
            public Entity Player;
            [ReadOnly] public ComponentLookup<LocalTransform> Transforms;
            [ReadOnly] public ComponentLookup<CircleCollider> Colliders;
            [ReadOnly] public ComponentLookup<Invulnerability> Invulnerability;
            public NativeReference<PlayerSnapshot> Snapshot;

            public void Execute()
            {
                if (!Transforms.HasComponent(Player) || !Colliders.HasComponent(Player))
                {
                    Snapshot.Value = default;
                    return;
                }

                // Invulnerable players are ghosts: bullets and enemy bodies pass through, nothing is spent.
                if (Invulnerability.HasComponent(Player) && Invulnerability[Player].Remaining > 0f)
                {
                    Snapshot.Value = default;
                    return;
                }

                Snapshot.Value = new PlayerSnapshot
                {
                    Valid = true,
                    Target = new Target
                    {
                        Entity = Player,
                        Position = Transforms[Player].Position.xy,
                        Radius = Colliders[Player].Radius,
                    },
                };
            }
        }

        [BurstCompile]
        private partial struct HashTargetsJob : IJobEntity
        {
            public NativeParallelMultiHashMap<int, Target>.ParallelWriter Grid;

            private void Execute(Entity entity, in LocalTransform transform, in CircleCollider collider)
            {
                var position = transform.Position.xy;
                Grid.Add(CellKey(CellOf(position)), new Target { Entity = entity, Position = position, Radius = collider.Radius });
            }
        }

        [BurstCompile]
        [WithAll(typeof(PlayerBulletTag))]
        // An EnabledRefRW<Dead> parameter alone would match only entities where Dead is already enabled.
        [WithPresent(typeof(Dead))]
        private partial struct PlayerBulletsJob : IJobEntity
        {
            [ReadOnly] public NativeParallelMultiHashMap<int, Target> Grid;
            public NativeQueue<Hit>.ParallelWriter Hits;

            private void Execute(in LocalTransform transform, in CircleCollider collider, in ContactDamage damage, EnabledRefRW<Dead> dead)
            {
                if (dead.ValueRO || !TryFindTarget(transform.Position.xy, collider.Radius, out var target))
                {
                    return;
                }

                Hits.Enqueue(new Hit { Target = target, Damage = damage.Value, Position = transform.Position.xy });
                dead.ValueRW = true;
            }

            // Any overlap lies in the bullet's own cell or one of its 8 neighbours (CellSize >= 2x radius).
            private bool TryFindTarget(float2 position, float radius, out Entity target)
            {
                var cell = CellOf(position);
                for (var y = -1; y <= 1; y++)
                {
                    for (var x = -1; x <= 1; x++)
                    {
                        if (TryFindInCell(CellKey(cell + new int2(x, y)), position, radius, out target))
                        {
                            return true;
                        }
                    }
                }

                target = Entity.Null;
                return false;
            }

            private bool TryFindInCell(int key, float2 position, float radius, out Entity target)
            {
                target = Entity.Null;
                if (!Grid.TryGetFirstValue(key, out var candidate, out var iterator))
                {
                    return false;
                }

                do
                {
                    var reach = candidate.Radius + radius;
                    if (math.distancesq(candidate.Position, position) <= reach * reach)
                    {
                        target = candidate.Entity;
                        return true;
                    }
                }
                while (Grid.TryGetNextValue(out candidate, ref iterator));

                return false;
            }
        }

        [BurstCompile]
        [WithAll(typeof(EnemyBulletTag))]
        [WithPresent(typeof(Dead))]
        private partial struct EnemyBulletsJob : IJobEntity, IJobEntityChunkBeginEnd
        {
            [ReadOnly] public NativeReference<PlayerSnapshot> Player;
            public NativeQueue<Hit>.ParallelWriter Hits;

            // No hittable player: skip whole chunks instead of visiting every bullet.
            public bool OnChunkBegin(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                return Player.Value.Valid;
            }

            public void OnChunkEnd(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask, bool chunkWasExecuted)
            {
            }

            private void Execute(in LocalTransform transform, in CircleCollider collider, in ContactDamage damage, EnabledRefRW<Dead> dead)
            {
                if (dead.ValueRO)
                {
                    return;
                }

                var player = Player.Value.Target;

                var reach = player.Radius + collider.Radius;
                if (math.distancesq(player.Position, transform.Position.xy) <= reach * reach)
                {
                    Hits.Enqueue(new Hit { Target = player.Entity, Damage = damage.Value, Position = transform.Position.xy });
                    dead.ValueRW = true;
                }
            }
        }

        [BurstCompile]
        [WithAll(typeof(EnemyTag))]
        [WithDisabled(typeof(Dead))]
        private partial struct EnemyRamJob : IJobEntity, IJobEntityChunkBeginEnd
        {
            [ReadOnly] public NativeReference<PlayerSnapshot> Player;
            public NativeQueue<Hit>.ParallelWriter Hits;

            public bool OnChunkBegin(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                return Player.Value.Valid;
            }

            public void OnChunkEnd(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask, bool chunkWasExecuted)
            {
            }

            private void Execute(Entity entity, in LocalTransform transform, in CircleCollider collider, in ContactDamage damage)
            {
                var player = Player.Value.Target;

                var reach = player.Radius + collider.Radius;
                if (math.distancesq(player.Position, transform.Position.xy) <= reach * reach)
                {
                    Hits.Enqueue(new Hit { Target = player.Entity, Damage = damage.Value, Position = player.Position });
                    Hits.Enqueue(new Hit { Target = entity, Damage = RamDamage, Position = transform.Position.xy });
                }
            }
        }

        [BurstCompile]
        private struct ApplyHitsJob : IJob
        {
            public NativeQueue<Hit> Hits;
            public bool ResolveDamage;
            public float ScoreBonusPerRound;
            public int ScoreStep;
            public ComponentLookup<Health> Health;
            public ComponentLookup<Dead> Dead;
            [ReadOnly] public ComponentLookup<ScoreValue> Scores;
            public ComponentLookup<Invulnerability> Invulnerability;
            public ComponentLookup<GameState> GameState;
            public Entity GameStateEntity;
            [ReadOnly] public ComponentLookup<Explosion> Explosions;
            [ReadOnly] public ComponentLookup<LocalTransform> Transforms;
            public BufferLookup<ExplosionEvent> Events;
            public BufferLookup<ScorePopup> Popups;
            [ReadOnly] public ComponentLookup<DeathScar> Scars;
            public BufferLookup<ScarMark> ScarMarks;
            public Entity Effects;

            public void Execute()
            {
                // Stress mode: every overlap was still found and every hitting bullet marked dead;
                // only the outcome is skipped, so nothing dies and the load stays steady.
                if (!ResolveDamage)
                {
                    Hits.Clear();
                    return;
                }

                var gameState = GameState.GetRefRW(GameStateEntity);
                while (Hits.TryDequeue(out var hit))
                {
                    Apply(hit, gameState);
                }
            }

            private void Apply(Hit hit, RefRW<GameState> gameState)
            {
                var target = hit.Target;
                if (!Health.HasComponent(target) || IsImmune(target))
                {
                    return;
                }

                var health = Health.GetRefRW(target);
                health.ValueRW.Value -= hit.Damage;
                if (health.ValueRO.Value > 0)
                {
                    Spark(hit);
                    if (Dead.HasComponent(target))
                    {
                        gameState.ValueRW.EnemyHits++;
                    }

                    return;
                }

                // No Dead tag (the player): PlayerLifeSystem owns that death and its burst.
                if (!Dead.HasComponent(target))
                {
                    return;
                }

                Dead.SetComponentEnabled(target, true);
                Explode(target);
                if (Scores.HasComponent(target))
                {
                    var score = WinConditions.KillScore(Scores[target].Value, gameState.ValueRO.RoundsCleared, ScoreBonusPerRound, ScoreStep);
                    gameState.ValueRW.Score += score;
                    Popup(target, score);
                    gameState.ValueRW.Kills++;
                }
            }

            // Kills only: a culled enemy leaves quietly, and stress mode resolves no hits at all.
            private void Explode(Entity target)
            {
                if (Explosions.HasComponent(target) && Events.HasBuffer(Effects))
                {
                    Events[Effects].Add(new ExplosionEvent { Position = Transforms[target].Position.xy, Explosion = Explosions[target] });
                }

                if (Scars.HasComponent(target) && ScarMarks.HasBuffer(Effects))
                {
                    ScarMark.Post(ScarMarks[Effects], Scars[target], Transforms[target]);
                }
            }

            // A hit that doesn't kill: a few of the target's sparks where the bullet landed.
            private void Spark(Hit hit)
            {
                if (Explosions.HasComponent(hit.Target) && Events.HasBuffer(Effects) && Explosions[hit.Target].HitSparkCount > 0)
                {
                    Events[Effects].Add(new ExplosionEvent { Position = hit.Position, Explosion = Explosions[hit.Target].Hit() });
                }
            }

            private void Popup(Entity target, int score)
            {
                if (Popups.HasBuffer(Effects))
                {
                    ScorePopup.Post(Popups[Effects], Transforms[target].Position.xy, score, PopupKind.Score);
                }
            }

            // Already dead (killed earlier in this queue), or inside i-frames. A hit that lands on a
            // vulnerable target starts its i-frames, so a second hit in the same step is absorbed.
            private bool IsImmune(Entity target)
            {
                if (Dead.HasComponent(target) && Dead.IsComponentEnabled(target))
                {
                    return true;
                }

                if (!Invulnerability.HasComponent(target))
                {
                    return false;
                }

                var invulnerability = Invulnerability.GetRefRW(target);
                if (invulnerability.ValueRO.Remaining > 0f)
                {
                    return true;
                }

                invulnerability.ValueRW.Remaining = invulnerability.ValueRO.OnHit;
                return false;
            }
        }
    }
}
