using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using InteropObjectRef = Radicle.Interop.PapyrusObjectRef;
using InteropOwner = Radicle.Interop.PapyrusOwner;
using InteropStruct = Radicle.Interop.PapyrusStructValue;
using RNative = Radicle.Interop.Native;
using StageInput = Radicle.Interop.QuestStageInput;
using StageSet = Radicle.Interop.QuestStageSet;

namespace OpenCommonwealth.Services.Papyrus.Host;
public sealed record StartupStageIdentification(IReadOnlyDictionary<string, int> Stages, int Unresolved, int Refused, string Report);

public static class RadicleStartupStages
{
    public static StartupStageIdentification Identify(IEnumerable<QuestStartupInput> quests)
    {
        var sets = quests.Where(input => input.Stages is not null)
            .Select(input => new StageSet(input.Quest, input.Stages!
                .Select(stage => new StageInput(stage.Index, stage.IsStartup, stage.Fragments)).ToArray())).ToArray();
        if (sets.Length == 0) return new StartupStageIdentification(new Dictionary<string, int>(), 0, 0, string.Empty);
        var report = Radicle.Interop.PapyrusQuestLifecycle.IdentifyStartupStages(sets);
        var identified = report.Outcomes
            .Where(outcome => outcome.State == Radicle.Interop.StartupStageState.Identified && outcome.Stage is not null)
            .ToDictionary(outcome => outcome.Quest, outcome => outcome.Stage!.Value, StringComparer.Ordinal);
        return new StartupStageIdentification(identified, report.Unresolved, report.Refused, report.Report);
    }
}

public sealed class RadicleValueAdapter
{
    private readonly HostObjectTable _table;

    public IHostTypeMetadata? TypeMetadata { get; set; }

    public RadicleValueAdapter(HostObjectTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        _table = table;
    }

    public object? ToRadicle(PapyrusValue value) => ToRadicle(value, null);

    private static readonly IReadOnlyDictionary<PapyrusValueKind, Func<RadicleValueAdapter, PapyrusValue, string?, object?>> ValueWriters =
        new Dictionary<PapyrusValueKind, Func<RadicleValueAdapter, PapyrusValue, string?, object?>>
        {
            [PapyrusValueKind.None] = (_, _, _) => null,
            [PapyrusValueKind.Int] = (_, value, _) => ToInt(value.Integer),
            [PapyrusValueKind.Float] = (_, value, _) => (float)value.Real,
            [PapyrusValueKind.Bool] = (_, value, _) => value.Flag,
            [PapyrusValueKind.String] = (_, value, _) => value.Text ?? "",
            [PapyrusValueKind.Object] = (adapter, value, type) => adapter._table.Describe(value.Reference, type),
            [PapyrusValueKind.Array] = (adapter, value, type) => adapter.WriteArray(value, type),
            [PapyrusValueKind.Struct] = (adapter, value, type) => adapter.WriteStruct(value, type),
        };

    public object? ToRadicle(PapyrusValue value, string? objectType) =>
        ValueWriters.TryGetValue(value.Kind, out var write)
            ? write(this, value, objectType)
            : throw new NotSupportedException($"Papyrus value kind {value.Kind} has no Radicle form.");

    private object WriteArray(PapyrusValue value, string? objectType)
    {
        var elementType = objectType is { } arrayType && arrayType.EndsWith("[]", StringComparison.Ordinal)
            ? arrayType[..^2] : null;
        var structElement = elementType is not null && elementType.Contains('#') ? elementType : null;
        return (value.Elements ?? Array.Empty<PapyrusValue>())
            .Select(element => ToRadicle(element, element.Kind switch
            {
                PapyrusValueKind.Struct => structElement,
                PapyrusValueKind.Object when element.Reference is EngineObjectReference engine =>
                    engine.ScriptType ?? (structElement is null ? elementType : null),
                _ => null,
            })).ToList();
    }

    private object WriteStruct(PapyrusValue value, string? objectType)
    {
        var members = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (objectType is not null && TypeMetadata?.StructDefaults(objectType) is { } declared)
            foreach (var (name, initial) in declared) members[name] = initial;
        foreach (var member in value.Members ?? new Dictionary<string, PapyrusValue>())
            members[member.Key] = ToRadicle(member.Value, objectType is null ? null : TypeMetadata?.StructMemberType(objectType, member.Key));
        return new InteropStruct(objectType ?? "", members);
    }

    public PapyrusValue FromRadicle(object? value)
    {
        if (value is null) return PapyrusValue.None;
        if (value is int number) return PapyrusValue.FromInt(number);
        if (value is float real) return PapyrusValue.FromFloat(real);
        if (value is bool flag) return PapyrusValue.FromBool(flag);
        if (value is string text) return PapyrusValue.FromString(text);
        if (value is InteropObjectRef reference) return PapyrusValue.FromObject(_table.Resolve(reference));
        if (value is InteropStruct structure) return ReadStruct(structure);
        if (value is IReadOnlyList<object?> items) return PapyrusValue.FromArray(items.Select(FromRadicle).ToList());
        throw new NotSupportedException($"Radicle value type {value.GetType().Name} has no Papyrus form.");
    }

    private PapyrusValue ReadStruct(InteropStruct structure)
    {
        var members = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in structure.Members)
            members[pair.Key] = FromRadicle(pair.Value);
        return PapyrusValue.FromStruct(members);
    }

    public static InteropOwner OwnerMap(PapyrusOwnerId id) =>
        new((RNative.PapyrusOwnerKind)(int)id.Kind, id.BaseFormKey, id.Discriminator);

    private static readonly IReadOnlyDictionary<RNative.PapyrusStatus, VmStopReason> StatusReasons =
        new Dictionary<RNative.PapyrusStatus, VmStopReason>
        {
            [RNative.PapyrusStatus.Ok] = VmStopReason.Completed,
            [RNative.PapyrusStatus.InstructionBudgetExceeded] = VmStopReason.BudgetExhausted,
            [RNative.PapyrusStatus.Paused] = VmStopReason.Paused,
            [RNative.PapyrusStatus.Latent] = VmStopReason.Waiting,
            [RNative.PapyrusStatus.GateRefused] = VmStopReason.GateStopped,
            [RNative.PapyrusStatus.CallDepthExceeded] = VmStopReason.FrameDepthExceeded,
            [RNative.PapyrusStatus.HostError] = VmStopReason.NativeFailed,
        };

    public static VmResult StatusMap(RNative.PapyrusStatus status, long instructions)
    {
        var reason = StatusReasons.TryGetValue(status, out var mapped) ? mapped : VmStopReason.ModelError;
        return new VmResult(reason, PapyrusValue.None, status.ToString(), null, checked((int)instructions));
    }

    private static int ToInt(long number) => unchecked((int)number);
}

