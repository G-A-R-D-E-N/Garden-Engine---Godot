namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

public interface IQuestRecordSource
{
    bool TryHasObjective(string quest, int objective, out bool has);
    bool TryParentLocation(string location, out string? parent);
    bool TryOwningQuest(string package, out string? quest);
}

public sealed class QuestRecordNatives(IScriptHost host, EvidenceGate gate, IQuestRecordSource records)
{
    public const string SystemKey = "system.quest_records";
    public const int MaxParentDepth = 64;

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the quest, location and package records of the load order",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(Family("Quest", "HasObjective"), HasObjective),
        new NativeBinding.Native(Family("Location", "IsChild"), IsChild),
        new NativeBinding.Native(Family("Package", "GetOwningQuest"), GetOwningQuest));

    private static GameplayNativeFamily Family(string script, string name) => NativeBinding.Family("quest-records", SystemKey, script, name);

    private PapyrusValue HasObjective(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("Quest.HasObjective takes one integer objective index");
        return PapyrusValue.FromBool(ReadHasObjective(records, NativeReferenceKeys.ObjectKey(receiver), arguments[0].Integer));
    }

    internal static bool ReadHasObjective(IQuestRecordSource records, string quest, long index)
    {
        var objective = (int)Math.Clamp(index, -1, int.MaxValue);
        if (!records.TryHasObjective(quest, objective, out var has))
            throw new InvalidOperationException($"the objectives of quest {quest} cannot be read from the records");
        return has;
    }

    private PapyrusValue IsChild(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("Location.IsChild takes one location");
        var parent = NativeReferenceKeys.ObjectKey(receiver);
        if (arguments[0].Kind == PapyrusValueKind.None || arguments[0].Kind == PapyrusValueKind.Object && arguments[0].Reference is null)
            return PapyrusValue.FromBool(false);
        return PapyrusValue.FromBool(ReadIsChild(records, parent, NativeReferenceKeys.ObjectKey(arguments[0])));
    }

    internal static bool ReadIsChild(IQuestRecordSource records, string parent, string current)
    {
        var seen = new HashSet<string>(FormKeyComparer.Instance) { current };
        for (var depth = 0; depth < MaxParentDepth; depth++)
        {
            if (!records.TryParentLocation(current, out var next))
                throw new InvalidOperationException($"the parent of location {current} cannot be read from the records");
            if (next is null) return false;
            if (FormKeyComparer.Instance.Equals(next, parent)) return true;
            if (!seen.Add(next)) throw new InvalidOperationException($"the parent chain of location {current} loops");
            current = next;
        }
        throw new InvalidOperationException($"the parent chain of location {current} is deeper than {MaxParentDepth}");
    }

    private PapyrusValue GetOwningQuest(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("Package.GetOwningQuest takes no arguments");
        var package = NativeReferenceKeys.ObjectKey(receiver);
        if (!records.TryOwningQuest(package, out var quest))
            throw new InvalidOperationException($"the owning quest of package {package} cannot be read from the records");
        return quest is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(quest) { ScriptType = "Quest" });
    }
}
}
