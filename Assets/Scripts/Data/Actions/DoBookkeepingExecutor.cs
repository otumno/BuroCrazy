// Assets/Scripts/Data/Actions/DoBookkeepingExecutor.cs
using UnityEngine;
using System.Collections;
using Managers;

public class DoBookkeepingExecutor : ActionExecutor
{
    public override bool IsInterruptible => true;
    private ClerkController bookkeeper;
    private bool bonusApplied;

    protected override IEnumerator ActionRoutine()
    {
        bookkeeper = staff as ClerkController;
        // Используем стол бухгалтера из реестра
        var bookkeepingDesk = bookkeeper?.assignedWorkstation;
        
        if (bookkeeper == null || bookkeepingDesk == null || bookkeepingDesk.clerkStandPoint == null ||
            !actionData.AreConditionsMet(staff))
        {
            FinishAction(false); 
            yield break; 
        }

        // Идем к столу
        yield return bookkeeper.MoveToTarget(bookkeepingDesk.clerkStandPoint.position, ClerkController.ClerkState.Working.ToString());
        if (Vector2.Distance(bookkeeper.transform.position, bookkeepingDesk.clerkStandPoint.position) > 1f)
        { FinishAction(false); yield break; }
        
        bookkeeper.IsDoingBooks = true;
        ClientSpawner.AssignServiceProviderToDesk(bookkeeper, bookkeepingDesk);
        bookkeeper.SetState(ClerkController.ClerkState.Working);
        bookkeeper.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.accounts.taxes"), 4f, Color.gray);
        
        // Включаем бонус!
        // Чем выше навык PaperworkMastery, тем больше бонус (от 5% до 15%)
        float bonus = 0.05f + (bookkeeper.skills.paperworkMastery * 0.1f);
        if (PlayerWallet.Instance != null)
        {
            PlayerWallet.Instance.SetBookkeeperBonus(this, bonus);
            bonusApplied = true;
        }

        while (bookkeeper.assignedWorkstation == bookkeepingDesk && actionData.AreConditionsMet(staff))
        {
            // Каждые 5 секунд обновляем/проверяем
            if (bookkeepingDesk.deskId == 4 && bookkeepingDesk.IsClientPhysicallyReady)
            {
                var client = bookkeepingDesk.CurrentClient;
                if (client != null && client.billToPay > 0 && TryBeginClientService(client))
                {
                    int bill = client.billToPay;
                    bookkeeper.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.cashier.payment_due", bill), 2f, Color.white);
                    yield return WaitForClientService(client, 2f);
                    if (!CanServeAtWorkstation(client) || !IsAtWorkstation || client.billToPay != bill ||
                        PlayerWallet.Instance == null) { FinishAction(false); yield break; }

                    client.billToPay = 0;
                    PlayerWallet.Instance.AddMoney(bill, UI.GameText.Get("ledger.service_payment", client.name), IncomeType.Official);
                    if (client.paymentSound != null) AudioSource.PlayClipAtPoint(client.paymentSound, transform.position);
                    client.isLeavingSuccessfully = true;
                    client.reasonForLeaving = ClientPathfinding.LeaveReason.Processed;
                    client.stateMachine.SetGoal(ClientSpawner.Instance.exitWaypoint);
                    client.stateMachine.SetState(ClientState.Leaving);
                    FinishAction(true);
                    yield break;
                }
            }
            float nextLedgerCheck = Time.time + 5f;
            while (Time.time < nextLedgerCheck && bookkeepingDesk != null &&
                   !(bookkeepingDesk.deskId == 4 && bookkeepingDesk.IsClientPhysicallyReady))
                yield return new WaitForSeconds(.25f);
            if (bookkeepingDesk == null) break;
            if (bookkeepingDesk.deskId == 4 && bookkeepingDesk.IsClientPhysicallyReady)
            {
                yield return null;
                continue;
            }
            
            if (bookkeeper.assignedWorkstation != bookkeepingDesk || !actionData.AreConditionsMet(staff)) break;
            // Маленький шанс найти "заначку"
            if (Random.value < 0.05f)
            {
                int foundMoney = Random.Range(10, 50);
                PlayerWallet.Instance?.AddMoney(foundMoney, UI.GameText.Get("ledger.accountant_find"), IncomeType.Shadow);
                bookkeeper.thoughtBubble?.ShowPriorityMessage(UI.GameText.Get("staff.accounts.extra"), 2f, Color.green);
            }
        }
        FinishAction(true);
    }

    protected override void OnResourcesReleased()
    {
        // Когда действие прерывается (например, пошел спать или принесли папку), 
        // ВЫКЛЮЧАЕМ бонус
        var desk = bookkeeper?.assignedWorkstation;
        if (desk != null && desk.deskId == 4 && desk.CurrentClient != null)
            desk.CurrentClient.stateMachine?.CancelServiceCall(bookkeeper);
        if (bonusApplied && PlayerWallet.Instance != null)
        {
            PlayerWallet.Instance.SetBookkeeperBonus(this, 0f);
        }
        bonusApplied = false;

        if (bookkeeper != null)
        {
            bookkeeper.IsDoingBooks = false;
        }
    }
}
