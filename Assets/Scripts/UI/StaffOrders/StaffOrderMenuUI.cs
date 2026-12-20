using System.Collections.Generic;
using Managers;
using StaffOrders;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UI.StaffOrders
{
    /// <summary>
    /// Контекстное меню приказов по клику на сотруднике.
    /// В шапке — портрет, имя и роль, ниже — приказы и настройка обязанностей.
    /// Пока меню открыто, игра на паузе.
    /// </summary>
    public class StaffOrderMenuUI : MonoBehaviour
    {
        [SerializeField] private StaffOrderCatalog catalog;

        [Header("Шапка")]
        [SerializeField] private StaffPortraitUI portrait;
        [SerializeField] private TextMeshProUGUI nameText;
        [SerializeField] private TextMeshProUGUI roleText;

        [Header("Список")]
        [Tooltip("Панель меню. Пивот — левый верхний угол: меню открывается вправо-вниз от курсора.")]
        [SerializeField] private RectTransform panel;
        [SerializeField] private Transform itemsContainer;
        [SerializeField] private StaffOrderMenuItemUI itemPrefab;

        [Header("Закрытие")]
        [Tooltip("Прозрачная подложка на весь экран: клик мимо меню закрывает его.")]
        [SerializeField] private Button backgroundButton;

        [Header("Связи")]
        [SerializeField] private ActionConfigPopupUI tacticsPopup;

        private readonly List<StaffOrderMenuItemUI> _items = new List<StaffOrderMenuItemUI>();
        private StaffController _staff;
        private int _openedFrame;
        private int _closedFrame = -1;
        private MainUIManager _pauseOwner;
        private float _preferredWidth;
        private Vector2 _screenPosition;

        public bool IsOpen { get; private set; }
        public bool BlocksWorldInput => IsOpen || Time.frameCount == _closedFrame;

        private static bool CanInteract(StaffController staff) =>
            staff != null && staff.isActiveAndEnabled && staff.IsOnDuty();

        private void OnEnable() => UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocaleChanged += RefreshName;

        private void RefreshName(UnityEngine.Localization.Locale locale)
        {
            if (_staff != null && nameText != null) nameText.text = _staff.characterName;
        }

        private void Awake()
        {
            if (panel != null) _preferredWidth = panel.rect.width;
            if (backgroundButton != null) backgroundButton.onClick.AddListener(Close);
            if (tacticsPopup == null) tacticsPopup = FindFirstObjectByType<ActionConfigPopupUI>(FindObjectsInactive.Include);
        }

        private void Update()
        {
            if (!IsOpen) return;

            // Сотрудник ушёл домой или удалён, пока меню было открыто.
            if (!CanInteract(_staff))
            {
                Close();
                return;
            }

            // ПКМ, которым меню открыли, приходит и сюда в том же кадре — его пропускаем.
            if (Time.frameCount == _openedFrame) return;

            // ПКМ мимо меню тоже закрывает его: подложка-кнопка ловит только левый клик.
            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1))
            {
                Close();
            }
        }

        public void Open(StaffController staff, Vector2 screenPosition)
        {
            if (!CanInteract(staff)) return;
            if (catalog == null)
            {
                Debug.LogError("[StaffOrderMenuUI] Не назначен каталог приказов (StaffOrderCatalog).");
                return;
            }

            _staff = staff;
            _openedFrame = Time.frameCount;
            transform.SetAsLastSibling();
            if (!IsOpen)
            {
                gameObject.SetActive(true);
                if (!isActiveAndEnabled) return;
                IsOpen = true;
                _pauseOwner = MainUIManager.Instance;
                _pauseOwner?.PushPause();
            }

            FillHeader();
            RebuildItems();
            _screenPosition = screenPosition;
            PlaceAt(screenPosition);
        }

        private void OnRectTransformDimensionsChange()
        {
            if (IsOpen) PlaceAt(_screenPosition);
        }

        public void Close()
        {
            if (!IsOpen) return;

            gameObject.SetActive(false);
        }

        private void OnDisable()
        {
            UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocaleChanged -= RefreshName;
            if (!IsOpen) return;
            IsOpen = false;
            _closedFrame = Time.frameCount;
            _staff = null;
            if (_pauseOwner != null) _pauseOwner.PopPause();
            _pauseOwner = null;
        }

        private void FillHeader()
        {
            if (portrait != null) portrait.Show(_staff);
            if (nameText != null) nameText.text = _staff.characterName;
            if (roleText != null)
            {
                var label = roleText.GetComponent<LocalizedText>() ?? roleText.gameObject.AddComponent<LocalizedText>();
                label.SetReference(GameText.Table, StaffRoleNames.GetKey(_staff.currentRole));
            }
        }

        private void RebuildItems()
        {
            foreach (var item in _items)
            {
                if (item == null) continue;
                // Destroy отложен до конца кадра, а высота меню нужна уже при открытии.
                item.gameObject.SetActive(false);
                Destroy(item.gameObject);
            }
            _items.Clear();

            if (itemPrefab == null || itemsContainer == null) return;

            foreach (var definition in catalog.GetOrdersFor(_staff))
            {
                // Невыполнимый сейчас приказ показываем серым, а не прячем: игрок видит, что такой приказ вообще есть.
                bool canBeOrdered = definition.Action.CanBeOrdered(_staff);
                AddItem(definition.Label, definition.LabelKey, canBeOrdered, () => GiveOrder(definition));
            }

            if (tacticsPopup != null)
            {
                AddItem(null, "order.tactics", true, OpenTactics).ShowAsSettings();
            }
        }

        private StaffOrderMenuItemUI AddItem(string label, string key, bool isInteractable, System.Action onClick)
        {
            var item = Instantiate(itemPrefab, itemsContainer);
            item.Setup(label, isInteractable, onClick, key);
            _items.Add(item);
            return item;
        }

        private void GiveOrder(StaffOrderDefinition definition)
        {
            var staff = _staff;
            if (!CanInteract(staff) ||
                !definition.IsAvailableFor(staff) || !definition.Action.CanBeOrdered(staff))
            {
                Close();
                return;
            }
            var order = catalog.CreateOrder(definition);
            Close();

            if (DirectorAvatarController.Instance != null)
            {
                DirectorAvatarController.Instance.GiveOrder(staff, order);
            }
            else
            {
                staff.ReceiveOrder(order);
            }
        }

        private void OpenTactics()
        {
            if (CanInteract(_staff) && tacticsPopup != null) tacticsPopup.OpenForStaff(_staff);
            Close();
        }

        private void PlaceAt(Vector2 screenPosition)
        {
            if (panel == null) return;

            var parent = panel.parent as RectTransform;
            if (parent == null) return;

            var canvas = GetComponentInParent<Canvas>();
            Camera eventCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screenPosition, eventCamera, out var localPoint))
            {
                return;
            }

            // Размер панели зависит от числа пунктов, поэтому сначала пересчитываем раскладку, потом прижимаем к краям.
            Rect bounds = parent.rect;
            const float margin = 8f;
            if (bounds.width <= 2 * margin || bounds.height <= 2 * margin) return;
            panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                Mathf.Min(_preferredWidth, bounds.width - 2 * margin));
            LayoutRebuilder.ForceRebuildLayoutImmediate(panel);
            Vector2 size = panel.rect.size;
            localPoint.x = Mathf.Clamp(localPoint.x, bounds.xMin + margin, bounds.xMax - size.x - margin);
            localPoint.y = Mathf.Clamp(localPoint.y, bounds.yMin + size.y + margin, bounds.yMax - margin);

            panel.localPosition = localPoint;
        }
    }
}
