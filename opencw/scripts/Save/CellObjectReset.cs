using Godot;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Simulation;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class CellObjectReset
{
    // Constraint: must run before the container pass, which drops the saved inventory SendsReset asks about.
    public static void Run(IAutosaveCellResetService service, Node cellRoot, string cellKey)
    {
        var ledger = ContainerLedger.Current;
        foreach (var node in cellRoot.FindChildren("*", "", true, false))
        {
            if (!node.HasMeta(ScriptAttachments.MetadataKey) || !node.HasMeta(DoorToggle.FormKeyMeta)) continue;
            var key = node.GetMeta(DoorToggle.FormKeyMeta).AsString();
            if (service.SendsReset(key, ledger.Find(key) is not null)) PapyrusCellHost.MarkReset(cellRoot, node);
        }
        var resetTokens = service.ResetCellObjects(cellKey, ledger);
        if (resetTokens.Count > 0)
        {
            PlayerThrowables.RemoveLiveMinesByTokens(resetTokens);
            SavedCellInteraction.Apply(cellRoot);
            MovedReferenceNodes.Apply(cellRoot);
        }
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(cellRoot)) PapyrusRuntime.Of(cellRoot)?.CellHost.DeliverResets(cellRoot);
        }).CallDeferred();
    }
}
