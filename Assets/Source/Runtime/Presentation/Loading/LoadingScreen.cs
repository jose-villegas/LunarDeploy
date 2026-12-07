using System.Globalization;
using TMPro;
using UnityEngine;

namespace LunarDeploy.Presentation.Loading
{
    /// <summary>uGUI loading overlay, present in the scene from the first frame (it is not loaded itself).</summary>
    [RequireComponent(typeof(CanvasGroup))]
    public class LoadingScreen : MonoBehaviour
    {
        [SerializeField] private RectTransform progressFill;
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private Color errorColor = new(1f, 0.3f, 0.42f);

        private CanvasGroup group;
        private int shownPercent = -1;

        private void Awake()
        {
            group = GetComponent<CanvasGroup>();
        }

        internal void Show()
        {
            group.alpha = 1f;
            group.blocksRaycasts = true;
            SetProgress(0f);
        }

        internal void SetProgress(float fraction)
        {
            progressFill.anchorMax = new Vector2(fraction, 1f);

            // Text only changes on a new whole percent, so no string is built per frame.
            var percent = Mathf.FloorToInt(fraction * 100f);
            if (percent != shownPercent)
            {
                shownPercent = percent;
                statusText.SetText("LOADING  " + percent.ToString(CultureInfo.InvariantCulture) + "%");
            }
        }

        internal void ShowError(string message)
        {
            statusText.color = errorColor;
            statusText.SetText("Failed to load. Reload the page.\n<size=60%>" + message + "</size>");
        }

        internal void Hide()
        {
            group.alpha = 0f;
            group.blocksRaycasts = false;
            gameObject.SetActive(false);
        }
    }
}
