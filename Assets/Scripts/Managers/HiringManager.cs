// Assets/Scripts/Managers/HiringManager.cs
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Data.Calendar;
using UnityEngine;
using UnityEngine.SceneManagement;
using Utilities;
using Characters;
using UI;
using Enums;
using Managers.Teletype;
using Scriptables.Progression;

namespace Managers
{
    public class HiringManager : MonoBehaviour
    {
        public static HiringManager Instance { get; set; }

        [Header("Префабы сотрудников")]
        public GameObject internPrefab; 

        [Header("Базы данных")]
        public List<RoleData> allRoleData;
        public List<RankData> rankDatabase;

        public List<StaffController> AllStaff = new List<StaffController>();
        public List<StaffController> UnassignedStaff = new List<StaffController>();

        private List<Transform> unassignedStaffPoints = new List<Transform>();
        private Dictionary<Transform, StaffController> occupiedPoints = new Dictionary<Transform, StaffController>();

        [Header("Настройки генерации кандидатов")]
        public AnimationCurve internCountOverTime = new AnimationCurve(new Keyframe(1, 4), new Keyframe(30, 1));
        // Дебаг: на любой день минимум 1 специалист (по одной вакансии каждой роли).
        public AnimationCurve specialistCountOverTime = new AnimationCurve(new Keyframe(1, 1), new Keyframe(10, 2), new Keyframe(30, 3));
        [Tooltip("Шанс кандидата с рангом выше начального. Работает, только если такой ранг роли открыт карьерой Директора.")]
        public AnimationCurve experiencedInternChance = new AnimationCurve(new Keyframe(1, 0), new Keyframe(5, 0.1f), new Keyframe(30, 0.5f));

        [Header("Стоимость найма")]
        public int baseCost = 100;
        public int costPerSkillPoint = 150;
        [Tooltip("Множитель стоимости найма временного сотрудника (на текущий день).")]
        [Range(0f, 1f)]
        public float temporaryHiringCostMultiplier = 0.5f;

        [Header("Доступ к найму (карьера Директора)")]
        [Tooltip("Что доступно для найма без должностей. Остальное открывают JobTitleData.hiringAccessRules и unlockedRoles.")]
        public List<HiringAccessRule> startingHiringAccess = new List<HiringAccessRule>
        {
            new HiringAccessRule { role = StaffController.Role.Intern, maxRankLevel = 0 }
        };

        // --- Списки Имен ---
        // Все списки имён, фамилий и патронимов перенесены в Utilities.NameGenerator
        // (статические массивы на 40+ записей в стиле «отражений»).
        // Локализованные формы доступны через StaffNameData и Candidate.DisplayName; исходные строки остаются для сейвов.
        [System.Obsolete("Используйте Utilities.NameGenerator для генерации имён.")]
        private struct NameSet { public string full; public string shortName; public string diminutive; }

        public List<Candidate> AvailableCandidates { get; private set; } = new List<Candidate>();
        private List<StaffController> staffBeingModified = new List<StaffController>();
        private readonly Dictionary<StaffController, int> pendingArrivals = new Dictionary<StaffController, int>();
        private readonly Dictionary<StaffController, float> arrivalReadyTimes = new Dictionary<StaffController, float>();
        private readonly Dictionary<StaffController, int> arrivalRollDays = new Dictionary<StaffController, int>();

        void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
                SceneManager.sceneLoaded += OnSceneLoaded; 
            }
            else if (Instance != this)
            {
                Destroy(this); 
            }
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == "GameScene") 
            {
                FindSceneSpecificReferences();
                StartCoroutine(RegisterExistingStaffAndAssignDatabases());
            }
            else
            {
                unassignedStaffPoints.Clear();
                occupiedPoints.Clear();
            }
        }
		
		private void Start()
        {
            if (TimeManager.Instance != null)
            {
                TimeManager.Instance.OnPeriodChanged += OnTimePeriodChanged;
                TimeManager.Instance.OnDayChanged += TimeManager_DayChanged;
            }
        }

        void OnDestroy()
        {
            if (Instance == this)
            {
                SceneManager.sceneLoaded -= OnSceneLoaded;
                if (TimeManager.Instance != null)
                {
                    TimeManager.Instance.OnPeriodChanged -= OnTimePeriodChanged;
                    TimeManager.Instance.OnDayChanged -= TimeManager_DayChanged;
                }
            }
        }

        private void OnTimePeriodChanged(PeriodSettings settings)
        {
            CheckAllStaffShiftsImmediately();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            foreach (var staff in AllStaff)
            {
                if (staff == null) continue;
                Debug.Log($"[StaffShiftTrace] {staff.characterName}: день={TimeManager.Instance.GetCurrentDay()}, период={settings.PeriodType}, тип={staff.employmentType}, найм={staff.hireDay}/{staff.hirePeriod}, смена={staff.WorkShiftMask}, допущен={staff.HasEmploymentStarted()}, активен={staff.gameObject.activeSelf}, ушёл={staff.hasLeftToday}, опоздание={staff.currentLateness}, ожидает={pendingArrivals.ContainsKey(staff)}, выход={staff.ShiftSequence}");
            }
#endif
        }

        // Дневные флаги прихода раньше не сбрасывались. CheckAllStaffShiftsImmediately не пересчитывает приход,
        // пока hasArrivedToday == true, поэтому заболевший оставался на больничном навсегда.
        // OnDayChanged приходит раньше OnPeriodChanged, так что к проверке смен флаги уже чистые.
        private void TimeManager_DayChanged(int day)
        {
            pendingArrivals.Clear();
            arrivalReadyTimes.Clear();
            foreach (var staff in AllStaff)
            {
                // Тем, кто ещё на смене (ночные смены), день не обрываем.
                if (staff == null || staff.gameObject.activeSelf) continue;

                staff.ResetDailySchedule();
            }
        }

        private IEnumerator RegisterExistingStaffAndAssignDatabases()
        {
            yield return new WaitForEndOfFrame();
            // Не Clear(): к этому моменту SaveLoadManager мог уже пересоздать сотрудников из сейва,
            // а они выключены (сидят дома) — FindObjectsByType без Include их бы не нашёл, и они выпали бы из AllStaff.
            AllStaff.RemoveAll(s => s == null);
            UnassignedStaff.RemoveAll(s => s == null);
            StaffController[] existingStaff = FindObjectsByType<StaffController>(FindObjectsInactive.Include, FindObjectsSortMode.None);

            ActionDatabase systemActions = null;
            var firstValidStaff = existingStaff.FirstOrDefault(s => s != null && !(s is DirectorAvatarController));
            if (firstValidStaff != null) systemActions = firstValidStaff.systemActionDatabase;

            foreach (var staffMember in existingStaff)
            {
                if (staffMember == null || staffMember is DirectorAvatarController) continue;

                if (!AllStaff.Contains(staffMember)) 
                {
                    AllStaff.Add(staffMember);
                    if (staffMember.systemActionDatabase == null && systemActions != null)
                        staffMember.systemActionDatabase = systemActions;

                    var agentMover = staffMember.GetComponent<AgentMover>();
                    var visuals = staffMember.GetComponent<CharacterVisuals>();
                    var logger = staffMember.GetComponent<CharacterStateLogger>();
                    
                    if (agentMover != null && visuals != null && logger != null) 
                        staffMember.ForceInitializeBaseComponents(agentMover, visuals, logger);
                } 
            }
        }

        // ... (Методы RebuildControllerComponent и AssignNewRole_Immediate пропущены для краткости, они не менялись)

        private System.Type GetControllerTypeForRole(StaffController.Role role)
        {
            switch (role)
            {
                case StaffController.Role.Guard: return typeof(GuardMovement);
                case StaffController.Role.Clerk:
                case StaffController.Role.Registrar:
                case StaffController.Role.Cashier:
                case StaffController.Role.Archivist: 
                case StaffController.Role.Accountant: return typeof(ClerkController);
                case StaffController.Role.Janitor:
                case StaffController.Role.ServiceWorker: return typeof(ServiceWorkerController);
                case StaffController.Role.Intern: return typeof(InternController);
                case StaffController.Role.OfficeManager: return typeof(OfficeManagerController);
                default: return null;
            }
        }

        private ClerkController.ClerkRole GetClerkRoleFromStaffRole(StaffController.Role role)
        {
            switch (role)
            {
                case StaffController.Role.Registrar: return ClerkController.ClerkRole.Registrar;
                case StaffController.Role.Cashier: return ClerkController.ClerkRole.Cashier;
                case StaffController.Role.Archivist: return ClerkController.ClerkRole.Archivist;
                case StaffController.Role.Accountant: return ClerkController.ClerkRole.Accountant;
                default: return ClerkController.ClerkRole.Regular;
            }
        }

        /// <summary>
        /// Можно ли нанять кандидата на указанных условиях (без учёта денег).
        /// </summary>
        public bool CanHireAs(Candidate candidate, EmploymentType employmentType)
        {
            if (candidate == null) return false;
            int maxRank = GetMaxHireRankLevel(candidate.Role);
            if (maxRank < 0 || (candidate.Rank != null &&
                (candidate.Rank.associatedRole != candidate.Role || candidate.Rank.rankLevel > maxRank))) return false;

            if (employmentType == EmploymentType.Temporary)
            {
                if (candidate.Availability == EmploymentAvailability.PermanentOnly) return false;

                // На текущий день: хотя бы один рабочий период должен оставаться до ночи.
                return GetHiringShift(candidate.Rank, employmentType) != CalendarDayPeriodType.None;
            }

            return candidate.Availability != EmploymentAvailability.TemporaryOnly;
        }

        /// <summary>
        /// Сколько игрок платит при найме. Временный — предоплата всего за раз:
        /// найм со скидкой плюс доступные до ночи периоды смены. За периоды ему потом не начисляется.
        /// </summary>
        public int GetHiringCost(Candidate candidate, EmploymentType employmentType)
            => GetHiringCost(candidate, employmentType, out _);

        public int GetHiringCost(Candidate candidate, EmploymentType employmentType, out int paidPeriods)
        {
            paidPeriods = 0;
            if (candidate == null)
                return 0;
            
            if (employmentType == EmploymentType.Permanent)
                return candidate.HiringCost;

            int hiringPart = Mathf.Max(0, Mathf.RoundToInt(candidate.HiringCost * temporaryHiringCostMultiplier));
            var paidMask = GetHiringShift(candidate.Rank, employmentType);
            paidPeriods = StaffScheduleMath.CountPeriods(paidMask);
            int shiftPart = paidPeriods * GetSalaryPerPeriod(candidate.Rank);
            return hiringPart + shiftPart;
        }

        public int GetSalaryPerPeriod(RankData rank)
        {
            return rank != null && rank.salaryMultiplier > 0 ? Mathf.RoundToInt(baseCost * rank.salaryMultiplier) : baseCost;
        }

        // Длина смены по рангу; 3 — как в панели расписания, если ранга нет.
        public static int GetShiftPeriodsCount(RankData rank)
        {
            return rank != null ? rank.workPeriodsCount : 3;
        }

        public static CalendarDayPeriodType GetHiringShift(RankData rank, EmploymentType type)
        {
            var clock = TimeManager.Instance;
            var periods = clock != null ? clock.mainCalendarDay?.periodSettings : null;
            if (periods == null) return CalendarDayPeriodType.None;
            int current = periods.FindIndex(p => p.PeriodType == clock.GetCurrentPeriodType());
            int duration = GetShiftPeriodsCount(rank);
            return type == EmploymentType.Temporary
                ? StaffScheduleMath.BuildTemporaryShift(periods, current, duration)
                : StaffScheduleMath.BuildShift(periods, current, duration);
        }

        /// <summary>
        /// Смена постоянного по умолчанию: periodsCount дневных периодов подряд, начиная с утра.
        /// Если календаря нет, остаётся одно утро, как было раньше.
        /// </summary>
        private static Data.Calendar.CalendarDayPeriodType BuildMorningShiftMask(int periodsCount)
        {
            const Data.Calendar.CalendarDayPeriodType fallbackMask = Data.Calendar.CalendarDayPeriodType.Morning;

            var periods = TimeManager.Instance != null && TimeManager.Instance.mainCalendarDay != null
                ? TimeManager.Instance.mainCalendarDay.periodSettings
                : null;
            if (periods == null) return fallbackMask;

            int startIndex = periods.FindIndex(p => p.PeriodType == Data.Calendar.CalendarDayPeriodType.Morning);
            if (startIndex < 0) return fallbackMask;

            var mask = Data.Calendar.CalendarDayPeriodType.None;
            int collected = 0;
            for (int index = startIndex; index < periods.Count && collected < periodsCount; index++)
            {
                var periodType = periods[index].PeriodType;
                if (periodType.IsNight()) break;

                mask |= periodType;
                collected++;
            }

            return mask == Data.Calendar.CalendarDayPeriodType.None ? fallbackMask : mask;
        }

        private Transform GetFreeStaffPoint()
        {
            return unassignedStaffPoints.FirstOrDefault(p => p != null && !occupiedPoints.ContainsKey(p));
        }

        private RoleData GetRoleData(StaffController.Role role)
        {
            return allRoleData?.FirstOrDefault(data => data != null && data.roleType == role);
        }

        /// <summary>
        /// Создаёт сотрудника с контроллером нужной роли — выключенным, в зоне дома.
        /// Общая часть найма и загрузки сейва.
        /// </summary>
        private StaffController CreateStaffObject(StaffController.Role role, Transform freePoint)
        {
            // Используем единый префаб, скрипты накинутся сами
            if (internPrefab == null) { Debug.LogWarning($"[HiringManager] Prefab не найден!"); return null; }

            // Если точек нет, спавним просто где-то (чтобы найм не ломался)
            Vector3 spawnPos = freePoint != null ? freePoint.position : Vector3.zero;
            GameObject newStaffGO = Instantiate(internPrefab, spawnPos, Quaternion.identity, new InstantiateParameters { scene = gameObject.scene });

            // --- ПЕРЕМЕЩАЕМ В ЗОНУ ДОМА И СКРЫВАЕМ ---
            if (Managers.ScenePointsRegistry.Instance != null && Managers.ScenePointsRegistry.Instance.staffHomeZone != null)
            {
                newStaffGO.transform.position = Managers.ScenePointsRegistry.Instance.staffHomeZone.GetRandomPointInside();
            }

            // Сразу выключаем объект - он появится только когда менеджер смен решит его разбудить
            newStaffGO.SetActive(false);

            StaffController staffController = newStaffGO.GetComponent<StaffController>();
            if (staffController == null) staffController = newStaffGO.AddComponent<StaffController>(); // Fallback

            // Сразу меняем тип контроллера на правильный
            var targetType = GetControllerTypeForRole(role);
            if (targetType != null && staffController.GetType() != targetType)
            {
                RemoveRoleNotifications(newStaffGO);

                // На выключенном новом объекте должен остаться ровно один контроллер.
                // Иначе GetComponent возвращал базовый компонент вместо специализированного.
                DestroyImmediate(staffController);
                staffController = (StaffController)newStaffGO.AddComponent(targetType);
            }

            if (staffController == null)
            {
                Destroy(newStaffGO);
                return null;
            }

            staffController.currentRole = role;
            if (staffController is ClerkController clerk)
                clerk.clerkRole = GetClerkRoleFromStaffRole(role);

            // Инициализируем базовые компоненты как для существующих сотрудников
            var agentMover = newStaffGO.GetComponent<AgentMover>();
            var visuals = newStaffGO.GetComponent<CharacterVisuals>();
            var logger = newStaffGO.GetComponent<CharacterStateLogger>();
            if (agentMover != null && visuals != null && logger != null)
            {
                staffController.ForceInitializeBaseComponents(agentMover, visuals, logger);
            }

            EnsureRoleNotification(staffController);
            return staffController;
        }

        private static void RemoveRoleNotifications(GameObject go)
        {
            // RequireComponent prevents replacing a controller until its old notification is removed.
            foreach (var component in go.GetComponents<MonoBehaviour>())
                if (component is InternNotification || component is ClerkNotification || component is GuardNotification || component is ServiceWorkerNotification)
                    DestroyImmediate(component);
        }

        private static void EnsureRoleNotification(StaffController staff)
        {
            System.Type notification = staff is InternController ? typeof(InternNotification)
                : staff is ClerkController ? typeof(ClerkNotification)
                : staff is GuardMovement ? typeof(GuardNotification)
                : staff is ServiceWorkerController ? typeof(ServiceWorkerNotification) : null;
            if (notification != null && staff.GetComponent(notification) == null) staff.gameObject.AddComponent(notification);
        }

        /// <summary>
        /// Пересоздаёт нанятого сотрудника из сейва: выключенным дома, смену начнёт CheckAllStaffShiftsImmediately.
        /// Рабочее место назначает SaveLoadManager — общим кодом со старым форматом сейва.
        /// Перед серией вызовов нужен DestroyAllStaff, иначе штат задвоится.
        /// </summary>
        public StaffController RestoreStaff(StaffSaveData data)
        {
            Transform freePoint = GetFreeStaffPoint();
            StaffController staff = CreateStaffObject(data.role, freePoint);
            if (staff == null) return null;

            staff.nameData = data.nameData;
            // Сразу обёртку, а не CharacterSkills: неявное приведение копирует значения,
            // и правка исходного объекта потом не дошла бы до сотрудника.
            staff.skills = new StaffController.CharacterSkillsWrapper
            {
                paperworkMastery = data.paperworkMastery,
                sedentaryResilience = data.sedentaryResilience,
                pedantry = data.pedantry,
                softSkills = data.softSkills,
                corruption = data.corruption
            };
            staff.gender = data.gender;
            staff.currentRole = data.role;
            staff.currentRank = rankDatabase?.FirstOrDefault(r => r != null && r.name == data.rankName)
                                ?? rankDatabase?.FirstOrDefault(r => r != null && r.associatedRole == data.role && r.rankLevel == 0);
            staff.experiencePoints = data.experience;
            staff.salaryPerPeriod = data.salary;
            staff.permanentTrait = data.trait;
            staff.activeActions = FindActionsByName(data.activeActionNames);

            RoleData roleData = GetRoleData(data.role);
            if (roleData != null) staff.InitializeFromData(roleData);
            // После InitializeFromData: он сбрасывает dirtyHands бухгалтера в базовое значение роли.
            staff.skills.dirtyHands = data.dirtyHands;

            // Старые сейвы не содержат срока найма: сохраняем прежнее поведение для них.
            // Новые записи не должны выводить сотрудника раньше оплаченного периода после загрузки.
            staff.employmentType = data.employmentType;
            staff.hireDay = data.hasEmploymentTiming ? data.hireDay : -1;
            staff.hirePeriod = data.hasEmploymentTiming ? data.hirePeriod : CalendarDayPeriodType.None;
            staff.temporaryWorkDay = data.hasEmploymentTiming ? data.temporaryWorkDay
                : (TimeManager.Instance != null ? TimeManager.Instance.GetCurrentDay() : -1);
            staff.WorkShiftMask = data.workShiftMask;
            var clock = TimeManager.Instance;
            if (data.hasEmploymentTiming && data.hasVitals && !data.hasStartedAnyShift && clock != null &&
                data.hireDay == clock.GetCurrentDay() && data.hirePeriod == clock.GetCurrentPeriodType() &&
                (data.workShiftMask & data.hirePeriod) == 0)
            {
                // A pending contract from the previous version was already paid. Keep its purchased duration.
                var periods = clock.mainCalendarDay.periodSettings;
                int start = periods.FindIndex(p => p.PeriodType == data.hirePeriod);
                int count = StaffScheduleMath.CountPeriods(data.workShiftMask);
                var immediate = staff.IsTemporary ? StaffScheduleMath.BuildTemporaryShift(periods, start, count)
                    : StaffScheduleMath.BuildShift(periods, start, count);
                if (immediate != CalendarDayPeriodType.None) staff.WorkShiftMask = immediate;
            }
            staff.uiScheduleTrackIndex = data.scheduleTrackIndex;
            staff.unpaidPeriods = data.unpaidPeriods;
            staff.lastSalaryDay = data.lastSalaryDay;
            staff.lastSalaryPeriod = data.lastSalaryPeriod;
            // Old slots already booked a scheduled period when it began, before these markers existed.
            if (clock != null && data.lastSalaryPeriod == CalendarDayPeriodType.None && data.hasStartedAnyShift &&
                (data.workShiftMask & clock.GetCurrentPeriodType()) != 0)
            {
                staff.lastSalaryDay = clock.GetCurrentDay();
                staff.lastSalaryPeriod = clock.GetCurrentPeriodType();
            }
            staff.missedPaymentCount = data.missedPaymentCount;
            staff.gameObject.name = data.gameObjectName;

            AllStaff.Add(staff);
            if (data.assignedWorkstationId == -999) UnassignedStaff.Add(staff);
            if (freePoint != null) occupiedPoints.Add(freePoint, staff);

            RestoreAttendance(staff, data, TimeManager.Instance != null ? TimeManager.Instance.GetCurrentDay() : -1);
            return staff;
        }

        public void CaptureAttendance(StaffController staff, ref StaffSaveData data, int day)
        {
            bool working = staff.gameObject.activeInHierarchy && staff.IsOnDuty() && staff.HasStartedAnyShift;
            data.hasAttendanceState = working || (arrivalRollDays.TryGetValue(staff, out int rolledDay) && rolledDay == day);
            data.attendanceDay = day;
            data.activeShiftSequence = working ? staff.ShiftSequence : 0;
            data.arrivalDelayRemaining = working ? 0 : arrivalReadyTimes.TryGetValue(staff, out float readyAt)
                ? Mathf.Max(0, readyAt - Time.time) : staff.currentLateness;
        }

        public void RestoreAttendance(StaffController staff, StaffSaveData data, int day)
        {
            if (!data.hasAttendanceState || data.attendanceDay != day) return;
            var clock = TimeManager.Instance;
            if (clock != null && (staff.WorkShiftMask & clock.GetCurrentPeriodType()) != 0)
                staff.RestoreShiftSequence(data.activeShiftSequence);
            // Loading must not reroll illness or restart a completed lateness wait.
            arrivalRollDays[staff] = day;
            staff.currentLateness = data.arrivalDelayRemaining < 0 ? -1 : Mathf.Max(0, data.arrivalDelayRemaining);
            Debug.Log($"[StaffShiftTrace] Восстановлен выход {staff.characterName}: день={day}, ожидание={staff.currentLateness:F1}");
        }

        // Действия ищем и в ActionDatabase, и в рангах: тактики рангов в общую базу не входят.
        private List<StaffAction> FindActionsByName(List<string> actionNames)
        {
            var result = new List<StaffAction>();
            if (actionNames == null) return result;

            var knownActions = new List<StaffAction>();
            var actionDatabase = Resources.Load<ActionDatabase>("Databases/ActionDatabase");
            if (actionDatabase != null && actionDatabase.allActions != null) knownActions.AddRange(actionDatabase.allActions);
            if (rankDatabase != null)
            {
                foreach (var rank in rankDatabase)
                {
                    if (rank != null && rank.unlockedActions != null) knownActions.AddRange(rank.unlockedActions);
                }
            }

            foreach (var actionName in actionNames)
            {
                var action = knownActions.FirstOrDefault(a => a != null && a.name == actionName);
                if (action != null && !result.Contains(action)) result.Add(action);
                else if (action == null) Debug.LogWarning($"[HiringManager] Действие '{actionName}' из сейва не найдено.");
            }

            return result;
        }

        public bool HireCandidate(Candidate candidate, EmploymentType employmentType = EmploymentType.Permanent)
        {
            if (candidate == null || PlayerWallet.Instance == null) return false;
            // UI can still hold an old resume after hiring or regenerating the board.
            // Reject it here before creating an employee or charging the wallet twice.
            if (!AvailableCandidates.Contains(candidate)) return false;
            if (!CanHireAs(candidate, employmentType)) return false;
            var hiringShift = GetHiringShift(candidate.Rank, employmentType);
            if (hiringShift == CalendarDayPeriodType.None) return false;

            int hiringCost = GetHiringCost(candidate, employmentType);
            if (PlayerWallet.Instance.GetCurrentMoney() < hiringCost) return false;

            Transform freePoint = GetFreeStaffPoint();
            RoleData roleData = GetRoleData(candidate.Role);
            if (roleData == null) Debug.LogWarning($"[HiringManager] RoleData не найден для роли {candidate.Role}");

            StaffController staffController = CreateStaffObject(candidate.Role, freePoint);
            if (staffController == null) return false;
            GameObject newStaffGO = staffController.gameObject;

            staffController.nameData = candidate.NameData;
            staffController.skills = candidate.Skills;
            staffController.gender = candidate.Gender;
            staffController.currentRank = candidate.Rank;
            staffController.experiencePoints = candidate.Experience;
            staffController.salaryPerPeriod = GetSalaryPerPeriod(candidate.Rank);
            staffController.currentRole = candidate.Role; // ВАЖНО!
            staffController.permanentTrait = candidate.Trait; // Передаём трейт
            
            staffController.activeActions = new List<StaffAction>();

            // ---> ИСПРАВЛЕНИЕ: ВЫДАЕМ СТАРТОВЫЕ ДЕЙСТВИЯ ИЗ РАНГА <---
            if (candidate.Rank != null && candidate.Rank.unlockedActions != null)
            {
                foreach (var action in candidate.Rank.unlockedActions)
                {
                    if (action != null && action.category == ActionCategory.Tactic)
                    {
                        staffController.activeActions.Add(action);
                    }
                }
            }
            // ---------------------------------------------------------
            
            if (roleData != null) staffController.InitializeFromData(roleData);
            
            staffController.employmentType = employmentType;
            int currentDay = TimeManager.Instance != null ? TimeManager.Instance.GetCurrentDay() : 0;
            if (TimeManager.Instance != null)
            {
                staffController.hireDay = currentDay;
                staffController.hirePeriod = TimeManager.Instance.GetCurrentPeriodType();
            }

            // Both contracts include the period in which the player presses Hire.
            staffController.WorkShiftMask = hiringShift;
            if (staffController.IsTemporary) staffController.temporaryWorkDay = currentDay;

            newStaffGO.name = $"{candidate.NameData.lastName} {candidate.NameData.firstName}";

            AllStaff.Add(staffController);
            UnassignedStaff.Add(staffController);
            newStaffGO.name = candidate.Name;
            if(freePoint != null) occupiedPoints.Add(freePoint, staffController);
            AvailableCandidates.Remove(candidate);

            // Логирование найма с трейтом
            string traitName = StaffController.TraitLibrary[candidate.Trait].LocalizedName;
            string employmentLabel = UI.GameText.Get(employmentType == EmploymentType.Temporary ? "hire.kind_temp" : "hire.kind_perm");
            Debug.Log($"<color=cyan>[HIRING]</color> Нанят сотрудник {candidate.Name} ({employmentLabel}). Особенность: <b>{traitName}</b>");

            // Лог в Телетайп
            if (TeletypeManager.Instance != null)
            {
                TeletypeManager.Instance.LogImportant(UI.GameText.Get("hire.news", employmentLabel, staffController.characterName, traitName));
            }

            PlayerWallet.Instance.AddMoney(-hiringCost, UI.GameText.Get("ledger.hire", candidate.DisplayName));

            // Activate only this hire after registration and payment, even if the hiring panel paused game time.
            arrivalRollDays[staffController] = currentDay;
            staffController.StartShift();

            Debug.Log($"[HiringManager] Найм: {staffController.characterName}, тип={employmentType}, день={currentDay}, период={staffController.hirePeriod}, смена={staffController.WorkShiftMask}, стоимость={hiringCost}");

            // Ачивка: найм клерка
            if (candidate.Role == StaffController.Role.Clerk)
            {
                AchievementManager.Instance?.UnlockAchievement("Achv_ExperiencedClerkStory");
            }

            return true;
        }

        // ... (Остальные методы: FireStaff, CheckAllStaffShiftsImmediately и т.д. без изменений)
        
        public void FireStaff(StaffController staffToFire)
        {
            if (staffToFire == null) return;
            AllStaff.Remove(staffToFire);
            UnassignedStaff.Remove(staffToFire);
            if (staffToFire.assignedWorkstation != null && AssignmentManager.Instance != null)
                AssignmentManager.Instance.UnassignStaff(staffToFire);
            staffToFire.FireAndGoHome();
            staffBeingModified.RemoveAll(s => s == null || s == staffToFire);
            FindFirstObjectByType<HiringPanelUI>(FindObjectsInactive.Include)?.RefreshTeamList();
        }

        /// <summary>
        /// Убирает всех нанятых сотрудников. Нужно перед загрузкой сейва поверх уже идущей сцены
        /// (перезагрузка после отстранения), иначе RestoreStaff задвоит штат.
        /// </summary>
        public void DestroyAllStaff()
        {
            pendingArrivals.Clear();
            arrivalReadyTimes.Clear();
            arrivalRollDays.Clear();
            foreach (var staff in AllStaff.ToList())
            {
                if (staff != null) staff.FireAndGoHome();
            }

            AllStaff.Clear();
            UnassignedStaff.Clear();
            occupiedPoints.Clear();
            staffBeingModified.Clear();
        }

        public List<StaffController> GetTemporaryStaff()
        {
            return AllStaff.Where(s => s != null && s.IsTemporary).ToList();
        }

        /// <summary>
        /// Максимальный уровень ранга, с которым можно нанять роль: стартовый доступ плюс все открытые должности Директора.
        /// </summary>
        /// <returns>-1, если роль для найма закрыта.</returns>
        public int GetMaxHireRankLevel(StaffController.Role role)
        {
            int maxRankLevel = GetMaxRankLevel(startingHiringAccess, role);
            int unlockedRoleRankLevel = -1;

            var progression = ProgressionManager.Instance;
            if (progression == null || progression.allJobsDatabase == null) return maxRankLevel;

            foreach (var job in progression.allJobsDatabase)
            {
                if (job == null || !progression.IsJobUnlocked(job.jobID)) continue;

                // unlockedRoles — старый формат: открывает роль только с начальным рангом.
                if (job.unlockedRoles != null && job.unlockedRoles.Contains(role))
                    maxRankLevel = Mathf.Max(maxRankLevel, 0);

                maxRankLevel = Mathf.Max(maxRankLevel, GetMaxRankLevel(job.hiringAccessRules, role));
                unlockedRoleRankLevel = Mathf.Max(unlockedRoleRankLevel, job.maxUnlockedRoleHireRankLevel);
            }

            // Apply the shared rank cap only after resolving role access across ALL jobs.
            // Otherwise database order could open a locked branch or skip a later unlocked role.
            return maxRankLevel < 0 ? -1 : Mathf.Max(maxRankLevel, unlockedRoleRankLevel);
        }

        public bool IsRoleHireable(StaffController.Role role) => GetMaxHireRankLevel(role) >= 0;

        private static int GetMaxRankLevel(List<HiringAccessRule> rules, StaffController.Role role)
        {
            int maxRankLevel = -1;
            if (rules == null) return maxRankLevel;

            foreach (var rule in rules)
            {
                if (rule != null && rule.role == role)
                    maxRankLevel = Mathf.Max(maxRankLevel, rule.maxRankLevel);
            }

            return maxRankLevel;
        }

        public void RemoveStaff(StaffController staff)
        {
            if (staff == null) return;
            pendingArrivals.Remove(staff);
            arrivalReadyTimes.Remove(staff);
            arrivalRollDays.Remove(staff);
            AllStaff.Remove(staff);
            UnassignedStaff.Remove(staff);
            staffBeingModified.RemoveAll(s => s == null || s == staff);
            foreach (var point in occupiedPoints.Where(p => p.Value == staff).Select(p => p.Key).ToList())
                occupiedPoints.Remove(point);
        }

        public void CheckAllStaffShiftsImmediately()
        {
            var clock = TimeManager.Instance;
            if (clock == null) return;
            var period = clock.GetCurrentPeriodType();
            int day = clock.GetCurrentDay();
            foreach (var staff in AllStaff.ToList())
            {
                if (staff == null || !staff.HasEmploymentStarted()) continue;
                if (staff.IsTemporary && (period.IsNight() || (staff.temporaryWorkDay >= 0 && day != staff.temporaryWorkDay))) continue;
                if ((staff.WorkShiftMask & period) == 0 || staff.gameObject.activeSelf || pendingArrivals.ContainsKey(staff)) continue;

                if (!arrivalRollDays.TryGetValue(staff, out int rolledDay) || rolledDay != day)
                {
                    arrivalRollDays[staff] = day;
                    // Первый выход после покупки гарантирован: случайное опоздание/болезнь
                    // не должны отменять обещанный игроку быстрый результат найма.
                    if (!staff.HasStartedAnyShift && staff.hireDay >= 0)
                        staff.currentLateness = 0;
                    else
                        staff.CalculateArrivalTime();
                    if (staff.currentLateness < 0)
                        TeletypeManager.Instance?.LogImportant(UI.GameText.Get("hire.sick", staff.characterName));
                }
                if (staff.currentLateness < 0) continue;
                if (staff.currentLateness > 0)
                {
                    pendingArrivals[staff] = day;
                    arrivalReadyTimes[staff] = Time.time + staff.currentLateness;
                    StartCoroutine(DelayedStartShift(staff, staff.currentLateness, day));
                }
                else
                {
                    Debug.Log($"[HiringManager] Выход на смену: {staff.characterName}, день={day}, период={period}, смена={staff.WorkShiftMask}");
                    staff.StartShift();
                }
            }
        }

        private IEnumerator DelayedStartShift(StaffController staff, float delay, int scheduledDay)
        {
            yield return new WaitForSeconds(delay);
            // An old day's delayed arrival must not erase a new day's pending arrival.
            if (!pendingArrivals.TryGetValue(staff, out int pendingDay) || pendingDay != scheduledDay) yield break;
            pendingArrivals.Remove(staff);
            arrivalReadyTimes.Remove(staff);
            var clock = TimeManager.Instance;
            if (staff == null || !AllStaff.Contains(staff) || clock == null || clock.GetCurrentDay() != scheduledDay) yield break;
            staff.currentLateness = 0;
            // F10 and a changed schedule can end the shift while the lateness timer is running.
            if ((staff.WorkShiftMask & clock.GetCurrentPeriodType()) == 0 || staff.gameObject.activeSelf) yield break;
            if (staff.IsTemporary && clock.IsNight()) yield break;
            staff.currentLateness = 0;
            staff.StartShift();
            staff.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("shift.traffic"), 3f, Color.yellow);
        }

        private int candidateBoardDay = -1;

        public void EnsureCandidateBoard()
        {
            int day = CalendarManager.Instance != null ? CalendarManager.Instance.CurrentDay : 1;
            if (day != candidateBoardDay) GenerateNewCandidates();
        }

        public void GenerateNewCandidates()
        {
            AvailableCandidates.Clear();
            int currentDay = CalendarManager.Instance != null ? CalendarManager.Instance.CurrentDay : 1;

            candidateBoardDay = currentDay;
            int internsToCreate = Mathf.Max(0, Mathf.RoundToInt(internCountOverTime.Evaluate(currentDay)));
            int specialistsToCreate = Mathf.Max(0, Mathf.RoundToInt(specialistCountOverTime.Evaluate(currentDay)));
            float experiencedChance = Mathf.Clamp01(experiencedInternChance.Evaluate(currentDay));

            // Только роли, открытые карьерой Директора (на старте — никого, кроме стажёров).
            var specialistRoles = System.Enum.GetValues(typeof(StaffController.Role))
                .Cast<StaffController.Role>()
                .Where(r => r != StaffController.Role.Intern && r != StaffController.Role.Unassigned && r != StaffController.Role.Director)
                .Where(IsRoleHireable)
                .ToList();

            int totalSpecialists = specialistRoles.Count > 0 ? specialistsToCreate : 0;

            if (totalSpecialists >= 1 && totalSpecialists <= 3)
            {
                foreach (var role in specialistRoles)
                {
                    Candidate candidate = CreateRandomCandidate(role, experiencedChance);
                    if (candidate != null) AvailableCandidates.Add(candidate);
                }
            }
            else
            {
                for (int i = 0; i < totalSpecialists; i++)
                {
                    StaffController.Role randomRole = specialistRoles[Random.Range(0, specialistRoles.Count)];
                    Candidate newSpecialist = CreateRandomCandidate(randomRole, experiencedChance);
                    if (newSpecialist != null) AvailableCandidates.Add(newSpecialist);
                }
            }

            if (!IsRoleHireable(StaffController.Role.Intern)) return;

            for (int i = 0; i < internsToCreate; i++)
            {
                Candidate newIntern = CreateRandomCandidate(StaffController.Role.Intern, experiencedChance);
                if (newIntern != null) AvailableCandidates.Add(newIntern);
            }
#if DEBUG_ENABLED || UNITY_EDITOR || DEVELOPMENT_BUILD
            Debug.Log($"[HiringAccessTrace] Доска, день={currentDay}: " + string.Join(", ",
                AvailableCandidates.Select(c => $"{c.Role}/ранг={c.Rank.rankLevel}/доступ={GetMaxHireRankLevel(c.Role)}")));
#endif
        }
        
        private Candidate CreateRandomCandidate(StaffController.Role role, float experiencedChance)
        {
             Candidate candidate = new Candidate();
            candidate.Role = role;
            candidate.Gender = (Random.value > 0.5f) ? Gender.Male : Gender.Female;

            // Создаем StaffNameData через новый генератор вымышленных имён
            candidate.NameData = NameGenerator.BuildStaffName(candidate.Gender);

            if (!string.IsNullOrEmpty(candidate.NameData.firstName))
            {
                // UI fallback - полное ФИО
                candidate.Name = $"{candidate.NameData.lastName} {candidate.NameData.firstName} {candidate.NameData.patronymic}";
            }
            else candidate.Name = "Кандидат " + Random.Range(100, 999);

            if (rankDatabase == null) return null;

            // Ранг выше начального — только если его открыла карьера Директора.
            int maxRankLevel = GetMaxHireRankLevel(role);
            RankData startingRank = null;
            if (maxRankLevel > 0 && Random.value < experiencedChance)
            {
                var experiencedRanks = rankDatabase
                    .Where(r => r != null && r.associatedRole == role && r.rankLevel > 0 && r.rankLevel <= maxRankLevel)
                    .ToList();
                if (experiencedRanks.Count > 0)
                    startingRank = experiencedRanks[Random.Range(0, experiencedRanks.Count)];
            }
            if (startingRank == null)
            {
                startingRank = rankDatabase.FirstOrDefault(r => r != null && r.associatedRole == role && r.rankLevel == 0);
            }
            if (startingRank == null) return null;
            
            // Experienced recruits have a higher floor on trained skills. Corruption is independent of seniority.
            int minSkillStep = Mathf.Clamp(startingRank.rankLevel, 0, 4);
            candidate.Skills = ScriptableObject.CreateInstance<CharacterSkills>();
            candidate.Skills.paperworkMastery = Random.Range(minSkillStep, 5) * 0.25f;
            candidate.Skills.sedentaryResilience = Random.Range(minSkillStep, 5) * 0.25f;
            candidate.Skills.pedantry = Random.Range(minSkillStep, 5) * 0.25f;
            candidate.Skills.softSkills = Random.Range(minSkillStep, 5) * 0.25f;
            candidate.Skills.corruption = Random.Range(0, 5) * 0.25f;

            candidate.Rank = startingRank;
            candidate.Experience = candidate.Rank.experienceRequired;

            RoleData roleData = allRoleData?.FirstOrDefault(data => data != null && data.roleType == role);
            int roleBaseCost = (roleData != null) ? roleData.baseHiringCost : this.baseCost;

            float totalSkillPoints = candidate.Skills.paperworkMastery + candidate.Skills.sedentaryResilience +
                                     candidate.Skills.pedantry + candidate.Skills.softSkills;

            candidate.HiringCost = roleBaseCost + (int)(totalSkillPoints * costPerSkillPoint);
            candidate.HiringCost += candidate.Rank.promotionCost;
            candidate.HiringCost = Mathf.Max(10, candidate.HiringCost);

            candidate.GeneratedBio = ResumeGenerator.Generate();
            candidate.UniqueActionsPool = new List<StaffAction>();
            
            // Присваиваем случайный трейт (исключая None и ToiletRush для разнообразия)
            var traitValues = System.Enum.GetValues(typeof(StaffController.TraitType));
            candidate.Trait = (StaffController.TraitType)traitValues.GetValue(Random.Range(1, traitValues.Length));

            return candidate;
        }
        
        public void PromoteStaff(StaffController staff, RankData newRankData)
        {
            if (staff == null || newRankData == null) return;
            if (staff.experiencePoints < newRankData.experienceRequired) return;
            if (PlayerWallet.Instance == null || PlayerWallet.Instance.GetCurrentMoney() < newRankData.promotionCost) return;

            PlayerWallet.Instance.AddMoney(-newRankData.promotionCost, UI.GameText.Get("ledger.promotion", staff.characterName));

            staff.currentRank = newRankData;
            staff.salaryPerPeriod = Mathf.Max(staff.salaryPerPeriod, (int)(staff.salaryPerPeriod * newRankData.salaryMultiplier));

            CharacterVisuals visuals = staff.GetComponent<CharacterVisuals>();
            visuals?.PlayLevelUpEffect();
            staff.promotionAvailableNotificationPlayed = false;

            if (newRankData.unlockedActions != null)
            {
                foreach (var action in newRankData.unlockedActions)
                {
                    if (action != null && action.category == ActionCategory.Tactic && !staff.activeActions.Contains(action))
                        staff.activeActions.Add(action);
                }
            }

            if (staff.currentRole != newRankData.associatedRole)
            {
                // Тут мы используем корутину, но она не определена в этом сокращенном варианте кода.
                // Предполагаем, что она есть в полной версии HiringManager.cs
                 StartCoroutine(RebuildControllerComponent(staff, newRankData.associatedRole, staff.activeActions));

                // Ачивка: повышение стажёра до клерка
                if (newRankData.associatedRole == StaffController.Role.Clerk)
                {
                    AchievementManager.Instance?.UnlockAchievement("Achv_ExperiencedClerkStory");
                }
            }

            FindFirstObjectByType<HiringPanelUI>(FindObjectsInactive.Include)?.RefreshTeamList();
        }
        
        public Coroutine AssignNewRole_Immediate(StaffController staff, StaffController.Role newRole, List<StaffAction> newActions)
        {
            // Упрощенная заглушка для совместимости
             return StartCoroutine(RebuildControllerComponent(staff, newRole, newActions));
        }
        
        public IEnumerator RebuildControllerComponent(StaffController staff, StaffController.Role newRole, List<StaffAction> newActions)
        {
            if (staff == null) yield break;
            var targetType = GetControllerTypeForRole(newRole);
            if (targetType == null) yield break;
            bool onDuty = staff.gameObject.activeInHierarchy && staff.IsOnDuty();
            long sequence = staff.ShiftSequence;
            bool startedBefore = staff.HasStartedAnyShift;
            int attendanceDay = TimeManager.Instance != null ? TimeManager.Instance.GetCurrentDay() : -1;
            var attendance = new StaffSaveData();
            CaptureAttendance(staff, ref attendance, attendanceDay);
            staff.PrepareForRoleChange();
            AssignmentManager.Instance?.UnassignStaff(staff);
            staff.assignedWorkstation = null;
            var replacement = staff;
            if (staff.GetType() != targetType)
            {
                // Preserve serialized identity, rank, needs, skills and employment timing, not just the new role.
                string state = JsonUtility.ToJson(staff);
                var go = staff.gameObject;
                bool active = go.activeSelf;
                go.SetActive(false);
                int staffIndex = AllStaff.IndexOf(staff);
                bool unassigned = UnassignedStaff.Remove(staff);
                staffBeingModified.Remove(staff);
                pendingArrivals.Remove(staff);
                arrivalReadyTimes.Remove(staff);
                arrivalRollDays.Remove(staff);
                var points = occupiedPoints.Where(p => p.Value == staff).Select(p => p.Key).ToList();
                // GetComponent must never return the obsolete controller when the new role starts.
                RemoveRoleNotifications(go);
                DestroyImmediate(staff);
                replacement = (StaffController)go.AddComponent(targetType);
                JsonUtility.FromJsonOverwrite(state, replacement);
                replacement.ForceInitializeBaseComponents(go.GetComponent<AgentMover>(), go.GetComponent<Characters.CharacterVisuals>(), go.GetComponent<CharacterStateLogger>());
                if (staffIndex >= 0) AllStaff[staffIndex] = replacement;
                if (unassigned) UnassignedStaff.Add(replacement);
                foreach (var point in points) occupiedPoints[point] = replacement;
                if (targetType != typeof(InternController))
                {
                    var notification = go.GetComponent<InternNotification>();
                    if (notification != null) Destroy(notification);
                }
                go.SetActive(active);
            }
            replacement.HasStartedAnyShift = startedBefore;
            replacement.currentRole = newRole;
            EnsureRoleNotification(replacement);
            if (replacement is ClerkController clerk) clerk.clerkRole = GetClerkRoleFromStaffRole(newRole);
            if (newActions != null) replacement.activeActions = new List<StaffAction>(newActions);
            replacement.InitializeFromData(GetRoleData(newRole));
            RestoreAttendance(replacement, attendance, attendanceDay);
            if (onDuty) replacement.ResumeAfterRoleChange(sequence);
            else CheckAllStaffShiftsImmediately();
            Debug.Log($"[StaffRoleTrace] {replacement.characterName}: роль={newRole}, контроллер={replacement.GetType().Name}, на смене={onDuty}");
            FindFirstObjectByType<HiringPanelUI>(FindObjectsInactive.Include)?.RefreshTeamList();
            yield break;
        }

        public void ResetState()
        {
            // Через DestroyAllStaff, а не просто очистку списков: сброс бывает и поверх идущей сцены
            // (перезагрузка после отстранения), и объекты сотрудников остались бы в ней без учёта.
            DestroyAllStaff();
            candidateBoardDay = -1;
            AvailableCandidates.Clear();
        }

        public void SpawnStaff(StaffController.Role role, string customName, int skillLevel)
        {
            if (internPrefab == null)
            {
                Debug.LogError("[HiringManager] internPrefab не назначен!");
                return;
            }

            Transform freePoint = unassignedStaffPoints.FirstOrDefault(p => p != null && !occupiedPoints.ContainsKey(p));
            Vector3 spawnPos = freePoint != null ? freePoint.position : Vector3.zero;

            GameObject newStaffGO = Instantiate(internPrefab, spawnPos, Quaternion.identity, new InstantiateParameters { scene = gameObject.scene });
            StaffController staffController = newStaffGO.GetComponent<StaffController>();
            
            if (staffController == null)
            {
                staffController = newStaffGO.AddComponent<StaffController>();
            }

            // --- ПЕРЕМЕЩАЕМ В ЗОНУ ДОМА И СКРЫВАЕМ (как при найме) ---
            if (Managers.ScenePointsRegistry.Instance != null && Managers.ScenePointsRegistry.Instance.staffHomeZone != null)
            {
                newStaffGO.transform.position = Managers.ScenePointsRegistry.Instance.staffHomeZone.GetRandomPointInside();
            }
            // Скрываем - проснется когда начнется его смена
            newStaffGO.SetActive(false);
            // ----------------------------------------------------------------

            staffController.role = role;
            if (!string.IsNullOrEmpty(customName))
            {
                staffController.nameData = new StaffController.StaffNameData { 
                    lastName = customName, 
                    firstName = "", 
                    patronymic = "", 
                    shortName = customName, 
                    diminutiveName = customName 
                };
                newStaffGO.name = customName;
            }
            else
            {
                // Generate a fallback if customName is empty
                staffController.nameData = new StaffController.StaffNameData { 
                    lastName = "Неизвестный", firstName = "Сотрудник", patronymic = "", shortName = "Сотрудник", diminutiveName = "Сотрудник" 
                };
                newStaffGO.name = "Staff_Unknown";
            }

            if (skillLevel > 0)
            {
                staffController.experiencePoints = skillLevel * 100;
            }

            // Без этого остаётся маска из префаба: у стажёра она пустая и превращается в одно утро (InternController.StartShift),
            // хотя ранг даёт больше рабочих периодов.
            staffController.WorkShiftMask = BuildMorningShiftMask(GetShiftPeriodsCount(staffController.currentRank));

            AllStaff.Add(staffController);
            UnassignedStaff.Add(staffController);

            Debug.Log($"[HiringManager] Спавн сотрудника: {role}, Имя: {customName}, Навык: {skillLevel}");
        }

        private void FindSceneSpecificReferences()
        {
            unassignedStaffPoints.Clear();
            occupiedPoints.Clear();
            InternPointsRegistry registry = FindFirstObjectByType<InternPointsRegistry>();
            if (registry != null)
                unassignedStaffPoints = registry.points?.Where(p => p != null).ToList() ?? new List<Transform>();
        }
    }
}
