using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace LunarDeploy.Effects
{
    /// <summary>
    /// The background spring-mass grid (Geometry Wars style). Points sit at
    /// <see cref="Rest"/> positions; the buffers hold how far each is pushed and how fast it moves.
    /// </summary>
    public struct Grid : IComponentData
    {
        public int Columns;
        public int Rows;
        public float Spacing;
        public float2 Origin;

        /// <summary>Scroll offset in [0, Spacing): the grid drifts down, 1942-style.</summary>
        public float Scroll;

        /// <summary>
        /// Scroll wraps so far, mod <see cref="Rows"/>. On a wrap every point takes the state of the
        /// row above, so its mesh-space row is its index plus this: what's drawn in mesh space
        /// (death scars) stays on the same patch of grid.
        /// </summary>
        public int Wraps;
        public float ScrollSpeed;

        /// <summary>Pull toward the neighbours' displacement: how far a push spreads as a wave.</summary>
        public float Stiffness;

        /// <summary>Pull back toward rest: how fast the grid settles.</summary>
        public float Anchor;

        /// <summary>Velocity lost per second (exponential).</summary>
        public float Damping;

        /// <summary>An explosion pushes within ExplosionRadius + ExplosionRadiusPerTrauma × its trauma.</summary>
        public float ExplosionRadius;
        public float ExplosionRadiusPerTrauma;

        /// <summary>Kick at an explosion's centre, per unit of trauma.</summary>
        public float ExplosionKickPerTrauma;

        public float WakeRadius;

        /// <summary>The ship's wake push, per second.</summary>
        public float WakeStrength;

        /// <summary>Extra line brightness per unit of displacement.</summary>
        public float GlowPerUnit;

        /// <summary>Each bullet pushes the four points around it away, per second.</summary>
        public float BulletStrength;

        /// <summary>Player bullets push BulletStrength × this per weapon level, so each power-up warps the grid visibly more.</summary>
        public float PlayerBulletGrowth;

        public int Count => Columns * Rows;

        public float2 Rest(int index)
        {
            return Origin + new float2(index % Columns, index / Columns) * Spacing;
        }

        /// <summary>A world position in grid units (column, row), accounting for the scroll.</summary>
        public float2 ToGrid(float2 world)
        {
            return (world + new float2(0f, Scroll) - Origin) / Spacing;
        }
    }

    /// <summary>How far one grid point is pushed from rest.</summary>
    [InternalBufferCapacity(0)]
    public struct GridDisplacement : IBufferElementData
    {
        public float2 Value;
    }

    /// <summary>How fast one grid point moves. Separate from displacement so spring forces read one buffer and write the other.</summary>
    [InternalBufferCapacity(0)]
    public struct GridVelocity : IBufferElementData
    {
        public float2 Value;
    }

    /// <summary>
    /// The death scars' map and look: a render texture in the grid's mesh space,
    /// <see cref="TexelsPerSquare"/> texels a square, faded over <see cref="FadeSeconds"/>.
    /// </summary>
    public struct GridScarSettings : IComponentData
    {
        public UnityObjectRef<Material> Surface;
        public UnityObjectRef<Material> Paint;
        public int TexelsPerSquare;
        public float FadeSeconds;
        public float LineTexels;

        /// <summary>Whether any scar is still alive: when not, the map's fade and the grid's scar surface are skipped.</summary>
        public bool Visible;
    }

    /// <summary>The grid lines' material, drawn by <see cref="GridRenderSystem"/>.</summary>
    public struct GridMaterial : IComponentData
    {
        public UnityObjectRef<Material> Value;
    }
}
