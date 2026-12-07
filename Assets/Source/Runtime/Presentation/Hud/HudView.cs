using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using LunarDeploy.Simulation;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace LunarDeploy.Presentation.Hud
{
    /// <summary>
    /// uGUI view of <see cref="HudModel"/>: applies each change to its widgets, shows the result
    /// dialog when the round ends, and the same dialog as the start menu (title, the saved board,
    /// music and effects volume, START) before the first round. The canvas renders through the main camera, so it stays inside
    /// the portrait viewport and the game's Bloom makes its bright parts glow.
    /// Knows nothing about ECS.
    /// </summary>
    public class HudView : MonoBehaviour
    {
        [SerializeField] private TMP_Text scoreText;
        [SerializeField] private TMP_Text bestText;
        [SerializeField] private TMP_Text roundText;
        [SerializeField] private TMP_Text objectiveText;
        [SerializeField] private RectTransform healthFill;
        [SerializeField] private UnityEngine.UI.Image healthFillImage;
        [SerializeField] private RectTransform livesContainer;
        [SerializeField] private UnityEngine.UI.Image lifeIconTemplate;

        [SerializeField] private CanvasGroup resultDialog;
        [SerializeField] private TMP_Text resultTitle;
        [SerializeField] private TMP_Text resultDetail;
        [SerializeField] private TMP_Text highScoresText;
        [SerializeField] private UnityEngine.UI.Button playAgainButton;
        [SerializeField] private GameObject volumePanel;
        [SerializeField] private UnityEngine.UI.Slider musicSlider;
        [SerializeField] private UnityEngine.UI.Slider effectsSlider;

        [SerializeField] private Color healthyColor = new(0.35f, 0.94f, 0.55f);
        [SerializeField] private Color lowHealthColor = new(1f, 0.3f, 0.42f);
        [SerializeField] private Color victoryColor = new(0.35f, 0.94f, 0.55f);
        [SerializeField] private Color gameOverColor = new(1f, 0.3f, 0.42f);
        [SerializeField] private Color newHighScoreColor = new(1f, 0.84f, 0.3f);
        [SerializeField] private Color startColor = new(0.45f, 0.9f, 1f);
        [SerializeField] private float blinkInterval = 0.18f;
        [SerializeField, Range(0f, 1f)] private float blinkOffAlpha = 0.15f;
        [SerializeField, Range(0f, 1f)] private float spentLifeAlpha = 0.18f;
        [SerializeField, Min(0.01f)] private float restorePulseSeconds = 0.45f;
        [SerializeField, Min(0f)] private float restorePulseScale = 0.8f;

        private readonly List<UnityEngine.UI.Image> lifeIcons = new();
        private readonly StringBuilder board = new();

        private HudModel model;
        private bool starting;
        private int pulsingLife = -1;
        private float pulseStarted;
        private TMP_Text buttonLabel;
        private string playAgainText;

        internal event Action PlayAgainClicked;

        internal event Action StartClicked;

        internal event Action<float> MusicVolumeChanged;

        internal event Action<float> EffectsVolumeChanged;

        private void Awake()
        {
            GetComponent<Canvas>().worldCamera = Camera.main;
            buttonLabel = playAgainButton.GetComponentInChildren<TMP_Text>();
            playAgainText = buttonLabel.text;
            playAgainButton.onClick.AddListener(OnButtonClicked);
            musicSlider.onValueChanged.AddListener(value => MusicVolumeChanged?.Invoke(value));
            effectsSlider.onValueChanged.AddListener(value => EffectsVolumeChanged?.Invoke(value));
            volumePanel.SetActive(false);
            ShowResult(false);
        }

        private void Update()
        {
            Blink();
            Pulse();
        }

        private void OnDestroy()
        {
            if (model != null)
            {
                model.PropertyChanged -= OnModelChanged;
            }
        }

        internal void Bind(HudModel hudModel)
        {
            model = hudModel;
            model.PropertyChanged += OnModelChanged;
            lifeIconTemplate.gameObject.SetActive(false);
        }

        /// <summary>One icon per starting life; spent lives stay as faded slots.</summary>
        internal void SetStartingLives(int startingLives)
        {
            while (lifeIcons.Count < startingLives)
            {
                var icon = Instantiate(lifeIconTemplate, livesContainer);
                icon.gameObject.SetActive(true);
                lifeIcons.Add(icon);
            }

            RefreshLives();
        }

        /// <summary>The result dialog as the start menu: the game's name, the saved board, the volume sliders and START.</summary>
        internal void ShowStart(float musicVolume, float effectsVolume)
        {
            starting = true;
            resultTitle.SetText("LUNAR DEPLOY");
            resultTitle.color = startColor;
            resultDetail.SetText(string.Empty);
            musicSlider.SetValueWithoutNotify(musicVolume);
            effectsSlider.SetValueWithoutNotify(effectsVolume);
            volumePanel.SetActive(true);
            buttonLabel.SetText("START");
            ShowResult(true);
        }

        internal void HideStart()
        {
            starting = false;
            volumePanel.SetActive(false);
            buttonLabel.SetText(playAgainText);
            ShowResult(false);
        }

        private void OnModelChanged(object sender, PropertyChangedEventArgs args)
        {
            switch (args.PropertyName)
            {
                case nameof(HudModel.ScoreText):
                    scoreText.SetText(model.ScoreText);
                    break;
                case nameof(HudModel.BestText):
                    bestText.SetText(model.BestText);
                    break;
                case nameof(HudModel.HighScoreRows):
                    RefreshHighScores();
                    break;
                case nameof(HudModel.RoundText):
                    roundText.SetText(model.RoundText);
                    break;
                case nameof(HudModel.ObjectiveText):
                    objectiveText.SetText(model.ObjectiveText);
                    break;
                case nameof(HudModel.HealthFraction):
                    healthFill.anchorMax = new Vector2(model.HealthFraction, 1f);
                    break;
                case nameof(HudModel.IsHealthLow):
                    healthFillImage.color = model.IsHealthLow ? lowHealthColor : healthyColor;
                    healthFillImage.canvasRenderer.SetAlpha(1f);
                    break;
                case nameof(HudModel.Lives):
                    RefreshLives();
                    break;
                case nameof(HudModel.RestoredLife):
                    pulsingLife = model.RestoredLife;
                    pulseStarted = Time.unscaledTime;
                    break;
                case nameof(HudModel.Phase):
                    RefreshResult();
                    break;
            }
        }

        private void OnButtonClicked()
        {
            if (starting)
            {
                StartClicked?.Invoke();
            }
            else
            {
                PlayAgainClicked?.Invoke();
            }
        }

        private void RefreshLives()
        {
            for (var i = 0; i < lifeIcons.Count; i++)
            {
                lifeIcons[i].canvasRenderer.SetAlpha(i < model.Lives ? 1f : spentLifeAlpha);
            }
        }

        // A new life's icon pops and settles, so the bar dropping to a third reads as a gain, not a hit.
        private void Pulse()
        {
            if (pulsingLife < 0 || pulsingLife >= lifeIcons.Count)
            {
                return;
            }

            var progress = (Time.unscaledTime - pulseStarted) / restorePulseSeconds;
            var scale = progress >= 1f ? 1f : 1f + restorePulseScale * (1f - progress) * (1f - progress);
            lifeIcons[pulsingLife].rectTransform.localScale = Vector3.one * scale;
            if (progress >= 1f)
            {
                pulsingLife = -1;
            }
        }

        private void RefreshResult()
        {
            // The start screen owns the dialog until the round begins.
            if (starting)
            {
                return;
            }

            var roundOver = model.Phase.IsRoundOver();
            resultTitle.SetText(model.ResultTitle);
            resultTitle.color = model.Phase == GamePhase.Victory ? victoryColor : gameOverColor;
            buttonLabel.SetText(model.Phase == GamePhase.Victory ? "CONTINUE" : playAgainText);
            resultDetail.SetText(model.ResultDetail);
            ShowResult(roundOver);
        }

        // Built once per board change. <pos> tags line the columns up in a proportional font.
        private void RefreshHighScores()
        {
            var highlight = "#" + ColorUtility.ToHtmlStringRGB(newHighScoreColor);
            board.Clear();
            board.Append(model.NewHighScoreRank == 0
                ? "<align=center><b><color=" + highlight + ">NEW HIGH SCORE!</color></b></align>"
                : "<align=center><b>HIGH SCORES</b></align>");

            var rows = model.HighScoreRows;
            if (rows.Count == 0)
            {
                board.Append("\n<align=center>no scores yet</align>");
            }

            for (var i = 0; i < rows.Count; i++)
            {
                var isNew = i == model.NewHighScoreRank;
                board.Append('\n');
                if (isNew)
                {
                    board.Append("<color=").Append(highlight).Append('>');
                }

                board.Append("<pos=8%>").Append(rows[i].Rank)
                    .Append("<pos=22%>").Append(rows[i].Score)
                    .Append("<pos=62%>").Append(rows[i].Detail);
                if (isNew)
                {
                    board.Append("</color>");
                }
            }

            highScoresText.SetText(board);
        }

        private void ShowResult(bool visible)
        {
            resultDialog.alpha = visible ? 1f : 0f;
            resultDialog.interactable = visible;
            resultDialog.blocksRaycasts = visible;
            if (visible && EventSystem.current != null)
            {
                // Selected, so keyboard/gamepad submit works without touching the mouse.
                EventSystem.current.SetSelectedGameObject(playAgainButton.gameObject);
            }
        }

        // CanvasRenderer alpha changes the draw without rebuilding the canvas mesh.
        private void Blink()
        {
            if (model == null || !model.IsHealthLow)
            {
                return;
            }

            var on = Mathf.Repeat(Time.unscaledTime, blinkInterval * 2f) < blinkInterval;
            healthFillImage.canvasRenderer.SetAlpha(on ? 1f : blinkOffAlpha);
        }
    }
}
