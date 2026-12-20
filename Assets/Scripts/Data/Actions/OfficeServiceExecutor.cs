using System.Collections;
using System.Linq;
using Managers;
using UnityEngine;

public abstract class OfficeServiceExecutor : ActionExecutor
{
    private ArchiveRequest activeArchiveRequest;
    private bool _lastServiceSuccess;

    protected IEnumerator HandleOtherVisit(ClerkController clerk, ClientPathfinding client)
    {
        if (client.mainGoal == ClientGoal.GetArchiveRecord)
            yield return HandleArchiveRequest(clerk, client);
        else
        {
            yield return WaitForClientService(client, 2f);
            if (CanServeAtWorkstation(client) && IsAtWorkstation)
            {
                client.stateMachine.FinishConsultation();
                _lastServiceSuccess = true;
            }
        }
        FinishAction(_lastServiceSuccess);
    }

    protected override void OnResourcesReleased()
    {
        if (activeArchiveRequest != null && !activeArchiveRequest.IsDelegated && !activeArchiveRequest.IsDelivered)
            ArchiveRequestManager.Instance?.CancelRequest(activeArchiveRequest);
    }

    private IEnumerator HandleArchiveRequest(ClerkController clerk, ClientPathfinding client)
    {
        client.ShowThoughtBubble(UI.GameText.Get("client.archive.request"), 2.5f);
        yield return WaitForClientService(client, 2.5f);
        if (!CanServeAtWorkstation(client)) yield break;

        // FIXED: Проверяем, есть ли вообще архивариус на работе
        bool hasArchivist = ClientSpawner.GetServiceProviderAtDesk(3) is DirectorAvatarController director && director.isActiveAndEnabled ||
            HiringManager.Instance != null && HiringManager.Instance.AllStaff.Any(s => s != null && s.currentRole == StaffController.Role.Archivist && s.gameObject.activeInHierarchy && s.IsOnDuty());
        if (!hasArchivist || ArchiveRequestManager.Instance == null)
        {
            clerk.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.archive.unavailable"), 3f, Color.red);
            yield return WaitForClientService(client, 2f);
            if (!CanServeAtWorkstation(client)) yield break;
            client.ApplyStressJump(client.stressJump_Refusal * 1.5f);
            if (client.stateMachine.MyQueueNumber != -1) ClientQueueManager.Instance?.RemoveClientFromQueue(client);
            client.reasonForLeaving = ClientPathfinding.LeaveReason.Upset;
            client.stateMachine.SetGoal(ClientSpawner.Instance?.exitWaypoint);
            client.stateMachine.SetState(ClientState.LeavingUpset);
            _lastServiceSuccess = false;
            yield break;
        }

        // --- НОВАЯ ЛОГИКА ДЕЛЕГИРОВАНИЯ ---
        bool hasCouriers = HiringManager.Instance != null && HiringManager.Instance.AllStaff.Any(s => s != null &&
            (s.currentRole == StaffController.Role.Intern || s.currentRole == StaffController.Role.OfficeManager) &&
            s.gameObject.activeInHierarchy && s.IsOnDuty() && s.activeActions.Exists(a => a is Action_DelegateArchiveFetch));

        // Шанс делегировать (пока 50%, если есть свободные руки. Позже можно привязать к softSkills)
        bool willDelegate = hasCouriers && ClientQueueManager.Instance?.mainWaitingZone != null && (Random.value < 0.5f);

        if (willDelegate)
        {
            clerk.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.archive.call_courier"), 3f, Color.cyan);
            yield return WaitForClientService(client, 1.5f);
            if (!CanServeAtWorkstation(client)) yield break;

            var queue = ClientQueueManager.Instance;
            var waitingPoint = queue != null && queue.mainWaitingZone != null ? queue.ChooseNewGoal(client) : null;
            if (waitingPoint != null && ArchiveRequestManager.Instance != null)
            {
                activeArchiveRequest = ArchiveRequestManager.Instance.CreateRequest(clerk, client, true);
                if (activeArchiveRequest == null) yield break;
                client.ShowThoughtBubble(UI.GameText.Get("client.archive.wait_in_hall"), 2.5f);
                queue.ServiceFinishedForNumber(client.stateMachine.MyQueueNumber);
                client.stateMachine.SetGoal(waitingPoint);
                client.stateMachine.SetState(ClientState.MovingToGoal);
                clerk.assignedWorkstation.ClearClient(client);
                _lastServiceSuccess = true;
                clerk.SetState(ClerkController.ClerkState.ReturningToWork);
                yield break;
            }
        }
        // --- КОНЕЦ ЛОГИКИ ДЕЛЕГИРОВАНИЯ ---

        clerk.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.archive.requesting"), 3f, Color.yellow);
        yield return WaitForClientService(client, 1.5f);
        if (!CanServeAtWorkstation(client)) yield break;

        if (ArchiveRequestManager.Instance == null) {
            client.reasonForLeaving = ClientPathfinding.LeaveReason.Upset;
            client.stateMachine.SetGoal(ClientSpawner.Instance?.exitWaypoint);
            client.stateMachine.SetState(ClientState.LeavingUpset);
            yield break;
        }

        var archivistDesk = ScenePointsRegistry.Instance?.GetServicePointByID(3);
        if (archivistDesk == null || archivistDesk.clerkStandPoint == null)
        {
            client.reasonForLeaving = ClientPathfinding.LeaveReason.Upset;
            client.stateMachine.SetGoal(ClientSpawner.Instance?.exitWaypoint);
            client.stateMachine.SetState(ClientState.LeavingUpset);
            clerk.SetState(ClerkController.ClerkState.ReturningToWork);
            yield return clerk.MoveToTarget(clerk.assignedWorkstation.clerkStandPoint.position, ClerkController.ClerkState.Working.ToString());
            yield break;
        }

        activeArchiveRequest = ArchiveRequestManager.Instance.CreateRequest(clerk, client, false);
        if (activeArchiveRequest == null) yield break;
        clerk.SetState(ClerkController.ClerkState.WaitingForArchive);
        client.stateMachine.SetState(ClientState.WaitingForDocument);
        yield return clerk.MoveToTarget(archivistDesk.clerkStandPoint.position, ClerkController.ClerkState.WaitingForArchive.ToString());
        if (!CanServeAtWorkstation(client) || archivistDesk == null || archivistDesk.clerkStandPoint == null ||
            Vector2.Distance(clerk.transform.position, archivistDesk.clerkStandPoint.position) > 1f)
        {
            Debug.LogWarning("[ArchiveTrace] Clerk could not reach archive desk; request cancelled.", clerk);
            yield break;
        }


        float waitTimer = 0f;
        float maxWaitTime = Gameplay.AIBalanceConfig.Instance != null ? Gameplay.AIBalanceConfig.Instance.archiveWaitTimeout : 60f;
        bool requestFulfilled = false;
        ArchiveRequest request = activeArchiveRequest;

        int lastBubbleQuarter = 0;

        while(waitTimer < maxWaitTime)
        {
            if (!CanServeAtWorkstation(client) || ArchiveRequestManager.Instance == null || request == null || request.IsCancelled) break;

            if (request != null && request.IsFulfilled) { requestFulfilled = true; break; }


            // --- Flavor thoughts ---
            float progress = waitTimer / maxWaitTime;
            int currentQuarter = Mathf.FloorToInt(progress * 4); // 0, 1, 2, 3
            if (currentQuarter > lastBubbleQuarter)
            {
                lastBubbleQuarter = currentQuarter;
                string[] waitingThoughts = { UI.GameText.Get("staff.archive.wait_where"), UI.GameText.Get("staff.archive.wait_eager"), UI.GameText.Get("staff.archive.wait_long"), UI.GameText.Get("staff.archive.wait_asleep") };
                clerk.thoughtBubble?.ShowPriorityMessage(waitingThoughts[Random.Range(0, waitingThoughts.Length)], 2f, Color.yellow);
            }
            // -----------------------

            waitTimer += Time.deltaTime;
            yield return null;
        }

        if (requestFulfilled)
        {
            clerk.GetComponent<StackHolder>()?.ShowSingleDocumentSprite();
            clerk.SetState(ClerkController.ClerkState.ReturningToWork);
            yield return clerk.MoveToTarget(clerk.assignedWorkstation.clerkStandPoint.position, ClerkController.ClerkState.Working.ToString());
            clerk.GetComponent<StackHolder>()?.HideStack();

            if (CanServeAtWorkstation(client) && IsAtWorkstation &&
                ArchiveRequestManager.Instance != null && client.stateMachine.GetCurrentState() == ClientState.WaitingForDocument)
            {
                client.billToPay += 150;
                ArchiveRequestManager.Instance.CompleteDelivery(request);
                ClientQueueManager.Instance?.RemoveClientFromQueue(client);
                client.stateMachine.RequestPayment();
                _lastServiceSuccess = true; // FIXED: Store success
            }
        }
        else
        {
            if (CanServeAtWorkstation(client))
            {
                clerk.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.archive.timeout"), 3f, Color.red);
                yield return WaitForClientService(client, 1.0f);
                if (!CanServeAtWorkstation(client)) yield break;
                client.reasonForLeaving = ClientPathfinding.LeaveReason.Upset;
                client.stateMachine.SetGoal(ClientSpawner.Instance?.exitWaypoint);
                client.stateMachine.SetState(ClientState.LeavingUpset);
                _lastServiceSuccess = false; // FIXED: Store failure
            }
            clerk.SetState(ClerkController.ClerkState.ReturningToWork);
            yield return clerk.MoveToTarget(clerk.assignedWorkstation.clerkStandPoint.position, ClerkController.ClerkState.Working.ToString());
        }
    }

}
