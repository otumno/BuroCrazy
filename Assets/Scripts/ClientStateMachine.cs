using UnityEngine;
using System.Collections;
using System.Linq;
using Managers;
using Utilities;
using Characters;

[RequireComponent(typeof(ClientMessGenerator))]
[RequireComponent(typeof(ClientActionExecutor))]
[RequireComponent(typeof(ClientFeedbackController))]
[RequireComponent(typeof(ActionDiary))]
public class ClientStateMachine : MonoBehaviour
{
    // --- Components ---
    private ClientPathfinding parent;
    private CharacterStateLogger logger;
    private ActionDiary actionDiary;
    
    // --- Modules ---
    private ClientMessGenerator messGenerator;
    private ClientActionExecutor actionExecutor;
    private ClientFeedbackController feedbackController;

    [Header("Settings")]
    [SerializeField] private float zonePatienceTime = 15f;
    [SerializeField] private float rageDuration = 10f;

    // --- State Data ---
    private ClientState currentState = ClientState.Spawning;
    public ClientState GetCurrentState() => currentState;

    private Waypoint currentGoal;
    public Waypoint GetCurrentGoal() => currentGoal;
    
    private LimitedCapacityZone targetZone; // Зона, в которую пытаемся войти или уже вошли
    public LimitedCapacityZone GetTargetZone() => targetZone;
    
    private Waypoint occupiedWaypoint = null; // Место, которое мы физически заняли (стул/стойка)
    private LimitedCapacityZone zoneToReturnTo; // Для возврата за бланком
    
    // --- ИСПРАВЛЕНИЕ: Вернули переменную seatTarget ---
    private Transform seatTarget; 

    // --- Service Data ---
    private int myQueueNumber = -1;
    public int MyQueueNumber => myQueueNumber;
    private IServiceProvider myServiceProvider;
    private ServicePoint assignedServicePoint;
    public IServiceProvider MyServiceProvider => myServiceProvider;
    public ServicePoint AssignedServicePoint => assignedServicePoint;

    // --- Routine Handles ---
    private Coroutine mainActionCoroutine;
    private bool isActionRunning;
    private int actionVersion;
    private Coroutine zonePatienceCoroutine;

    public int ReferredDesk { get; private set; }
    public bool OnToiletBreak { get; private set; }
    public bool NeedsFiles { get; private set; }
    public bool WeakBladder { get; private set; }
    private float nextNeedCheck, toiletReadyAt;
    private Waypoint resumeGoal;
    private ClientState resumeState;
    public const int AnyOffice = -2;
    public bool Registered { get; private set; }
    public bool PersonalVisit => parent.mainGoal == ClientGoal.DirectorApproval || parent.mainGoal == ClientGoal.DirectorAudience;
    public bool CertificateVisit => parent.mainGoal == ClientGoal.GetCertificate1 || parent.mainGoal == ClientGoal.GetCertificate2;
    public DocumentType RequiredForm => parent.mainGoal == ClientGoal.GetCertificate1 ? DocumentType.Form1 : DocumentType.Form2;
    public DocumentType Certificate => parent.mainGoal == ClientGoal.GetCertificate1 ? DocumentType.Certificate1 : DocumentType.Certificate2;
    public int CertificateFee => parent.mainGoal == ClientGoal.GetCertificate1 ? 100 : 250;
    public string Direction => UI.GameText.Get(PersonalVisit ? "place.director_reception" : "activity.waiting_office");

    public void CompleteRegistration()
    {
        if (Registered || !parent.CanContinueService) return;
        Registered = true;
        ClientQueueManager.Instance.RemoveClientFromQueue(parent);
        myQueueNumber = -1;
        if (PersonalVisit)
        {
            SetGoal(ClientSpawner.Instance.directorReceptionZone.waitingWaypoint);
            SetState(ClientState.MovingToGoal);
            return;
        }
        NeedsFiles = CertificateVisit && Random.value < .3f;
        float chance = Gameplay.AIBalanceConfig.Instance != null ? Gameplay.AIBalanceConfig.Instance.queueJumperChance : .1f;
        parent.isQueueJumper = Random.value < chance;
        if (parent.isQueueJumper)
        {
            parent.GetVisuals()?.SetEmotion(Emotion.Sly);
            parent.ShowThoughtBubble("Мне только спросить!", 3f);
            ReportQueueJump();
        }
        WaitInLobby(AnyOffice);
        if (parent.mainGoal == ClientGoal.VisitToilet) DecideToVisitToilet();
    }

    public void FinishConsultation()
    {
        if (parent.mainGoal == ClientGoal.PayTax)
        {
            parent.billToPay = Random.Range(20, 121);
            RequestPayment();
            return;
        }
        parent.isQueueJumper = false;
        parent.isLeavingSuccessfully = true;
        parent.reasonForLeaving = ClientPathfinding.LeaveReason.Processed;
        SetGoal(ClientSpawner.Instance.exitWaypoint);
        SetState(ClientState.Leaving);
    }

    public void RequestPayment()
    {
        parent.StopDirectorWaitTimer();
        parent.isQueueJumper = false;
        WaitInLobby(4);
    }

    private void WaitInLobby(int desk)
    {
        StopAllActionCoroutines();
        var queue = ClientQueueManager.Instance;
        queue.RemoveClientFromQueue(parent);
        ReferredDesk = desk;
        myQueueNumber = -1;
        queue.Refer(this);
        SetGoal(queue.ChooseNewGoal(parent));
        SetState(currentGoal != null ? ClientState.MovingToGoal : ClientState.AtWaitingArea);
    }

    public bool TryDispatchReferral()
    {
        if (ReferredDesk == 0 || !parent.CanContinueService || assignedServicePoint != null) return true;
        if (OnToiletBreak || (currentState != ClientState.SittingInWaitingArea &&
            currentState != ClientState.AtWaitingArea)) return false;
        if (ArchiveRequestManager.Instance?.IsWaitingForCourier(parent) == true) return false;
        var providers = ReferredDesk == AnyOffice
            ? ClientSpawner.GetServiceProvidersForDeskType(1).Concat(ClientSpawner.GetServiceProvidersForDeskType(2))
            : ClientSpawner.GetServiceProvidersForDeskType(ReferredDesk);
        foreach (var provider in providers)
        {
            var desk = provider.GetWorkstation();
            if (!provider.IsAvailableToServe || desk.CurrentClient != null || desk.clerkStandPoint == null ||
                !(provider is MonoBehaviour worker) ||
                Vector2.Distance(worker.transform.position, desk.clerkStandPoint.position) > 1f) continue;
            if (provider is ClerkController clerk && ReferredDesk != 4 &&
                !clerk.activeActions.Any(a => desk.deskId == 1 ? a is ProcessDocumentCat1Action :
                    a is ProcessDocumentCat2Action && clerk.currentRank != null && clerk.currentRank.rankLevel >= a.minRankRequired))
                continue;
            if (provider is InternController && parent.mainGoal == ClientGoal.GetArchiveRecord) continue;
            if (ReferredDesk == 4 && !(provider is DirectorAvatarController) &&
                !(provider is ClerkController accountant && accountant.IsDoingBooks)) continue;
            if (TryGetCalledToSpecificDesk(desk.clientStandPoint, myQueueNumber, provider)) return true;
        }
        return false;
    }

    public void FilesCollected() => NeedsFiles = false;

    public bool IsCuttingIn => parent != null && parent.isQueueJumper && parent.CanContinueService &&
        parent.billToPay == 0 && !OnToiletBreak;

    private void ReturnToRegistration()
    {
        if (Registered) { RejoinOfficeQueue(); return; }
        parent.isQueueJumper = false;
        StopAllActionCoroutines();
        var queue = ClientQueueManager.Instance;
        queue.RemoveClientFromQueue(parent);
        myQueueNumber = -1;
        ReferredDesk = 0;
        var terminal = Objects.TicketTerminal.Instance;
        if (terminal != null && terminal.GetStandWaypoint() != null)
        {
            SetGoal(terminal.GetStandWaypoint());
            SetState(ClientState.MovingToTerminal);
        }
        else
        {
            queue.JoinQueue(parent);
            myQueueNumber = queue.queue[parent];
            SetGoal(queue.ChooseNewGoal(parent));
            SetState(ClientState.MovingToGoal);
        }
    }

    public void RejoinOfficeQueue()
    {
        parent.isQueueJumper = false;
        WaitInLobby(AnyOffice);
    }

    private void ReportQueueJump()
    {
        GuardManager.Instance?.ReportViolator(gameObject);
        foreach (var other in FindObjectsByType<ClientPathfinding>(FindObjectsSortMode.None))
            if (other != parent && other.CanContinueService && other.babushkaFactor < .8f &&
                !other.isQueueJumper) other.ApplyStressJump(.05f);
        foreach (var worker in FindObjectsByType<StaffController>(FindObjectsSortMode.None))
        {
            if (!worker.IsOnDuty() || worker.currentRole == StaffController.Role.Director ||
                worker.HasTrait(StaffController.TraitType.Sloppy)) continue;
            if (worker.HasTrait(StaffController.TraitType.Loudmouth) ||
                worker.HasTrait(StaffController.TraitType.Panicky) || worker.skills.pedantry >= .5f)
                worker.AddStress(5f);
        }
    }

    public void Initialize(ClientPathfinding p)
    {
        parent = p;
        WeakBladder = Random.value < .1f;
        nextNeedCheck = Time.time + 1f;
        logger = GetComponent<CharacterStateLogger>();
        actionDiary = GetComponent<ActionDiary>();

        // Init Modules
        messGenerator = GetComponent<ClientMessGenerator>();
        messGenerator.Initialize(parent);

        actionExecutor = GetComponent<ClientActionExecutor>();
        actionExecutor.Initialize(parent);

        feedbackController = GetComponent<ClientFeedbackController>();
        feedbackController.Initialize(parent);

        if (parent.movement == null) { enabled = false; return; }

        StartCoroutine(MainLogicLoop());
		
		StartCoroutine(GlobalPatienceMonitor());
    }
	
	private IEnumerator GlobalPatienceMonitor()
    {
        float checkInterval = 0.2f; // Проверяем 5 раз в секунду
        var wait = new WaitForSeconds(checkInterval);
        
        while (true)
        {
            yield return wait;

            // Keep one monitor alive across temporary states. Grumbling still accumulates
            // stress; its own routine decides what happens when patience runs out.
            if (IsLeavingState(currentState) || currentState == ClientState.PassedRegistration ||
                currentState == ClientState.Enraged || currentState == ClientState.Confused) continue;

            // 1. Базовая скорость накопления зависит от состояния
            float currentMultiplier = parent.stressMod_Standing; // База (1.0)

            switch (currentState)
            {
                case ClientState.SittingInWaitingArea:
                    currentMultiplier = parent.stressMod_Sitting; // Сидит (0.5)
                    break;

                // Состояния "При деле" (почти не злится)
                case ClientState.AtRegistration: 
                case ClientState.AtDesk1:        
                case ClientState.AtDesk2:
                case ClientState.AtCashier:
                case ClientState.InsideLimitedZone: 
                case ClientState.MovingToSeat:      
                case ClientState.ReturningToWait:   
                case ClientState.WaitingForDocument: 
                    currentMultiplier = parent.stressMod_BusyOrServed; // (0.1)
                    break;
                
                case ClientState.MovingToGoal:
                    // Если идет к врачу - спокоен, если просто в очередь - стрессует
                    currentMultiplier = (targetZone != null) ? parent.stressMod_BusyOrServed : parent.stressMod_Standing;
                    break;
            }

            // 1.5 Наглецы закипают быстрее!
            if (parent.isQueueJumper)
            {
                float jumperMult = Gameplay.AIBalanceConfig.Instance != null ? Gameplay.AIBalanceConfig.Instance.jumperStressMultiplier : 2.5f;
                currentMultiplier *= jumperMult;
            }

            // 2. Проверка окружения (Мусор) - только если стоит и ждет
            if (currentState == ClientState.AtWaitingArea || currentState == ClientState.SittingInWaitingArea)
            {
                if (MessManager.Instance != null)
                {
                    // Упрощенная проверка: берем ближайшие объекты грязи
                    int nearbyMessCount = MessManager.Instance.GetSortedMessList(transform.position)
                        .Take(5) // Проверяем только 5 ближайших
                        .Count(m => m != null && Vector2.Distance(transform.position, m.transform.position) < 3f);

                    if (nearbyMessCount > 0)
                    {
                        float messPenalty = nearbyMessCount * parent.stressAdd_NearbyMess;
                        if (parent.suetunFactor > 0.5f) messPenalty *= 1.5f; // Суетуны ненавидят грязь
                        currentMultiplier += messPenalty;
                    }
                }
            }

            // 3. Применяем стресс
            if (Time.time >= nextNeedCheck)
            {
                float elapsed = 1f + Time.time - nextNeedCheck;
                nextNeedCheck = Time.time + 1f;
                if (Random.value < ToiletNeed.Chance(WeakBladder, elapsed)) DecideToVisitToilet();
                if (ReferredDesk != 0 && assignedServicePoint != null &&
                    ClientSpawner.GetServiceProviderAtDesk(assignedServicePoint) != myServiceProvider)
                    WaitInLobby(ReferredDesk);
            }
            parent.AddStress(checkInterval * currentMultiplier * OfficeDecoration.StressFactor(transform.position));
            if (currentState == ClientState.Grumbling) continue;

            // 4. Проверка перехода в Grumbling (промежуточное недовольство)
            bool hasServiceAppointment = assignedServicePoint != null && assignedServicePoint.CurrentClient == parent;
            if (!hasServiceAppointment && !OnToiletBreak && ReferredDesk == 0 && !parent.isQueueJumper &&
                (currentState == ClientState.AtWaitingArea || currentState == ClientState.SittingInWaitingArea) && parent.canGrumble &&
                parent.PatienceHeat >= parent.GetEffectiveGrumblingThreshold() && parent.PatienceHeat < 1.0f)
            {
                // Начинает ворчать - лог убран
                SetState(ClientState.Grumbling);
                continue;
            }

            // 5. Проверка срыва (100%)
            if (parent.PatienceHeat >= 1.0f)
            {
                // Терпение лопнуло - лог убран
                HandlePatienceExhausted();
            }
        }
    }
	
	private void HandlePatienceExhausted()
	{
	    // ЗАПРЕТ УХОДА ВО ВРЕМЯ ОБСЛУЖИВАНИЯ (только если работник ФИЗИЧЕСКИ взял в работу)
	    if (IsInsideZoneState(currentState) && MyServiceProvider != null)
	    {
	        // Терпение на исходе, но уже в процессе - лог убран
	        return;
	    }
	    
	    // --- ЗЛАЯ ОПЛАТА ---
	    // Если клиент у кассира и должен оплатить - бросаем деньги и уходим злым
	    if (parent.billToPay > 0 &&
	        (currentState == ClientState.AtCashier || currentState == ClientState.GoingToCashier))
	    {
	        // Точная сумма (после рефакторинга: Кассир принимает ровно billToPay)
	        int finalBill = Mathf.Max(1, parent.billToPay);

	        // Спавн денег - летят на ближайший ServicePoint кассы (deskId == -1)
	        var allServicePoints = Object.FindObjectsByType<ServicePoint>(FindObjectsSortMode.None);
	        ServicePoint cashierPoint = null;
	        float minDist = float.MaxValue;
	        foreach (var sp in allServicePoints)
	        {
	            if (sp.deskId == -1) // Касса
	            {
	                float d = Vector2.Distance(parent.transform.position, sp.transform.position);
	                if (d < minDist)
	                {
	                    minDist = d;
	                    cashierPoint = sp;
	                }
	            }
	        }

	        if (parent.moneyPrefab != null && cashierPoint != null)
	        {
	            GameObject money = Object.Instantiate(parent.moneyPrefab, parent.transform.position, Quaternion.identity);
	            // Анимация полёта к moneyTrayPoint кассира (или documentPointOnDesk как fallback)
	            Transform targetPoint = cashierPoint.moneyTrayPoint ?? cashierPoint.documentPointOnDesk;
	            if (targetPoint != null)
	            {
	                MoneyMover mover = money.GetComponent<MoneyMover>();
	                if (mover != null) mover.StartMove(targetPoint);
	                else money.transform.position = targetPoint.position;
	            }
	        }

	        // Добавляем деньги в кошелёк (точная сумма)
	        if (Managers.PlayerWallet.Instance != null)
	        {
	            Managers.PlayerWallet.Instance.AddMoney(finalBill, $"Оплата услуги (клиент ушёл)", Managers.IncomeType.Official);
	        }

	        // Показываем бабл и сбрасываем
	        parent.ShowThoughtBubble("Подавитесь своими деньгами!", 3f);
	        parent.billToPay = 0;

	        // Уходим злым (без мусора/луж)
	        StopAllActionCoroutines();
	        parent.reasonForLeaving = ClientPathfinding.LeaveReason.Upset;
	        SetGoal(ClientSpawner.Instance.exitWaypoint);
	        SetState(ClientState.LeavingUpset);
	        return;
	    }
	    // --- КОНЕЦ ЗЛОЙ ОПЛАТЫ ---
	    
	    StopAllActionCoroutines();

	    if (Random.value < 0.4f) // 40% шанс скандала
	    {
	        SetState(ClientState.Enraged);
	    }
	    else
	    {
	        parent.reasonForLeaving = ClientPathfinding.LeaveReason.Upset;
	        SetGoal(ClientSpawner.Instance.exitWaypoint);
	        SetState(ClientState.LeavingUpset);
	    }
	}
	

    public IEnumerator MainLogicLoop()
    {
        yield return new WaitForSeconds(0.1f);
        while (true)
        {
            if (parent.notification != null) parent.notification.UpdateNotification();
            
            // Если текущее действие завершилось, запускаем новое в зависимости от состояния
            if (!isActionRunning)
            {
                int version = ++actionVersion;
                isActionRunning = true;
                var routine = StartCoroutine(RunCurrentState(version));
                // StartCoroutine may finish synchronously (e.g. Spawning chooses a goal).
                // Never store its completed handle as evidence that an action is still running.
                if (isActionRunning && version == actionVersion) mainActionCoroutine = routine;
            }
            yield return null;
        }
    }

    private IEnumerator RunCurrentState(int version)
    {
        try
        {
            yield return HandleCurrentState();
        }
        finally
        {
            if (version == actionVersion)
            {
                isActionRunning = false;
                mainActionCoroutine = null;
            }
        }
    }

	public float GetNormalizedProgress()
    {
        // Если уже уходим (успешно) - 100%
        if (currentState == ClientState.Leaving && parent.reasonForLeaving == ClientPathfinding.LeaveReason.Processed) return 1f;
        // Если уходим злыми - прогресс останавливается на том, где был (или 0, как решишь)
        if (currentState == ClientState.Leaving || currentState == ClientState.LeavingUpset) return 0f;

        switch (parent.mainGoal)
        {
            case ClientGoal.AskAndLeave:
                // Пришел -> Регистратура -> Ушел
                if (currentState == ClientState.Spawning || currentState == ClientState.MovingToGoal) return 0.1f;
                if (currentState == ClientState.AtRegistration) return 0.5f; // В процессе разговора
                if (currentState == ClientState.Leaving) return 1f;
                return 0.1f;

            case ClientGoal.GetCertificate1:
            case ClientGoal.GetCertificate2:
                // Пришел(0) -> Регистратура(33) -> Бланк/Ожидание(66) -> Клерк(100)
                
                // Этап 1: До регистрации
                if (currentState == ClientState.Spawning || currentState == ClientState.MovingToGoal && targetZone == null) return 0.0f;
                
                // Этап 2: Регистрация (направление)
                if (currentState == ClientState.AtRegistration || currentState == ClientState.AtLimitedZoneEntrance) return 0.33f;

                // Этап 3: Получение бланка / Ожидание в очереди к клерку
                // Если мы уже прошли регистрацию и сидим ждем или идем за бланком
                if (currentState == ClientState.MovingToSeat || currentState == ClientState.SittingInWaitingArea || 
                    currentState == ClientState.AtWaitingArea || currentState == ClientState.WaitingForDocument) return 0.66f;

                // Этап 4: У стола клерка (или внутри зоны клерка)
                if (currentState == ClientState.AtDesk1 || currentState == ClientState.AtDesk2 || 
                    (currentState == ClientState.InsideLimitedZone && (targetZone == ClientSpawner.GetDesk1Zone() || targetZone == ClientSpawner.GetDesk2Zone()))) 
                    return 0.9f; // Почти готово

                // Этап 5: Касса (это уже 100% выполнения услуги, осталась оплата)
                if (currentState == ClientState.AtCashier || currentState == ClientState.GoingToCashier || parent.billToPay > 0) return 1f;

                return 0.1f;

            case ClientGoal.PayTax:
                // Сразу в кассу: Пришел(0) -> Касса(100)
                if (currentState == ClientState.AtCashier || currentState == ClientState.GoingToCashier) return 1f;
                return 0.1f;
                
            case ClientGoal.GetArchiveRecord:
                 if (currentState == ClientState.WaitingForDocument) return 0.5f;
                 if (parent.billToPay > 0) return 1f;
                 return 0.1f;

            default:
                return 0f;
        }
    }


    // --- ИСПРАВЛЕНИЕ: Вернули метод StopAllActionCoroutines (public, т.к. нужен в ClientPathfinding) ---
    public void StopAllActionCoroutines()
    {
        ++actionVersion;
        isActionRunning = false;
        // 1. Останавливаем логические корутины
        if (mainActionCoroutine != null) StopCoroutine(mainActionCoroutine);
        mainActionCoroutine = null;
        
        if (zonePatienceCoroutine != null) StopCoroutine(zonePatienceCoroutine);
        zonePatienceCoroutine = null;

        // 2. Останавливаем физического исполнителя
        if (actionExecutor != null)
        {
            actionExecutor.StopAllActions();
        }
    }

    // Основная развилка логики
    private IEnumerator HandleCurrentState()
    {
        switch (currentState)
        {
            case ClientState.Spawning:
                DecideInitialGoal();
                break;

            // Аппарат талонов
            case ClientState.MovingToTerminal:
                yield return actionExecutor.MoveToGoalRoutine(currentGoal);
                if (!actionExecutor.ReachedDestination) { SetState(ClientState.Confused); break; }
                SetState(ClientState.GettingTicket);
                break;
            case ClientState.GettingTicket:
                yield return GetTicketRoutine();
                break;

            // Группа состояний "Движение"
            case ClientState.MovingToGoal:
            case ClientState.GoingToCashier:
            case ClientState.Leaving:
            case ClientState.LeavingUpset:
            case ClientState.MovingToRegistrarImpolite:
            case ClientState.ReturningToRegistrar:
                yield return actionExecutor.MoveToGoalRoutine(currentGoal);
                if (!actionExecutor.ReachedDestination)
                {
                    // A failed exit path must not despawn a visitor still inside the building.
                    // Retry the exit after a pause; other routes use the existing recovery state.
                    if (IsLeavingState(currentState)) yield return new WaitForSeconds(3f);
                    else SetState(ClientState.Confused);
                    break;
                }
                yield return HandleMovementArrival(); // Прибыли, решаем что дальше
                break;

            case ClientState.MovingToSeat:
                // Используем seatTarget, который теперь объявлен
                yield return actionExecutor.MoveToSeatRoutine(seatTarget);
                if (!actionExecutor.ReachedDestination)
                {
                    ClientQueueManager.Instance?.OnClientLeavesWaitingZone(parent);
                    SetState(ClientState.AtWaitingArea);
                    break;
                }
                SetState(ClientState.SittingInWaitingArea);
                break;

            case ClientState.AtLimitedZoneEntrance:
                // Запускаем мониторинг терпения параллельно
                if (zonePatienceCoroutine != null) StopCoroutine(zonePatienceCoroutine);
                //zonePatienceCoroutine = StartCoroutine(PatienceMonitorForZone(targetZone));
                
                // Делегируем сложную логику входа экзекьютору
                yield return actionExecutor.EnterZoneRoutine(targetZone);
                break;

            // Группа состояний "Ожидание обслуживания"
            case ClientState.AtRegistration:
            case ClientState.AtCashier:
            case ClientState.InsideLimitedZone:
            case ClientState.AtDesk1:
            case ClientState.AtDesk2:
                // Спец. логика для туалета
                if (targetZone != null && targetZone == ClientSpawner.GetToiletZone())
                {
                    yield return HandleToiletVisitRoutine();
                    break;
                }
                // Пассивное ожидание. Сотрудник сам пнет нас дальше.
                yield return WaitForServiceRoutine();
                break;

            case ClientState.SittingInWaitingArea:
            case ClientState.AtWaitingArea:
                //ClientQueueManager.Instance.StartPatienceTimer(parent);
                // Если стоим - можем слоняться и разговаривать
                if (currentState == ClientState.AtWaitingArea) 
                    yield return MillAroundWithChatRoutine();
                else 
                    yield return WaitingInSeatWithChatRoutine();
                break;

            case ClientState.Confused:
                yield return ConfusedRoutine();
                break;

            case ClientState.Grumbling:
                yield return GrumblingRoutine();
                break;

            case ClientState.Enraged:
                yield return EnragedRoutine();
                break;
            
            case ClientState.WaitingForDocument:
                feedbackController.UpdateStateVisuals(currentState, parent.reasonForLeaving);
                yield return new WaitForSeconds(30f);
                if (currentState == ClientState.WaitingForDocument)
                {
                    Debug.LogWarning($"[ClientStateMachine] Клиент {parent.name} слишком долго ждал документ, переход в Confused");
                    SetState(ClientState.Confused);
                }
                break;

            case ClientState.PassedRegistration:
                yield return PassedRegistrationRoutine();
                break;

            default:
                Debug.LogWarning($"[ClientStateMachine] Необработанное состояние: {currentState} для клиента {parent.name}");
                SetState(ClientState.Confused);
                break;
        }

    }

    // --- Callbacks from Executor ---

    public void OnZoneEntryApproved(Waypoint spot, LimitedCapacityZone zone)
    {
        if (zonePatienceCoroutine != null) StopCoroutine(zonePatienceCoroutine);
        
        targetZone = zone;
        occupiedWaypoint = spot;
        SetGoal(spot);
        
        SetState(ClientState.MovingToGoal);
    }

    // --- State Transition Logic ---

    public void SetState(ClientState newState)
    {
        if (newState == currentState) return;

        CleanupOldState(newState);
        
        // --- ИСПРАВЛЕНИЕ: Используем централизованный метод остановки ---
        StopAllActionCoroutines();
        
        if (newState == ClientState.Confused)
        {
            feedbackController.PlayStateSound(ClientState.Confused);
        }

#if DEBUG_ENABLED
        Debug.Log($"[ClientFlowTrace] {name}: state={currentState}->{newState}, goal={currentGoal?.name}");
#endif
        currentState = newState;
        
        // --- Логирование в ActionDiary (только важные состояния) ---
        LogImportantStateChange(newState);
        
        logger?.LogState(GetStatusInfo());
        feedbackController.UpdateStateVisuals(newState, parent.reasonForLeaving);
    }

    /// <summary>
    /// Логирует важные изменения состояния клиента в ActionDiary
    /// </summary>
    private void LogImportantStateChange(ClientState newState)
    {
        // Используем безопасный вызов через ?. чтобы избежать NullReference
        switch (newState)
        {
            case ClientState.Spawning:
                actionDiary?.LogEvent("Заспавнен");
                break;
            case ClientState.MovingToTerminal:
                actionDiary?.LogEvent("Идёт к терминалу");
                break;
            case ClientState.GettingTicket:
                actionDiary?.LogEvent("Получает талон");
                break;
            case ClientState.MovingToRegistrarImpolite:
                actionDiary?.LogEvent("Направляется к регистратуре (без очереди)");
                break;
            case ClientState.MovingToGoal:
                actionDiary?.LogEvent("Движется к цели");
                break;
            case ClientState.AtRegistration:
                actionDiary?.LogEvent("Начал обслуживание у регистратора");
                break;
            case ClientState.PassedRegistration:
                actionDiary?.LogEvent("Прошёл регистратуру, получил направление");
                break;
            case ClientState.AtWaitingArea:
                actionDiary?.LogEvent("Вошёл в зону ожидания");
                break;
            case ClientState.SittingInWaitingArea:
                actionDiary?.LogEvent("Сел в зоне ожидания");
                break;
            case ClientState.AtDesk1:
            case ClientState.AtDesk2:
                actionDiary?.LogEvent("Обслуживается у клерка");
                break;
            case ClientState.GoingToCashier:
                actionDiary?.LogEvent("Идёт к кассе");
                break;
            case ClientState.AtCashier:
                actionDiary?.LogEvent("У кассы");
                break;
            case ClientState.AtToilet:
                actionDiary?.LogEvent("В туалете");
                break;
            case ClientState.Confused:
                actionDiary?.LogEvent("СБИЛСЯ С ПУТИ!");
                break;
            case ClientState.Grumbling:
                actionDiary?.LogEvent("Начал ворчать от нетерпения");
                break;
            case ClientState.Enraged:
                actionDiary?.LogEvent("ВЗБЕШЁН!");
                break;
            case ClientState.Leaving:
                // Безопасный доступ к parent.reasonForLeaving (LeaveReason enum)
                string reason = parent != null ? parent.reasonForLeaving.ToString() : "неизвестно";
                actionDiary?.LogEvent($"Покидает офис (причина: {reason})");
                break;
            case ClientState.LeavingUpset:
                actionDiary?.LogEvent("Уходит расстроенный");
                break;
            case ClientState.ReturningToWait:
                actionDiary.LogEvent("Возвращается в зону ожидания");
                break;
            case ClientState.WaitingForDocument:
                actionDiary.LogEvent("Ждёт документ");
                break;
        }
    }

    public void SetGoal(Waypoint g)
    {
        if (g != currentGoal && (occupiedWaypoint == null || g != occupiedWaypoint))
            ReleaseZoneReservation();
        if (g != currentGoal && assignedServicePoint != null && g != assignedServicePoint.clientStandPoint)
            ReleaseServiceAssignment();
        if (g != currentGoal && myServiceProvider is MonoBehaviour provider && provider != null
            && (g == null || g.transform != myServiceProvider.GetClientStandPoint())) myServiceProvider = null;
        currentGoal = g;
    }

    // --- Helper Logic ---

    private void DecideInitialGoal()
    {
        targetZone = null;
        ReturnToRegistration();
    }

    private IEnumerator GetTicketRoutine()
    {
        // Защита от повторного запуска
        if (myQueueNumber != -1)
        {
            // Уже имеет талон - лог убран
            yield break;
        }

        // Начинаю получать талон - лог убран
        
        // Клиент тупит у аппарата
        if (Objects.TicketTerminal.Instance != null)
        {
            yield return new WaitForSeconds(Objects.TicketTerminal.Instance.interactionTime);
            if (Objects.TicketTerminal.Instance.printSound != null)
                feedbackController.PlaySound(Objects.TicketTerminal.Instance.printSound);
        }
        else yield return new WaitForSeconds(1f);

        // Получаем талон
        // JoinQueue лог убран
        ClientQueueManager.Instance.JoinQueue(parent);
        
        // Устанавливаем локальный номер очереди (同步 с ClientQueueManager)
        if (ClientQueueManager.Instance.queue.TryGetValue(parent, out int queueNum))
        {
            myQueueNumber = queueNum;
        }
        
        // JoinQueue завершён - лог убран

        // Выбираем место для ожидания
        Waypoint nextGoal = ClientQueueManager.Instance.ChooseNewGoal(parent);
            
        // nextGoal лог убран
        
        if (nextGoal != null)
        {
            SetGoal(nextGoal);
            Transform seat = ClientQueueManager.Instance.FindSeatForClient(parent);
            // seat лог убран
            if (seat != null) GoToSeat(seat);
            else SetState(ClientState.MovingToGoal);
        }
        else
        {
            Debug.LogWarning($"[GetTicketRoutine] {parent.name}: nextGoal == NULL! Переход в Confused!");
            SetState(ClientState.Confused);
        }
    }

    private IEnumerator HandleMovementArrival()
    {
        // HandleMovementArrival лог убран
        
        // Бронебойная проверка: если статус ухода ИЛИ цель - это выход из здания
        if (currentState == ClientState.Leaving || currentState == ClientState.LeavingUpset ||
            (currentGoal != null && Managers.ClientSpawner.Instance != null && currentGoal == Managers.ClientSpawner.Instance.exitWaypoint))
        {
            parent.OnClientExit();
            yield break;
        }
        if (currentState == ClientState.GoingToCashier)
        {
            SetState(ClientState.AtCashier);
            yield break;
        }
        if (currentState == ClientState.ReturningToRegistrar)
        {
            SetState(ClientState.AtRegistration);
            yield break;
        }
        // Проверка: если клиент уже получил талон (myQueueNumber != -1), не запускать GetTicketRoutine повторно
        if (currentState == ClientState.MovingToTerminal || (currentGoal != null && currentGoal.name == "TicketStandPoint"))
        {
            if (myQueueNumber == -1) // Ещё не в очереди - идём за талоном
            {
                // Прибыл к терминалу - лог убран
                SetState(ClientState.GettingTicket);
            }
            else
            {
                // Устранение бага: если талон уже есть, принудительно даем новую цель, чтобы не застрять в цикле
                Waypoint nextGoal = ClientQueueManager.Instance.ChooseNewGoal(parent);
                if (nextGoal != null) {
                    SetGoal(nextGoal);
                    SetState(ClientState.MovingToGoal);
                } else {
                    SetState(ClientState.Confused);
                }
            }
            yield break;
        }
        // currentGoal лог убран
        if (currentGoal == null) {
            // currentGoal == NULL - лог убран
            SetState(ClientState.Confused);
            yield break;
        }

        // БРОНЕБОЙНЫЙ ПОИСК: Ищем ServicePoint по ссылке, даже если забыли галочку isServicePoint
        var servicePoint = currentGoal.GetComponentInParent<ServicePoint>() ??
                           FindObjectsByType<ServicePoint>(FindObjectsSortMode.None).FirstOrDefault(s => s.clientStandPoint == currentGoal);

        // Если это точка обслуживания - жестко чекинимся
        if (servicePoint != null || currentGoal.isServicePoint)
        {
            var owningZone = currentGoal.GetComponentInParent<LimitedCapacityZone>() ?? servicePoint?.GetComponentInParent<LimitedCapacityZone>();
            if (owningZone != null)
            {
                if (!owningZone.TryOccupyWaypoint(currentGoal, parent.gameObject))
                {
                    ReturnToZoneEntrance(owningZone);
                    yield break;
                }
                targetZone = owningZone;
                occupiedWaypoint = currentGoal;
                SetState(ClientState.InsideLimitedZone);

                TryGreetWorkerAtServicePoint(currentGoal);
                yield break;
            }
        }

        // FIXED: Recognize if the client arrived at an inside spot of a queue zone
        if (targetZone != null && targetZone.insideWaypoints.Contains(currentGoal))
        {
            SetState(ClientState.InsideLimitedZone);
            yield break;
        }

        // Проверка: это точка входа в LimitedCapacityZone (waitingWaypoint)?
        var newTargetZone = FindObjectsByType<LimitedCapacityZone>(FindObjectsSortMode.None)
            .FirstOrDefault(z => z.waitingWaypoint == currentGoal);
        
        if (newTargetZone != null)
        {
            targetZone = newTargetZone;
            SetState(ClientState.AtLimitedZoneEntrance);
            yield break; // Немедленно прерываем - они уже перешли в состояние входа в зону!
        }

        // Проверка: это точка ожидания в зоне очереди?
        if (ClientQueueManager.Instance.IsWaypointInWaitingZone(currentGoal))
        {


            Transform seat = ClientQueueManager.Instance.FindSeatForClient(parent);
            if (seat != null)
            {
                GoToSeat(seat);
            }
            else
            {
                SetState(ClientState.AtWaitingArea);
            }
            yield break;
        }

        // Проверка: это стол с формой?
        if (ClientSpawner.Instance.formTable != null && currentGoal == ClientSpawner.Instance.formTable.tableWaypoint)
        {
            yield return GetFormFromTableRoutine();
            yield break;
        }

        SetState(ClientState.Confused);
    }

    private void CleanupOldState(ClientState newState)
    {
        // Admission reserves the destination BEFORE walking there. Releasing on every
        // MovingToGoal transition lets a second visitor claim it and breaks toilet visits.
        bool walkingToReservedPlace = newState == ClientState.MovingToGoal &&
                                      occupiedWaypoint != null && currentGoal == occupiedWaypoint;
        if (!IsInsideZoneState(newState) && newState != ClientState.WaitingForDocument && !walkingToReservedPlace)
            ReleaseZoneReservation();

        bool walkingToAssignedDesk = newState == ClientState.MovingToGoal && assignedServicePoint != null &&
                                     currentGoal == assignedServicePoint.clientStandPoint;
        if (!IsInsideZoneState(newState) && newState != ClientState.WaitingForDocument && !walkingToAssignedDesk)
            ReleaseServiceAssignment();

        if (IsLeavingState(newState) || newState == ClientState.Enraged)
            ClientQueueManager.Instance?.OnClientLeavesWaitingZone(parent);
        if (IsLeavingState(newState) && myQueueNumber != -1)
        {
            if (newState != ClientState.Leaving || parent?.reasonForLeaving != ClientPathfinding.LeaveReason.Processed)
                ClientQueueManager.Instance?.ServiceFinishedForNumber(myQueueNumber);
        }
    }

    public void ReleaseZoneReservation()
    {
        if (targetZone != null)
        {
            targetZone.LeaveQueue(gameObject);
            targetZone.ReleaseWaypoint(occupiedWaypoint, gameObject);
#if DEBUG_ENABLED
            Debug.Log($"[ClientZoneTrace] {name}: released zone={targetZone.name}, spot={occupiedWaypoint?.name}, state={currentState}");
#endif
        }
        occupiedWaypoint = null;
        targetZone = null;
    }

    private void OnDisable()
    {
        StopAllActionCoroutines();
        ReleaseZoneReservation();
        ReleaseServiceAssignment();
    }

    private void ReleaseServiceAssignment()
    {
        if (assignedServicePoint != null)
            ClientQueueManager.Instance?.ServiceFinishedForNumber(myQueueNumber);
        if (assignedServicePoint != null && assignedServicePoint.CurrentClient == parent)
            assignedServicePoint.ClearClient();
        assignedServicePoint = null;
        myServiceProvider = null;
    }

    // --- Action Routines ---

    private IEnumerator GetFormFromTableRoutine()
    {
        yield return new WaitForSeconds(Random.Range(2f, 4f));
        DocumentType docToGet = (parent.mainGoal == ClientGoal.GetCertificate1) ? DocumentType.Form1 : DocumentType.Form2;
        if (docToGet != DocumentType.None) parent.docHolder.SetDocument(docToGet);

        if (ReferredDesk == AnyOffice)
        {
            zoneToReturnTo = null;
            WaitInLobby(AnyOffice);
            yield break;
        }
        if (zoneToReturnTo != null && zoneToReturnTo.waitingWaypoint != null)
        {
            SetGoal(zoneToReturnTo.waitingWaypoint);
            zoneToReturnTo = null;
        }
        else
        {
            SetGoal(ClientQueueManager.Instance.ChooseNewGoal(parent));
        }
        SetState(ClientState.MovingToGoal);
    }

    private IEnumerator ConfusedRoutine()
    {
        // ConfusedRoutine вошёл - лог убран
        
        actionExecutor.StopMoving();

        // 1. Показываем мысли потеряшки
        string[] confusedThoughts = {
            "Так куда это мне надо было?",
            "Где я?",
            "Ой, а я за кем занимал?",
            "Что-то я запамятовал...",
            "Голова кругом от этих кабинетов...",
            "Кажется, я заблудился..."
        };
        parent.ShowThoughtBubble(confusedThoughts[Random.Range(0, confusedThoughts.Length)], 3f);

        // Ждем 3 секунды, давая стажеру шанс перехватить клиента
        yield return new WaitForSeconds(3f);

        // 2. Кидаем кубик на память (бабушки забывают чаще)
        if (OnToiletBreak) { ResumeAfterToilet(); yield break; }
        if (IsCuttingIn) { ReturnToRegistration(); yield break; }
        if (Registered && PersonalVisit && ReferredDesk == 0)
        {
            SetGoal(ClientSpawner.Instance.directorReceptionZone.waitingWaypoint);
            SetState(ClientState.MovingToGoal);
            yield break;
        }
        if (ReferredDesk != 0) { WaitInLobby(ReferredDesk); yield break; }
        if (myQueueNumber < 0) ReturnToRegistration();
        else
        {
            SetGoal(ClientQueueManager.Instance.ChooseNewGoal(parent));
            SetState(ClientState.MovingToGoal);
        }
    }

    private IEnumerator GrumblingRoutine()
    {
        var thoughtController = GetComponent<ThoughtBubbleController>();
        var archetype = parent.GetComponent<CharacterVisuals>()?.currentArchetype;

        if (thoughtController != null && parent.ShouldShowGrumble())
        {
            string grumbleText = parent.GetGrumblingText(archetype);
            thoughtController.ShowPriorityMessage(grumbleText, 2f, Color.yellow);
        }

        float checkInterval = 0.5f;
        while (currentState == ClientState.Grumbling)
        {
            yield return new WaitForSeconds(checkInterval);

            if (parent.PatienceHeat >= 1.0f)
            {
                if (Random.value < 0.4f)
                {
                    SetState(ClientState.Enraged);
                }
                else
                {
                    parent.reasonForLeaving = ClientPathfinding.LeaveReason.Upset;
                    SetGoal(ClientSpawner.Instance.exitWaypoint);
                    SetState(ClientState.LeavingUpset);
                }
                yield break;
            }

            if (parent.ShouldShowGrumble() && thoughtController != null)
            {
                string grumbleText = parent.GetGrumblingText(archetype);
                thoughtController.ShowPriorityMessage(grumbleText, 2f, Color.yellow);
            }
        }
    }

    private IEnumerator EnragedRoutine()
    {
        GuardManager.Instance?.ReportViolator(parent.gameObject);
        bool damaged = OfficeDecoration.TryBreak(transform.position);
        ClientQueueManager.Instance?.AddAngryClient(parent);
        
        // МУСОРИМ БУМАГАМИ ПРИ СРЫВЕ
        for(int i = 0; i < 5; i++)
        {
            if (parent.trashPrefabs != null && parent.trashPrefabs.Count > 0)
            {
                GameObject trash = parent.trashPrefabs[Random.Range(0, parent.trashPrefabs.Count)];
                Vector3 spawnPos = transform.position + (Vector3)Random.insideUnitCircle * 1.5f;
                Instantiate(trash, spawnPos, Quaternion.identity);
            }
        }

        var thoughtController = GetComponent<ThoughtBubbleController>();
        if (thoughtController != null) thoughtController.StopThinking();

        float rageTimer = Time.time + rageDuration;
        var waypoints = FindObjectsByType<Waypoint>(FindObjectsSortMode.None);
        var mover = GetComponent<AgentMover>();
        while (Time.time < rageTimer && currentState == ClientState.Enraged)
        {
            if (!damaged) damaged = OfficeDecoration.TryBreak(transform.position);
            string[] shouts = { "БЕЗОБРАЗИЕ!", "Я БУДУ ЖАЛОВАТЬСЯ!", "ВЫ ВСЕ УВОЛЕНЫ!" };
            thoughtController?.ShowPriorityMessage(shouts[Random.Range(0, shouts.Length)], 2f, Color.red);
            var affected = new System.Collections.Generic.HashSet<GameObject>();
            foreach (var hit in Physics2D.OverlapCircleAll(transform.position, 3f))
            {
                var employee = hit.GetComponentInParent<StaffController>();
                if (employee != null && affected.Add(employee.gameObject)) employee.AddStress(2f);
                var visitor = hit.GetComponentInParent<ClientPathfinding>();
                if (visitor != null && visitor != parent && affected.Add(visitor.gameObject)
                    && visitor.stateMachine != null && visitor.stateMachine.GetCurrentState() != ClientState.Leaving
                    && visitor.stateMachine.GetCurrentState() != ClientState.LeavingUpset)
                    visitor.ApplyStressJump(.03f);
            }
            if (waypoints.Length > 0 && mover != null)
            {
                var target = waypoints[Random.Range(0, waypoints.Length)];
                if (target != null) mover.SetTarget(target.transform.position);
            }
            // Fixed cadence: shouting/stress must not depend on frame rate or a blocked path.
            yield return new WaitForSeconds(2f);
        }
        mover?.Stop();
        if (currentState != ClientState.Enraged) yield break;

        parent.reasonForLeaving = ClientPathfinding.LeaveReason.Angry;
        SetGoal(ClientSpawner.Instance?.exitWaypoint);
        SetState(ClientState.Leaving);
    }

    private IEnumerator MillAroundRoutine()
    {
        //ClientQueueManager.Instance.StartPatienceTimer(parent);
        while (currentState == ClientState.AtWaitingArea)
        {
            Transform freeSeat = ClientQueueManager.Instance.FindSeatForClient(parent);
            if (freeSeat != null)
            {
                GoToSeat(freeSeat);
                yield break;
            }
            Waypoint randomPoint = ClientQueueManager.Instance.ChooseNewGoal(parent);
            if (randomPoint != null)
            {
                SetGoal(randomPoint);
                yield return actionExecutor.MoveToGoalRoutine(randomPoint);
            }
            yield return new WaitForSeconds(Random.Range(2f, 4f));
        }
    }

    private IEnumerator MillAroundWithChatRoutine()
    {
        float lastChatAttempt = 0f;
        const float CHAT_INTERVAL = 5f;

        while (currentState == ClientState.AtWaitingArea)
        {
            // Пытаемся поговорить с соседями
            if (Time.time - lastChatAttempt > CHAT_INTERVAL)
            {
                parent.TryChatWithNearbyClients();
                lastChatAttempt = Time.time;
            }

            Transform freeSeat = ClientQueueManager.Instance.FindSeatForClient(parent);
            if (freeSeat != null)
            {
                GoToSeat(freeSeat);
                yield break;
            }
            Waypoint randomPoint = ClientQueueManager.Instance.ChooseNewGoal(parent);
            if (randomPoint != null)
            {
                SetGoal(randomPoint);
                yield return actionExecutor.MoveToGoalRoutine(randomPoint);
            }
            yield return new WaitForSeconds(Random.Range(2f, 4f));
        }
    }

    private IEnumerator WaitingInSeatWithChatRoutine()
    {
        float lastChatAttempt = 0f;
        const float CHAT_INTERVAL = 5f;

        while (currentState == ClientState.SittingInWaitingArea)
        {
            // Пытаемся поговорить с соседями
            if (Time.time - lastChatAttempt > CHAT_INTERVAL)
            {
                parent.TryChatWithNearbyClients();
                lastChatAttempt = Time.time;
            }

            yield return new WaitForSeconds(2f);
        }
    }
    
    private IEnumerator PassedRegistrationRoutine() 
    { 
        if (myQueueNumber != -1) ClientQueueManager.Instance.RemoveClientFromQueue(parent);
        CompleteRegistration();
        yield break;
    }

    private IEnumerator WaitForServiceRoutine()
    {
        yield return new WaitUntil(() => !IsInsideZoneState(currentState));
    }

    // --- Public Utility Methods (API) ---

    public void GetCalledToSpecificDesk(Waypoint destination, int queueNumber, IServiceProvider provider)
    {
        if (!TryGetCalledToSpecificDesk(destination, queueNumber, provider))
            ClientQueueManager.Instance?.ServiceFinishedForNumber(queueNumber);
    }

    public bool TryGetCalledToSpecificDesk(Waypoint destination, int queueNumber, IServiceProvider provider)
    {
        var desk = provider?.GetWorkstation();
        if (parent == null || !parent.CanContinueService || destination == null || desk == null ||
            desk.clientStandPoint != destination || (desk.CurrentClient != null && desk.CurrentClient != parent)) return false;
        var zone = destination.GetComponentInParent<LimitedCapacityZone>() ?? desk.GetComponentInParent<LimitedCapacityZone>();
        // Reserve before calling: a walk-in must not take the place while the ticket holder approaches.
        if (zone != null && !zone.TryOccupyWaypoint(destination, gameObject)) return false;
        if (!desk.TryAssignClient(parent))
        {
            zone?.ReleaseWaypoint(destination, gameObject);
            return false;
        }
        // --- ИСПРАВЛЕНИЕ: Используем централизованный метод остановки ---
        StopAllActionCoroutines();
        
        ClientQueueManager.Instance?.OnClientLeavesWaitingZone(parent);
        myQueueNumber = queueNumber;
        
        // --- Логирование вызова клиента к стойке ---
        actionDiary?.LogEvent($"Вызван к окну №{queueNumber}");
        
        SetGoal(destination);
        myServiceProvider = provider;
        assignedServicePoint = provider?.GetWorkstation();
        targetZone = zone;
        occupiedWaypoint = zone != null ? destination : null;
        SetState(ClientState.MovingToGoal);
        Debug.Log($"[ClientServiceTrace] {name}: ticket={queueNumber}, reserved desk={desk.name}");
        return true;
    }

    private void ReturnToZoneEntrance(LimitedCapacityZone zone)
    {
        ClientQueueManager.Instance?.ServiceFinishedForNumber(myQueueNumber);
        ReleaseZoneReservation();
        ReleaseServiceAssignment();
        SetGoal(zone != null ? zone.waitingWaypoint : ClientQueueManager.Instance?.ChooseNewGoal(parent));
        SetState(currentGoal != null ? ClientState.MovingToGoal : ClientState.Confused);
        Debug.Log($"[ClientServiceTrace] {name}: desk busy, returning to queue, ticket={myQueueNumber}");
    }

    public void CancelServiceCall(IServiceProvider provider)
    {
        if (myServiceProvider != provider || provider == null) return;
        myServiceProvider = null;
        if (currentState == ClientState.Leaving || currentState == ClientState.LeavingUpset || currentState == ClientState.Enraged) return;
        StopAllActionCoroutines();
        var queue = ClientQueueManager.Instance;
        if (queue == null) { SetState(ClientState.Confused); return; }
        queue.currentlyCalledNumbers.Remove(myQueueNumber);
        queue.clientsAwaitingResponse.Remove(myQueueNumber);
        if (IsCuttingIn) { ReturnToRegistration(); return; }
        if (ReferredDesk != 0) { WaitInLobby(ReferredDesk); return; }
        queue.JoinQueue(parent);
        if (queue.queue.TryGetValue(parent, out int ticket)) myQueueNumber = ticket;
        var goal = queue.ChooseNewGoal(parent);
        if (goal == null) { SetState(ClientState.Confused); return; }
        SetGoal(goal);
        SetState(ClientState.MovingToGoal);
    }

    public void DecideToVisitToilet()
    {
        var entrance = ClientSpawner.GetToiletZone()?.waitingWaypoint;
        if (OnToiletBreak || Time.time < toiletReadyAt || entrance == null || !parent.CanContinueService ||
            currentState == ClientState.Spawning ||
            currentGoal == null) return;

        resumeState = currentState;
        resumeGoal = targetZone != null ? targetZone.waitingWaypoint : currentGoal;
        if (assignedServicePoint != null && assignedServicePoint.deskId == 0)
            resumeGoal = ClientQueueManager.Instance.ChooseNewGoal(parent);
        if (Registered && PersonalVisit && ReferredDesk == 0)
        {
            parent.StopDirectorWaitTimer();
            StartOfDayPanel.Instance?.RemoveDocumentIcon(parent);
            resumeGoal = ClientSpawner.Instance.directorReceptionZone.waitingWaypoint;
        }
        OnToiletBreak = true;
        StopAllActionCoroutines();
        ClientQueueManager.Instance.OnClientLeavesWaitingZone(parent);
        ClientQueueManager.Instance.ServiceFinishedForNumber(myQueueNumber);
        SetGoal(entrance);
        SetState(ClientState.MovingToGoal);
    }

    private void ResumeAfterToilet()
    {
        OnToiletBreak = false;
        if (parent.isQueueJumper) GuardManager.Instance?.ReportViolator(gameObject);
        if (ReferredDesk != 0 && zoneToReturnTo == null) { WaitInLobby(ReferredDesk); return; }
        SetGoal(resumeGoal ?? ClientQueueManager.Instance.ChooseNewGoal(parent));
        SetState(resumeState == ClientState.MovingToTerminal || resumeState == ClientState.GettingTicket
            ? ClientState.MovingToTerminal : ClientState.MovingToGoal);
        resumeGoal = null;
    }

    private IEnumerator HandleToiletVisitRoutine()
    {
        if (targetZone == null || occupiedWaypoint == null)
        {
            SetState(ClientState.Confused);
            yield break;
        }

        float toiletDuration = Random.Range(3f, 6f);
        yield return new WaitForSeconds(toiletDuration);

        var messGenerator = GetComponent<ClientMessGenerator>();
        if (messGenerator != null && Random.value < 0.3f)
        {
            messGenerator.TrySpawnPuddle();
        }

        ReleaseZoneReservation();

        toiletReadyAt = Time.time + ToiletNeed.Cooldown(WeakBladder);
        if (OnToiletBreak) ResumeAfterToilet();
        else
        {
            SetGoal(ClientSpawner.Instance.exitWaypoint);
            parent.isLeavingSuccessfully = true;
            parent.reasonForLeaving = ClientPathfinding.LeaveReason.Processed;
            SetState(ClientState.Leaving);
        }
    }

    public void GoGetFormAndReturn()
    {
        zoneToReturnTo = targetZone;
        parent.hasBeenSentForRevision = true;
        SetGoal(ClientSpawner.Instance.formTable.tableWaypoint);
        SetState(ClientState.MovingToGoal);
    }
    
    public void GoToSeat(Transform seat)
    {
        StopAllActionCoroutines();
        // --- ИСПРАВЛЕНИЕ: Используем переменную seatTarget, которая теперь есть ---
        seatTarget = seat; 
        SetState(ClientState.MovingToSeat);
    }
    
    public void GetHelpFromIntern(Waypoint newGoal)
    {
        if (OnToiletBreak) { ResumeAfterToilet(); return; }
        if (!Registered)
        {
            if (myQueueNumber < 0) { ReturnToRegistration(); return; }
            newGoal = ClientQueueManager.Instance.ChooseNewGoal(parent);
            SetGoal(newGoal);
            SetState(ClientState.MovingToGoal);
            return;
        }
        if (ReferredDesk != 0) { WaitInLobby(ReferredDesk); return; }
        if (PersonalVisit) newGoal = ClientSpawner.Instance.directorReceptionZone.waitingWaypoint;
        if (parent.helpedByInternSound != null) feedbackController.PlaySound(parent.helpedByInternSound);
        StopAllActionCoroutines();
        if (newGoal != null)
        {
            ClientQueueManager.Instance.RemoveClientFromQueue(parent);
            SetGoal(newGoal);
            if (newGoal == ClientSpawner.Instance.exitWaypoint) SetState(ClientState.Leaving);
            else SetState(ClientState.MovingToGoal);
        }
    }

    // --- Helpers ---
    private bool IsInsideZoneState(ClientState state)
    {
        return state == ClientState.InsideLimitedZone || state == ClientState.AtLimitedZoneEntrance || 
               state == ClientState.AtRegistration || state == ClientState.AtDesk1 || 
               state == ClientState.AtDesk2 || state == ClientState.AtCashier;
    }
    
    private bool IsLeavingState(ClientState state)
    {
        return state == ClientState.Leaving || state == ClientState.LeavingUpset;
    }

    private bool hasEnteredBuilding = false;

    public void OnEnteredBuilding()
    {
        if (hasEnteredBuilding) return;
        hasEnteredBuilding = true;

        // 1. БАЗОВЫЙ ЗВУК ПОЯВЛЕНИЯ (Для всех клиентов)
        if (parent != null && parent.spawnSound != null && feedbackController != null)
        {
            feedbackController.PlaySound(parent.spawnSound);
        }

        if (parent.isQueueJumper)
        {
            // 2. ДОП. ЗВУК НАГЛЕЦА И БАБЛ
            if (parent != null && parent.impoliteSound != null && feedbackController != null)
            {
                feedbackController.PlaySound(parent.impoliteSound);
            }
            
            var thoughtController = GetComponent<ThoughtBubbleController>();
            if (thoughtController != null) thoughtController.ShowPriorityMessage("Я только спросить!", 3.5f, Color.red);
        }
        else
        {
            // 3. ПРИВЕТСТВИЕ НОРМАЛЬНОГО КЛИЕНТА
            if (parent != null) parent.ShowSpawnThought();
        }
    }

    public string GetStatusInfo()
    {
        if (parent == null) return "No data";
        return $"{currentState} (Goal: {currentGoal?.name})";
    }

    // --- Система приветствий ---
    private void TryGreetWorkerAtServicePoint(Waypoint destPoint)
    {
        if (parent == null || destPoint == null) return;

        // Resolve the destination before the previous provider, otherwise cashier arrivals notify registration.
        ServicePoint targetDesk = destPoint.GetComponentInParent<ServicePoint>() ??
            FindObjectsByType<ServicePoint>(FindObjectsSortMode.None).FirstOrDefault(d => d.clientStandPoint == destPoint);

        if (targetDesk != null)
        {
            if (!targetDesk.TryAssignClient(parent))
            {
                ReturnToZoneEntrance(targetZone);
                return;
            }
            assignedServicePoint = targetDesk;
            
            targetDesk.SetClientReady(); // ГОВОРИМ СТОЛУ "Я ПРИШЕЛ!"
            ClientQueueManager.Instance?.ClientArrivedAtDesk(myQueueNumber);
            myServiceProvider = ClientSpawner.GetServiceProviderAtDesk(targetDesk);
            if (myServiceProvider != null && myServiceProvider.IsAvailableToServe)
                myServiceProvider.AssignClient(parent);
            Debug.Log($"[ClientServiceTrace] {parent.name}: прибыл к столу={targetDesk.deskId}, сотрудник={(myServiceProvider as MonoBehaviour)?.name}");

            var worker = targetDesk.GetAssignedStaff();
            if (worker != null)
            {
                parent.TryGreetStaff(worker);
            }
        }
        else
        {
            Debug.LogWarning($"[ClientStateMachine] Клиент {parent.name} пришел на точку {destPoint.name}, но ServicePoint не найден!");
        }
    }
}
