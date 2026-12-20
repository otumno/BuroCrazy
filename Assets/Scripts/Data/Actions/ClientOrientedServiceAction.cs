using UnityEngine;
using System.Linq;
using Managers;

[CreateAssetMenu(fileName = "Action_ClientOrientedService", menuName = "Bureau/Actions/ClientOrientedService")]
public class ClientOrientedServiceAction : StaffAction
{
    public override bool AreConditionsMet(StaffController staff)
    {
        if (!(staff is ClerkController clerk) || clerk.assignedWorkstation == null ||
            clerk.IsOnBreak() || clerk.GetCurrentState() != ClerkController.ClerkState.Working)
        {
            return false;
        }

        var zone = clerk.assignedWorkstation.GetComponentInParent<LimitedCapacityZone>();
        if (zone == null) return false;

        ClientPathfinding client = zone.GetOccupyingClients().FirstOrDefault();
        return client != null;
    }

    public override System.Type GetExecutorType()
    {
        return typeof(ClientOrientedServiceExecutor);
    }
}
