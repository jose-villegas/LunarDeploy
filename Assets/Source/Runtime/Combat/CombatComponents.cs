using Unity.Entities;
using Unity.Mathematics;

namespace LunarDeploy.Combat
{
    public struct CircleCollider : IComponentData
    {
        public float Radius;
    }

    public struct Health : IComponentData
    {
        public int Value;
        public int Max;
    }

    /// <summary>Damage dealt to whatever this entity touches: bullets, and enemy bodies ramming the player.</summary>
    public struct ContactDamage : IComponentData
    {
        public int Value;
    }

    public struct ScoreValue : IComponentData
    {
        public int Value;
    }

    /// <summary>
    /// Enabled = destroy at the end of this step. Systems mark instead of destroying, so an entity
    /// that is both hit and culled in one step is destroyed exactly once, in one batch.
    /// </summary>
    public struct Dead : IComponentData, IEnableableComponent
    {
    }

    public struct EnemyTag : IComponentData
    {
    }

    public struct PlayerBulletTag : IComponentData
    {
    }

    public struct EnemyBulletTag : IComponentData
    {
    }

    /// <summary>A pending damage event, applied single-threaded after the parallel collision passes.</summary>
    public struct Hit
    {
        public Entity Target;
        public int Damage;

        /// <summary>Where it landed: the bullet, or the rammed body.</summary>
        public float2 Position;
    }
}
