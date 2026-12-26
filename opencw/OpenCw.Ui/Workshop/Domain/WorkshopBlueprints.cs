namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Linq;

public static class WorkshopSettlementTools
{
    public static int AutoAssignIdleSettlers(ISettlementProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var assigned = 0;
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var settler in provider.Settlers)
        {
            if (!settler.CanCommand || settler.Job != SettlerJob.Unassigned || !string.IsNullOrWhiteSpace(settler.WorkObject))
                continue;
            var target = provider.ListJobTargets(settler.Id)
                .Where(t => string.IsNullOrWhiteSpace(t.TakenBy) && !claimed.Contains(t.ObjectId))
                .OrderByDescending(t => t.NeedsWorker)
                .FirstOrDefault();
            if (target is null)
                continue;
            if (provider.AssignJob(settler.Id, target.ObjectId).Ok)
            {
                claimed.Add(target.ObjectId);
                assigned++;
            }
        }
        return assigned;
    }
}
}
