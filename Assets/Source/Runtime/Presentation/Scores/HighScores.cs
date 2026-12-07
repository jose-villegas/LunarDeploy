using System;
using System.Collections.Generic;
using UnityEngine;

namespace LunarDeploy.Presentation.Scores
{
    /// <summary>One finished round on the board.</summary>
    [Serializable]
    public struct HighScoreEntry
    {
        [SerializeField] private int score;
        [SerializeField] private int rounds;
        [SerializeField] private bool victory;

        public int Score => score;

        /// <summary>Rounds cleared.</summary>
        public int Rounds => rounds;

        public bool Victory => victory;

        public HighScoreEntry(int score, int rounds, bool victory)
        {
            this.score = score;
            this.rounds = rounds;
            this.victory = victory;
        }
    }

    /// <summary>
    /// The top scores, highest first, saved as JSON in PlayerPrefs: the registry on Windows,
    /// IndexedDB on WebGL, with no manual filesystem sync. Plain C#, so the ranking and
    /// persistence rules are unit-tested (under their own key) without a player or a UI.
    /// </summary>
    public sealed class HighScores
    {
        public const int NotRanked = -1;
        public const int Capacity = 5;
        public const string PlayerPrefsKey = "HighScores";

        private readonly string key;
        private readonly List<HighScoreEntry> entries = new();

        public IReadOnlyList<HighScoreEntry> Entries => entries;

        /// <summary>Levels won so far; each win raises the next round's targets.</summary>
        public int Wins { get; private set; }

        public HighScores(string playerPrefsKey)
        {
            key = playerPrefsKey;
            Load();
        }

        /// <summary>
        /// Adds a finished round if it makes the board and saves. Returns its rank (0 = best), or
        /// <see cref="NotRanked"/>. A tie ranks below the score already there: first to reach it keeps it.
        /// </summary>
        public int Record(in HighScoreEntry entry)
        {
            if (entry.Score <= 0)
            {
                return NotRanked;
            }

            var score = entry.Score;
            var rank = entries.FindIndex(existing => score > existing.Score);
            if (rank < 0)
            {
                rank = entries.Count;
            }

            if (rank >= Capacity)
            {
                return NotRanked;
            }

            entries.Insert(rank, entry);
            if (entries.Count > Capacity)
            {
                entries.RemoveAt(entries.Count - 1);
            }

            Save();
            return rank;
        }

        /// <summary>
        /// A run that continued after a victory: drops its earlier entry (if still on the board),
        /// then records the new one, so one run never takes two rows.
        /// </summary>
        public int Replace(in HighScoreEntry previous, in HighScoreEntry entry)
        {
            var old = previous;
            var index = entries.FindIndex(existing => existing.Score == old.Score && existing.Rounds == old.Rounds && existing.Victory == old.Victory);
            if (index >= 0)
            {
                entries.RemoveAt(index);
            }

            return Record(entry);
        }

        public void AddWin()
        {
            Wins++;
            Save();
        }

        private void Save()
        {
            PlayerPrefs.SetString(key, JsonUtility.ToJson(new Board { entries = entries.ToArray(), wins = Wins }));
            PlayerPrefs.Save();
        }

        // Missing or corrupt data starts an empty board rather than breaking the game.
        private void Load()
        {
            Board board = null;
            try
            {
                var json = PlayerPrefs.GetString(key, string.Empty);
                board = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<Board>(json);
            }
            catch (ArgumentException exception)
            {
                Debug.LogWarning("[HighScores] Ignoring unreadable board: " + exception.Message);
            }

            if (board?.entries == null)
            {
                return;
            }

            Wins = Mathf.Max(0, board.wins);
            entries.AddRange(board.entries);
            entries.Sort((a, b) => b.Score.CompareTo(a.Score));
            if (entries.Count > Capacity)
            {
                entries.RemoveRange(Capacity, entries.Count - Capacity);
            }
        }

        // JsonUtility cannot serialize a bare array or list; it needs a wrapper object.
        [Serializable]
        private sealed class Board
        {
            public HighScoreEntry[] entries;
            public int wins;
        }
    }
}
