using LunarDeploy.Combat;
using LunarDeploy.Effects;
using LunarDeploy.Player;
using LunarDeploy.Weapons;
using NUnit.Framework;
using Unity.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;

namespace LunarDeploy.Tests.Effects
{
    internal class GridSystemTests
    {
        private const float Step = 1f / 60f;

        private World world;
        private EntityManager entityManager;
        private SystemHandle system;
        private Entity grid;
        private Entity effects;

        [SetUp]
        public void SetUp()
        {
            world = new World("GridSystemTest");
            entityManager = world.EntityManager;
            system = world.CreateSystem<GridSystem>();

            // 11 x 11 points, 1 unit apart, centred on the origin; no scroll unless a test sets it.
            grid = entityManager.CreateEntity(typeof(Grid));
            entityManager.SetComponentData(grid, new Grid
            {
                Columns = 11, Rows = 11, Spacing = 1f, Origin = new float2(-5f, -5f),
                Stiffness = 60f, Anchor = 4f, Damping = 2.5f,
                ExplosionRadius = 1.5f, ExplosionRadiusPerTrauma = 5f, ExplosionKickPerTrauma = 40f,
                BulletStrength = 60f, PlayerBulletGrowth = 2f,
            });
            entityManager.AddBuffer<GridDisplacement>(grid).Resize(121, Unity.Collections.NativeArrayOptions.ClearMemory);
            entityManager.AddBuffer<GridVelocity>(grid).Resize(121, Unity.Collections.NativeArrayOptions.ClearMemory);

            effects = entityManager.CreateEntity(typeof(ScreenShake));
            entityManager.AddBuffer<ExplosionEvent>(effects);
        }

        [TearDown]
        public void TearDown()
        {
            world.Dispose();
        }

        [Test]
        public void Push_InsideRadius_PointsAwayAndFadesWithDistance()
        {
            var near = GridSystem.Push(new float2(1f, 0f), float2.zero, 4f, 10f);
            var far = GridSystem.Push(new float2(3f, 0f), float2.zero, 4f, 10f);

            Assert.That(near.x, Is.GreaterThan(far.x));
            Assert.That(far.x, Is.GreaterThan(0f));
            Assert.That(GridSystem.Push(new float2(5f, 0f), float2.zero, 4f, 10f), Is.EqualTo(float2.zero));
        }

        [Test]
        public void Update_Explosion_PushesNearbyPointsOutward()
        {
            entityManager.GetBuffer<ExplosionEvent>(effects).Add(new ExplosionEvent
            {
                Position = float2.zero,
                Explosion = new Explosion { Trauma = 0.5f },
            });

            Tick(3);

            // The point one unit right of the centre (column 6, row 5) moved right, away from the blast.
            Assert.That(Displacement(6, 5).x, Is.GreaterThan(0f));
            Assert.That(Displacement(4, 5).x, Is.LessThan(0f));
        }

        [Test]
        public void Update_Bullet_PushesTheFourPointsAroundItAway()
        {
            // Between columns 5 and 6 and rows 5 and 6 (world x 0..1, y 0..1), nearer the lower-left point.
            var bullet = entityManager.CreateEntity(typeof(EnemyBulletTag), typeof(LocalTransform));
            entityManager.SetComponentData(bullet, LocalTransform.FromPosition(new float3(0.25f, 0.25f, 0f)));

            Tick(1);

            Assert.That(Displacement(5, 5).x, Is.LessThan(0f), "lower-left pushed left");
            Assert.That(Displacement(6, 6).x, Is.GreaterThan(0f), "upper-right pushed right");
            Assert.That(math.length(Displacement(5, 5)), Is.GreaterThan(math.length(Displacement(6, 6))), "nearer moves more");
        }

        [Test]
        public void BulletPush_PlayerBulletsGrowPerLevel_EnemyBulletsDoNot()
        {
            Assert.That(GridSystem.BulletPush(10f, 1.5f, 0, true), Is.EqualTo(10f));
            Assert.That(GridSystem.BulletPush(10f, 1.5f, 2, true), Is.EqualTo(22.5f).Within(1e-4f));
            Assert.That(GridSystem.BulletPush(10f, 1.5f, 2, false), Is.EqualTo(10f));
        }

        [Test]
        public void Update_PoweredUpPlayerBullet_PushesHarderThanAnEnemyBullet()
        {
            var player = entityManager.CreateEntity(typeof(PlayerTag), typeof(WeaponLevel));
            entityManager.SetComponentData(player, new WeaponLevel { Level = 2 });
            var shot = entityManager.CreateEntity(typeof(PlayerBulletTag), typeof(LocalTransform));
            entityManager.SetComponentData(shot, LocalTransform.FromPosition(new float3(-2.75f, 0.25f, 0f)));
            var enemyShot = entityManager.CreateEntity(typeof(EnemyBulletTag), typeof(LocalTransform));
            entityManager.SetComponentData(enemyShot, LocalTransform.FromPosition(new float3(2.25f, 0.25f, 0f)));

            Tick(1);

            // Same spot within their cells, far enough apart not to share points: growth 2, level 2 = 4x.
            var powered = math.length(Displacement(2, 5));
            var plain = math.length(Displacement(7, 5));
            Assert.That(powered, Is.EqualTo(plain * 4f).Within(plain * 0.01f));
        }

        [Test]
        public void Update_ShockwaveRing_PushesPointsOnItOutward_LeavesFarPointsAlone()
        {
            entityManager.AddComponentData(effects, new Shockwave { Origin = float2.zero, Radius = 2f, Active = true });
            entityManager.SetComponentData(entityManager.CreateEntity(typeof(ShockwaveSettings)), new ShockwaveSettings { GridBand = 1f, GridKick = 60f });

            Tick(1);

            // (2, 0) sits on the ring: pushed away from its centre. (-5, 0) is 3 units past it.
            Assert.That(Displacement(7, 5).x, Is.GreaterThan(0f));
            Assert.That(Displacement(0, 5), Is.EqualTo(float2.zero));
        }

        [Test]
        public void Update_AfterPush_SettlesBackToRest()
        {
            entityManager.GetBuffer<GridDisplacement>(grid).ElementAt(60).Value = new float2(0.5f, 0.5f);

            Tick(600);

            Assert.That(math.length(Displacement(5, 5)), Is.LessThan(0.01f));
        }

        [Test]
        public void Update_ScrollPassesSpacing_WrapsAndShiftsRows()
        {
            var settings = entityManager.GetComponentData<Grid>(grid);
            settings.Scroll = 0.99f;
            settings.ScrollSpeed = 1f;
            entityManager.SetComponentData(grid, settings);
            entityManager.GetBuffer<GridDisplacement>(grid).ElementAt(1 * 11 + 3).Value = new float2(0.3f, 0f);

            Tick(1);

            Assert.That(entityManager.GetComponentData<Grid>(grid).Scroll, Is.LessThan(0.1f));
            Assert.That(Displacement(3, 0).x, Is.GreaterThan(0.2f), "row 1's state moved down to row 0");
            Assert.That(entityManager.GetComponentData<Grid>(grid).Wraps, Is.EqualTo(1), "mesh-space rows follow the shift");
        }

        private float2 Displacement(int column, int row)
        {
            return entityManager.GetBuffer<GridDisplacement>(grid)[row * 11 + column].Value;
        }

        private void Tick(int steps)
        {
            for (var i = 0; i < steps; i++)
            {
                world.SetTime(new TimeData(i * Step, Step));
                system.Update(world.Unmanaged);
                entityManager.CompleteAllTrackedJobs();
            }
        }
    }
}
