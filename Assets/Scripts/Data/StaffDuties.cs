using System.Collections.Generic;
using System.Linq;
using Role = StaffController.Role;

public static class StaffDuties
{
    // The same action can be a primary job for one role and optional for another.
    public static bool IsRequired(Role role, StaffAction action) => role switch
    {
        Role.Registrar => action is Action_ServiceAtRegistration,
        Role.Cashier => action is Action_ServiceAtCashier,
        Role.Accountant => action is DoBookkeepingAction,
        Role.Clerk => action is ProcessDocumentCat1Action or ProcessDocumentCat2Action,
        // A registrar can be waiting at the archive until this request is fulfilled.
        Role.Archivist => action is ArchiveDocumentAction or RetrieveDocumentAction,
        Role.Guard => action is CalmDownViolatorAction,
        Role.Janitor => action is CleanDirtAction or CleanTrashAction,
        Role.Intern => action is HandleSituationAction,
        _ => false
    };

    public static IEnumerable<(StaffAction action, int level)> Options(RankData rank, List<RankData> ranks)
    {
        if (rank == null) yield break;
        var seen = new HashSet<StaffAction>();
        foreach (var source in (ranks ?? new List<RankData>()).Append(rank)
                     .Where(r => r != null && r.associatedRole == rank.associatedRole)
                     .OrderBy(r => r.rankLevel))
        {
            if (source.unlockedActions == null) continue;
            foreach (var action in source.unlockedActions)
                if (action != null && action.category == ActionCategory.Tactic && seen.Add(action))
                    yield return (action, source.rankLevel);
        }
    }

    public static List<StaffAction> Select(RankData rank, List<RankData> ranks, IEnumerable<StaffAction> requested)
    {
        if (rank == null) return new List<StaffAction>();
        var allowed = Options(rank, ranks).Where(o => o.level <= rank.rankLevel).Select(o => o.action).ToList();
        var result = allowed.Where(a => IsRequired(rank.associatedRole, a)).ToList();
        // Only a new hire gets defaults. An empty saved selection is intentional.
        result.AddRange((requested ?? allowed).Where(a => allowed.Contains(a) && !IsRequired(rank.associatedRole, a))
            .Distinct().Take(rank.maxActions));
        return result;
    }
}
