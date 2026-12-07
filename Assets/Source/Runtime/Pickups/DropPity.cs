using Unity.Mathematics;

namespace LunarDeploy.Pickups
{
    /// <summary>
    /// Self-balancing drops: a struggling player's drop chances rise, up to a capped boost. Health
    /// rises with the health missing across every life; power with how far the gun trails the pace
    /// the rounds cleared expect. Pure, so it is unit-tested without a World.
    /// </summary>
    internal static class DropPity
    {
        /// <summary>
        /// Health missing, 0 (every life full) to 1 (nothing left): lives are stacked bars, so the
        /// last life's sliver counts as nearly empty.
        /// </summary>
        internal static float HealthNeed(int health, int maxHealth, int lives, int maxLives)
        {
            if (maxHealth <= 0 || maxLives <= 0)
            {
                return 0f;
            }

            var total = math.max(0, lives - 1) * maxHealth + math.max(0, health);
            return math.saturate(1f - (float)total / (maxLives * maxHealth));
        }

        /// <summary>
        /// How far the gun trails the expected pace, 0 (on pace or ahead) to 1: the pace climbs from
        /// the starting gun to <paramref name="topLevel"/> over <paramref name="paceRounds"/> rounds.
        /// </summary>
        internal static float PowerDeficit(int roundsCleared, int paceRounds, int level, int topLevel)
        {
            if (topLevel <= 0 || paceRounds <= 0)
            {
                return 0f;
            }

            var expected = math.saturate((float)roundsCleared / paceRounds);
            return math.saturate(expected - (float)level / topLevel);
        }

        /// <summary>The chance raised by up to <paramref name="maxBoost"/> of itself (0.3 = +30%) as <paramref name="need"/> goes to 1.</summary>
        internal static float Boost(float chance, float need, float maxBoost)
        {
            return math.saturate(chance * (1f + math.max(0f, maxBoost) * math.saturate(need)));
        }
    }
}
