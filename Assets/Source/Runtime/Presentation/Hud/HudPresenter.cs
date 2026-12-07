using LunarDeploy.Combat;
using LunarDeploy.Player;
using LunarDeploy.Presentation.Audio;
using LunarDeploy.Presentation.Scores;
using LunarDeploy.Rules;
using LunarDeploy.Simulation;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LunarDeploy.Presentation.Hud
{
    /// <summary>
    /// The bridge from the simulation into <see cref="HudModel"/> and <see cref="HudView"/> (the popups and
    /// the sound cues read the same state independently, for their own jobs). Reads the GameState, player Health and
    /// win-condition singletons once per frame into <see cref="HudModel"/>, which
    /// <see cref="HudView"/> renders, and records each finished round in <see cref="HighScores"/>.
    /// Its one write into the simulation is a request entity from the view's button (or Enter):
    /// <see cref="ContinueRequest"/> after a victory, <see cref="RestartRequest"/> after a game over.
    /// </summary>
    [RequireComponent(typeof(HudView))]
    public class HudPresenter : MonoBehaviour
    {
        [SerializeField] private float lowHealthFraction = 0.34f;

        private readonly HudModel model = new();
        private readonly ObjectiveFormatter objectives = new();

        private HudView view;
        private SoundCues sounds;
        private HighScores highScores;
        private InputAction submit;
        private int startingLives;
        private HighScoreEntry runEntry;
        private bool runRecorded;
        private bool runWon;
        private World world;
        private EntityQuery gameStateQuery;
        private EntityQuery playerQuery;
        private EntityQuery rulesQuery;

        // The HUD is instantiated by the loader after the world exists, and destroyed with the scene.
        private void Awake()
        {
            model.LowHealthFraction = lowHealthFraction;
            view = GetComponent<HudView>();
            sounds = GetComponent<SoundCues>();
            view.Bind(model);
            highScores = new HighScores(HighScores.PlayerPrefsKey);
            model.SetHighScores(highScores.Entries, HighScores.NotRanked);

            world = World.DefaultGameObjectInjectionWorld;
            var entityManager = world.EntityManager;
            gameStateQuery = entityManager.CreateEntityQuery(ComponentType.ReadOnly<GameState>());
            playerQuery = entityManager.CreateEntityQuery(ComponentType.ReadOnly<PlayerTag>(), ComponentType.ReadOnly<Health>());
            rulesQuery = entityManager.CreateEntityQuery(ComponentType.ReadOnly<WinRules>(), ComponentType.ReadOnly<WinConditionElement>());
        }

        private void OnEnable()
        {
            view.PlayAgainClicked += RequestRestart;
            view.MusicVolumeChanged += SetMusicVolume;
            view.EffectsVolumeChanged += SetEffectsVolume;

            submit = new InputAction("Submit", InputActionType.Button);
            submit.AddBinding("<Keyboard>/enter");
            submit.AddBinding("<Keyboard>/numpadEnter");
            submit.performed += OnSubmit;
            submit.Enable();
        }

        private void LateUpdate()
        {
            if (!gameStateQuery.TryGetSingleton(out GameState gameState) || !playerQuery.TryGetSingleton(out Health health))
            {
                return;
            }

            if (startingLives == 0)
            {
                startingLives = gameState.Lives;
                view.SetStartingLives(startingLives);
            }

            if (model.Apply(new HudSnapshot(gameState, health.Value, health.Max, ReadObjective(gameState))))
            {
                RecordRound(gameState);
            }
        }

        private void OnDisable()
        {
            view.PlayAgainClicked -= RequestRestart;
            view.MusicVolumeChanged -= SetMusicVolume;
            view.EffectsVolumeChanged -= SetEffectsVolume;
            submit.performed -= OnSubmit;
            submit.Dispose();
        }

        private void OnDestroy()
        {
            if (world.IsCreated)
            {
                gameStateQuery.Dispose();
                playerQuery.Dispose();
                rulesQuery.Dispose();
            }
        }

        // One board entry per run: a run that continued past a victory replaces its earlier one.
        private void RecordRound(in GameState gameState)
        {
            if (gameState.Phase == GamePhase.Victory)
            {
                highScores.AddWin();
                runWon = true;
            }

            var entry = new HighScoreEntry(gameState.Score, gameState.RoundsCleared, runWon);
            var rank = runRecorded ? highScores.Replace(runEntry, entry) : highScores.Record(entry);
            runEntry = entry;
            runRecorded = true;
            model.SetHighScores(highScores.Entries, rank);
        }

        private string ReadObjective(in GameState gameState)
        {
            if (!rulesQuery.TryGetSingletonEntity<WinRules>(out var rulesEntity))
            {
                return string.Empty;
            }

            var entityManager = world.EntityManager;
            return objectives.Format(
                entityManager.GetComponentData<WinRules>(rulesEntity).Mode,
                entityManager.GetBuffer<WinConditionElement>(rulesEntity, true),
                gameState);
        }

        private void SetMusicVolume(float volume)
        {
            sounds.MusicVolume = volume;
        }

        private void SetEffectsVolume(float volume)
        {
            sounds.EffectsVolume = volume;
        }

        private void OnSubmit(InputAction.CallbackContext context)
        {
            RequestRestart();
        }

        // The UI never edits entities directly: it posts a request that RestartSystem consumes.
        private void RequestRestart()
        {
            if (!world.IsCreated || !model.Phase.IsRoundOver())
            {
                return;
            }

            var entityManager = world.EntityManager;
            if (model.Phase == GamePhase.Victory)
            {
                using var continuing = entityManager.CreateEntityQuery(ComponentType.ReadOnly<ContinueRequest>());
                if (continuing.IsEmptyIgnoreFilter)
                {
                    entityManager.CreateEntity(typeof(ContinueRequest));
                }

                return;
            }

            using var pending = entityManager.CreateEntityQuery(ComponentType.ReadOnly<RestartRequest>());
            if (pending.IsEmptyIgnoreFilter)
            {
                entityManager.AddComponentData(entityManager.CreateEntity(), new RestartRequest { Wins = highScores.Wins });
                runRecorded = false;
                runWon = false;
            }
        }
    }
}
