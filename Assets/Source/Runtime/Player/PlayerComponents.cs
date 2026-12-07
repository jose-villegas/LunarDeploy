using Unity.Entities;

namespace LunarDeploy.Player
{
    public struct PlayerTag : IComponentData
    {
    }

    public struct PlayerMovement : IComponentData
    {
        public float Speed;
        public float FocusSpeed;

        /// <summary>Half the plane's size, kept inside the playfield edge.</summary>
        public float BoundsMargin;

        /// <summary>Bank at full sideways speed: roll around the ship's own axis, radians.</summary>
        public float LeanRoll;

        /// <summary>Nose turn toward the move at full sideways speed, radians.</summary>
        public float LeanTilt;

        /// <summary>How fast the lean follows the input (exponential, per second).</summary>
        public float LeanSharpness;

        /// <summary>Current lean, -1 (full left) to 1 (full right).</summary>
        public float Lean;
    }

    /// <summary>While <see cref="Remaining"/> is above zero, nothing hurts the player.</summary>
    public struct Invulnerability : IComponentData
    {
        public float Remaining;
        public float OnHit;
        public float OnRespawn;

        /// <summary>The ship flashes on and off at this period (seconds) while invulnerable.</summary>
        public float BlinkInterval;
    }

    public struct PlayerSpawn : IComponentData
    {
        public Unity.Mathematics.float3 Position;
    }
}
