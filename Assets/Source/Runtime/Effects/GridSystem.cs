using LunarDeploy.Combat;
using LunarDeploy.Player;
using LunarDeploy.Simulation;
using LunarDeploy.Weapons;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;

namespace LunarDeploy.Effects
{
    /// <summary>
    /// Steps the background grid. It lives in <see cref="GameplaySystemGroup"/>, so at game over or
    /// victory it freezes with the rest of the scene behind the result dialog. Three parallel Burst jobs: explosions and the ship's wake push points, springs pull them
    /// toward their neighbours and their rest, then points move. Runs after collisions and lost
    /// lives, so it sees this step's <see cref="ExplosionEvent"/>s before <see cref="ExplosionSystem"/> clears them.
    /// </summary>
    [BurstCompile]
    [UpdateInGroup(typeof(GameplaySystemGroup))]
    [UpdateAfter(typeof(CollisionSystem))]
    [UpdateAfter(typeof(PlayerLifeSystem))]
    public partial struct GridSystem : ISystem
    {
        private const int BatchSize = 64;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<Grid>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var deltaTime = SystemAPI.Time.DeltaTime;
            var grid = SystemAPI.GetSingletonRW<Grid>();
            var scrolled = grid.ValueRO.Scroll + grid.ValueRO.ScrollSpeed * deltaTime;
            var wrapped = scrolled >= grid.ValueRO.Spacing;
            grid.ValueRW.Scroll = scrolled % grid.ValueRO.Spacing;
            if (wrapped)
            {
                grid.ValueRW.Wraps = (grid.ValueRO.Wraps + 1) % grid.ValueRO.Rows;
            }

            var gridEntity = SystemAPI.GetSingletonEntity<Grid>();
            var displacement = SystemAPI.GetBuffer<GridDisplacement>(gridEntity).Reinterpret<float2>().AsNativeArray();
            var velocity = SystemAPI.GetBuffer<GridVelocity>(gridEntity).Reinterpret<float2>().AsNativeArray();
            var settings = grid.ValueRO;

            // On wrap every point jumps up one row, so move each row's state down one to keep ripples in place.
            var dependency = wrapped
                ? new ShiftRowsJob { Columns = settings.Columns, Displacement = displacement, Velocity = velocity }.Schedule(state.Dependency)
                : state.Dependency;

            SystemAPI.TryGetSingletonEntity<ScreenShake>(out var effects);
            SystemAPI.TryGetSingletonEntity<PlayerTag>(out var player);
            var pushed = new ImpulseJob
            {
                Grid = settings,
                Displacement = displacement,
                Velocity = velocity,
                Events = SystemAPI.GetBufferLookup<ExplosionEvent>(true),
                Effects = effects,
                Transforms = SystemAPI.GetComponentLookup<LocalTransform>(true),
                Player = player,
                DeltaTime = deltaTime,
                Waves = SystemAPI.GetComponentLookup<Shockwave>(true),
                Wave = SystemAPI.TryGetSingleton<ShockwaveSettings>(out var wave) ? wave : default,
            }.Schedule(settings.Count, BatchSize, dependency);

            // Single-threaded: each bullet writes to four shared points. A few operations per
            // bullet, so tens of thousands still fit in a fraction of a millisecond.
            var shot = new BulletJob
            {
                Grid = settings,
                Velocity = velocity,
                Strength = settings.BulletStrength * deltaTime,
                Levels = SystemAPI.GetComponentLookup<WeaponLevel>(true),
                Player = player,
            }.Schedule(pushed);

            var sprung = new SpringJob
            {
                Grid = settings,
                Displacement = displacement,
                Velocity = velocity,
                DeltaTime = deltaTime,
                Decay = math.exp(-settings.Damping * deltaTime),
            }.Schedule(settings.Count, BatchSize, shot);

            state.Dependency = new MoveJob { Displacement = displacement, Velocity = velocity, DeltaTime = deltaTime }
                .Schedule(settings.Count, BatchSize, sprung);
        }

        /// <summary>A bullet's push at a weapon level: player bullets grow by <paramref name="growth"/> per level, enemy bullets never.</summary>
        internal static float BulletPush(float strength, float growth, int level, bool playerBullet)
        {
            return playerBullet ? strength * math.pow(growth, level) : strength;
        }

        /// <summary>Radial push: 1 at the centre, easing to 0 at the edge.</summary>
        internal static float2 Push(float2 point, float2 centre, float radius, float strength)
        {
            var offset = point - centre;
            var distance = math.length(offset);
            if (distance >= radius || distance < 1e-4f)
            {
                return float2.zero;
            }

            var falloff = 1f - distance / radius;
            return offset / distance * (strength * falloff * falloff);
        }

        [BurstCompile]
        private struct ImpulseJob : IJobParallelFor
        {
            public Grid Grid;
            [ReadOnly] public NativeArray<float2> Displacement;
            public NativeArray<float2> Velocity;
            [ReadOnly] public BufferLookup<ExplosionEvent> Events;
            public Entity Effects;
            [ReadOnly] public ComponentLookup<LocalTransform> Transforms;
            public Entity Player;
            public float DeltaTime;
            [ReadOnly] public ComponentLookup<Shockwave> Waves;
            public ShockwaveSettings Wave;

            public void Execute(int index)
            {
                // Explosions happen in world space; the grid is scrolled down by Scroll.
                var point = Grid.Rest(index) + Displacement[index] - new float2(0f, Grid.Scroll);
                var kick = float2.zero;
                if (Events.HasBuffer(Effects))
                {
                    foreach (var explosion in Events[Effects])
                    {
                        var trauma = explosion.Explosion.Trauma;
                        var radius = Grid.ExplosionRadius + Grid.ExplosionRadiusPerTrauma * trauma;
                        kick += Push(point, explosion.Position, radius, Grid.ExplosionKickPerTrauma * trauma);
                    }
                }

                if (Transforms.HasComponent(Player))
                {
                    kick += Push(point, Transforms[Player].Position.xy, Grid.WakeRadius, Grid.WakeStrength * DeltaTime);
                }

                Velocity[index] += kick + RingKick(point);
            }

            // Points near the shockwave's ring are shoved outward, so the grid rolls with the wave.
            private float2 RingKick(float2 point)
            {
                if (!Waves.HasComponent(Effects) || !Waves[Effects].Active || Wave.GridBand <= 0f)
                {
                    return float2.zero;
                }

                var wave = Waves[Effects];
                var offset = point - wave.Origin;
                var distance = math.length(offset);
                var band = math.abs(distance - wave.Radius);
                if (band >= Wave.GridBand || distance < 1e-4f)
                {
                    return float2.zero;
                }

                return offset / distance * (Wave.GridKick * DeltaTime * (1f - band / Wave.GridBand));
            }
        }

        // Pushes the four points around each bullet away from it, weighted by how close each is.
        // The push is set per chunk: player and enemy bullets never share one, so it costs nothing per bullet.
        [BurstCompile]
        [WithAny(typeof(PlayerBulletTag), typeof(EnemyBulletTag))]
        private partial struct BulletJob : IJobEntity, IJobEntityChunkBeginEnd
        {
            public Grid Grid;
            public NativeArray<float2> Velocity;
            public float Strength;
            [ReadOnly] public ComponentLookup<WeaponLevel> Levels;
            public Entity Player;
            private float chunkStrength;

            public bool OnChunkBegin(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                var level = Levels.HasComponent(Player) ? Levels[Player].Level : 0;
                chunkStrength = BulletPush(Strength, Grid.PlayerBulletGrowth, level, chunk.Has<PlayerBulletTag>());
                return true;
            }

            public void OnChunkEnd(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask, bool chunkWasExecuted)
            {
            }

            private void Execute(in LocalTransform transform)
            {
                var cell = Grid.ToGrid(transform.Position.xy);
                var corner = (int2)math.floor(cell);
                var fraction = cell - corner;
                Nudge(corner, fraction, new int2(0, 0), (1f - fraction.x) * (1f - fraction.y));
                Nudge(corner, fraction, new int2(1, 0), fraction.x * (1f - fraction.y));
                Nudge(corner, fraction, new int2(0, 1), (1f - fraction.x) * fraction.y);
                Nudge(corner, fraction, new int2(1, 1), fraction.x * fraction.y);
            }

            private void Nudge(int2 corner, float2 fraction, int2 offset, float weight)
            {
                var point = corner + offset;
                if (math.any(point < 0) || point.x >= Grid.Columns || point.y >= Grid.Rows)
                {
                    return;
                }

                Velocity[point.y * Grid.Columns + point.x] += math.normalizesafe((float2)offset - fraction) * (chunkStrength * weight);
            }
        }

        // The border is pinned: a missing neighbour counts as a point at rest.
        [BurstCompile]
        private struct SpringJob : IJobParallelFor
        {
            public Grid Grid;
            [ReadOnly] public NativeArray<float2> Displacement;
            public NativeArray<float2> Velocity;
            public float DeltaTime;
            public float Decay;

            public void Execute(int index)
            {
                var column = index % Grid.Columns;
                var row = index / Grid.Columns;
                var self = Displacement[index];
                var neighbours = Neighbour(column - 1, row) + Neighbour(column + 1, row)
                    + Neighbour(column, row - 1) + Neighbour(column, row + 1);
                var force = Grid.Stiffness * (neighbours - 4f * self) - Grid.Anchor * self;
                Velocity[index] = (Velocity[index] + force * DeltaTime) * Decay;
            }

            private float2 Neighbour(int column, int row)
            {
                var inside = column >= 0 && column < Grid.Columns && row >= 0 && row < Grid.Rows;
                return inside ? Displacement[row * Grid.Columns + column] : float2.zero;
            }
        }

        [BurstCompile]
        private struct ShiftRowsJob : IJob
        {
            public int Columns;
            public NativeArray<float2> Displacement;
            public NativeArray<float2> Velocity;

            public void Execute()
            {
                var last = Displacement.Length - Columns;
                NativeArray<float2>.Copy(Displacement, Columns, Displacement, 0, last);
                NativeArray<float2>.Copy(Velocity, Columns, Velocity, 0, last);
                for (var i = last; i < Displacement.Length; i++)
                {
                    Displacement[i] = float2.zero;
                    Velocity[i] = float2.zero;
                }
            }
        }

        [BurstCompile]
        private struct MoveJob : IJobParallelFor
        {
            public NativeArray<float2> Displacement;
            [ReadOnly] public NativeArray<float2> Velocity;
            public float DeltaTime;

            public void Execute(int index)
            {
                Displacement[index] += Velocity[index] * DeltaTime;
            }
        }
    }
}
