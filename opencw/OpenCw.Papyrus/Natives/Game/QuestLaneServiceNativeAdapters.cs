using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class QuestLaneServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Quest", "HasObjective"),
        new("Location", "IsChild"),
        new("Package", "GetOwningQuest"),
    };

    [PapyrusNative("Quest", "HasObjective")]
    public static bool HasObjective(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int objective) =>
        quests.QuestHasObjective(ObjectKey(receiver), objective);

    [PapyrusNative("Location", "IsChild")]
    public static bool IsChild(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue location)
    {
        var parent = ObjectKey(receiver);
        return location.Kind == EngineValueKind.Reference && quests.IsChildLocation(parent, ObjectKey(location));
    }

    [PapyrusNative("Package", "GetOwningQuest")]
    public static EngineRefHandle GetOwningQuest(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var package = ObjectKey(receiver);
        if (!quests.TryGetPackageOwningQuest(package, out var quest))
            throw new InvalidOperationException($"the owning quest of package {package} cannot be read from the records");
        return quest is null ? EngineRefHandle.Empty : NativeReferenceKeys.Handle(new EngineObjectReference(quest) { ScriptType = "Quest" });
    }

    private static string ObjectKey(EngineValue value) =>
        value.Kind == EngineValueKind.Reference && value.Reference.IsValid
            ? value.Reference.RefKey
            : value.Kind == EngineValueKind.Reference && value.Reference.OwnerKind is { } kind
                ? throw new InvalidOperationException($"the receiver owner kind {kind} has no reference key")
                : throw new InvalidOperationException("the receiver is not an object reference");
}
