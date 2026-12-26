using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopLocationNatives(WorkshopNativeContext ctx, LocationRefTypeOverlay refTypes)
{
    public void Bind()
    {
        ctx.Reg("Location", "AddLinkedLocation", (r, a) => Linked(r, a, add: true));
        ctx.Reg("Location", "RemoveLinkedLocation", (r, a) => Linked(r, a, add: false));
        ctx.Reg("Location", "GetAllLinkedLocations", (r, a) => PapyrusValue.FromArray(
            NativeWorldState.Current.LinkedOf(LocationKey(r), OptionalForm(a, 0, "keyword") ?? "").Select(key => Form(key, "Location")).ToArray()));
        ctx.Reg("Location", "GetRefTypeAliveCount", (r, a) => PapyrusValue.FromInt(AliveCount(r, a)));
        ctx.Reg("Location", "GetRefTypeDeadCount", (r, a) => PapyrusValue.FromInt(DeadCount(r, a)));
        ctx.Reg("Location", "HasRefType", (r, a) => PapyrusValue.FromBool(HasRefType(r, a)));
        ctx.Reg("Location", "HasCommonParent", (r, a) => PapyrusValue.FromBool(HasCommonParent(LocationKey(r), a)));
        ctx.Reg("Location", "IsChild", (r, a) => PapyrusValue.FromBool(IsChild(LocationKey(r), a)));
        ctx.Reg("Location", "Reset", (r, _) => Done(() => ResetLocation(LocationKey(r))));
        ctx.Reg("Location", "IsCleared", (r, _) => PapyrusValue.FromBool(NativeWorldState.Current.IsCleared(LocationKey(r))));
        ctx.Reg("Location", "SetCleared", (r, a) => Done(() => SetCleared(LocationKey(r), Flag(a, 0, true))));
        ctx.Reg("Location", "IsLoaded", (r, _) => PapyrusValue.FromBool(IsLoaded(LocationKey(r))));
        ctx.Reg("Cell", "Reset", (r, _) => Done(() => ResetCell(LocationKey(r))));
        ctx.Reg("Cell", "SetPublic", (r, a) => Done(() => NativeWorldState.Current.SetCellPublic(LocationKey(r), Flag(a, 0, true))));
    }

    private void SetCleared(string location, bool cleared)
    {
        var was = NativeWorldState.Current.IsCleared(location);
        NativeWorldState.Current.SetCleared(location, cleared);
        if (cleared && !was) ScriptRuntimeAccess.Of(ctx.HostNode)?.Session?.AnnounceRemote("OnLocationCleared", PapyrusOwnerId.ForForm(location));
    }

    private static PapyrusValue Linked(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool add)
    {
        var location = LocationKey(receiver);
        var keyword = OptionalForm(arguments, 1, "keyword") ?? "";
        if (OptionalForm(arguments, 0, "linked location") is not { } target) return PapyrusValue.None;
        if (add) NativeWorldState.Current.AddLinked(location, keyword, target);
        else NativeWorldState.Current.RemoveLinked(location, keyword, target);
        return PapyrusValue.None;
    }

    private int AliveCount(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        CountRefs(LocationKey(receiver), OptionalForm(arguments, 0, "location reference type") ?? throw Refused("Location.GetRefTypeAliveCount", "the reference type is none", RefusalReason.InvalidArgument), deadOnly: false);

    private int DeadCount(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        CountRefs(LocationKey(receiver), OptionalForm(arguments, 0, "location reference type") ?? throw Refused("Location.GetRefTypeDeadCount", "the reference type is none", RefusalReason.InvalidArgument), deadOnly: true);

    private bool HasRefType(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refType = OptionalForm(arguments, 0, "location reference type");
        if (refType is null) return false;
        var location = LocationKey(receiver);
        if (refTypes.RefsOf(location, refType).Count > 0) return true;
        if (ctx.HostNode.IsInsideTree() && WorkshopLocationRefs.Placed(ctx.HostNode.GetTree().Root, location, refType).Count > 0) return true;
        return GameLoader.TryParseKey(location, out var locKey)
            && GameLoader.TryParseKey(refType, out var rtKey)
            && PlayRecordAccess.TryReadActiveRecords(records =>
                records.Winner(locKey) is { } rec && records.Environment.LocationRefTypes(rec).SpecialRefs.Any(e => e.RefType == rtKey),
                out var found) && found;
    }

    private int CountRefs(string location, string refType, bool deadOnly)
    {
        IReadOnlyList<string> placed = ctx.HostNode.IsInsideTree() ? WorkshopLocationRefs.Placed(ctx.HostNode.GetTree().Root, location, refType) : Array.Empty<string>();
        return refTypes.RefsOf(location, refType).Concat(placed.Where(key => !refTypes.Overrides(key, location))).Distinct(StringComparer.OrdinalIgnoreCase)
            .Count(key =>
            {
                bool dead = ctx.Services.ActorState.TryGetActorDead(key, out var d) && d;
                return deadOnly ? dead : !dead;
            });
    }

    private static bool HasCommonParent(string location, IReadOnlyList<PapyrusValue> arguments)
    {
        var other = OptionalForm(arguments, 0, "other location");
        var filterKeyword = OptionalForm(arguments, 1, "keyword filter");
        if (other is null) return false;
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
            var ancestorsA = LocationAncestors(reader, location);
            var ancestorsB = LocationAncestors(reader, other);
            foreach (var ancestor in ancestorsA)
            {
                if (!ancestorsB.Contains(ancestor)) continue;
                if (filterKeyword is null || reader.KeywordsOf(ancestor)?.Contains(filterKeyword, StringComparer.OrdinalIgnoreCase) == true)
                    return true;
            }
            return false;
        }, out var result) && result;
    }

    private static bool IsChild(string location, IReadOnlyList<PapyrusValue> arguments)
    {
        var other = OptionalForm(arguments, 0, "parent location");
        if (other is null || SceneActorLookup.SameForm(location, other)) return false;
        return IsInLocationHierarchy(location, other);
    }

    private static HashSet<string> LocationAncestors(OpenCommonwealth.Services.Ui.Records.RadicleRecordReader reader, string location)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var at = reader.ParentLocation(location); at is { Length: > 0 } && set.Add(at); at = reader.ParentLocation(at)) { }
        return set;
    }

    internal static bool IsInLocationHierarchy(string startLocation, string targetLocation)
    {
        if (SceneActorLookup.SameForm(startLocation, targetLocation)) return true;
        return PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var at = startLocation; at is { Length: > 0 } && seen.Add(at); at = reader.ParentLocation(at))
                if (SceneActorLookup.SameForm(at, targetLocation)) return true;
            return false;
        }, out var matched) && matched;
    }

    private void ResetLocation(string location)
    {
        NativeWorldState.Current.SetCleared(location, false);
        if (!ctx.HostNode.IsInsideTree()) return;
        foreach (var cell in LoadedCellsWithNodes(ctx.HostNode.GetTree().Root))
        {
            if (PlayerCellLocation.LocationOf(cell.Key) is { Length: > 0 } loc && IsInLocationHierarchy(loc, location))
                CellObjectReset.Run(AutosaveCellResetHost.Service, cell.Node, cell.Key);
        }
    }

    private void ResetCell(string cellKey)
    {
        if (ctx.HostNode.IsInsideTree())
        {
            foreach (var cell in LoadedCellsWithNodes(ctx.HostNode.GetTree().Root))
            {
                if (SceneActorLookup.SameForm(cell.Key, cellKey))
                {
                    CellObjectReset.Run(AutosaveCellResetHost.Service, cell.Node, cell.Key);
                    return;
                }
            }
        }
        AutosaveCellResetHost.Service.ResetCellObjects(cellKey, OpenCommonwealth.Services.Ui.Trade.ContainerLedger.Current);
    }

    private bool IsLoaded(string location)
    {
        var cells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ctx.HostNode.IsInsideTree()) CollectCells(ctx.HostNode.GetTree().Root, cells);
        if (PlayTravelHost.CurrentInteriorCell is { Length: > 0 } interior) cells.Add(interior);
        return cells.Any(cell => PlayerCellLocation.LocationOf(cell) is { Length: > 0 } found && IsInLocationHierarchy(found, location));
    }

    private static List<(string Key, Node Node)> LoadedCellsWithNodes(Node root)
    {
        var list = new List<(string, Node)>();
        CollectCellNodes(root, list);
        return list;
    }

    private static void CollectCellNodes(Node node, List<(string Key, Node Node)> list)
    {
        if (node is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            list.Add((cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), cell));
            return;
        }
        foreach (var child in node.GetChildren()) CollectCellNodes(child, list);
    }

    private static void CollectCells(Node node, HashSet<string> cells)
    {
        if (node is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            cells.Add(cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString());
            return;
        }
        foreach (var child in node.GetChildren()) CollectCells(child, cells);
    }
}
