// Assets/Scripts/Managers/SaveLoadManager.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Gameplay; // Нужно для доступа к OfficeObjectDurability

namespace Managers
{
    public class SaveLoadManager : MonoBehaviour
    {
        public static SaveLoadManager Instance { get; set; }

        [Tooltip("Сколько слотов сохранения будет в игре")]
        public int numberOfSlots = 3;
        public bool isNewGame = true;
        // Флаг «нужна инициализация новой игры». В отличие от isNewGame, НЕ сбрасывается в
        // SaveNewGame/LoadGame — иначе к моменту проверки в MainUIManager.UnveilSequence он всегда
        // false, и настройки новой игры (ресеты менеджеров, арки, создание директора) не применяются.
        public bool pendingNewGameSetup = false;
        private int currentSlotIndex = 0;

        private void Awake()
        {
            if (Instance == null)
            {
                Instance = this;
            }
            else if (Instance != this)
            {
                Destroy(gameObject);
            }
        }

        public void SaveGame(int slotIndex)
        {
            isNewGame = false;
            currentSlotIndex = slotIndex;
            // Берём за основу текущий файл слота, а не пустой SaveData: часть полей живёт только в файле
            // (gameCompleted, код создания директора и т.п.) и ни один менеджер
            // их не держит — с CreateEmpty() каждое сохранение молча сбрасывало их в значения по умолчанию.
            // Всё, что собирается ниже, перезаписывается целиком (списки — новыми списками).
            SaveData data = GetDataForSlot(slotIndex) ?? SaveData.CreateEmpty();

            // 1. Глобальные счетчики
            data.day = CalendarManager.Instance.CurrentDay;
            data.money = PlayerWallet.Instance.GetCurrentMoney();
            var salaryStack = ScenePointsRegistry.Instance?.salaryStackPoint;
            if (salaryStack != null) data.salaryEnvelopeCount = salaryStack.CurrentEnvelopeCount;
            data.archiveDocumentCount = ArchiveManager.Instance.GetCurrentDocumentCount();
            data.periodSpawnProgress = WaveManager.Instance?.CaptureSpawnProgress();
            if (TimeManager.Instance != null)
            {
                data.hasCalendarProgress = true;
                data.savedPeriod = TimeManager.Instance.GetCurrentPeriodType();
                data.savedPeriodElapsed = TimeManager.Instance.GetPeriodTimer();
            }

            // 2. Приказы
            if (OrderManager.Instance != null)
            {
                data.hasOrderState = true;
                data.hasSelectedDailyOrder = OrderManager.Instance.HasSelectedOrderForDay;
                data.activeOrderNames = OrderManager.Instance.activeOrders.Where(o => o != null).Select(o => o.name).ToList();
                data.pendingOrderName = OrderManager.Instance.PendingOrder != null ? OrderManager.Instance.PendingOrder.name : null;
                data.activePermanentOrderNames = OrderManager.Instance.activePermanentOrders.Select(order => order.name).ToList();
                data.completedOneTimeOrderNames = OrderManager.Instance.completedOneTimeOrders.Select(order => order.name).ToList();
            }

            // 3. Персонал
            // Берём список из HiringManager, а не FindObjectsByType: сотрудники вне смены выключены (сидят дома)
            // и поиском по сцене не находятся. Временных тоже сохраняем: их смена оплачена вперёд.
            data.allStaffData = new List<StaffSaveData>();
            if (HiringManager.Instance != null)
            {
                foreach (var staffMember in HiringManager.Instance.AllStaff)
                {
                    if (staffMember == null) continue;
                    data.allStaffData.Add(CaptureStaff(staffMember, isHired: true));
                }
            }

            // Директор лежит в сцене — его, как и раньше, только находим по имени и обновляем.
            if (DirectorAvatarController.Instance != null)
            {
                data.allStaffData.Add(CaptureStaff(DirectorAvatarController.Instance, isHired: false));
            }

            // 4. Стопки документов
            data.allDocumentStackData = new List<DocumentStackSaveData>();
            DocumentStack[] allStacks = FindObjectsByType<DocumentStack>(FindObjectsSortMode.None);
            foreach (var stack in allStacks)
            {
                var documents = stack.GetDocumentsForSave();
                var projects = documents.Select(d => d.GetComponent<Gameplay.Documents.ProjectDocumentObject>())
                    .Where(d => d != null && d.documentData != null).ToList();
                DocumentStackSaveData stackData = new DocumentStackSaveData
                {
                    stackOwnerName = stack.gameObject.name,
                    hierarchyPath = GetHierarchyPath(stack.transform),
                    documentCount = documents.Count,
                    hasDocumentContents = true,
                    ordinaryCount = documents.Count - projects.Count,
                    projects = projects.Select(d => CaptureProject(d.documentData)).ToList()
                };
                data.allDocumentStackData.Add(stackData);
            }
            
            // 5. Сюжет
            if (StoryStateManager.Instance != null)
            {
                StoryStateManager.Instance.SaveToData(data);
            }

            // 6. [НОВОЕ] Прочность объектов (Durability)
            data.allDurabilityData = new List<DurabilitySaveData>();
            var allDurables = FindObjectsByType<OfficeObjectDurability>(FindObjectsSortMode.None);
            
            foreach (var item in allDurables)
            {
                DurabilitySaveData dData = new DurabilitySaveData();
                dData.objectName = item.gameObject.name;
                dData.position = item.transform.position;
                dData.currentHealth = item.currentHealth;
                
                data.allDurabilityData.Add(dData);
            }

            // 7. Контакты телефона
            if (PhoneManager.Instance != null)
            {
                data.unlockedContactIDs = PhoneManager.Instance.GetUnlockedContactIDs();
            }

            // 7.0. Доигранные события (катсцены, в том числе туториал)
            if (CinematicSystem.CinematicTriggerManager.Instance != null)
            {
                data.cinematicTriggerStates = CinematicSystem.CinematicTriggerManager.Instance.GetTriggerStates();
            }

            // 7.1. Прогресс Директора: должности (от них зависит, кого можно нанимать), влияние, регионы
            if (ProgressionManager.Instance != null)
            {
                data.unlockedJobIDs = ProgressionManager.Instance.GetUnlockedJobIDsForSave();
                data.influence = ProgressionManager.Instance.GetInfluence();
                data.unlockedRegions = ProgressionManager.Instance.GetRegionsForSave();
            }

            // 7.2. Страйки
            if (DirectorManager.Instance != null)
            {
                data.strikes = DirectorManager.Instance.currentStrikes;
            }

            // 8. [НОВОЕ] Прогресс сюжетных арок
            if (StorySystem.ArcManager.Instance != null)
            {
                data.arcProgress = StorySystem.ArcManager.Instance.GetArcProgress();
            }

            // 9. [НОВОЕ] Черты личности Директора
            if (TraitManager.Instance != null)
            {
                TraitManager.Instance.Save(ref data);
            }

            // 10. Пол Директора (выбран в книге создания, влияет на внешность и портрет)
            if (DirectorAvatarController.Instance != null)
            {
                data.gender = DirectorAvatarController.Instance.gender;
            }

            // Запись на диск
            WriteSaveDataToFile(slotIndex, data);
            PlayerPrefs.SetInt("LastUsedSlot", slotIndex);
            // Debug.Log($"Игра сохранена в слот {slotIndex}");
        }

        public static ServicePoint ResolveSavedWorkstation(StaffSaveData saved, ScenePointsRegistry registry, AssignmentManager assignments)
        {
            if (saved.assignedWorkstationId == -999 || registry == null) return null;
            var candidates = registry.allServicePoints.Where(p => p != null && p.deskId == saved.assignedWorkstationId &&
                (saved.role != StaffController.Role.Registrar || p.clientStandPoint != null));
            // Older saves have only a service type. Restore two registrars to separate available windows.
            return candidates.FirstOrDefault(p => GetHierarchyPath(p.transform) == saved.assignedWorkstationPath)
                ?? candidates.FirstOrDefault(p => assignments == null || assignments.GetAssignedStaff(p) == null);
        }

        private static string GetHierarchyPath(Transform target)
        {
            string path = target.name + "[" + target.GetSiblingIndex() + "]";
            while (target.parent != null)
            {
                target = target.parent;
                path = target.name + "[" + target.GetSiblingIndex() + "]/" + path;
            }
            return path;
        }

        private static ProjectDocumentSaveData CaptureProject(Data.Documents.ProjectDocumentDefinition doc) => new ProjectDocumentSaveData
        {
            documentName = doc.documentName, docType = doc.docType,
            regionId = doc.targetRegion != null ? doc.targetRegion.regionID : null,
            jobId = doc.targetJob != null ? doc.targetJob.jobID : null,
            targetUpgradeID = doc.targetUpgradeID, signedByDirector = doc.signedByDirector,
            processedByRegistrar = doc.processedByRegistrar, paidAtCashier = doc.paidAtCashier,
            archived = doc.archived, jobPathType = doc.jobPathType,
            jobMoneyCost = doc.jobMoneyCost, jobCorruptionCost = doc.jobCorruptionCost
        };

        private static void RestoreProject(DocumentStack stack, ProjectDocumentSaveData saved)
        {
            if (saved == null) return;
            var progression = ProgressionManager.Instance;
            var data = new Data.Documents.ProjectDocumentDefinition
            {
                documentName = saved.documentName, docType = saved.docType,
                targetRegion = progression?.allRegionsDatabase?.FirstOrDefault(r => r != null && r.regionID == saved.regionId),
                targetJob = progression?.allJobsDatabase?.FirstOrDefault(j => j != null && j.jobID == saved.jobId),
                targetUpgradeID = saved.targetUpgradeID, signedByDirector = saved.signedByDirector,
                processedByRegistrar = saved.processedByRegistrar, paidAtCashier = saved.paidAtCashier,
                archived = saved.archived, jobPathType = saved.jobPathType,
                jobMoneyCost = saved.jobMoneyCost, jobCorruptionCost = saved.jobCorruptionCost
            };
            var map = FindFirstObjectByType<UI.Map.MapPanelUI>(FindObjectsInactive.Include);
            var prefab = map != null ? map.GetProjectDocumentPrefab(saved.docType) : null;
            if (prefab == null && PolicyManager.Instance != null) prefab = PolicyManager.Instance.policyDocumentPrefab;
            // Preserve the business document even when a visual prefab is missing in a custom scene.
            if (prefab == null) prefab = stack.documentPrefab;
            var go = prefab != null ? Instantiate(prefab) : new GameObject(saved.documentName);
            var document = go.GetComponent<Gameplay.Documents.ProjectDocumentObject>()
                ?? go.AddComponent<Gameplay.Documents.ProjectDocumentObject>();
            document.Initialize(data);
            stack.ReceiveExistingDocument(go, returningToSource: true);
        }

        private static StaffSaveData CaptureStaff(StaffController staffMember, bool isHired)
        {
            StaffSaveData staffData = new StaffSaveData();
            staffData.isHired = isHired;
            staffData.gameObjectName = staffMember.gameObject.name;
            staffData.nameData = staffMember.nameData;
            staffData.position = staffMember.transform.position;
            staffData.stressLevel = staffMember.GetCurrentFrustration();
            staffData.hasVitals = true;
            staffData.savedStress = staffMember.stress;
            staffData.savedBladder = staffMember.bladder;
            staffData.savedEnergy = staffMember.energy;
            staffData.hasStartedAnyShift = staffMember.HasStartedAnyShift;
            if (isHired && HiringManager.Instance != null)
                HiringManager.Instance.CaptureAttendance(staffMember, ref staffData, CalendarManager.Instance.CurrentDay);

            staffData.role = staffMember.currentRole;
            staffData.gender = staffMember.gender;
            staffData.salary = staffMember.salaryPerPeriod;
            staffData.experience = staffMember.experiencePoints;
            staffData.rankName = staffMember.currentRank != null ? staffMember.currentRank.name : "";
            staffData.employmentType = staffMember.employmentType;
            staffData.hasEmploymentTiming = true;
            staffData.lastSalaryDay = staffMember.lastSalaryDay;
            staffData.lastSalaryPeriod = staffMember.lastSalaryPeriod;
            staffData.hireDay = staffMember.hireDay;
            staffData.hirePeriod = staffMember.hirePeriod;
            staffData.temporaryWorkDay = staffMember.temporaryWorkDay;
            staffData.activeActionNames = staffMember.activeActions != null
                ? staffMember.activeActions.Where(a => a != null).Select(a => a.name).ToList()
                : new List<string>();

            if (staffMember.skills != null)
            {
                staffData.paperworkMastery = staffMember.skills.paperworkMastery;
                staffData.sedentaryResilience = staffMember.skills.sedentaryResilience;
                staffData.pedantry = staffMember.skills.pedantry;
                staffData.softSkills = staffMember.skills.softSkills;
                staffData.corruption = staffMember.skills.corruption;
                staffData.dirtyHands = staffMember.skills.dirtyHands;
            }

            staffData.assignedWorkstationPath = staffMember.assignedWorkstation != null ? GetHierarchyPath(staffMember.assignedWorkstation.transform) : null;
            staffData.assignedWorkstationId = staffMember.assignedWorkstation != null ? staffMember.assignedWorkstation.deskId : -999;
            staffData.scheduleTrackIndex = staffMember.uiScheduleTrackIndex;
            staffData.workShiftMask = staffMember.WorkShiftMask;

            staffData.unpaidPeriods = staffMember.unpaidPeriods;
            staffData.missedPaymentCount = staffMember.missedPaymentCount;

            // Статистика посещаемости
            staffData.totalLatenessCount = staffMember.totalLatenessCount;
            staffData.sickDaysCount = staffMember.sickDaysCount;

            // Особенность (trait)
            staffData.trait = staffMember.permanentTrait;

            return staffData;
        }

        public void SaveNewGame(int slotIndex, SaveData initialData)
        {
#if UNITY_EDITOR
            if (BuroDebug.PlayModePreferences.SkipTutorial)
                BuroDebug.PlayModePreferences.SkipFirstDayTutorial(initialData);
#endif
            isNewGame = false;
            currentSlotIndex = slotIndex;
            WriteSaveDataToFile(slotIndex, initialData);
            
            if (StoryStateManager.Instance != null)
            {
                StoryStateManager.Instance.ResetState();
            }
            
            PlayerPrefs.SetInt("LastUsedSlot", slotIndex);
            // Debug.Log($"Новая игра создана и сохранена в слот {slotIndex}");
        }
    
        private void WriteSaveDataToFile(int slotIndex, SaveData data)
        {
            string json = JsonUtility.ToJson(data, true);
            string path = Path.Combine(Application.persistentDataPath, $"save_slot_{slotIndex}.json");
            File.WriteAllText(path, json);
        }
    
        public void SetCurrentSlot(int slotIndex)
        {
            currentSlotIndex = slotIndex;
            // Debug.Log($"[SaveLoadManager] Текущий слот изменен на {slotIndex}");
        }
    
        public int GetCurrentSlot()
        {
            return currentSlotIndex;
        }

        public bool LoadGame(int slotIndex)
        {
            isNewGame = false;
            string path = Path.Combine(Application.persistentDataPath, $"save_slot_{slotIndex}.json");
            if (File.Exists(path))
            {
                currentSlotIndex = slotIndex;
                string json = File.ReadAllText(path);
                SaveData data = JsonUtility.FromJson<SaveData>(json);

                // 1. Восстановление глобальных данных
                CalendarManager.Instance.SetDay(data.day);
                if (TimeManager.Instance != null)
                {
                    TimeManager.Instance.RestoreProgress(data.hasCalendarProgress ? data.savedPeriod : Data.Calendar.CalendarDayPeriodType.EndNight,
                        data.hasCalendarProgress ? data.savedPeriodElapsed : 0, data.hasCalendarProgress);
                }
                PlayerWallet.Instance.SetMoney(data.money);
                ScenePointsRegistry.Instance?.salaryStackPoint?.RestoreCount(data.salaryEnvelopeCount);
                WaveManager.Instance?.RestoreSpawnProgress(data.periodSpawnProgress);
                ArchiveManager.Instance.SetDocumentCount(data.archiveDocumentCount);
                
                if (StoryStateManager.Instance != null)
                {
                    StoryStateManager.Instance.LoadFromData(data);
                }

                // 2. Восстановление приказов
                if (OrderManager.Instance != null)
                {
                    var allOrders = OrderManager.Instance.allPossibleOrders ?? new List<DirectorOrder>();
                    OrderManager.Instance.activePermanentOrders.Clear();
                    OrderManager.Instance.completedOneTimeOrders.Clear();

                    if (data.activePermanentOrderNames != null)
                    {
                        foreach (string orderName in data.activePermanentOrderNames)
                        {
                            DirectorOrder orderAsset = allOrders.FirstOrDefault(o => o != null && o.name == orderName);
                            if (orderAsset != null)
                            {
                                OrderManager.Instance.activePermanentOrders.Add(orderAsset);
                            }
                        }
                    }
                
                    if (data.completedOneTimeOrderNames != null)
                    {
                        foreach (string orderName in data.completedOneTimeOrderNames)
                        {
                            DirectorOrder orderAsset = allOrders.FirstOrDefault(o => o != null && o.name == orderName);
                            if (orderAsset != null)
                            {
                                OrderManager.Instance.completedOneTimeOrders.Add(orderAsset);
                            }
                        }
                    }
                }

                if (OrderManager.Instance != null)
                {
                    var orders = OrderManager.Instance;
                    var all = orders.allPossibleOrders ?? new List<DirectorOrder>();
                    var active = data.hasOrderState && data.activeOrderNames != null
                        ? all.Where(o => o != null && data.activeOrderNames.Contains(o.name)).ToList()
                        : new List<DirectorOrder>(orders.activePermanentOrders);
                    var pending = all.FirstOrDefault(o => o != null && o.name == data.pendingOrderName);
                    orders.RestoreSelection(active, pending, data.hasOrderState && data.hasSelectedDailyOrder);
                }

                // 3. Восстановление персонала
                // Нанятых пересоздаём, остальных (директор, записи старых сейвов) ищем по имени.
                // Сначала убираем текущий штат: LoadGame вызывают и поверх идущей сцены (перезагрузка после отстранения).
                HiringManager.Instance?.DestroyAllStaff();
                StaffController[] allStaff = FindObjectsByType<StaffController>(FindObjectsSortMode.None);
                foreach (var staffData in data.allStaffData ?? new List<StaffSaveData>())
                {
                    StaffController staffMember = staffData.isHired
                        ? HiringManager.Instance?.RestoreStaff(staffData)
                        : allStaff.FirstOrDefault(s => s.gameObject.name == staffData.gameObjectName);
                    if (staffMember != null)
                    {
                        // Нанятые стартуют дома (их выводит на смену менеджер смен), позицию берём только у объектов сцены.
                        if (!staffData.isHired)
                        {
                            staffMember.transform.position = staffData.position;
                            HiringManager.Instance?.RestoreAttendance(staffMember, staffData, TimeManager.Instance != null ? TimeManager.Instance.GetCurrentDay() : -1);
                        }
                        staffMember.SetCurrentFrustration(staffData.stressLevel);
                        if (staffData.hasVitals)
                        {
                            staffMember.stress = Mathf.Clamp(staffData.savedStress, 0, 100);
                            staffMember.bladder = Mathf.Clamp(staffData.savedBladder, 0, 100);
                            staffMember.energy = Mathf.Clamp(staffData.savedEnergy, 0, 100);
                            staffMember.HasStartedAnyShift = staffData.hasStartedAnyShift;
                        }
                        staffMember.nameData = staffData.nameData;
                        
                        // Загружаем статистику посещаемости
                        staffMember.totalLatenessCount = staffData.totalLatenessCount;
                        staffMember.sickDaysCount = staffData.sickDaysCount;
                        
                        // Загружаем особенность (trait)
                        staffMember.permanentTrait = staffData.trait;
                    
                        if (staffData.assignedWorkstationId != -999)
                        {
                            var workstation = ResolveSavedWorkstation(staffData, ScenePointsRegistry.Instance, AssignmentManager.Instance);
                            if (workstation != null)
                            {
                                AssignmentManager.Instance.AssignStaffToWorkstation(staffMember, workstation);
                            }
                        }
                    }
                }

                // Если загрузились посреди дня, выводим на смену тех, чей период уже идёт, не дожидаясь следующего.
                HiringManager.Instance?.CheckAllStaffShiftsImmediately();

                // 4. Восстановление документов
                // Overflow stacks are created at runtime, so recreate their known registry locations before matching saved stacks.
                var archive = ArchiveManager.Instance;
                if (archive != null && archive.overflowPoints != null)
                    foreach (var point in archive.overflowPoints)
                        if (point != null) archive.GetDropOffStack(point);
                DocumentStack[] allStacks = FindObjectsByType<DocumentStack>(FindObjectsSortMode.None);
                foreach (var stackData in data.allDocumentStackData ?? new List<DocumentStackSaveData>())
                {
                    DocumentStack stack = !string.IsNullOrEmpty(stackData.hierarchyPath)
                        ? allStacks.FirstOrDefault(st => GetHierarchyPath(st.transform) == stackData.hierarchyPath)
                        : allStacks.FirstOrDefault(st => st.gameObject.name == stackData.stackOwnerName);
                    if (stack == null)
                    {
                        Debug.LogWarning($"[SaveLoadTrace] Не найдена стопка {stackData.stackOwnerName} ({stackData.hierarchyPath})");
                        continue;
                    }
                    if (!stackData.hasDocumentContents) stack.SetCount(stackData.documentCount);
                    else
                    {
                        stack.SetCount(stackData.ordinaryCount);
                        foreach (var project in stackData.projects ?? new List<ProjectDocumentSaveData>()) RestoreProject(stack, project);
                    }

                }

                // 5. [НОВОЕ] Восстановление прочности объектов
                if (data.allDurabilityData != null)
                {
                    var allDurables = FindObjectsByType<OfficeObjectDurability>(FindObjectsSortMode.None);
                    
                    foreach (var dData in data.allDurabilityData)
                    {
                        // Ищем объект по имени
                        var targetObj = allDurables.FirstOrDefault(d => d.gameObject.name == dData.objectName);
                        
                        if (targetObj != null)
                        {
                            targetObj.currentHealth = dData.currentHealth;
                            
                            // Вызываем публичный метод для обновления визуалов
                            targetObj.CheckState(); 
                        }
                    }
                }

                // 6. Восстановление контактов телефона
                if (PhoneManager.Instance != null && data.unlockedContactIDs != null)
                {
                    PhoneManager.Instance.LoadUnlockedContacts(data.unlockedContactIDs);
                }

                // 6.0. Доигранные события — до того, как MainUIManager запустит события начала дня
                if (CinematicSystem.CinematicTriggerManager.Instance != null)
                {
                    CinematicSystem.CinematicTriggerManager.Instance.RestoreTriggerStates(data.cinematicTriggerStates);
                }

                // 6.1. Прогресс Директора: должности, влияние, регионы
                if (ProgressionManager.Instance != null)
                {
                    ProgressionManager.Instance.LoadUnlockedJobIDs(data.unlockedJobIDs);
                    ProgressionManager.Instance.SetInfluence(data.influence);
                    ProgressionManager.Instance.LoadRegions(data.unlockedRegions);
                }

                // 6.2. Страйки
                if (DirectorManager.Instance != null)
                {
                    DirectorManager.Instance.SetStrikes(data.strikes);
                }

                // 7. [НОВОЕ] Восстановление прогресса сюжетных арок
                if (StorySystem.ArcManager.Instance != null)
                {
                    StorySystem.ArcManager.Instance.LoadArcProgress(data.arcProgress);
                }

                // 8. [НОВОЕ] Восстановление черт личности Директора
                if (TraitManager.Instance != null)
                {
                    TraitManager.Instance.Load(data);
                }

                // 9. Пол Директора. Директор лежит в GameScene префабом с полом по умолчанию,
                //    поэтому пол из сейва накатываем поверх и перерисовываем внешность.
                if (DirectorAvatarController.Instance != null)
                {
                    DirectorAvatarController.Instance.ApplyAppearance(data.gender);
                }

                PlayerPrefs.SetInt("LastUsedSlot", slotIndex);
                Debug.Log($"Игра загружена из слота {slotIndex}");
                return true;
            }
        
            Debug.LogWarning($"Файл сохранения для слота {slotIndex} не найден!");
            return false;
        }

        public SaveData GetDataForSlot(int slotIndex)
        {
            string path = Path.Combine(Application.persistentDataPath, $"save_slot_{slotIndex}.json");
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                return JsonUtility.FromJson<SaveData>(json);
            }
            return null;
        }

        public void DeleteSave(int slotIndex)
        {
            isNewGame = true;
            string path = Path.Combine(Application.persistentDataPath, $"save_slot_{slotIndex}.json");
            if (File.Exists(path))
            {
                File.Delete(path);
                // Debug.Log($"Сохранение в слоте {slotIndex} удалено.");
            }
        }

        public bool DoesSaveExist(int slotIndex)
        {
            string path = Path.Combine(Application.persistentDataPath, $"save_slot_{slotIndex}.json");
            return File.Exists(path);
        }
    
        public bool DoesAnySaveExist()
        {
            for (int i = 0; i < numberOfSlots; i++)
            {
                if (DoesSaveExist(i))
                {
                    return true;
                }
            }
            return false;
        }
    
        public int GetLatestSaveSlotIndex()
        {
            int latestSlot = -1;
            DateTime latestTime = DateTime.MinValue;

            for (int i = 0; i < numberOfSlots; i++)
            {
                string path = Path.Combine(Application.persistentDataPath, $"save_slot_{i}.json");
                if (File.Exists(path))
                {
                    DateTime writeTime = File.GetLastWriteTime(path);
                    if (writeTime > latestTime)
                    {
                        latestTime = writeTime;
                        latestSlot = i;
                    }
                }
            }
            return latestSlot;
        }
    
        public bool IsSlotEmpty(int slotIndex)
        {
            return !DoesSaveExist(slotIndex);
        }
    }
}
