using UnityEngine;
using UnityEngine.EventSystems;
using System.Linq;
using System.Collections;
using Managers;
using UI;
using UI.StaffOrders;
using Clinch;

public class PlayerInputController : MonoBehaviour
{
    // --- ДЕБАГ ФЛАГИ ---
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    public static bool DebugForceBookkeeping = false;
#endif
    // --------------------
    
    [Header("Настройки")]
    public Camera mainCamera;
    public LayerMask movementLayerMask;
    public GameObject clickMarkerPrefab;
	
    [Tooltip("Слои коллайдеров персонала для взаимодействия по ЛКМ и ПКМ")]
    public LayerMask staffInteractionLayerMask;

    [Header("Ссылки для взаимодействия")]
    [Tooltip("Перетащите сюда объект ActionConfigPopup из UI")]
    public ActionConfigPopupUI actionConfigPopup;

    [Tooltip("Меню приказов по клику на сотруднике (создаётся командой Bureau → Create Staff Order Menu)")]
    public StaffOrderMenuUI staffOrderMenu;
    
    [Tooltip("Курсор-контроллер для смены курсора во время катсцен")]
    public CursorController cursorController;
    
    // Hover для клинчей
    private Clinch.ClinchTarget _currentHoveredClinch;
    
    // --- CUTSCENE BLOCKING ---
    [Tooltip("Блокирует ввод во время катсцен/туториалов")]
    private bool _isCutscenePlaying = false;
    
    public bool IsCutscenePlaying
    {
        get => _isCutscenePlaying;
        set
        {
            _isCutscenePlaying = value;
            // Используем статический Instance если cursorController не назначен
            if (cursorController != null)
                cursorController.SetCutsceneCursor(value);
            else
                CursorController.Instance?.SetCutsceneCursor(value);
        }
    }

    // --- DIABLO MOVEMENT ---
    private bool _isHoldingMouse = false;
    private Waypoint _lastTargetWaypoint;
    // -----------------------

    void Awake()
    {
        if (actionConfigPopup == null)
        {
            actionConfigPopup = FindFirstObjectByType<ActionConfigPopupUI>(FindObjectsInactive.Include);
        }
        if (cursorController == null)
        {
            cursorController = FindFirstObjectByType<CursorController>();
        }
        if (staffOrderMenu == null)
        {
            staffOrderMenu = FindFirstObjectByType<StaffOrderMenuUI>(FindObjectsInactive.Include);
        }
    }

    void Update()
    {
        // --- CUTSCENE BLOCKING ---
        if (IsCutscenePlaying)
        {
            // Не обрабатываем ввод во время катсцен
            return;
        }
        
        // Update меню может отработать первым и уже скрыть подложку в кадре закрытия.
        if (staffOrderMenu != null && staffOrderMenu.BlocksWorldInput)
        {
            _isHoldingMouse = false;
            return;
        }

        // --- ПРОБЕЛ (ПАУЗА) ---
        if (Input.GetKeyDown(KeyCode.Space))
        {
            if (MainUIManager.Instance != null && MusicPlayer.Instance != null)
            {
                bool isCurrentlyPaused = Time.timeScale == 0f;
                bool isBlockingUIOpen = MainUIManager.Instance.pauseCount > 0;
                bool isDirectorDeskOpen = StartOfDayPanel.Instance != null && StartOfDayPanel.Instance.gameObject.activeInHierarchy;

                if (!isBlockingUIOpen && !isDirectorDeskOpen)
                {
                    if (isCurrentlyPaused)
                    {
                        Debug.Log("[PlayerInputController] Снимаем ручную паузу");
                        MainUIManager.Instance.ResumeGame();
                        MusicPlayer.Instance.ResumeGameplayMusicFromManualPause();
                    }
                    else
                    {
                        Debug.Log("[PlayerInputController] Ставим ручную паузу");
                        Time.timeScale = 0f;
                        MusicPlayer.Instance.PauseGameplayMusicForManualPause();
                    }
                }
                else
                {
                    Debug.Log($"[PlayerInputController] Пробел игнорируется: UI открыт ({isBlockingUIOpen}) или Стол открыт ({isDirectorDeskOpen})");
                }
            }
        }

        DirectorAvatarController director = DirectorAvatarController.Instance;
        AgentMover directorMover = director?.GetComponent<AgentMover>();

        // Если директор существует, у него есть AgentMover и он сейчас скользит/лежит - игнорируем ввод
        if (directorMover != null && directorMover.IsSlipping)
        {
            _isHoldingMouse = false; // Сбрасываем удержание при падении
            return; 
        }

        // --- ЧИТ НА ДЕНЬГИ (КЛАВИША M) ---
        if (Input.GetKeyDown(KeyCode.M))
        {
            if (PlayerWallet.Instance != null)
            {
                PlayerWallet.Instance.AddMoney(10000, "Чит-код разработчика", IncomeType.Shadow);
                Debug.Log("<color=green>[ЧИТ]</color> Добавлено $10,000!");
            }
        }
        
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // --- ДЕБАГ: ОТКРЫТЬ БУХГАЛТЕРИЮ (КЛАВИША B) ---
        if (Input.GetKeyDown(KeyCode.B))
        {
            DebugForceBookkeeping = !DebugForceBookkeeping;
            Debug.Log($"<color=green>[ЧИТ]</color> Бухгалтерия принудительно {(DebugForceBookkeeping ? "ОТКРЫТА" : "ЗАКРЫТА")}!");

            var calc = FindFirstObjectByType<DeskCalculator>(FindObjectsInactive.Include);
            if (calc != null) calc.CheckAvailability();

            var bookBtn = FindFirstObjectByType<BookkeepingButtonController>(FindObjectsInactive.Include);
            if (bookBtn != null)
            {
                bookBtn.gameObject.SetActive(true);
            }
        }
#endif

        // Physics2DRaycaster также видит коллайдер подсветки сотрудника на слое HoverController.
        // При нажатии проверяем именно UI под курсором, а не попадание в любой объект EventSystem.
        bool leftClick = Input.GetMouseButtonDown(0);
        bool rightClick = Input.GetMouseButtonDown(1);
        bool overUI = leftClick || rightClick
            ? IsPointerOverUI(Input.mousePosition)
            : EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

        // --- HOVER ДЛЯ КЛИНЧЕЙ ---
        if (!overUI)
        {
            Vector2 mousePos = mainCamera.ScreenToWorldPoint(Input.mousePosition);
            Collider2D[] hoverHits = Physics2D.OverlapCircleAll(mousePos, 0.8f);
            Clinch.ClinchTarget foundClinch = null;

            foreach (var hit in hoverHits)
            {
                if (hit.isTrigger) continue;
                Clinch.ClinchTarget c = hit.GetComponentInParent<Clinch.ClinchTarget>();
                if (c != null && c.IsActive)
                {
                    foundClinch = c;
                    break;
                }
            }

            if (foundClinch != _currentHoveredClinch)
            {
                if (_currentHoveredClinch != null) _currentHoveredClinch.SetHover(false);
                _currentHoveredClinch = foundClinch;
                if (_currentHoveredClinch != null) _currentHoveredClinch.SetHover(true);
            }
        }
        else if (_currentHoveredClinch != null)
        {
            _currentHoveredClinch.SetHover(false);
            _currentHoveredClinch = null;
        }


        // ========================================================
        // --- ЛЕВЫЙ КЛИК (DIABLO-STYLE ДВИЖЕНИЕ ИЛИ КЛИНЧ) ---
        // ========================================================
        
        // 1. Первый клик (нажали кнопку)
        if (leftClick)
        {
            if (overUI) return;
            if (DirectorAvatarController.Instance != null && DirectorAvatarController.Instance.IsInUninterruptibleAction) return;

            Vector2 clickWorldPosition = mainCamera.ScreenToWorldPoint(Input.mousePosition);

            var hits = Physics2D.OverlapPointAll(clickWorldPosition);
            foreach (var hit in hits)
            {
                var client = hit.GetComponentInParent<ClientPathfinding>();
                if (client == null || client.stateMachine == null || client.stateMachine.GetCurrentState() != ClientState.Enraged) continue;
                client.ForceLeave(ClientPathfinding.LeaveReason.CalmedDown);
                Debug.Log($"[GuardTrace] Игрок выдворил {client.name}");
                _isHoldingMouse = false;
                return;
            }

            // Сначала проверяем клик по активному клинчу
            if (TryHandleClinchClick(clickWorldPosition))
            {
                _isHoldingMouse = false; // Клинч обработан, не переходим в режим бега
                return; 
            }

            if (DirectorAvatarController.Instance != null && DirectorAvatarController.Instance.TryUseMop(clickWorldPosition))
            {
                _isHoldingMouse = false;
                return;
            }

            if (staffOrderMenu != null && TryOpenStaffMenu(clickWorldPosition, hits)) return;

            // Если не кликнули по клинчу - активируем режим удержания
            _isHoldingMouse = true;

            // Спавним маркер клика (только один раз при нажатии)
            Collider2D groundHit = Physics2D.OverlapPoint(clickWorldPosition, movementLayerMask);
            if (groundHit != null && clickMarkerPrefab != null)
            {
                Instantiate(clickMarkerPrefab, clickWorldPosition, Quaternion.identity);
            }
        }

        // 2. Отпустили кнопку
        if (Input.GetMouseButtonUp(0))
        {
            _isHoldingMouse = false;
            _lastTargetWaypoint = null; // Сбрасываем цель, чтобы следующий клик туда же сработал
        }

        // 3. Удержание кнопки (Diablo-style)
        if (_isHoldingMouse && Input.GetMouseButton(0))
        {
            // Перестаем бежать за мышью, если навели на UI
            if (overUI) return;

            if (DirectorAvatarController.Instance != null && DirectorAvatarController.Instance.IsInUninterruptibleAction)
            {
                _isHoldingMouse = false;
                return;
            }

            Vector2 currentMousePos = mainCamera.ScreenToWorldPoint(Input.mousePosition);
            Waypoint nearestWaypoint = FindNearestWaypointTo(currentMousePos);

            // Даем команду идти ТОЛЬКО если ближайший вейпоинт сменился. 
            // Это спасет от перестроения пути каждый кадр и диких дерганий!
            if (nearestWaypoint != null && nearestWaypoint != _lastTargetWaypoint)
            {
                _lastTargetWaypoint = nearestWaypoint;
                DirectorAvatarController.Instance?.MoveToWaypoint(nearestWaypoint);
            }
        }


        // --- ПРАВЫЙ КЛИК (взаимодействие с персоналом) ---
        if (rightClick && !overUI)
        {
            if (DirectorAvatarController.Instance != null && DirectorAvatarController.Instance.IsInUninterruptibleAction) return;
            Vector2 point = mainCamera.ScreenToWorldPoint(Input.mousePosition);
            TryOpenStaffMenu(point, Physics2D.OverlapPointAll(point, staffInteractionLayerMask));
        }
    }

    public static bool IsPointerOverUI(Vector2 position)
    {
        var events = EventSystem.current;
        if (events == null) return false;
        var results = new System.Collections.Generic.List<RaycastResult>();
        events.RaycastAll(new PointerEventData(events) { position = position }, results);
        return results.Exists(hit => hit.module is UnityEngine.UI.GraphicRaycaster);
    }

    private bool TryOpenStaffMenu(Vector2 point, Collider2D[] hits)
    {
        // Посетители и сотрудники делят слой Client, первый коллайдер может принадлежать посетителю.
        StaffController nearest = null;
        float bestDistance = float.PositiveInfinity;
        foreach (var hit in hits)
        {
            if ((staffInteractionLayerMask.value & (1 << hit.gameObject.layer)) == 0) continue;
            var staff = hit.GetComponentInParent<StaffController>();
            if (staff == null || staff is DirectorAvatarController || !staff.isActiveAndEnabled || !staff.IsOnDuty()) continue;
            float distance = ((Vector2)staff.transform.position - point).sqrMagnitude;
            if (distance >= bestDistance) continue;
            nearest = staff;
            bestDistance = distance;
        }

        if (nearest == null) return false;
        _isHoldingMouse = false;
        _lastTargetWaypoint = null;
        OpenStaffInteraction(nearest);
        return true;
    }

    private void OpenStaffInteraction(StaffController targetStaff)
    {
        if (staffOrderMenu != null)
        {
            staffOrderMenu.Open(targetStaff, Input.mousePosition);
            return;
        }

        // Меню приказов ещё не поставлено в сцену — оставляем старое поведение: директор идёт к сотруднику и открывает тактику.
        StartCoroutine(DirectorInteractRoutine(targetStaff));
    }

    private IEnumerator DirectorInteractRoutine(StaffController targetStaff)
    {
        DirectorAvatarController director = DirectorAvatarController.Instance;
        if (director == null || actionConfigPopup == null) yield break;

        Waypoint targetWaypoint = FindNearestWaypointTo(targetStaff.transform.position); 
        if(targetWaypoint != null)
        {
            director.MoveToWaypoint(targetWaypoint);
        }

        yield return new WaitUntil(() => !director.AgentMover.IsMoving());

        actionConfigPopup.OpenForStaff(targetStaff);
    }

    private bool TryHandleClinchClick(Vector2 clickWorldPosition)
    {
        Collider2D[] hits = Physics2D.OverlapCircleAll(clickWorldPosition, 0.8f);
        foreach (Collider2D hit in hits)
        {
            if (hit.isTrigger) continue;
            Clinch.ClinchTarget clinchTarget = hit.GetComponentInParent<Clinch.ClinchTarget>();
            if (clinchTarget != null && clinchTarget.IsActive)
            {
                if (Managers.AudioManager.Instance != null) Managers.AudioManager.Instance.PlaySound(Scriptables.Audio.SoundID.UI_Click_Default, clinchTarget.transform.position);
                DirectorAvatarController.Instance?.GoAndResolveClinch(clinchTarget);
                return true;
            }
        }
        return false;
    }

    private Waypoint FindNearestWaypointTo(Vector2 position)
    {
        var allWaypoints = FindObjectsByType<Waypoint>(FindObjectsSortMode.None);
        return allWaypoints
             .OrderBy(wp => Vector2.Distance(position, wp.transform.position))
            .FirstOrDefault();
    }
}
