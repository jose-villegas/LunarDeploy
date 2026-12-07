using Unity.Entities;

namespace LunarDeploy.Simulation
{
    /// <summary>
    /// Every gameplay system runs here, on the fixed step, so the simulation is independent of
    /// frame rate. Input is sampled per frame outside this group. Game over and victory freeze the
    /// whole group at one point instead of every system checking the phase.
    /// </summary>
    [UpdateInGroup(typeof(FixedStepSimulationSystemGroup))]
    public partial class GameplaySystemGroup : ComponentSystemGroup
    {
        // After a hitch the fixed step catches up by running several steps in one frame. The 1/3 s
        // default allows ~20 steps; on single-threaded web that can snowball into more slow frames.
        private const float MaximumCatchUpSeconds = 1f / 10f;

        protected override void OnCreate()
        {
            base.OnCreate();
            World.MaximumDeltaTime = MaximumCatchUpSeconds;
        }

        protected override void OnUpdate()
        {
            if (SystemAPI.TryGetSingleton<GameState>(out var gameState) && !gameState.IsPlaying)
            {
                return;
            }

            base.OnUpdate();
        }
    }
}
