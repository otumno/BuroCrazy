using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Managers;
using Gameplay;
using Clinch;
using Enums;

public class ServiceAtRegistrationExecutor : ActionExecutor
{
    public override bool IsInterruptible => false; // Цикл контролирует себя сам
    private ClientPathfinding servingClient;
    private ServicePoint servingDesk;
    private float currentEfficiency = 1.0f;
    private OfficeObjectDurability currentDurabilityComponent;
    private bool _lastServiceSuccess;

    private static bool HasPriority(ClerkController registrar, ClientGoal goal) => goal switch
    {
        ClientGoal.AskAndLeave => registrar.activeActions.Exists(a => a is PrioritizeConsultationAction),
        ClientGoal.DirectorApproval => registrar.activeActions.Exists(a => a is PrioritizeDirectorDocAction),
        ClientGoal.PayTax => registrar.activeActions.Exists(a => a is PrioritizePayTaxAction),
        _ => false
    };

    protected override IEnumerator ActionRoutine()
    {
        yield return ReturnToWorkstation();
        if (!IsAtWorkstation) { FinishAction(false); yield break; }
        var registrar = staff as ClerkController;
        if (registrar == null || registrar.assignedWorkstation == null) { FinishAction(false); yield break; }

        currentDurabilityComponent = registrar.assignedWorkstation.GetComponent<OfficeObjectDurability>();
        if (currentDurabilityComponent != null && !currentDurabilityComponent.IsUsable())
        {
            registrar.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.broken"), 3f, Color.red);
            FinishAction(false);
            yield break;
        }
        currentEfficiency = Mathf.Max(.05f, currentDurabilityComponent != null ? currentDurabilityComponent.GetEfficiencyMultiplier() : 1.0f);

        ServicePoint desk = registrar.assignedWorkstation;
        servingDesk = desk;

        // === ПОЛНЫЙ ЦИКЛ ОБСЛУЖИВАНИЯ (PULL-МОДЕЛЬ) ===
        while (desk != null && registrar.assignedWorkstation == desk)
        {
            _lastServiceSuccess = false;
            registrar.SetState(ClerkController.ClerkState.Working);

            // 1. Проверяем, есть ли уже наглый клиент у стола
            ClientPathfinding client = desk.CurrentClient;

            // 2. Если у стола пусто - тянем клиента из глобальной очереди
            if (client == null && ClientQueueManager.Instance != null && ClientQueueManager.Instance.queue.Count > 0)
            {
                var nextInQueue = ClientQueueManager.Instance.queue
                    .Where(c => ClientQueueManager.Instance.CanCallForRegistration(c.Key, c.Value))
                    // This executor can serve several tickets without returning to the AI action picker.
                    .OrderByDescending(entry => HasPriority(registrar, entry.Key.mainGoal))
                    .ThenBy(entry => entry.Value)
                    .FirstOrDefault();

                client = nextInQueue.Key;

                if (client != null)
                {
                    int ticketNum = nextInQueue.Value;
                    if (!client.stateMachine.TryGetCalledToSpecificDesk(desk.clientStandPoint, ticketNum, registrar)) break;
                    ClientQueueManager.Instance.currentlyCalledNumbers.Add(ticketNum);
                    ClientQueueManager.Instance.clientsAwaitingResponse[ticketNum] = Time.time;

                    registrar.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.call_ticket", ticketNum), 3f, Color.green);
                    if (ClientQueueManager.Instance.nextClientSound != null)
                        Managers.AudioManager.Instance?.PlayAudioClip2D(ClientQueueManager.Instance.nextClientSound);

                }
            }

            // Если после всех проверок клиента нет - очередь пуста, выходим сортировать бумаги
            if (client == null) break;
            servingClient = client;

            // --- ЛОГИКА НАГЛЕЦОВ (QUEUE JUMPERS) ---
            if (client != null && client.isQueueJumper)
            {
                // Читаем статы работника (если skills не назначен, берем базовые значения)
                // Предполагается, что у StaffController есть ссылка на CharacterSkills (например, skills)
                float currentSoftSkills = (staff.skills != null) ? staff.skills.softSkills : 0.5f;
                float currentCorruption = (staff.skills != null) ? staff.skills.corruption : 0.0f;

                // Проверка SoftSkills: хватит ли духу прогнать наглеца?
                bool willKickOut = Random.value < currentSoftSkills;

                if (willKickOut)
                {
                    staff.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.join_queue"), 3f, Color.red);
                    client.ShowThoughtBubble(UI.GameText.Get("client.registration.bureaucrats"), 2f);
                    
                    // Снимаем флаг наглеца (теперь он послушный, но злой)
                    client.isQueueJumper = false;
                    
                    // Отправляем обратно к аппарату за талоном
                    if (Objects.TicketTerminal.Instance != null && Objects.TicketTerminal.Instance.GetStandWaypoint() != null)
                    {
                        client.stateMachine.SetGoal(Objects.TicketTerminal.Instance.GetStandWaypoint());
                        client.stateMachine.SetState(ClientState.MovingToTerminal);
                    }
                    else
                    {
                        client.stateMachine.SetState(ClientState.Confused);
                    }
                    
                    desk.ClearClient(client);
                    yield return new WaitForSeconds(2f);
                    continue; // Пропускаем обслуживание, ждем нормального клиента
                }
                else
                {
                    // Согласился обслужить. Проверка на Взятку (Corruption)
                    bool willTakeBribe = Random.value < currentCorruption;
                    
                    if (willTakeBribe)
                    {
                        staff.thoughtBubble?.ShowPriorityMessage("$$$", 2f, Color.green);
                        if (Managers.PlayerWallet.Instance != null) Managers.PlayerWallet.Instance.AddMoney(50, UI.GameText.Get("ledger.bribe"), IncomeType.Shadow);
                        if (Managers.AudioManager.Instance != null) Managers.AudioManager.Instance.PlaySound(Scriptables.Audio.SoundID.UI_Money_Income, staff.transform.position);
                    }
                    else
                    {
                        staff.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.accept_jumper"), 2f, Color.gray);
                    }
                    
                    // Снимаем флаг, чтобы нормально обслужить
                    client.isQueueJumper = false;
                }
            }
            // --- КОНЕЦ ЛОГИКИ НАГЛЕЦОВ ---

            // 3. ЖДЕМ КЛИЕНТА (Таймаут уменьшен до 15 секунд!)
            float waitTimer = 0f;
            bool clientArrived = false;
            
            // Безопасное получение позиции точки для клиента
            Vector2 wpPos = desk.clientStandPoint != null ? (Vector2)desk.clientStandPoint.transform.position : (Vector2)desk.transform.position;

            while (waitTimer < 15f)
            {
                if (client == null || client.stateMachine == null || desk.CurrentClient != client) break;

                if (desk.IsClientPhysicallyReady && client.CanContinueService)
                {
                    clientArrived = true;
                    // --- ИСПРАВЛЕНИЕ: Принудительно останавливаем клиента у стола ---
                    client.stateMachine.StopAllActionCoroutines();
                    client.GetComponent<AgentMover>()?.Stop();
                    client.stateMachine.SetState(ClientState.AtRegistration);
                    // ---------------------------------------------------------------
                    break;
                }

                var state = client.stateMachine.GetCurrentState();
                if (state == ClientState.Leaving || state == ClientState.LeavingUpset || state == ClientState.Confused || state == ClientState.Enraged)
                {
                    break; // Клиент сорвался - не ждем
                }

                // Визуальная реакция ИИ - он ждет и раздражается!
                if (waitTimer == 5f) registrar.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.where_client"), 2f, Color.yellow);
                if (waitTimer == 10f) registrar.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.impatient"), 2f, new Color(1f, 0.5f, 0f));

                waitTimer += 0.5f;
                staff.CurrentSubStatus = UI.GameText.Get("staff.registration.waiting", client.name, CharacterActivityOverlay.DeskName(desk), waitTimer);
                yield return new WaitForSeconds(0.5f);
            }

            // 4. ТАЙМАУТ - СБРАСЫВАЕМ И БЕРЕМ СЛЕДУЮЩЕГО
            if (!clientArrived)
            {
                registrar.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.no_show"), 2f, Color.red);
                desk.ClearClient(client);
                if (client != null && ClientQueueManager.Instance != null)
                {
                    client.stateMachine?.CancelServiceCall(registrar);
                }
                yield return new WaitForSeconds(1f);
                continue; // Крутим цикл заново
            }

            // 5. КЛИЕНТ ПОДОШЕЛ - НАЧИНАЕМ ОБСЛУЖИВАНИЕ
            staff.CurrentSubStatus = UI.GameText.Get("staff.service.serving", CharacterActivityOverlay.DeskName(desk), client.name);
            
            // --- ЖЕЛЕЗОБЕТОННЫЙ КЛИНЧ (НЕЗАВИСИМЫЕ КУБИКИ) ---
            var clinchConfig = Gameplay.AIBalanceConfig.Instance;
            Clinch.ClinchTarget clinchToTrigger = null;
            
            if (clinchConfig != null)
            {
                // Бросок для клиента
                bool rollClient = Random.value < (clinchConfig.clientClinchBaseChance * (1f + client.suetunFactor));
                // Бросок для персонала
                bool rollStaff = Random.value < (clinchConfig.staffClinchBaseChance * (1f - staff.skills.sedentaryResilience));
                
                Clinch.ClinchTarget clinch = null;
                
                if (rollClient)
                {
                    clinch = client?.GetComponent<Clinch.ClinchTarget>();
                    if (clinch == null) clinch = client?.gameObject.AddComponent<Clinch.ClinchTarget>();
                }
                else if (rollStaff)
                {
                    clinch = staff.GetComponent<Clinch.ClinchTarget>();
                    if (clinch == null) clinch = staff.gameObject.AddComponent<Clinch.ClinchTarget>();
                }

                if (clinch != null && !clinch.IsActive)
                {
                    clinchToTrigger = clinch;
                }
                
                if (clinchToTrigger != null)
                {
                    Debug.Log($"<color=orange>[Клинч-Тест]</color> Запускаем TriggerClinch(). Ставим обслуживание на паузу.");
                    clinchToTrigger.TriggerClinch();
                    registrar.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.service.call_director"), 3f, Color.yellow);
                    
                    // ЖДЕМ РАЗРЕШЕНИЯ КЛИНЧА
                    yield return new WaitWhile(() => clinchToTrigger != null && clinchToTrigger.IsActive && CanServeAtWorkstation(client));
                    yield return WaitForClientService(client, 2.5f); // Даём реакции проявиться
                    
                    Debug.Log($"<color=orange>[Клинч-Тест]</color> Клинч завершен. Проверяем статус клиента.");
                    
                    // ПРОВЕРКА: Если клиент расстроился и ушел (провал клинча)
                    if (!CanServeAtWorkstation(client))
                    {
                        Debug.Log($"<color=orange>[Клинч-Тест]</color> Клиент ушел злым. Прерываем обслуживание.");
                        _lastServiceSuccess = false;
                        desk.ClearClient(client);
                        yield return new WaitForSeconds(1f);
                        continue; // Переходим к следующему клиенту в очереди
                    }
                }
            }
            // --- КОНЕЦ КЛИНЧА ---
            
            if (!CanServeAtWorkstation(client)) { FinishAction(false); yield break; }
            
            yield return HandleStandardRegistration(registrar, client);

            // 6. ОТЧЕТ НА СТОЛ (Обязательная генерация макулатуры)
            if (_lastServiceSuccess && desk.documentStack != null) desk.documentStack.AddDocumentToStack();

            // 7. ОЧИСТКА И ПЕРЕХОД К СЛЕДУЮЩЕМУ
            if (!_lastServiceSuccess && desk.CurrentClient == client)
                client.stateMachine?.CancelServiceCall(registrar);
            desk.ClearClient(client);
            if (_lastServiceSuccess && currentDurabilityComponent != null) currentDurabilityComponent.Degrade(2f);

            // Return to AI after each client: otherwise a continuous queue prevents shift end.
            FinishAction(_lastServiceSuccess);
            yield break;
        }

        FinishAction(true);
    }

    protected override void OnResourcesReleased()
    {
        if (servingDesk != null && servingClient != null && servingDesk.CurrentClient == servingClient)
        {
            servingDesk.ClearClient(servingClient);
            servingClient.stateMachine?.CancelServiceCall(staff as IServiceProvider);
        }
        if (staff != null) staff.CurrentSubStatus = "";
    }

    private IEnumerator HandleStandardRegistration(ClerkController registrar, ClientPathfinding client)
    {
        client.ShowThoughtBubble(UI.GameText.Get("client.registration.hello"), 1.5f);
        yield return WaitForClientService(client, 1.5f);
        if (!CanServeAtWorkstation(client)) yield break;

        string[] greetings = { UI.GameText.Get("staff.registration.greeting_listening"), UI.GameText.Get("staff.registration.greeting_purpose"), UI.GameText.Get("staff.registration.greeting_need"), UI.GameText.Get("staff.registration.greeting_documents") };
        registrar.thoughtBubble?.ShowPriorityMessage(greetings[Random.Range(0, greetings.Length)], 2f, Color.white);
        yield return WaitForClientService(client, 2f);
        if (!CanServeAtWorkstation(client)) yield break;

        client.ShowThoughtBubble(GetClientGoalText(client.mainGoal), 2.5f);
        yield return WaitForClientService(client, 2.5f);
        if (!CanServeAtWorkstation(client)) yield break;

        float waitTime = Random.Range(1f, 2.5f) / currentEfficiency;
        registrar.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.registration.checking"), waitTime, Color.cyan);
        ShowProcessing(client.transform.position, waitTime);
        yield return WaitForClientService(client, waitTime);
        if (!CanServeAtWorkstation(client)) yield break;

        registrar.thoughtBubble?.ShowPriorityMessage(client.stateMachine.Direction, 3f, Color.green);
        yield return WaitForClientService(client, 1.5f);
        if (!CanServeAtWorkstation(client)) yield break;
        client.ShowThoughtBubble(UI.GameText.Get("client.registration.thanks"), 2f);
        client.stateMachine.CompleteRegistration();
        _lastServiceSuccess = true;
    }

    private string GetClientGoalText(ClientGoal goal)
    {
        switch(goal)
        {
            case ClientGoal.GetCertificate1: return UI.GameText.Get("client.goal.certificate1");
            case ClientGoal.GetCertificate2: return UI.GameText.Get("client.goal.certificate2");
            case ClientGoal.PayTax: return UI.GameText.Get("client.goal.tax");
            case ClientGoal.GetArchiveRecord: return UI.GameText.Get("client.goal.archive");
            case ClientGoal.VisitToilet: return UI.GameText.Get("client.goal.toilet");
            case ClientGoal.DirectorApproval: return UI.GameText.Get("client.goal.director_signature");
            case ClientGoal.DirectorAudience: return UI.GameText.Get("client.goal.director_meeting");
            case ClientGoal.AskAndLeave: return UI.GameText.Get("client.goal.ask");
            default: return UI.GameText.Get("client.goal.ask");
        }
    }
}
