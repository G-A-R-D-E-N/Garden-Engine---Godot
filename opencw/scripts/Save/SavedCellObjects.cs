using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class SavedCellObjects
{
    public static void RestoreCell(Node cellRoot)
    {
        SavedCellInteraction.Apply(cellRoot);
        MovedReferenceNodes.Apply(cellRoot);
        ReferenceEnable.Register(cellRoot);
        RestoreSpawners(cellRoot, rebuild: false);
    }

    public static void RestoreCells(IReadOnlyList<Node> cells)
    {
        foreach (var cell in cells)
        {
            SavedCellInteraction.Apply(cell);
            MovedReferenceNodes.Apply(cell);
            RestoreSpawners(cell, rebuild: true);
        }
    }

    private static void RestoreSpawners(Node cellRoot, bool rebuild)
    {
        BuiltObjectSpawner.RestoreBuilt(cellRoot, rebuild);
        DroppedRefSpawner.Restore(cellRoot, rebuild);
    }
}

internal static class SavedCellInteraction
{
    public static void Apply(Node node)
    {
        var ledger = ContainerLedger.Current;
        foreach (var child in node.GetChildren())
        {
            if (child is Node3D holder && TryGetFormKey(holder, out var key))
            {
                ApplyHolderState(holder, ledger, key);
            }
            Apply(child);
        }
    }

    private static bool TryGetFormKey(Node3D holder, out string key)
    {
        if (holder.HasMeta(DoorToggle.FormKeyMeta))
        {
            var value = holder.GetMeta(DoorToggle.FormKeyMeta).AsString();
            if (value.Length > 0)
            {
                key = value;
                return true;
            }
        }
        key = string.Empty;
        return false;
    }

    private static void ApplyHolderState(Node3D holder, ContainerLedger ledger, string key)
    {
        var gone = ledger.IsTaken(key) || ledger.Wearers.IsTakenFrom(key, ActorRegistry.PlayerKey);
        TakenReference.SetTaken(holder, gone);
        if (gone)
        {
            return;
        }
        var door = DoorInteraction.IsDoor(holder);
        if (!door && !holder.IsInGroup("containers"))
        {
            return;
        }
        var opened = ledger.IsOpened(key);
        holder.SetMeta(DoorToggle.OpenMeta, opened);
        if (door)
        {
            DoorToggle.Restore(holder, opened);
            NavService.NotifyDoorStateChanged(holder, opened);
        }
    }
}
