using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed class PapyrusWorkshopHost(Node hostNode) : IWorkshopNativeHost
{
    public string? WorkshopKey(string refKey) =>
        hostNode.IsInsideTree() && PapyrusReferenceQueryHost.FindContainer(hostNode.GetTree(), refKey) is { } bench && WorkshopBenches.Is(bench)
            ? bench.GetMeta("fo4_form_key").AsString() : null;

    public IReadOnlyList<string> ObjectsOwnedBy(string workshopKey, string actorKey)
    {
        if (!hostNode.IsInsideTree() || PapyrusReferenceQueryHost.FindContainer(hostNode.GetTree(), workshopKey) is not { } bench)
            throw new InvalidOperationException($"the workshop {workshopKey} is not in the loaded scene");
        using var hold = new RecordReadScope();
        var sources = UiRecordSources.Current() ?? throw new InvalidOperationException("the record sources are not loaded");
        return SettlerAssignments.Current.OwnedBy(WorkshopSettlers.ObjectsIn(bench, WorkshopBenches.AreaOf(bench), sources.Records),
            owner => SceneActorLookup.SameForm(owner, actorKey));
    }

    public IReadOnlyDictionary<string, int>? ComponentYield(string itemKey)
    {
        using var hold = new RecordReadScope();
        var sources = UiRecordSources.Current() ?? throw new InvalidOperationException("the record sources are not loaded");
        return ScrapYield.PerComponent(sources.Records, itemKey);
    }

    internal static InventoryItemEntry? InventoryItemInfo(string key)
    {
        using var hold = new RecordReadScope();
        var item = UiRecordSources.Current()?.Items.Find(key);
        return item is null ? null : new InventoryItemEntry(key, item.Name, 0, item.CarryWeight ?? 0,
            item.Value ?? 0, false, false, false);
    }
}
