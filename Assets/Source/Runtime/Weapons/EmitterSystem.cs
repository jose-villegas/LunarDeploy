using LunarDeploy.Player;
using LunarDeploy.Simulation;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace LunarDeploy.Weapons
{
    [BurstCompile]
    [UpdateInGroup(typeof(GameplaySystemGroup))]
    [UpdateBefore(typeof(MovementSystem))]
    public partial struct EmitterSystem : ISystem
    {
        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<Playfield>();
            state.RequireForUpdate<EndFixedStepSimulationEntityCommandBufferSystem.Singleton>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            SystemAPI.TryGetSingletonEntity<PlayerTag>(out var player);
            SystemAPI.TryGetSingleton<Stress>(out var stress);

            new EmitJob
            {
                Commands = SystemAPI.GetSingleton<EndFixedStepSimulationEntityCommandBufferSystem.Singleton>()
                    .CreateCommandBuffer(state.WorldUnmanaged)
                    .AsParallelWriter(),
                Transforms = SystemAPI.GetComponentLookup<LocalTransform>(true),
                Player = player,
                HalfExtents = SystemAPI.GetSingleton<Playfield>().HalfExtents,
                DeltaTime = SystemAPI.Time.DeltaTime,
                Multiplier = stress.Multiplier,
            }.ScheduleParallel();
        }

        [BurstCompile]
        private partial struct EmitJob : IJobEntity
        {
            public EntityCommandBuffer.ParallelWriter Commands;

            // Reads the player's position (aimed shots) and bullet prefab scales; nothing writes them here.
            [ReadOnly] public ComponentLookup<LocalTransform> Transforms;
            public Entity Player;
            public float2 HalfExtents;
            public float DeltaTime;
            public int Multiplier;

            private void Execute([ChunkIndexInQuery] int sortKey, Entity entity, ref Emitter emitter)
            {
                emitter.SinceFired += DeltaTime;
                emitter.Timer -= DeltaTime;
                if (emitter.Timer > 0f)
                {
                    return;
                }

                emitter.Timer += emitter.Interval;

                var origin = Transforms[entity].Position.xy;
                // Off-screen enemies hold fire, so nothing shoots from outside the player's view.
                if (math.any(math.abs(origin) > HalfExtents))
                {
                    return;
                }

                var aim = new float2(0f, -1f);
                if (Transforms.HasComponent(Player))
                {
                    aim = math.normalizesafe(Transforms[Player].Position.xy - origin, aim);
                }

                var bulletTransform = Transforms[emitter.BulletPrefab];
                bulletTransform.Position.xy = origin;

                var count = emitter.Count * Multiplier;
                for (var i = 0; i < count; i++)
                {
                    var direction = EmitterPatterns.Direction(emitter.Pattern, i, count, emitter.SpreadRadians, emitter.VolleyAngle, aim);
                    var bullet = Commands.Instantiate(sortKey, emitter.BulletPrefab);
                    Commands.SetComponent(sortKey, bullet, bulletTransform);
                    Commands.SetComponent(sortKey, bullet, new Velocity { Value = direction * emitter.BulletSpeed });
                }

                emitter.VolleyAngle += emitter.SpinRadians;
                emitter.SinceFired = 0f;
            }
        }
    }
}
