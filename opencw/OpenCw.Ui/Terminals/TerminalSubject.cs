using System;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Records;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Ui.Terminals;

public interface ITerminalSubject
{
    double? Value(RecordCondition condition);
}

public interface ITerminalSubjectState
{
    bool? IsLocked(string refKey) => null;
    int? OpenState(string refKey) => null;
    bool? IsPowered(string refKey) => null;
    bool? IsDestroyed(string refKey) => null;
    bool? IsDead(string refKey) => null;
}

public sealed class TerminalSubject(IRecordReader records, string refKey, string terminalKey, KeywordOverlay? keywords = null, IActorStateService? actors = null, IScriptHost? scripts = null, ITerminalSubjectState? state = null)
    : ITerminalSubject, IConditionFacts
{
    private static readonly ushort? GetLockedId = RadicleConditionIds.Id("GetLocked");
    private static readonly ushort? GetOpenStateId = RadicleConditionIds.Id("GetOpenState");
    private static readonly ushort? IsPoweredId = RadicleConditionIds.Id("IsPowered");
    private static readonly ushort? GetDestroyedId = RadicleConditionIds.Id("GetDestroyed");

    public bool? IsDead => state?.IsDead(refKey);
    public double? Value(RecordCondition condition)
    {
        var function = condition.Row.Function;
        if (function == RadicleConditionIds.Id("GetVMScriptVariable"))
            return condition.Row.Parameter2String is { Length: > 0 } name && records.ResolveFormId(terminalKey, unchecked((uint)condition.Row.Param1)) is { } owner
                ? QuestScriptVariables.OnReference(scripts, owner, name)
                : null;
        if (function == RadicleConditionIds.Id("GetIsReference"))
            return condition.Param1 is { } other ? (Same(RecordKey.Format(other), refKey) ? 1 : 0) : null;
        if (state is not null)
        {
            if (GetLockedId is { } lockedId && function == lockedId)
                return state.IsLocked(refKey) is { } locked ? (locked ? 1.0 : 0.0) : null;
            if (GetOpenStateId is { } openId && function == openId)
                return state.OpenState(refKey);
            if (IsPoweredId is { } poweredId && function == poweredId)
                return state.IsPowered(refKey) is { } powered ? (powered ? 1.0 : 0.0) : null;
            if (GetDestroyedId is { } destroyedId && function == destroyedId)
                return state.IsDestroyed(refKey) is { } destroyed ? (destroyed ? 1.0 : 0.0) : null;
        }
        return ConditionFunctionProvider.Value(condition.Row, condition.Param1, this);
    }

    public bool? IsId(FormKey form) =>
        records.PlacedBase(refKey) is { } own ? Same(own, RecordKey.Format(form)) : null;

    public bool? HasKeyword(FormKey keyword)
    {
        var key = RecordKey.Format(keyword);
        if (keywords?.Changed(refKey, key) is { } changed) return changed;
        if (records.PlacedBase(refKey) is not { } own) return null;
        var failures = records.FailureCount;
        var held = records.FormLinks(own, "KWDA");
        return records.FailureCount == failures ? held.Contains(key, StringComparer.OrdinalIgnoreCase) : null;
    }

    public double? ActorValue(FormKey actorValue) =>
        actors?.TryGetActorValue(refKey, RecordKey.Format(actorValue), out var entry) == true ? entry.CurrentValue : null;

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
