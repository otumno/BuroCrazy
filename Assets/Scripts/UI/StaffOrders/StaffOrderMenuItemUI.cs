using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UI.StaffOrders
{
    /// <summary>
    /// Один пункт меню приказов: кнопка с текстом.
    /// </summary>
    public class StaffOrderMenuItemUI : MonoBehaviour
    {
        private const float DisabledLabelAlpha = 0.6f;

        [SerializeField] private Button button;
        [SerializeField] private TextMeshProUGUI label;

        public void ShowAsSettings()
        {
            var colors = button.colors;
            colors.normalColor = colors.selectedColor = new Color(0.16f, 0.30f, 0.32f);
            colors.highlightedColor = new Color(0.22f, 0.40f, 0.43f);
            colors.pressedColor = new Color(0.10f, 0.21f, 0.23f);
            button.colors = colors;
            label.alignment = TextAlignmentOptions.Center;
        }

        public void Setup(string text, bool isInteractable, Action onClick, string key = null)
        {
            if (label != null)
            {
                label.text = text;
                if (!string.IsNullOrWhiteSpace(key))
                {
                    var binding = label.GetComponent<LocalizedText>() ?? label.gameObject.AddComponent<LocalizedText>();
                    binding.SetReference(GameText.Table, key);
                }
                // Кнопка при отключении тонирует только фон, текст приглушаем сами.
                label.alpha = isInteractable ? 1f : DisabledLabelAlpha;
            }
            if (button == null) return;

            button.interactable = isInteractable;
            button.onClick.RemoveAllListeners();
            if (onClick != null) button.onClick.AddListener(() => onClick());
        }
    }
}
