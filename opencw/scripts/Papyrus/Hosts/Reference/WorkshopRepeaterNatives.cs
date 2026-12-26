using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Vm;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopRepeaterNatives(WorkshopNativeContext ctx)
{
    public void Bind() =>
        ctx.Reg("ObjectReference", "MakeTransmitterRepeater", (r, a) => Done(() => MakeRepeater(ctx.Self(r), a)));

    private void MakeRepeater(string repeater, IReadOnlyList<PapyrusValue> arguments)
    {
        var state = NativeWorldState.Current.Workshop;
        if (arguments.Count == 0 || arguments[0].Kind != PapyrusValueKind.Object)
        {
            state.SetRepeater(repeater, null);
            return;
        }
        var transmitter = ctx.Self(arguments[0]);
        var inner = Number(arguments, 1, 0);
        var outer = Number(arguments, 2, 0);
        if (!double.IsFinite(inner) || !double.IsFinite(outer) || Math.Min(inner, outer) < 0)
            throw Refused("ObjectReference.MakeTransmitterRepeater", "the repeater radii are not finite and non-negative", RefusalReason.InvalidArgument);
        state.SetRepeater(repeater, new RepeaterEntry(transmitter, inner, outer, Flag(arguments, 3, false)));
    }
}
