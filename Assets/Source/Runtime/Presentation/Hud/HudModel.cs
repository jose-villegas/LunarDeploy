using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using LunarDeploy.Presentation.Scores;
using LunarDeploy.Simulation;

namespace LunarDeploy.Presentation.Hud
{
    /// <summary>What the HUD shows, copied out of the simulation once per frame.</summary>
    public readonly struct HudSnapshot
    {
        public readonly GameState State;
        public readonly int Health;
        public readonly int MaxHealth;

        /// <summary>Pre-formatted by the presenter, which only rebuilds it when the progress changes.</summary>
        public readonly string ObjectiveText;

        public HudSnapshot(in GameState state, int health, int maxHealth, string objectiveText)
        {
            State = state;
            Health = health;
            MaxHealth = maxHealth;
            ObjectiveText = objectiveText;
        }
    }

    /// <summary>One line of the high-score table, formatted for display.</summary>
    public readonly struct HighScoreRow
    {
        public readonly string Rank;
        public readonly string Score;
        public readonly string Detail;

        public HighScoreRow(string rank, string score, string detail)
        {
            Rank = rank;
            Score = score;
            Detail = detail;
        }
    }

    /// <summary>
    /// The HUD's state. Plain C# with the standard .NET change interface: no UI framework types, so
    /// it is unit-testable and survives a UI technology swap. Raises a change only when a value
    /// actually changes, so strings are formatted once per change, not once per frame.
    /// </summary>
    public sealed class HudModel : INotifyPropertyChanged
    {
        private readonly List<HighScoreRow> highScoreRows = new();

        private bool hasSnapshot;
        private HudSnapshot current;
        private int storedBest;
        private int shownBest = -1;

        public event PropertyChangedEventHandler PropertyChanged;

        public string ScoreText { get; private set; } = "0";

        /// <summary>0 to 1.</summary>
        public float HealthFraction { get; private set; } = 1f;

        public int Lives { get; private set; }

        /// <summary>The life a heal past full health just added; notified once per new life.</summary>
        public int RestoredLife { get; private set; } = -1;

        public bool IsHealthLow { get; private set; }

        public string RoundText { get; private set; } = "ROUND 1";

        public string ObjectiveText { get; private set; } = string.Empty;

        public GamePhase Phase { get; private set; }

        public string ResultTitle { get; private set; } = string.Empty;

        public string ResultDetail { get; private set; } = string.Empty;

        /// <summary>"HI" plus the higher of the saved best and the score being played.</summary>
        public string BestText { get; private set; } = string.Empty;

        public IReadOnlyList<HighScoreRow> HighScoreRows => highScoreRows;

        /// <summary>Row of the round that just ended, or <see cref="HighScores.NotRanked"/>.</summary>
        public int NewHighScoreRank { get; private set; } = HighScores.NotRanked;

        /// <summary>At or below this fraction of max health, the bar turns red and blinks.</summary>
        public float LowHealthFraction { get; set; } = 0.34f;

        /// <summary>Returns true on the one snapshot where the round ends, to record its score once.</summary>
        public bool Apply(in HudSnapshot snapshot)
        {
            var first = !hasSnapshot;
            hasSnapshot = true;
            var state = snapshot.State;
            var previous = current.State;

            if (first || state.Score != previous.Score)
            {
                ScoreText = FormatNumber(state.Score);
                Notify(nameof(ScoreText));
                RefreshBest(state.Score);
            }

            ApplyLives(snapshot, first);

            if (first || state.RoundsCleared != previous.RoundsCleared)
            {
                RoundText = "ROUND " + (state.RoundsCleared + 1).ToString(CultureInfo.InvariantCulture);
                Notify(nameof(RoundText));
            }

            if (first || snapshot.ObjectiveText != current.ObjectiveText)
            {
                ObjectiveText = snapshot.ObjectiveText ?? string.Empty;
                Notify(nameof(ObjectiveText));
            }

            if (first || snapshot.Health != current.Health || snapshot.MaxHealth != current.MaxHealth)
            {
                ApplyHealth(snapshot.Health, snapshot.MaxHealth, first);
            }

            var roundEnded = false;
            if (first || state.Phase != previous.Phase)
            {
                roundEnded = state.Phase.IsRoundOver() && (first || !previous.Phase.IsRoundOver());
                ApplyPhase(state);
            }

            current = snapshot;
            return roundEnded;
        }

        /// <summary>Shows the saved board; <paramref name="newRank"/> marks the round that just made it.</summary>
        public void SetHighScores(IReadOnlyList<HighScoreEntry> entries, int newRank)
        {
            highScoreRows.Clear();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                highScoreRows.Add(new HighScoreRow(
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    FormatNumber(entry.Score),
                    entry.Victory ? "VICTORY" : "ROUNDS " + entry.Rounds.ToString(CultureInfo.InvariantCulture)));
            }

            NewHighScoreRank = newRank;
            storedBest = entries.Count > 0 ? entries[0].Score : 0;
            Notify(nameof(HighScoreRows));
            RefreshBest(current.State.Score);
        }

        internal static string FormatNumber(int value)
        {
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        internal static string FormatTime(float seconds)
        {
            var whole = (int)seconds;
            return (whole / 60).ToString(CultureInfo.InvariantCulture) + ":" + (whole % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        private void ApplyLives(in HudSnapshot snapshot, bool first)
        {
            var state = snapshot.State;
            if (first || state.Lives != current.State.Lives)
            {
                // Mid-round, lives only rise when a heal past full health starts a new one (a restart changes the phase too).
                var restored = !first && state.Lives > current.State.Lives && state.IsPlaying && current.State.IsPlaying;
                Lives = state.Lives;
                Notify(nameof(Lives));
                if (restored)
                {
                    RestoredLife = state.Lives - 1;
                    Notify(nameof(RestoredLife));
                }
            }
        }

        private void ApplyHealth(int health, int maxHealth, bool first)
        {
            HealthFraction = maxHealth > 0 ? Math.Clamp((float)health / maxHealth, 0f, 1f) : 0f;
            Notify(nameof(HealthFraction));

            // Zero health is the respawn frame, not a warning state; the bar is simply empty.
            var low = health > 0 && HealthFraction <= LowHealthFraction;
            if (first || low != IsHealthLow)
            {
                IsHealthLow = low;
                Notify(nameof(IsHealthLow));
            }
        }

        // The result text is built once, when the round ends, from the final stats.
        private void ApplyPhase(in GameState state)
        {
            Phase = state.Phase;
            ResultTitle = state.Phase == GamePhase.Victory ? "VICTORY" : state.Phase == GamePhase.GameOver ? "GAME OVER" : string.Empty;
            ResultDetail = !state.Phase.IsRoundOver()
                ? string.Empty
                : "SCORE " + FormatNumber(state.Score)
                    + "   TIME " + FormatTime(state.ElapsedSeconds)
                    + "\nKILLS " + FormatNumber(state.Kills)
                    + "   ROUNDS " + state.RoundsCleared.ToString(CultureInfo.InvariantCulture);

            Notify(nameof(ResultTitle));
            Notify(nameof(ResultDetail));
            Notify(nameof(Phase));
        }

        private void RefreshBest(int score)
        {
            var best = Math.Max(storedBest, score);
            if (best == shownBest)
            {
                return;
            }

            shownBest = best;
            BestText = "HI " + FormatNumber(best);
            Notify(nameof(BestText));
        }

        private void Notify(string property)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }
}
