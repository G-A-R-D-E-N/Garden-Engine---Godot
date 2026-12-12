namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

public interface IQuestRecordSource
{
    bool TryHasObjective(string quest, int objective, out bool has);
    bool TryOwningQuest(string package, out string? quest);
}

public sealed class QuestRecordNatives(IScriptHost host, EvidenceGate gate, IQuestRecordSource records)
{
    public const string SystemKey = "system.quest_records";

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the quest, location and package records of the load order",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(Family("Quest", "HasObjective"), HasObjective),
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
