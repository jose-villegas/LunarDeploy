using System.Collections.Generic;
using UnityEngine;

namespace LunarDeploy.Rules
{
    /// <summary>
    /// A level's rules as a designer-editable asset: starting lives and how the level is won.
    /// Each win condition is a stat (<see cref="WinConditionKind"/>) and the target to reach.
    /// </summary>
    [CreateAssetMenu(menuName = "Lunar Deploy/Level Rules", fileName = "LevelRules")]
    public class LevelRules : ScriptableObject
    {
        [SerializeField, Min(1)] private int startingLives = 3;
        [SerializeField] private WinMode winMode = WinMode.Any;

        [Tooltip("Each target grows by its Growth Per Win every time the level is won; losing keeps it.")]
        [SerializeField] private List<WinConditionElement> winConditions = new();

        [Tooltip("Each round cleared adds this fraction to every kill's score (0.25 = +25% per round).")]
        [SerializeField, Range(0f, 1f)] private float scoreBonusPerRound = 0.25f;

        [Tooltip("Kill scores round to a multiple of this (50: 215 becomes 200, 225 becomes 250).")]
        [SerializeField, Min(1)] private int scoreStep = 50;

        [Tooltip("Seconds of play after a power pickup drops before another can: paces the gun's upgrades.")]
        [SerializeField, Min(0f)] private float powerDropCooldown = 20f;

        [Tooltip("No health pickup drops while this many are on the board, so healing can't pile up.")]
        [SerializeField, Min(0)] private int maxHealthPickups = 3;

        [Tooltip("Pity: health chances rise by up to this fraction of themselves as the player's health (every life) runs out.")]
        [SerializeField, Range(0f, 1f)] private float healthPity = 0.15f;

        [Tooltip("Pity: power chances rise by up to this fraction of themselves as the gun trails the pace below.")]
        [SerializeField, Range(0f, 1f)] private float powerPity = 0.3f;

        [Tooltip("The pace power pity measures against: the gun is expected at max after this many rounds cleared.")]
        [SerializeField, Min(1)] private int powerPaceRounds = 10;

        public int StartingLives => startingLives;
        public WinMode WinMode => winMode;
        public IReadOnlyList<WinConditionElement> WinConditions => winConditions;
        public float ScoreBonusPerRound => scoreBonusPerRound;
        public int ScoreStep => scoreStep;
        public float PowerDropCooldown => powerDropCooldown;
        public int MaxHealthPickups => maxHealthPickups;
        public float HealthPity => healthPity;
        public float PowerPity => powerPity;
        public int PowerPaceRounds => powerPaceRounds;
    }
}
