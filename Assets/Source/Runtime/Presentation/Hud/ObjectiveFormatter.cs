using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LunarDeploy.Rules;
using LunarDeploy.Simulation;
using Unity.Entities;

namespace LunarDeploy.Presentation.Hud
{
    /// <summary>
    /// Turns the baked win conditions into the HUD objective line, e.g. "ROUNDS 2/5  or  SCORE 1,200/25,000".
    /// Rebuilds only when the whole-number progress changes, so it allocates at most once per second
    /// for a timer and otherwise only on real progress.
    /// </summary>
    public sealed class ObjectiveFormatter
    {
        private readonly StringBuilder builder = new();
        private readonly List<int> lastProgress = new();
        private WinMode lastMode;
        private int lastWins;
        private string text;

        public string Format(WinMode mode, DynamicBuffer<WinConditionElement> conditions, in GameState state)
        {
            if (text != null && !Changed(mode, conditions, state))
            {
                return text;
            }

            lastMode = mode;
            lastWins = state.Wins;
            lastProgress.Clear();
            for (var i = 0; i < conditions.Length; i++)
            {
                lastProgress.Add((int)WinConditions.Progress(conditions[i].Kind, state));
            }

            builder.Clear();
            for (var i = 0; i < conditions.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(mode == WinMode.Any ? "  or  " : "  +  ");
                }

                Append(conditions[i], state);
            }

            text = builder.ToString();
            return text;
        }

        // Exact comparison of the displayed (whole-number) progress; no hashing.
        private bool Changed(WinMode mode, DynamicBuffer<WinConditionElement> conditions, in GameState state)
        {
            if (mode != lastMode || conditions.Length != lastProgress.Count || state.Wins != lastWins)
            {
                return true;
            }

            for (var i = 0; i < conditions.Length; i++)
            {
                if ((int)WinConditions.Progress(conditions[i].Kind, state) != lastProgress[i])
                {
                    return true;
                }
            }

            return false;
        }

        private void Append(in WinConditionElement condition, in GameState state)
        {
            var progress = (int)WinConditions.Progress(condition.Kind, state);
            var target = (int)WinConditions.TargetFor(condition, state.Wins);
            switch (condition.Kind)
            {
                case WinConditionKind.SurviveSeconds:
                    builder.Append("SURVIVE ").Append(HudModel.FormatTime(progress)).Append('/').Append(HudModel.FormatTime(target));
                    break;
                case WinConditionKind.ReachScore:
                    builder.Append("SCORE ").Append(HudModel.FormatNumber(progress)).Append('/').Append(HudModel.FormatNumber(target));
                    break;
                case WinConditionKind.DestroyEnemies:
                    builder.Append("KILLS ").Append(progress.ToString(CultureInfo.InvariantCulture)).Append('/').Append(target.ToString(CultureInfo.InvariantCulture));
                    break;
                default:
                    builder.Append("ROUNDS ").Append(progress.ToString(CultureInfo.InvariantCulture)).Append('/').Append(target.ToString(CultureInfo.InvariantCulture));
                    break;
            }
        }
    }
}
