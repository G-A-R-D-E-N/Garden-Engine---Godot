using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Workshop;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopPowerNatives(WorkshopNativeContext ctx)
{
    public void Bind()
    {
        ctx.Reg("ObjectReference", "IsPowered", (r, _) => PapyrusValue.FromBool(WorkshopPowerGrid.Current.IsPowered(ctx.Self(r))));
        ctx.Reg("ObjectReference", "HasSharedPowerGrid", (r, a) => PapyrusValue.FromBool(SharesGrid(r, a)));
        ctx.Reg("ObjectReference", "StartWorkshop", (r, a) => Done(() => Start(ctx.Self(r), Flag(a, 0, true))));
    }

    private bool SharesGrid(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count == 0 || arguments[0].Kind != PapyrusValueKind.Object) return false;
        return WorkshopPowerGrid.Current.HasSharedPowerGrid(
            ctx.Self(receiver),
            NativeReferenceKeys.RefKey(arguments[0], ctx.Owners.ResolveAlias));
    }

    private void Start(string workshop, bool start)
    {
        var bench = ctx.HostNode.IsInsideTree() ? PapyrusReferenceQueryHost.FindContainer(ctx.HostNode.GetTree(), workshop) : null;
        if (bench is null || !WorkshopBenches.Is(bench))
            throw Refused("ObjectReference.StartWorkshop", $"the workshop {workshop} is not in the loaded scene");
        BuiltObjectScripts.WorkshopMode(bench, start);
    }
}
