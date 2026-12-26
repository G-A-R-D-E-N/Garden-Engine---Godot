using System;

namespace OpenCommonwealth;

public static class SettlerAssignmentPolicy
{
    public static ActivePackage? Apply(ActivePackage? scheduled, string? workObject, string? bed, Func<string, bool> resolves)
    {
        if (scheduled?.Kind == PackageProcedureKind.Sleep && bed is not null && resolves(bed))
            return new ActivePackage("assigned-bed", PackageProcedureKind.Sleep, new PackageAnchor(RefKey: bed));
        if (workObject is not null && scheduled?.Kind is null or PackageProcedureKind.Sandbox or PackageProcedureKind.Wander or PackageProcedureKind.Stay && resolves(workObject))
            return new ActivePackage("assigned-work", PackageProcedureKind.Travel, new PackageAnchor(RefKey: workObject));
        return scheduled;
    }
}
