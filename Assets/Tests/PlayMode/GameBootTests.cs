using System.Collections;
using LunarDeploy.Presentation.Audio;
using LunarDeploy.Presentation.Hud;
using LunarDeploy.Presentation.Loading;
using LunarDeploy.Simulation;
using NUnit.Framework;
using Unity.Entities;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.TestTools;

namespace LunarDeploy.Tests.PlayMode
{
    /// <summary>
    /// End-to-end boot: Game.unity must load the HUD (Addressables) and the gameplay subscene
    /// (streamed), show the start menu, then leave Ready and start the round when START is pressed. Guards the one failure no EditMode test
    /// sees: a loader that never starts the game, leaving it frozen in Ready with no error.
    /// </summary>
    internal class GameBootTests
    {
        private const float TimeoutSeconds = 30f;

        [UnityTest]
        public IEnumerator GameScene_Boots_HudLoadedAndRoundPlaying()
        {
            Application.runInBackground = true;
            yield return SceneManager.LoadSceneAsync("Game");

            var deadline = Time.realtimeSinceStartup + TimeoutSeconds;
            Button start = null;
            while (Time.realtimeSinceStartup < deadline && !Booted())
            {
                // The start menu is the result dialog's button, relabelled START, once it's clickable.
                start ??= StartButton();
                if (start != null && Phase() == GamePhase.Ready)
                {
                    start.onClick.Invoke();
                }

                yield return null;
            }

            Assert.That(Object.FindAnyObjectByType<HudPresenter>(), Is.Not.Null, "HUD was not instantiated through Addressables");
            Assert.That(Object.FindAnyObjectByType<SoundCues>(), Is.Not.Null, "sound cues not wired on the HUD");
            Assert.That(Phase(), Is.EqualTo(GamePhase.Playing), "the round never left Ready");
            Assert.That(Object.FindAnyObjectByType<LoadingScreen>(), Is.Null, "loading screen still showing");
        }

        private static Button StartButton()
        {
            var hud = Object.FindAnyObjectByType<HudView>();
            var dialog = hud != null ? hud.GetComponentInChildren<CanvasGroup>() : null;
            return dialog != null && dialog.interactable ? dialog.GetComponentInChildren<Button>() : null;
        }

        private static bool Booted()
        {
            // The loader hides its screen a frame after the phase flips; wait for both, not the first.
            return Object.FindAnyObjectByType<HudPresenter>() != null
                && Phase() == GamePhase.Playing
                && Object.FindAnyObjectByType<LoadingScreen>() == null;
        }

        private static GamePhase? Phase()
        {
            var world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return null;
            }

            using var query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<GameState>());
            return query.TryGetSingleton(out GameState state) ? state.Phase : null;
        }
    }
}
