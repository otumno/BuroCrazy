// Assets/Scripts/Characters/Controllers/StaffController.cs
using UnityEngine;
using Gameplay;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using Managers;
using Utilities;
using Data.Calendar;
using Scriptables.Audio;
using Characters;
using Managers.Teletype;
using Enums;
using StaffOrders;

[RequireComponent(typeof(AgentMover))]
[RequireComponent(typeof(CharacterStateLogger))]
[RequireComponent(typeof(ThoughtBubbleController))]
[RequireComponent(typeof(ActionDiary))]
public class StaffController : MonoBehaviour
{
    // === TRAITS SYSTEM ===
    public enum TraitType
    {
        None, Shilo, Gossip, Allergy, Sloppy, Forgetful, Clumsy, Sprinter, Panicky, Loudmouth, ToiletRush
    }

    [System.Serializable]
    public struct TraitStaticData
    {
        public string Name;
        public string Description;
        public string LocalizationKey;
        public string LocalizedName => string.IsNullOrEmpty(LocalizationKey) ? Name : UI.GameText.Get(LocalizationKey + ".name");
        public string LocalizedDescription => string.IsNullOrEmpty(LocalizationKey) ? Description : UI.GameText.Get(LocalizationKey + ".description");
    }

    public static readonly Dictionary<TraitType, TraitStaticData> TraitLibrary = new Dictionary<TraitType, TraitStaticData>
    {
        { TraitType.None, new TraitStaticData { Name = "", Description = "" } },
        { TraitType.Shilo, new TraitStaticData { LocalizationKey = "trait.shilo", Name = "Шило", Description = "Не может стоять на месте" } },
        { TraitType.Gossip, new TraitStaticData { LocalizationKey = "trait.gossip", Name = "Сплетник", Description = "Любит поболтать при встрече" } },
        { TraitType.Allergy, new TraitStaticData { LocalizationKey = "trait.allergy", Name = "Аллергик", Description = "Чихает и расталкивает всех" } },
        { TraitType.Sloppy, new TraitStaticData { LocalizationKey = "trait.sloppy", Name = "Неряха", Description = "Оставляет после себя лужи" } },
        { TraitType.Forgetful, new TraitStaticData { LocalizationKey = "trait.forgetful", Name = "Забывчивый", Description = "Иногда теряет цель пути" } },
        { TraitType.Clumsy, new TraitStaticData { LocalizationKey = "trait.clumsy", Name = "Неуклюжий", Description = "Падает на ровном месте" } },
        { TraitType.Sprinter, new TraitStaticData { LocalizationKey = "trait.sprinter", Name = "Спринтер", Description = "Бежит быстро, но недолго" } },
        { TraitType.Panicky, new TraitStaticData { LocalizationKey = "trait.panicky", Name = "Паникёр", Description = "Ускоряется при скоплении людей" } },
        { TraitType.Loudmouth, new TraitStaticData { LocalizationKey = "trait.loudmouth", Name = "Несдержанный", Description = "Внезапно кричит от стресса" } },
        { TraitType.ToiletRush, new TraitStaticData { LocalizationKey = "trait.toiletrush", Name = "Слабый мочевой пузырь", Description = "Чаще прерывает работу, чтобы сходить в туалет" } }
    };

    public bool HasTrait(TraitType type) => permanentTrait == type;
    
    public enum Role
    {
        Unassigned, Intern, Registrar, Cashier, Archivist, Guard, Janitor, Clerk, OfficeManager, Accountant, ServiceWorker, Director
    }

    [System.Serializable]
    public class StaffNameData
    {
        public string firstName;
        public string lastName;
        public string patronymic;
        public string shortName;
        public string diminutiveName;

        // Keep authored strings for older saves and custom names; keys identify localized variants.
        public string firstNameKey;
        public string lastNameKey;
        public string patronymicKey;
        public string shortNameKey;
        public string diminutiveNameKey;

        public string LocalizedFirstName => Utilities.NameGenerator.LocalizeStaffNamePart(firstName, firstNameKey);
        public string LocalizedLastName => Utilities.NameGenerator.LocalizeStaffNamePart(lastName, lastNameKey);
        public string LocalizedPatronymic => Utilities.NameGenerator.LocalizeStaffNamePart(patronymic, patronymicKey);
        public string LocalizedShortName => Utilities.NameGenerator.LocalizeStaffNamePart(shortName, shortNameKey);
        public string LocalizedDiminutiveName => Utilities.NameGenerator.LocalizeStaffNamePart(diminutiveName, diminutiveNameKey);
        public string GetFullName() => string.Join(" ", new[] { LocalizedLastName, LocalizedFirstName, LocalizedPatronymic }.Where(s => !string.IsNullOrWhiteSpace(s)));

        public string GetDisplayName(StaffController.Role role, Enums.Gender gender)
        {
            string elderPrefix = (gender == Enums.Gender.Male) ? UI.GameText.Get("name.uncle") : UI.GameText.Get("name.aunt");
            switch (role)
            {
                case StaffController.Role.Janitor:
                case StaffController.Role.ServiceWorker: return $"{elderPrefix} {LocalizedShortName}";
                case StaffController.Role.Guard: return LocalizedShortName;
                case StaffController.Role.Intern: return LocalizedDiminutiveName;
                case StaffController.Role.Clerk:
                case StaffController.Role.OfficeManager:
                case StaffController.Role.Archivist: return $"{LocalizedFirstName} {LocalizedLastName}";
                case StaffController.Role.Cashier:
                case StaffController.Role.Accountant:
                case StaffController.Role.Registrar:
                case StaffController.Role.Director: return $"{LocalizedFirstName} {LocalizedPatronymic}";
                default: return $"{LocalizedFirstName} {LocalizedLastName}";
            }
        }
    }

    [Header("Базовые настройки")]
    public StaffNameData nameData;
    public string characterName => nameData != null ? nameData.GetDisplayName(currentRole, gender) : UI.GameText.Get("role.staff");
    public Role role = Role.Unassigned;
    
    // === Для отладки и мониторинга ===
    /// <summary>Текущий подстатус для отображения в дебаггере (например, фазы регистрации)</summary>
    [HideInInspector] public string CurrentSubStatus = "";
    // ================================
    public RoleData roleData;
    public Gender gender;
    
    [Header("Особенности")]
    public TraitType permanentTrait = TraitType.None;

    // Префабы перенесены в StaffPrefabReferences для защиты от удаления при смене роли

    [Header("Карьера")]
    public RankData currentRankData; 
    public RankData currentRank 
    {
        get => currentRankData;
        set => currentRankData = value;
    }
    public int currentRankLevel => currentRankData != null ? currentRankData.rankLevel : 1;

    public int salaryPerPeriod = 100;
    public int unpaidPeriods = 0;
    public int missedPaymentCount = 0;
    public float experiencePoints = 0f;
    public bool promotionAvailableNotificationPlayed = false;

    [Header("Статистика посещаемости")]
    public int totalLatenessCount = 0;
    public int sickDaysCount = 0;

    // Обертка для скиллов (совместимость)
    [System.Serializable]
    public class CharacterSkillsWrapper
    {
        public float speed = 1f;
        public float efficiency = 1f;
        public float paperworkMastery = 0f;
        public float sedentaryResilience = 0f;
        public float pedantry = 0f;
        public float softSkills = 0f;
        public float corruption = 0f;
        public float dirtyHands = 0f;

        public string GetSkillShortText(SkillType type)
        {
            float value = type switch
            {
                SkillType.PaperworkMastery => paperworkMastery,
                SkillType.SedentaryResilience => sedentaryResilience,
                SkillType.Pedantry => pedantry,
                SkillType.SoftSkills => softSkills,
                SkillType.Corruption => corruption,
                SkillType.DirtyHands => dirtyHands,
                _ => 0f
            };
            return CharacterSkills.FormatSkill(type, value);
        }

        public static implicit operator CharacterSkillsWrapper(CharacterSkills s)
        {
            if (s == null) return new CharacterSkillsWrapper();
            return new CharacterSkillsWrapper
            {
                paperworkMastery = s.paperworkMastery,
                sedentaryResilience = s.sedentaryResilience,
                pedantry = s.pedantry,
                softSkills = s.softSkills,
                corruption = s.corruption,
                dirtyHands = s.dirtyHands
            };
        }

        public static implicit operator CharacterSkills(CharacterSkillsWrapper w)
        {
            var s = ScriptableObject.CreateInstance<CharacterSkills>();
            s.paperworkMastery = w.paperworkMastery;
            s.sedentaryResilience = w.sedentaryResilience;
            s.pedantry = w.pedantry;
            s.softSkills = w.softSkills;
            s.corruption = w.corruption;
            s.dirtyHands = w.dirtyHands;
            return s;
        }
    }
    public CharacterSkillsWrapper skills = new CharacterSkillsWrapper();

    // === UTILITY AI DEBUG DATA ===
    [System.Serializable]
    public class UtilityDebugData
    {
        public string ActionName;
        public string AssetName; // Имя ассета для резервного отображения
        public bool ConditionsMet;
        public float Score;
        public string StatusMessage; // Градация от действия
    }

    [HideInInspector]
    public List<UtilityDebugData> currentBrainDump = new List<UtilityDebugData>();

    // === TASK DIARY (ДНЕВНИК ЗАДАЧ) ===
    [System.Serializable]
    public class TaskDiaryEntry
    {
        public string TaskName;
        public float StartTime;
        public float EndTime;
        
        public TaskDiaryEntry(string taskName, float startTime)
        {
            TaskName = taskName;
            StartTime = startTime;
            EndTime = 0f;
        }
        
        public float Duration => EndTime > 0f ? EndTime - StartTime : 0f;
        public bool IsCompleted => EndTime > 0f;
    }
    
    [HideInInspector]
    public List<TaskDiaryEntry> taskDiary = new List<TaskDiaryEntry>();
    public TaskDiaryEntry CurrentTaskEntry { get; private set; }
    
    /// <summary>
    /// Начинает запись новой задачи в дневнике
    /// </summary>
    public void LogTaskStart(string taskName)
    {
        // Завершаем текущую задачу если есть
        if (CurrentTaskEntry != null && !CurrentTaskEntry.IsCompleted)
        {
            LogTaskEnd();
        }
        
        CurrentTaskEntry = new TaskDiaryEntry(taskName, Time.time);
        taskDiary.Add(CurrentTaskEntry);
        Debug.Log($"[TaskDiary] {characterName} START: {taskName}");
    }
    
    /// <summary>
    /// Завершает текущую задачу
    /// </summary>
    public void LogTaskEnd()
    {
        if (CurrentTaskEntry != null && !CurrentTaskEntry.IsCompleted)
        {
            CurrentTaskEntry.EndTime = Time.time;
            Debug.Log($"[TaskDiary] {characterName} END: {CurrentTaskEntry.TaskName} ({CurrentTaskEntry.Duration:F1}s)");
            CurrentTaskEntry = null;
            
            // Сбрасываем подстатус при завершении задачи
            CurrentSubStatus = "";
        }
    }

    [Header("График работы")]
    public CalendarDayPeriodType WorkShiftMask = CalendarDayPeriodTypeExtensions.FullDay;

    [Header("Занятость")]
    public EmploymentType employmentType = EmploymentType.Permanent;
    [Tooltip("День найма (TimeManager.GetCurrentDay). -1 — уже работает (стартовый штат или загружен из сейва).")]
    public int hireDay = -1;
    [Tooltip("Период, в который сотрудника наняли.")]
    public CalendarDayPeriodType hirePeriod = CalendarDayPeriodType.None;
    [Tooltip("Только для временного: день, на который выпала его смена. В конце этого дня он увольняется.")]
    public int temporaryWorkDay = -1;

    [HideInInspector] public int lastSalaryDay = -1;
    [HideInInspector] public CalendarDayPeriodType lastSalaryPeriod;

    public bool IsTemporary => employmentType == EmploymentType.Temporary;

    /// <summary>
    /// Контракт действует с периода найма, в том числе при загрузке в этот же период.
    /// </summary>
    public bool HasEmploymentStarted()
    {
        if (hireDay < 0 || TimeManager.Instance == null) return true;

        int currentDay = TimeManager.Instance.GetCurrentDay();
        if (currentDay > hireDay) return true;
        if (currentDay < hireDay) return false;

        var clock = TimeManager.Instance;
        var periods = clock.mainCalendarDay?.periodSettings;
        if (periods == null) return false;
        int hiredIndex = periods.FindIndex(p => p.PeriodType == hirePeriod);
        int currentIndex = periods.FindIndex(p => p.PeriodType == clock.GetCurrentPeriodType());
        // Загрузка начинает день заново: другой период может быть РАНЬШЕ найма.
        return hiredIndex >= 0 && currentIndex >= hiredIndex;
    }

    /// <summary>
    /// Отработал ли временный свой день (проверяется в конце дня).
    /// </summary>
    public bool IsTemporaryWorkDayOver()
    {
        if (!IsTemporary) return false;
        if (TimeManager.Instance == null) return true;
        return TimeManager.Instance.GetCurrentDay() >= temporaryWorkDay;
    }

    [Header("Пунктуальность")]
    [Tooltip("Педантичность (0-1).")]
    [Range(0f, 1f)]
    public float punctuality = 0.5f;
    public float maxLateness = 30f;
    public float latenessVariance = 5f;

    [Header("Время прихода/ухода")]
    public float shiftStartTime = 0f;
    public float currentLateness = 0f;
    public float currentEarlyLeave = 0f;
    public bool hasArrivedToday = false;
    public bool hasLeftToday = false;

    [Header("Обед и перерывы")]
    public bool hasLunchBreak = true;
    public bool HasTakenBreakToday { get; protected set; }
    public bool isOnBreak = false;
    public float breakStartTime = 0f;
    
    // --- ПЕРЕРЫВЫ И ПОТРЕБНОСТИ (новая система по периодам) ---
    [Header("Перерывы и потребности")]
    public float stressThresholdToilet = 90f;   // 90% стресса - срочно в туалет
    public float stressThresholdBreak = 60f;   // 60% стресса - можно на перерыв
    public float baseBreakChancePerPeriod = 0.15f; // Базовый шанс перерыва за период
    public float breakDuration = 120f;            // Длительность перерыва (2 минуты)
    public float toiletBreakCooldown = 300f;     // 5 минут между туалетами
    public float breakCheckInterval = 30f;        // Базовый интервал проверки
    public float breakCheckVariation = 15f;       // Вариация (±сек) чтобы не ходили толпой

    [Header("Действия")]
    public List<StaffAction> activeActions = new List<StaffAction>();
    public ActionDatabase systemActionDatabase; 
    
    [Header("Компоненты")]
    public AgentMover agentMover; 
    public ThoughtBubbleController thoughtBubble;
    public CharacterStateLogger logger;
    public CharacterVisuals visuals; 
    public VoiceData voiceProfile;
    public VoiceData femaleVoiceProfile;

    [Header("Состояние")]
    public float energy = 100f;
    public float stress = 0f;
    public float frustration = 0f;
    public float bladder = 0f; 
    public float morale = 100f;

    public ServicePoint assignedWorkstation; 
    public int uiScheduleTrackIndex = -1;

    public StaffAction currentAction;
    public ActionExecutor currentExecutor;
    
    // === СИСТЕМА МИКРОМЕНЕДЖМЕНТА ===
    /// <summary>
    /// Текущий приказ директора. Сбрасывается, когда приказанное действие завершилось или бонус приказа упал до нуля.
    /// </summary>
    public StaffOrder ActiveOrder { get; private set; }

    private Coroutine aiLoopCoroutine;
    private Coroutine arrivalCoroutine;
    private Coroutine needCoroutine;
    private static long nextShiftSequence;
    public long ShiftSequence { get; private set; }
    public bool HasStartedAnyShift { get; set; }
    private float shiftSpeedMultiplier = 1f;

    private long resumedShiftSequence;

    public void RestoreShiftSequence(long sequence)
    {
        if (sequence <= 0) return;
        // Reserve all restored positions before the manager starts shifts in roster order.
        nextShiftSequence = System.Math.Max(nextShiftSequence, sequence);
        resumedShiftSequence = sequence;
    }

    protected void MarkShiftStarted()
    {
        ShiftSequence = resumedShiftSequence > 0 ? resumedShiftSequence : ++nextShiftSequence;
        resumedShiftSequence = 0;
        PayStaffManager.AccrueCurrentPeriod(this);
        HasStartedAnyShift = true;
        shiftStartTime = Time.time;
        hasLeftToday = false;
        hasArrivedToday = true;
        currentLateness = 0;
        HasTakenBreakToday = false;
        ResetShiftSpeedBonus();
        if (permanentTrait == TraitType.Sprinter && agentMover != null)
        {
            shiftSpeedMultiplier = 1.3f;
            agentMover.moveSpeed *= shiftSpeedMultiplier;
        }
    }

    private void ResetShiftSpeedBonus()
    {
        // The trait is a shift bonus, not an exponential multiplier on every return to work.
        if (agentMover != null && shiftSpeedMultiplier != 1f) agentMover.moveSpeed /= shiftSpeedMultiplier;
        shiftSpeedMultiplier = 1f;
    }


    protected virtual void Awake()
    {
        CharacterActivityOverlay.Ensure(gameObject);
        agentMover = GetComponent<AgentMover>();
        thoughtBubble = GetComponent<ThoughtBubbleController>();
        logger = GetComponent<CharacterStateLogger>();
        visuals = GetComponent<CharacterVisuals>();
        if (systemActionDatabase == null)
        {
            systemActionDatabase = Resources.Load<ActionDatabase>("Databases/ActionDatabase");
        }
    }

        // --- StartShift с новой логикой ---
    public virtual void StartShift()
    {
        MarkShiftStarted();
        // Логируем начало смены в дневнике задач
        LogTaskStart($"Смена: {role}");
        
        if (thoughtBubble) thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.shift.start"), 2f, Color.white);

        hasArrivedToday = false;
        hasLeftToday = false;
        currentLateness = 0f;
        currentEarlyLeave = 0f;
        HasTakenBreakToday = false;
        
        gameObject.SetActive(true); // Включаем, если был выключен
        
        // Arrival is rolled once by HiringManager, never again while starting the shift.

        // 1. Попытка авто-назначения (только для ролей, которым нужен стол)
        bool needsDesk = (role == Role.Clerk || role == Role.Registrar || role == Role.Cashier || role == Role.Archivist || role == Role.Accountant);
        if (needsDesk && assignedWorkstation == null)
        {
            AssignmentManager.Instance?.AutoAssignStaff(this);
        }

        // 2. Логика прибытия
        if (assignedWorkstation != null)
        {
            Debug.Log($"[StaffController] {characterName}: Иду на место {assignedWorkstation.name}");
            arrivalCoroutine = StartCoroutine(GoToWorkstationRoutine());
        }
        else if (needsDesk)
        {
             // Только если нужен стол, но не нашли - идем в зону ожидания
             Debug.Log($"[StaffController] {characterName}: Нет места, иду в зону ожидания");
             arrivalCoroutine = StartCoroutine(GoToHangoutRoutine());
        }
        // Для ролей без стола (Intern, Guard, Janitor, OfficeManager) - сразу начинаем работу

        // 3. Запуск "Мозга"
        if (aiLoopCoroutine != null) StopCoroutine(aiLoopCoroutine);
        aiLoopCoroutine = StartCoroutine(AIUpdateLoop());
    }

    public void ReturnToNewAssignment()
    {
        // A break already follows the current assignment on return. Preserve its need recovery.
        if (!isActiveAndEnabled || !IsOnDuty() || IsOnBreak()) return;
        currentExecutor?.Interrupt();
        if (arrivalCoroutine != null) StopCoroutine(arrivalCoroutine);
        agentMover?.Stop();
        arrivalCoroutine = StartCoroutine(assignedWorkstation != null ? GoToWorkstationRoutine() : GoToHangoutRoutine());
    }

    protected virtual IEnumerator GoToWorkstationRoutine()
    {
        if (assignedWorkstation == null || assignedWorkstation.clerkStandPoint == null) yield break;

        var desk = assignedWorkstation;
        var targetPos = desk.clerkStandPoint.position;
        if (agentMover != null)
        {
            agentMover.SetPath(PathfindingUtility.BuildPathTo(transform.position, targetPos, gameObject));
            while (agentMover.IsMoving()) yield return null;
        }

        if (desk == null || desk != assignedWorkstation || Vector2.Distance(transform.position, targetPos) > 1f || !IsOnDuty()) yield break;
        hasArrivedToday = true;
        // Сообщаем в телетайп только когда ФАКТИЧЕСКИ прибыл на рабочее место
        TeletypeManager.Instance?.LogStaffWork(characterName, role.ToString(), isStartShift: true);
    }

    protected virtual IEnumerator GoToHangoutRoutine()
    {
        Vector3 targetPos = transform.position; 
        
        var kitchenPoint = ScenePointsRegistry.Instance?.RequestKitchenPoint();
        if (kitchenPoint != null)
        {
            targetPos = kitchenPoint.transform.position;
        }
        else
        {
            var homeZone = ScenePointsRegistry.Instance?.staffHomeZone;
            if (homeZone != null)
            {
                targetPos = homeZone.GetRandomPointInside();
            }
        }
        
        if (agentMover != null)
        {
            agentMover.SetPath(PathfindingUtility.BuildPathTo(transform.position, targetPos, gameObject));
            while (agentMover.IsMoving()) yield return null;
        }
        
        hasArrivedToday = true;
        Managers.Teletype.TeletypeManager.Instance?.LogStaffWork(characterName, role.ToString(), isStartShift: true);
    }

    // --- AI Loop ---
    // --- ПЕРЕРЫВЫ И ПОТРЕБНОСТИ ---
    // Примечание: stress используется как 0-100f (публичное поле в состоянии)
    private int currentPeriodIndex = 0;          // Какой период смены сейчас (0, 1, 2...)
    private bool hasTakenBreakInCurrentPeriod = false;
    private float lastBreakCheckTime = 0f;
    private float lastToiletBreak = -1000f;      // Время последнего туалета

    protected virtual IEnumerator AIUpdateLoop()
    {
        currentPeriodIndex = 0;
        
        // Инициализируем время проверки с вариацией чтобы не ходили толпой
        lastBreakCheckTime = Time.time + Random.Range(-breakCheckVariation, breakCheckVariation);
        float previousNeedsUpdate = Time.time;
#if DEBUG_ENABLED
        float nextNeedsTrace = Time.time + 30f;
#endif
        
        while (IsOnDuty())
        {
            yield return new WaitForSeconds(1f);
            // This coroutine ticks once a second, so frame deltaTime would slow needs down with higher FPS.
            float needsElapsed = Mathf.Max(0f, Time.time - previousNeedsUpdate);
            previousNeedsUpdate = Time.time;
            if (TimeManager.Instance != null && (WorkShiftMask & TimeManager.Instance.GetCurrentPeriodType()) == 0
                && (currentExecutor == null || currentExecutor.IsInterruptible))
            {
                EndShift();
                yield break;
            }

            GetActiveOrder();

            // === МЕТАБОЛИЗМ (каждую секунду) ===
            var aiConfig = AIBalanceConfig.Instance;
            if (aiConfig != null)
            {
                // Energy: падает, модификатор - resilience
                float energyResilience = 1f - (skills.sedentaryResilience * 0.5f);
                float energyDelta = aiConfig.baseEnergyLoss * energyResilience * needsElapsed;
                energyDelta = ApplyTraitModifiers("Energy", energyDelta);
                energy = Mathf.Clamp(energy - energyDelta, 0f, 100f);

                // Morale: падает, интроверты теряют медленнее
                float moraleResilience = 1f - (skills.softSkills * 0.3f);
                float moraleDelta = aiConfig.baseMoraleLoss * moraleResilience * needsElapsed;
                moraleDelta = ApplyTraitModifiers("Morale", moraleDelta);
                morale = Mathf.Clamp(morale - moraleDelta, 0f, 100f);
                
                // Stress: базовая скорость + бонус от мусора
                float stressDelta = aiConfig.baseStressGain * needsElapsed;
                
                // Проверка мусора рядом
                bool hasMess = false;
                if (MessManager.Instance != null)
                {
                    var messList = MessManager.Instance.GetSortedMessList(transform.position);
                    hasMess = messList != null && messList.Any(m => Vector2.Distance(transform.position, m.transform.position) < 5f);
                }
                
                if (hasMess && skills.pedantry > 0.5f)
                {
                    stressDelta *= aiConfig.messStressMultiplier;
                }
                stressDelta = ApplyTraitModifiers("Stress", stressDelta) * OfficeDecoration.StressFactor(transform.position);
                stress = Mathf.Clamp(stress + stressDelta, 0f, 100f);
            }
#if DEBUG_ENABLED
            if (Time.time >= nextNeedsTrace)
            {
                nextNeedsTrace = Time.time + 30f;
                Debug.Log($"[StaffNeedsTrace] {characterName}: energy={energy:F1}, bladder={bladder:F1}, stress={stress:F1}, morale={morale:F1}, state={GetCurrentStateName()}");
            }
#endif
            
            // === ОБРАБОТКА ТРЕЙТОВ ===
            ProcessTraitBehavior();
            if ((stress >= 90f || morale <= 10f) && Time.time >= nextOutburst && Random.value < .05f &&
                OfficeDecoration.TryBreak(transform.position))
            {
                nextOutburst = Time.time + 60f;
                thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.outburst"), 2f, Color.red);
            }
            if (CanVisitToilet && Random.value < ToiletNeed.Chance(HasTrait(TraitType.ToiletRush), needsElapsed)
                && TryInterruptForToilet()) continue;

            // 2. Если заняты делом - проверяем можно ли прервать
            if (currentExecutor != null)
            {
                // Если действие НЕльзя прервать - пропускаем выбор
                if (!currentExecutor.IsInterruptible)
                    continue;
            }
            
            // Если идем или на перерыве - пропускаем
            if ((agentMover != null && agentMover.IsMoving()) || IsOnBreak())
                continue;

            // 3. Авто-поиск стола, если его нет
            // --- ИСПРАВЛЕНО: Только клерки и бухгалтеры нуждаются в столах ---
            bool needsDesk = (role == Role.Clerk || role == Role.Registrar || role == Role.Cashier || role == Role.Archivist || role == Role.Accountant);
            
            if (assignedWorkstation == null && needsDesk)
            {
                if (AssignmentManager.Instance != null && AssignmentManager.Instance.AutoAssignStaff(this))
                {
                    arrivalCoroutine = StartCoroutine(GoToWorkstationRoutine());
                }
                continue;
            }
            
            // 4. Выбор лучшего действия (Utility AI)
            TryPickAction();
        }
    }

    private void UpdatePeriodIndex()
    {
        // Простая логика: считаем сколько периодов прошло с начала смены
        // В реальности TimeManager может подсказать текущий индекс
        if (TimeManager.Instance != null)
        {
            var currentPeriod = TimeManager.Instance.GetCurrentPeriodType();
            // Примерная логика - в реальном коде нужно знать с какого периода началась смена
        }
    }

    private bool ShouldTakeBreak()
    {
        // Шанс перерыва = базовый шанс × (1 + periodIndex) × (1 - sedentaryResilience)
        // Непоседливые (низкая усидчивость) чаще хотят перерыв
        float chance = baseBreakChancePerPeriod * (1f + currentPeriodIndex) * (1f - skills.sedentaryResilience);
        
        // Туалетная тревога - повышает шанс перерыва на 50%
        if (permanentTrait == TraitType.ToiletRush)
        {
            chance *= 1.5f;
        }
        
        // Проверяем рандомно
        return Random.value < chance;
    }

    private bool TryStartBreak()
    {
        var breakZone = ScenePointsRegistry.Instance?.kitchenPoints;
        if (breakZone != null && breakZone.Count > 0)
        {
            var targetPoint = breakZone[Random.Range(0, breakZone.Count)];
            if (targetPoint != null && targetPoint.transform != null)
            {
                needCoroutine = StartCoroutine(BreakRoutine(targetPoint.transform.position));
                return true;
            }
        }
        return false;
    }

    private float nextOutburst;
    public bool CanVisitToilet => !(currentAction is Action_GoToToilet) &&
        Time.time >= lastToiletBreak + ToiletNeed.Cooldown(HasTrait(TraitType.ToiletRush));

    public void CompleteToiletBreak()
    {
        lastToiletBreak = Time.time;
        bladder = 0f;
    }

    private bool TryInterruptForToilet()
    {
        var action = GetAutonomousActions().OfType<Action_GoToToilet>().FirstOrDefault();
        if (action == null || ScenePointsRegistry.Instance?.staffToiletPoint == null) return false;
        currentExecutor?.Interrupt();
        if (arrivalCoroutine != null) StopCoroutine(arrivalCoroutine);
        if (needCoroutine != null) StopCoroutine(needCoroutine);
        arrivalCoroutine = needCoroutine = null;
        agentMover?.Stop();
        if (IsOnBreak()) EndBreak();
        bladder = 100f;
        ExecuteAction(action);
        return true;
    }

    private IEnumerator BreakRoutine(Vector3 breakPos)
    {
        BeginNeedActivity(false);
        try
        {
            thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.break.started"), 2f, Color.white);
            yield return MoveToTarget(breakPos, "OnBreak");
            if (Vector2.Distance(transform.position, breakPos) > 2f) yield break;
            CurrentSubStatus = UI.GameText.Get("staff.break.resting");
            float elapsed = 0f;
            while (elapsed < breakDuration && IsOnDuty())
            {
                stress = Mathf.Lerp(stress, 0f, Time.deltaTime * 5f);
                energy = Mathf.Min(100f, energy + Time.deltaTime * 10f);
                elapsed += Time.deltaTime;
                yield return null;
            }
            hasTakenBreakInCurrentPeriod = true;
            yield return ReturnAfterNeed();
        }
        finally { ClearNeedActivity(); needCoroutine = null; }
    }

    private IEnumerator ReturnAfterNeed()
    {
        // Keep the break flag during the walk so the legacy intern AI cannot start a second action.
        if (assignedWorkstation?.clerkStandPoint == null || !IsOnDuty()) yield break;
        CurrentSubStatus = UI.GameText.Get("activity.returning");
        yield return MoveToTarget(assignedWorkstation.clerkStandPoint.position, "ReturningToWork");
    }

    // Общий метод проверки перерывов - возвращает true если перерыв начался
    protected bool CheckAndHandleBreaks()
    {
        if (currentExecutor != null || (agentMover != null && agentMover.IsMoving()) || IsOnBreak())
            return false;

        // Перерыв - проверяем периодически с вариацией
        if (Time.time - lastBreakCheckTime >= breakCheckInterval)
        {
            // Следующая проверка с вариацией
            lastBreakCheckTime = Time.time + Random.Range(-breakCheckVariation, breakCheckVariation);
            
            if (!hasTakenBreakInCurrentPeriod && ShouldTakeBreak())
            {
                if (TryStartBreak()) return true;
            }
        }

        return false;
    }

    // Метод для добавления стресса (вызывается извне)
    public void AddStress(float amount)
    {
        if (amount == 0) return;
        stress += amount;
        stress = Mathf.Clamp(stress, 0f, 100f);
    }

    /// <summary>
    /// Виртуальный метод для применения модификаторов от черт характера.
    /// Переопределяется в наследниках для кастомизации метаболизма.
    /// </summary>
    /// <param name="vitalType">Тип потребности: "Energy", "Bladder", "Morale", "Stress"</param>
    /// <param name="baseDelta">Базовая дельта изменения</param>
    /// <returns>Модифицированная дельта</returns>
    protected virtual float ApplyTraitModifiers(string vitalType, float baseDelta)
    {
        // Модификаторы от черт характера
        switch (permanentTrait)
        {
            case TraitType.Sprinter:
                // Спринтер тратит энергию быстрее на 30%
                if (vitalType == "Energy")
                    return baseDelta * 1.3f;
                break;
            case TraitType.Sloppy:
                // Неряха - немного повышает стресс
                if (vitalType == "Stress")
                    return baseDelta * 1.1f;
                break;
            case TraitType.Clumsy:
                // Неуклюжий получает больше стресса
                if (vitalType == "Stress")
                    return baseDelta * 1.15f;
                break;
            case TraitType.Panicky:
                // Паникёр получает больше стресса
                if (vitalType == "Stress")
                    return baseDelta * 1.25f;
                break;
        }
        
        return baseDelta;
    }

    // === СИСТЕМА МИКРОМЕНЕДЖМЕНТА ===
    /// <summary>
    /// Получить приказ от директора с настройками по умолчанию (используется окном тактики).
    /// </summary>
    public void ReceiveOrder(StaffAction action)
    {
        if (action == null) return;

        ReceiveOrder(new StaffOrder(action));
    }

    /// <summary>
    /// Получить приказ от директора. Сотрудник бросает текущее дело и берётся за приказ;
    /// бонус приказа со временем падает, после чего сотрудник снова решает сам.
    /// </summary>
    public virtual void ReceiveOrder(StaffOrder order)
    {
        if (order == null || order.Action == null || !gameObject.activeInHierarchy || !IsOnDuty()
            || !order.Action.CanBeOrdered(this)) return;
        var executorType = order.Action.GetExecutorType();
        if (executorType == null || executorType.IsAbstract || !typeof(ActionExecutor).IsAssignableFrom(executorType)) return;

        // Director orders override normal AI locks, after synchronous resource rollback.
        var previousAction = currentAction;
        currentExecutor?.Interrupt();
        if (arrivalCoroutine != null) StopCoroutine(arrivalCoroutine);
        if (needCoroutine != null) StopCoroutine(needCoroutine);
        arrivalCoroutine = null;
        needCoroutine = null;
        agentMover?.Stop();
        if (IsOnBreak()) EndBreak();

        AddStress(order.StressCost);
        order.Start(Time.time);
        ActiveOrder = order;
        thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.order.accept"), 2f, Color.yellow);
        Debug.Log($"[StaffOrderTrace] {characterName}: приказ={order.Action.name}, отменён={previousAction?.name}, стресс={stress:F1}, срок={order.DecaySeconds:F1}");
        ExecuteAction(order.Action);
    }

    private StaffOrder GetActiveOrder()
    {
        if (ActiveOrder != null && ActiveOrder.IsExpired(Time.time))
        {
            var expiredAction = ActiveOrder.Action;
            ActiveOrder = null;
            // Expiry must also stop an infinite patrol while moving, before the AI early returns.
            if (currentAction == expiredAction) currentExecutor?.Interrupt();
            Debug.Log($"[StaffOrderTrace] {characterName}: истёк приказ={expiredAction.name}");
        }
        return ActiveOrder;
    }

    public float GetCurrentStress() => stress;

    public List<StaffAction> GetAutonomousActions()
    {
        var actions = new List<StaffAction>();
        void Include(StaffAction action)
        {
            if (action != null && !actions.Contains(action)) actions.Add(action);
        }
        if (activeActions != null) foreach (var action in activeActions) Include(action);
        // The global catalogue also contains selectable tactics for lookup by name.
        if (systemActionDatabase?.allActions != null)
            foreach (var action in systemActionDatabase.allActions)
                if (action != null && action.category == ActionCategory.System) Include(action);
        if (currentRank?.unlockedActions != null)
            foreach (var action in currentRank.unlockedActions)
                if (action != null && action.category == ActionCategory.System) Include(action);
        return actions;
    }

    protected void TryPickAction()
    {
        // Очищаем brain dump перед новым решением
        currentBrainDump.Clear();

        // === ГАРАНТИЯ БАЗЫ ДАННЫХ ===
        // Если база не загружена - пробуем загрузить
        if (systemActionDatabase == null)
        {
            systemActionDatabase = Resources.Load<ActionDatabase>("Databases/ActionDatabase");
            if (systemActionDatabase == null)
            {
                Debug.LogWarning($"[StaffController] {characterName}: База действий не найдена! AI не может выбрать действия.");
            }
        }
        
        var allAvailable = GetAutonomousActions();

        // Приказанное действие участвует в выборе, даже если его нет в тактике сотрудника.
        StaffOrder order = GetActiveOrder();
        if (order != null && !allAvailable.Contains(order.Action))
            allAvailable.Add(order.Action);

        StaffAction bestAction = null;
        float highestUtility = -1f;

        foreach (var action in allAvailable)
        {
            if (action == null) continue;

            bool isOrdered = order != null && action == order.Action;
            bool conditionsMet = isOrdered ? action.CanBeOrdered(this) : action.AreConditionsMet(this);
            float utility = 0f;

            if (conditionsMet)
            {
                utility = action.CalculateUtility(this);

                // === ПРИКАЗ ДИРЕКТОРА (МИКРОМЕНЕДЖМЕНТ) ===
                // Бонус падает со временем, поэтому приказ не держит сотрудника вечно.
                if (isOrdered)
                {
                    utility += order.GetPriorityBonus(Time.time);
                }

                // Немного рандома для живости
                utility += Random.Range(0f, 2f);
                
                // --- ИНЕРЦИЯ: +30 очков если это текущее действие ---
                if (currentAction != null && action == currentAction)
                {
                    utility += 30f;
                }
                
                // === ПРИОРИТЕТ РЕГИСТРАТОРА ===
                // Если это Регистратор и в радиусе 2 метров есть клиент
                if (this is ClerkController clerk && clerk.clerkRole == ClerkController.ClerkRole.Registrar)
                {
                    var clientStandPoint = clerk.GetClientStandPoint();
                    if (clientStandPoint != null && Vector2.Distance(transform.position, clientStandPoint.position) <= 2f)
                    {
                        // Проверяем есть ли клиент на точке (не уходит)
                        var clients = FindObjectsOfType<ClientPathfinding>();
                        foreach (var client in clients)
                        {
                            if (client != null && client.stateMachine != null)
                            {
                                var state = client.stateMachine.GetCurrentState();
                                // Проверяем что клиент не уходит
                                bool isLeaving = state.ToString().Contains("Leaving") || state.ToString().Contains("AtCashier");
                                
                                if (!isLeaving && Vector2.Distance(client.transform.position, clientStandPoint.position) < 1.5f)
                                {
                                    // Клиент найден - повышаем приоритет Action_ServiceAtRegistration
                                    if (action is Action_ServiceAtRegistration)
                                    {
                                        utility += 2000f;
                                        Debug.Log($"[RegistrarPriority] {characterName}: Клиент обнаружен, повышаю приоритет регистрации!");
                                    }
                                    break;
                                }
                            }
                        }
                    }
                }

                if (utility > highestUtility)
                {
                    highestUtility = utility;
                    bestAction = action;
                }
            }

            // Записываем в brain dump для отладки
            currentBrainDump.Add(new UtilityDebugData
            {
                ActionName = action != null ? action.displayName : "NULL",
                AssetName = action != null ? action.name : "",
                ConditionsMet = conditionsMet,
                Score = utility,
                StatusMessage = action != null ? action.GetDebugInfo(this) : ""
            });
        }

        if (bestAction != null)
        {
            // --- ПРОВЕРКА НА ПРЕРЫВАНИЕ ---
            // Если лучшее действие = текущему, не делаем ничего
            if (currentAction != null && bestAction == currentAction)
            {
                return; // Остаемся на текущем действии
            }
            
            if (currentExecutor != null && !currentExecutor.IsInterruptible) return;

            // Если есть текущее действие и оно прерываемое - прерываем
            if (currentExecutor != null && currentExecutor.IsInterruptible)
            {
                currentExecutor.Interrupt();
            }
            
            // Выполняем новое действие
            // --- ЖИВЫЕ РЕАКЦИИ ПЕРЕД ВЫПОЛНЕНИЕМ ---
            if (bestAction is Action_GoToToilet && highestUtility > 80f)
            {
                thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.need.urgent"), 3f, Color.yellow);
            }
            else if (bestAction.actionType == ActionType.ServiceAtRegistration || bestAction.actionType == ActionType.ProcessDocumentCat1)
            {
                if (highestUtility > 100f) 
                {
                    thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.need.crowd"), 2f, new Color(1f, 0.4f, 0.4f));
                }
            }
            else if (bestAction is Action_GoToCooler)
            {
                thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.need.thirst"), 2f, Color.cyan);
            }
            else if (bestAction is SortPapersAction)
            {
                if (Random.value < 0.3f) 
                    thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.need.quiet"), 2f, Color.gray);
            }

            Debug.Log($"[Utility AI] {characterName} выбрал {bestAction.displayName} (Вес: {highestUtility:F1})");
            
            // Логируем начало нового действия в дневнике задач (с защитой от пустого имени)
            string taskNameToLog = string.IsNullOrEmpty(bestAction.displayName) ? $"[{bestAction.name}]" : bestAction.displayName;
            LogTaskStart(taskNameToLog);
            
            ExecuteAction(bestAction);
        }
        else
        {
            if (Random.value < 0.05f)
            {
                // --- ИСПРАВЛЕНО: Только клерки и бухгалтеры нуждаются в столах ---
                bool needsDesk = (role == Role.Clerk || role == Role.Registrar || role == Role.Cashier || role == Role.Archivist || role == Role.Accountant);
                if (assignedWorkstation == null && needsDesk)
                    thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.no_workstation"), 3f, Color.red);
                else
                    thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.idle"), 2f, Color.gray);
            }
        }
    }
    
    public virtual void EndShift()
    {
        if (hasLeftToday) return;
        // Movement coroutines belong to StaffController, so stopping only the executor leaves stale paths running.
        StopAllCoroutines();
        if (currentExecutor != null) currentExecutor.Interrupt();
        ResetShiftSpeedBonus();
        currentAction = null;
        currentExecutor = null;
        ActiveOrder = null;
        isOnBreak = false;
        agentMover?.Stop();
        if (this is IServiceProvider provider)
            ClientSpawner.UnassignServiceProviderFromDesk(assignedWorkstation, provider);
        // Логируем окончание смены в дневнике задач
        LogTaskEnd();
        
        if (aiLoopCoroutine != null) StopCoroutine(aiLoopCoroutine);

        if (thoughtBubble) thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.shift.home"), 2f, Color.white);
        TeletypeManager.Instance?.LogStaffWork(characterName, role.ToString(), isStartShift: false);
        hasLeftToday = true;
        currentEarlyLeave = CalculateEarlyLeave();
        
        if (ScenePointsRegistry.Instance != null && ScenePointsRegistry.Instance.staffHomeZone != null)
        {
            Vector3 exitPos = ScenePointsRegistry.Instance.staffHomeZone.GetRandomPointInside();
            StartCoroutine(ExitRoutine(exitPos));
        }
        else
        {
            gameObject.SetActive(false);
        }
    }
    
    /// <summary>
    /// Голос с учётом пола. Если женский голос не назначен, возвращает основной voiceProfile.
    /// </summary>
    public VoiceData GetVoiceProfile()
    {
        if (gender == Gender.Female && femaleVoiceProfile != null)
        {
            return femaleVoiceProfile;
        }

        return voiceProfile;
    }

    /// <summary>
    /// Показывает визуальный эффект успеха/неудачи над головой персонажа.
    /// Директор переопределит этот метод как пустой.
    /// </summary>
    public virtual void ShowActionEffect(bool success)
    {
        var refs = GetComponent<StaffPrefabReferences>();
        if (refs == null) return;

        GameObject prefab = success ? refs.successEffectPrefab : refs.failureEffectPrefab;
        Transform fixedSpawnPoint = success ? refs.successSpawnPoint : refs.failureSpawnPoint;
        
        // Берем точку из сейфа. Если забыли назначить - фоллбэк над головой
        Vector3 finalSpawnPos = fixedSpawnPoint != null ? fixedSpawnPoint.position : (transform.position + Vector3.up * 1.0f);

        // FIXED: Force spawn slightly in front of the worker on Z axis to guarantee visibility even without correct Sorting Layer order
        finalSpawnPos.z -= 0.1f;

        if (prefab != null)
        {
            // 1. ПЛЕЙ ЗВУК
            Scriptables.Audio.SoundID soundIDToPlay = success ? refs.successSoundID : refs.failureSoundID;
            if (soundIDToPlay != Scriptables.Audio.SoundID.None && Managers.AudioManager.Instance != null)
            {
                // Используем 3D звук в позиции работника
                Managers.AudioManager.Instance.PlaySound(soundIDToPlay, transform.position);
            }

            // 2. Спавним в мировых координатах в фиксированной точке (со сдвигом по Z)
            GameObject effect = Instantiate(prefab, finalSpawnPos, Quaternion.identity);
            effect.transform.SetParent(null); // Отвязываем, чтобы клерк мог уйти

            // Принудительно выводим поверх всех слоев
            SpriteRenderer[] renderers = effect.GetComponentsInChildren<SpriteRenderer>();
            foreach (var sr in renderers)
            {
                sr.sortingLayerName = "UI";
                sr.sortingOrder = 32000;
            }

            // 3. Устанавливаем жесткое направление полета (плюс вверх, минус вниз)
            ActionFeedbackIcon iconScript = effect.GetComponent<ActionFeedbackIcon>();
            if (iconScript != null)
            {
                iconScript.SetFixedDirection(success ? Vector3.up : Vector3.down);
            }
        }
    }
    
    private IEnumerator ExitRoutine(Vector3 target)
    {
        if (agentMover != null)
        {
            agentMover.SetPath(PathfindingUtility.BuildPathTo(transform.position, target, gameObject));
            while (agentMover.IsMoving()) yield return null;
        }
        gameObject.SetActive(false);
        // A new scheduled period may have started while this employee was still walking home.
        HiringManager.Instance?.CheckAllStaffShiftsImmediately();
    }

    // --- Методы состояния ---

    public virtual bool IsOnBreak() => isOnBreak;

    public void BeginNeedActivity(bool toilet)
    {
        isOnBreak = true;
        SetArrivalState(toilet ? "GoingToToilet" : "GoingToBreak");
        CurrentSubStatus = toilet ? UI.GameText.Get("activity.going_toilet") : UI.GameText.Get("activity.going_break");
    }

    public void ClearNeedActivity()
    {
        isOnBreak = false;
        // Enum names differ between roles; leaving a clerk in OnBreak stalls its AI forever.
        SetArrivalState(this is ClerkController ? "Working" : this is InternController ? "Patrolling" : "Idle");
        CurrentSubStatus = "";
    }

    public virtual void GoToBreak(float duration)
    {
        if (IsOnBreak()) return;
        isOnBreak = true;
        breakStartTime = Time.time;
        breakDuration = duration;
    }

    protected virtual void EndBreak()
    {
        ClearNeedActivity();
        if (thoughtBubble != null)
        {
            thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.break.finished"), 2f, Color.white);
        }
    }

    public bool IsOnDuty()
    {
        // Сотрудник считается "на смене", пока он физически не ушел домой
        // Теперь AI сам решит, когда уйти (на основе Action_EndShift)
        return !hasLeftToday;
    }

    // --- Вспомогательные методы ---

    public IEnumerator FetchReceptionFiles(ClientPathfinding client, ServicePoint desk)
    {
        var files = ClientSpawner.Instance?.receptionFiles;
        if (files == null || desk == null || desk.clerkStandPoint == null) yield break;
        CurrentSubStatus = UI.GameText.Get("staff.reception.files");
        thoughtBubble?.ShowPriorityMessage(CurrentSubStatus, 3f, Color.cyan);
        yield return MoveToTarget(files.transform.position, "GoingForDocuments");
        bool collected = files != null && Vector2.Distance(transform.position, files.transform.position) < 1f;
        var stack = GetComponent<StackHolder>();
        if (collected)
        {
            yield return new WaitForSeconds(1f);
            stack?.ShowSingleDocumentSprite();
        }
        if (desk != null && desk.clerkStandPoint != null)
            yield return MoveToTarget(desk.clerkStandPoint.position, "Working");
        stack?.HideStack();
        CurrentSubStatus = "";
        if (collected && desk != null && desk.CurrentClient == client && client != null && client.CanContinueService &&
            desk.clerkStandPoint != null && Vector2.Distance(transform.position, desk.clerkStandPoint.position) < 1f)
            client.stateMachine.FilesCollected();
    }

    public virtual IEnumerator MoveToTarget(Vector3 targetPosition, string stateOnArrival)
    {
        if (agentMover != null)
        {
            agentMover.SetPath(PathfindingUtility.BuildPathTo(transform.position, targetPosition, gameObject));
            while (agentMover.IsMoving()) yield return null;
        }

        // Устанавливаем состояние после прибытия (виртуальный метод для поддержки разных enum'ов)
        SetArrivalState(stateOnArrival);

        yield return null;
    }

    protected virtual void SetArrivalState(string stateName)
    {
        // Базовый класс не имеет enum состояний - только логируем
        logger?.LogState(stateName ?? "Idle");
    }
    
    // Перегрузка для удобства
    public virtual IEnumerator MoveToTarget(Vector2 targetPosition, string stateOnArrival) => MoveToTarget((Vector3)targetPosition, stateOnArrival);

    public virtual string GetStatusInfo() => "Idle";
    public virtual string GetCurrentStateName() => "Idle";
    public virtual float GetCurrentFrustration() => frustration;
    public void ChangeEnergy(float amount) => energy = Mathf.Clamp(energy + amount, 0, 100);
    public void ChangeStress(float amount) => stress = Mathf.Clamp(stress + amount, 0, 100);
    public void SetCurrentFrustration(float val) => frustration = val;

    protected virtual void CalculateArrivalTime()
    {
        // Простая заглушка, реальная логика в расширениях или наследниках
    }

    protected float CalculateLateness() => 0f; 
    protected float CalculateEarlyLeave() => 0f;

    protected virtual void UpdateBreakLogic()
    {
        // Базовая логика перерывов (можно вызвать extension method если нужно)
    }

    public virtual void Initialize(string name, Role role, RankData rank, Gender gender, CharacterSkillsWrapper skills)
    {
        // characterName is now computed dynamically from nameData
        // For backward compatibility, create a basic nameData from the name string
        this.nameData = new StaffNameData
        {
            firstName = name,
            lastName = "",
            patronymic = "",
            shortName = name,
            diminutiveName = name
        };
        this.role = role;
        this.currentRankData = rank;
        this.gender = gender;
        this.skills = skills ?? new CharacterSkillsWrapper();
    }

    public virtual void InitializeFromData(RoleData data)
    {
        this.roleData = data;
        if (data != null && agentMover != null) { agentMover.moveSpeed = data.moveSpeed; agentMover.priority = data.priority; }
        if (data != null && visuals != null) visuals.SetupFromRoleData(data, gender);
        if (data != null && skills != null && data.roleType == Role.Accountant)
        {
            skills.dirtyHands = data.accountant_dirtyHandsBase;
        }
    }
    
    public void ForceInitializeBaseComponents(AgentMover mover, CharacterVisuals vis, CharacterStateLogger log) 
    { 
        agentMover = mover;
        visuals = vis;
        logger = log;
    }

    public void AddExperienceAndCheckForPromotion(float amount) { experiencePoints += amount; }
    
    public void FireAndGoHome()
    {
        PrepareForRoleChange();
        if (assignedWorkstation != null)
        {
            assignedWorkstation.ClearAssignedStaff();
            if (AssignmentManager.Instance != null)
            {
                AssignmentManager.Instance.UnassignWorkstation(assignedWorkstation);
            }
        }
        StopAllCoroutines();
        if (HiringManager.Instance != null)
        {
            HiringManager.Instance.RemoveStaff(this);
        }
        Destroy(gameObject);
    }

    public void PrepareForRoleChange()
    {
        StopAllCoroutines();
        currentExecutor?.Interrupt();
        ResetShiftSpeedBonus();
        currentExecutor = null;
        currentAction = null;
        ActiveOrder = null;
        agentMover?.Stop();
        ClearNeedActivity();
        if (this is InternController intern) intern.AssignCoveredWorkstation(null);
        if (this is IServiceProvider provider)
            ClientSpawner.UnassignServiceProviderFromDesk(assignedWorkstation, provider);
    }

    public void ResumeFromWalkHome()
    {
        if (!hasLeftToday || !gameObject.activeSelf) return;
        // EndShift already released the executor. Cancel its exit route before it can deactivate the new shift.
        StopAllCoroutines();
        agentMover?.Stop();
        StartShift();
    }

    public void ResumeAfterRoleChange(long originalSequence)
    {
        StartShift();
        ShiftSequence = originalSequence;
    }
    
    public void OnExecutorFinished(ActionExecutor executor, StaffAction action, bool success)
    {
        // Отложенный callback старого исполнителя не должен стирать уже запущенный приказ.
        if (currentExecutor != executor) return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        Debug.Log($"[StaffActionTrace] {characterName}: завершено={action?.name}, успех={success}, исполнитель={executor.GetType().Name}");
#endif
        OnActionFinished(action, success);
    }

    public void OnActionFinished(StaffAction action = null, bool success = true)
    {
        // Приказанное действие закончилось (или его прервали) — приказ выполнен, дальше сотрудник решает сам.
        // Смотрим на currentAction, а не на параметр: FinishAction у исполнителей вызывает этот метод без него.
        if (ActiveOrder != null && currentAction == ActiveOrder.Action)
        {
            ActiveOrder = null;
        }

        currentExecutor = null;
        // Раньше currentAction оставался после завершения, и TryPickAction считал законченное действие текущим:
        // если оно снова оказывалось лучшим, сотрудник «оставался на нём» и стоял без дела.
        currentAction = null;
    }
    
    public void ExecuteAction(StaffAction action)
    {
        if (action == null) return;
        
        // --- Логирование начала задачи в ActionDiary ---
        GetComponent<ActionDiary>()?.LogEvent($"Начал задачу: {action.displayName}");
        
        var executorType = action.GetExecutorType();
        if (executorType == null) return;
        if (executorType.IsAbstract || !typeof(ActionExecutor).IsAssignableFrom(executorType))
        {
            Debug.LogError($"[StaffActionTrace] Invalid executor {executorType.Name} for {action.name}", action);
            return;
        }
        var executor = (ActionExecutor)gameObject.AddComponent(executorType);
        currentAction = action;
        currentExecutor = executor;
        executor.Execute(this, action);
    }
    
    public Role currentRole 
    { 
        get => role; 
        set => role = value; 
    }
    
    // Свойства для доступа
    public AgentMover AgentMover => agentMover;
    public bool IsMoving => agentMover != null && agentMover.IsMoving();
    
    // === МЕТОДЫ ОБРАБОТКИ ТРЕЙТОВ ===
    
    private float _traitTimer;
    private float _distanceAccumulated;
    private float _nextAllergyCheckTime = -1f;
    
    public void ProcessTraitBehavior()
    {
        if (permanentTrait == TraitType.None) return;
        
        _traitTimer += Time.deltaTime;
        
        var aiConfig = AIBalanceConfig.Instance;
        
        // === ОБРАБОТКА ПО ТАЙМЕРУ (для персонажей за столами - Loudmouth) ===
        // Эти трейты должны работать ВСЕГДА, не только при движении
        float checkInterval = aiConfig != null ? aiConfig.traitCheckInterval : 250f;
        if (_traitTimer >= checkInterval)
        {
            _traitTimer = 0f;
            
            // Несдержанный - каждые traitCheckInterval проверяем
            float loudmouthChance = aiConfig != null ? aiConfig.loudmouthChance : 0.3f;
            if (permanentTrait == TraitType.Loudmouth && Random.value < loudmouthChance)
            {
                ProcessLoudmouthTrait();
                return;
            }
        }
        
        // === ОБРАБОТКА ПО ДИСТАНЦИИ (для движущихся - Sloppy, Clumsy) ===
        if (agentMover != null && agentMover.IsMoving())
        {
            Rigidbody2D rb = GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                _distanceAccumulated += rb.linearVelocity.magnitude * Time.deltaTime;
            }
        }
        
        switch (permanentTrait)
        {
            case TraitType.Gossip:
                ProcessGossipTrait();
                break;
            case TraitType.Allergy:
                ProcessAllergyTrait();
                break;
            case TraitType.Sloppy:
                ProcessSloppyTrait();
                break;
            case TraitType.Forgetful:
                ProcessForgetfulTrait();
                break;
            case TraitType.Clumsy:
                ProcessClumsyTrait();
                break;
            case TraitType.Sprinter:
                ProcessSprinterTrait();
                break;
            case TraitType.Shilo:
                ProcessShiloTrait();
                break;
            case TraitType.Panicky:
                ProcessPanickyTrait();
                break;
            case TraitType.Loudmouth:
                ProcessLoudmouthTrait();
                break;
            case TraitType.ToiletRush:
                ProcessToiletRushTrait();
                break;
        }
    }
    
    private void ProcessGossipTrait()
    {
        var aiConfig = AIBalanceConfig.Instance;
        float gossipCooldown = aiConfig != null ? aiConfig.gossipCooldown : 20f;
        
        // Каждые gossipCooldown секунд при встрече с другим сотрудником - болтовня
        if (_traitTimer >= gossipCooldown)
        {
            _traitTimer = 0f;
            
            // Проверяем сотрудников в радиусе 1.5f через слой Staff
            int staffLayer = LayerMask.NameToLayer("Staff");
            if (staffLayer == -1) staffLayer = 0; // Фолбек на дефолтный слой
            
            var colliders = Physics2D.OverlapCircleAll(transform.position, 1.5f, 1 << staffLayer);
            foreach (var col in colliders)
            {
                if (col.gameObject == gameObject) continue;
                
                var otherStaff = col.GetComponent<StaffController>();
                if (otherStaff != null)
                {
                    // Проверяем что другой сотрудник тоже движется
                    var otherMover = otherStaff.GetComponent<AgentMover>();
                    if (otherMover != null && otherMover.IsMoving())
                    {
                        if (thoughtBubble != null)
                        {
                            thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.gossip"), 3f, Color.cyan);
                        }
                        
                        // Останавливаем обоих на 3 секунды
                        if (agentMover != null) agentMover.Stop();
                        otherMover.Stop();
                        
                        Debug.Log($"[Trait] {characterName} сплетничает с {otherStaff.characterName}");
                        break;
                    }
                }
            }
        }
    }
    
    private void ProcessSloppyTrait()
    {
        var aiConfig = AIBalanceConfig.Instance;
        float sloppyDistance = aiConfig != null ? aiConfig.sloppyDistance : 0.5f;
        float sloppyChance = aiConfig != null ? aiConfig.sloppyChance : 0.2f;
        
        // Срабатывание каждые sloppyDistance единиц дистанции
        if (_distanceAccumulated >= sloppyDistance)
        {
            _distanceAccumulated = 0f; // Сброс после срабатывания
            
            // sloppyChance шанс создать лужу
            if (Random.value < sloppyChance)
            {
                if (thoughtBubble != null)
                {
                    thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.oops"), 3f, Color.gray);
                }
                
                // Проверяем лимит MessManager перед спавном
                if (MessManager.Instance != null && !MessManager.Instance.CanCreateMess())
                {
                    Debug.Log($"[Trait] {characterName} (Неряха) хотел создать беспорядок, но лимит исчерпан");
                    return;
                }
                
                // Спавн лужи или мусора
                try {
                    bool createPuddle = Random.value < 0.5f;
                    GameObject prefabToSpawn = null;
                    string messType = "";
                    
                    // Берем префабы напрямую из сейфа (StaffPrefabReferences)
                    var refs = GetComponent<StaffPrefabReferences>();
                    if (createPuddle) {
                        prefabToSpawn = refs != null ? refs.puddlePrefab : null;
                        messType = "лужу";
                    } else {
                        prefabToSpawn = refs != null ? refs.trashPrefab : null;
                        messType = "мусор";
                    }
                    
                    // Fallback: если поля не назначены, пробуем Resources.Load
                    if (prefabToSpawn == null) {
                        if (createPuddle) {
                            prefabToSpawn = Resources.Load<GameObject>("Prefabs/Whater1_0");
                        } else {
                            prefabToSpawn = Resources.Load<GameObject>("Prefabs/Trash_Object1");
                        }
                    }
                    
                    if (prefabToSpawn != null) {
                        Instantiate(prefabToSpawn, transform.position, Quaternion.identity);
                        Debug.Log($"[Trait] {characterName} (Неряха) создал {messType}!");
                    } else {
                        Debug.LogWarning($"[Sloppy] Не удалось найти префаб для {messType}");
                    }
                } catch (System.Exception e) {
                    Debug.LogWarning($"[Sloppy] Не удалось создать лужу/мусор: {e.Message}");
                }
            }
        }
    }
    
    private void ProcessClumsyTrait()
    {
        var aiConfig = AIBalanceConfig.Instance;
        float clumsyDistance = aiConfig != null ? aiConfig.clumsyDistance : 3.0f;
        float clumsyChance = aiConfig != null ? aiConfig.clumsyChance : 0.2f;
        
        // Срабатывание каждые clumsyDistance метра
        if (_distanceAccumulated >= clumsyDistance)
        {
            _distanceAccumulated = 0f; // Сброс после срабатывания
            
            // clumsyChance шанс поскользнуться
            if (Random.value < clumsyChance && agentMover != null && agentMover.IsMoving())
            {
                if (thoughtBubble != null)
                {
                    thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.crash"), 3f, Color.red);
                }
                
                // Вызов SlipAndRecover
                agentMover.SlipAndRecover();
                
                Debug.Log($"[Trait] {characterName} (Неуклюжий) поскользнулся!");
                
                // --- Логирование в ActionDiary ---
                GetComponent<ActionDiary>()?.LogEvent("Сработал трейт: Неуклюжий (упал)");
            }
        }
    }
    
    private void ProcessSprinterTrait()
    {
        var aiConfig = AIBalanceConfig.Instance;
        float sprinterDistance = aiConfig != null ? aiConfig.sprinterDistance : 8.0f;
        
        // Срабатывание каждые sprinterDistance единиц дистанции
        if (_distanceAccumulated >= sprinterDistance + Random.Range(0f, 2f))
        {
            _distanceAccumulated = 0f;
            
            // Остановка на 2 секунды
            agentMover.Stop();
            
            if (thoughtBubble != null)
            {
                thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.phew"), 1.5f, Color.cyan);
            }
            
            // Возврат скорости к норме (если была увеличена)
            StartCoroutine(ResetSprinterSpeed());
            
            Debug.Log($"[Trait] {characterName} (Спринтер) остановился передохнуть");
            
            // --- Логирование в ActionDiary ---
            GetComponent<ActionDiary>()?.LogEvent("Сработал трейт: Спринтер (передохнул)");
        }
    }
    
    private IEnumerator ResetSprinterSpeed()
    {
        yield return new WaitForSeconds(2f);
        // Скорость вернётся к норме благодаря перезапуску смены или другому механизму
    }
    
    private void ProcessToiletRushTrait()
    {
        // Туалетная тревога - обрабатывается в ShouldTakeBreak() - уменьшаем порог
    }
    
    private void ProcessAllergyTrait()
    {
        var aiConfig = AIBalanceConfig.Instance;
        // Both the AI loop and AgentMover can reach this method. A timestamp, not deltaTime
        // per invocation, keeps probability independent of frame rate and duplicate calls.
        float interval = Mathf.Max(1f, aiConfig != null ? aiConfig.traitCheckInterval : 10f);
        if (_nextAllergyCheckTime < 0f) _nextAllergyCheckTime = Time.time + interval;
        if (Time.deltaTime <= 0f || Time.time < _nextAllergyCheckTime) return;
        _nextAllergyCheckTime = Time.time + interval;
        float chance = Mathf.Clamp01(aiConfig != null ? aiConfig.allergyChance : 0.4f);
        if (Random.value >= chance) return;

        float allergyRadius = aiConfig != null ? aiConfig.allergyRadius : 2.5f;
        
        // Показываем бабл UI.GameText.Get("staff.trait.sneeze") на короткое время
        if (thoughtBubble != null)
        {
            thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.sneeze"), 0.8f, Color.white);
        }
        
        // Звук чихания
        var sneeze = AudioManager.Instance?.PlaySound(Scriptables.Audio.SoundID.Sneeze, transform.position);
        if (sneeze != null)
            sneeze.SetVolume(sneeze.soundData.volume * (aiConfig != null ? aiConfig.allergyVolumeMultiplier : 0.35f));
        
        // Отталкиваем всех вокруг (радиус allergyRadius, сила allergyPushForce)
        var colliders = Physics2D.OverlapCircleAll(transform.position, allergyRadius);
        foreach (var col in colliders)
        {
            if (col.gameObject == gameObject) continue;
            
            Rigidbody2D rb = col.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                Vector2 pushDirection = (col.transform.position - transform.position).normalized;
                Vector2 originalPos = col.transform.position;
                
                // Фаза 1: отталкиваем
                rb.AddForce(pushDirection * 5f, ForceMode2D.Impulse); // было 20f, уменьшили в 4 раза
                
                // Фаза 2: на резинке возвращаем обратно через 0.4 сек
                StartCoroutine(ElasticReturnRoutine(rb, originalPos, pushDirection));
            }
        }
        
#if DEBUG_ENABLED
        Debug.Log($"[Trait] {characterName} чихнул и оттолкнул окружающих!");
#endif
    }
    
    private IEnumerator ElasticReturnRoutine(Rigidbody2D rb, Vector2 originalPos, Vector2 pushDir)
    {
        yield return new WaitForSeconds(0.4f);
        if (rb == null) yield break;
        
        // Резинка: возвращаем с силой 30% от начального отталкивания, направление противоположное
        Vector2 pullDirection = -pushDir;
        rb.AddForce(pullDirection * 6f, ForceMode2D.Impulse);
    }
    
    private void ProcessForgetfulTrait()
    {
        // 0.1% шанс в секунду при ходьбе забыть цель
        if (agentMover.IsMoving() && Random.value < 0.001f)
        {
            agentMover.Stop();
            
            if (thoughtBubble != null)
            {
                thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.where"), 2f, Color.yellow);
            }
            
            StartCoroutine(ForgetfulRecover());
        }
    }
    
    private IEnumerator ForgetfulRecover()
    {
        yield return new WaitForSeconds(1f);
        
        // Разворот
        if (agentMover != null)
        {
            Vector3 currentPos = transform.position;
            // Идём назад 2 метра
            Vector2 direction = -transform.right;
            // Попробуем вернуться к цели
            TryPickAction();
        }
        
        if (thoughtBubble != null)
        {
            thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.remember"), 2f, Color.green);
        }
    }
    
    private void ProcessShiloTrait()
    {
        // Если персонаж бездельничает и стоит на месте более 5 секунд - начинает бесцельно ходить
        if (currentAction == null && !agentMover.IsMoving() && _traitTimer >= 5f)
        {
            _traitTimer = 0f;
            
            // Генерируем случайную точку в пределах 3-7 метров от текущей позиции
            float distance = Random.Range(3f, 7f);
            float angle = Random.Range(0f, 360f) * Mathf.Deg2Rad;
            
            Vector3 currentPos = transform.position;
            Vector3 targetPos = currentPos + new Vector3(Mathf.Cos(angle) * distance, Mathf.Sin(angle) * distance, 0);
            
            Debug.Log($"[Trait] {characterName} (Шило) пошёл бесцельно бродить к точке {targetPos}");
            
            // Показываем мысль
            if (thoughtBubble != null)
            {
                thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.fidget"), 1.5f, Color.yellow);
            }
            
            // Запускаем перемещение
            StartCoroutine(MoveToTarget(targetPos, "Idle"));
        }
    }
    
    private void ProcessLoudmouthTrait()
    {
        // 1% шанс крика в секунду ВСЕГДА при наличии трейта
        if (Random.value < 0.01f)
        {
            if (thoughtBubble != null)
            {
                thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.scream"), 3f, Color.red);
            }
            
            // Пытаемся воспроизвести крик напрямую без AudioManager
            try {
                AudioClip screamClip = Resources.Load<AudioClip>("Sounds/scream_7");
                if (screamClip != null) {
                    AudioSource.PlayClipAtPoint(screamClip, transform.position);
                } else {
                    // Резервный вариант - просто меняем pitch текущего источника
                    var audioSource = GetComponent<AudioSource>();
                    if (audioSource != null) {
                        audioSource.pitch = 1.5f;
                    }
                }
            } catch (System.Exception e) {
                Debug.LogWarning($"[Loudmouth] Не удалось воспроизвести крик: {e.Message}");
            }
            
            // Кратковременное ускорение на 3 секунды
            if (agentMover != null)
            {
                agentMover.ApplySpeedMultiplier(1.2f);
                StartCoroutine(ResetLoudmouthSpeed());
            }
            
            Debug.Log($"[Trait] {characterName} (Несдержанный) закричал!");
        }
    }
    
    private IEnumerator ResetLoudmouthSpeed()
    {
        yield return new WaitForSeconds(3f);
        agentMover.ApplySpeedMultiplier(1f); // Возврат к норме
    }
    
    private void ProcessPanickyTrait()
    {
        // При скоплении людей (более 3х в радиусе 5м) - убегает
        int nearbyCount = 0;
        var colliders = Physics2D.OverlapCircleAll(transform.position, 5f);
        foreach (var col in colliders)
        {
            if (col.gameObject != gameObject) nearbyCount++;
        }
        
        if (nearbyCount >= 3 && _traitTimer >= 5f) // Раз в 5 секунд максимум
        {
            _traitTimer = 0f;
            
            // Бабл
            if (thoughtBubble != null)
            {
                thoughtBubble.ShowPriorityMessage(UI.GameText.Get("staff.trait.crowd"), 1.5f, new Color(1f, 0.5f, 0f)); // Оранжевый
            }
            
            // Бросаем текущее действие
            currentAction = null;
            
            // Ускорение в 1.5 раза
            agentMover.ApplySpeedMultiplier(1.5f);
            
            // Находим случайную точку для побега (пытаемся найти staffHomeZone)
            // Пока просто убегаем в случайном направлении
            float angle = Random.Range(0f, 360f) * Mathf.Deg2Rad;
            float distance = Random.Range(5f, 10f);
            Vector3 targetPos = transform.position + new Vector3(Mathf.Cos(angle) * distance, Mathf.Sin(angle) * distance, 0);
            
            // Останавливаем текущий путь и идём к новой точке
            agentMover.Stop();
            StartCoroutine(MoveToTarget(targetPos, "Idle"));
            
            Debug.Log($"[Trait] {characterName} (Паникёр) сбежал от толпы!");
        }
    }
}
