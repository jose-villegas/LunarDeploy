using Unity.Entities;
using Unity.Mathematics;

namespace LunarDeploy.Simulation
{
    public struct Velocity : IComponentData
    {
        public float2 Value;
    }
}
