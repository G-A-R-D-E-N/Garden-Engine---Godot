using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.UI.Hud;
using System;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.UI.DevConsole;

internal sealed class GameConsoleWorld(Node owner) : IConsoleWorld
{
    private const float PickRange = 200f;

    public IEngineServices? Services => PapyrusRuntime.Find(owner)?.Session?.Services;

    public string PlayerKey => PlayerIdentity.PlayerRefKey;

    public string? Resolve(string name)
    {
        if (PapyrusRuntime.Find(owner)?.Session?.QuestStages.IsKnown(name) == true || RecordKey.TryParse(name, out _, out _)) return name;
        return UiRecordSources.Current()?.Records.FindEditorId(name);
    }

    public string Describe(string key) =>
        UiRecordSources.Current()?.Records.EditorId(key) is { Length: > 0 } editorId ? $"{editorId} ({key})" : key;

    public bool MoveTo(string mover, string target) =>
        PapyrusRuntime.Find(owner)?.References.MoveReference(mover, target, new double[3]) == true;

    public (bool Applied, string Message) CenterOnCell(string cell) =>
        MoveToEntry(cell, records => records.Environment.ResolveCell(cell));

    public (bool Applied, string Message) CenterOnExterior(string worldspace, int x, int y)
    {
        if (Resolve(worldspace) is not { } key || !GameLoader.TryParseKey(key, out var world)) return (false, $"Unknown worldspace: {worldspace}");
        if (LoadedWorldspace() is { } loaded && !string.Equals(loaded, RecordKey.FormatNonZero(key), StringComparison.OrdinalIgnoreCase))
            return (false, $"cow only moves inside the loaded worldspace ({Describe(loaded)}).");
        return MoveToEntry($"{worldspace} {x},{y}", records =>
            WorldspaceService.ExteriorGrid(records.Environment, world, WorldspaceService.EffectiveTopCellKeyFor(records.Environment, world, new RadicleRecordReader(records)))
                .TryGetValue((x, y), out var cell) ? cell : null);
    }

    public (bool Applied, string Message) ToggleGodMode()
    {
        PlayerHealth.GodMode = !PlayerHealth.GodMode;
        return (true, PlayerHealth.GodMode ? "God mode: on" : "God mode: off");
    }

    public (bool Applied, string Message) ToggleNoClip()
    {
        if (Player() is not { } player) return (false, "No player in the world.");
        player.NoClip = !player.NoClip;
        return (true, player.NoClip ? "Collision: off" : "Collision: on");
    }

    public bool IsLockable(string key) =>
        GameLoader.TryParseKey(key, out var form) && PlayRecordAccess.TryReadRecords(records =>
                records.Winner(form) is { } placed && records.PlacedReference(placed).Base is { } baseKey && records.Winner(baseKey) is { } baseRecord
                    ? records.Info(baseRecord).Signature
                    : null,
            out var signature, ex => GD.PushWarning($"[Console] lock target read failed: {ex.Message}")) && signature is "DOOR" or "CONT" or "TERM";

    public ConsoleTarget? Pick(double x, double y)
    {
        if (!GodotObject.IsInstanceValid(owner) || owner.GetViewport()?.GetCamera3D() is not { } camera || camera.GetWorld3D() is not { } world)
            return null;
        var point = new Vector2((float)x, (float)y);
        var from = camera.ProjectRayOrigin(point);
        using var query = PhysicsRayQueryParameters3D.Create(from, from + camera.ProjectRayNormal(point) * PickRange, PhysicsLayers.ReachMask);
        if (Player() is { } player && GodotObject.IsInstanceValid(player)) query.Exclude = [player.GetRid()];
        using var hit = world.DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return null;
        for (var node = hit["collider"].As<Node>(); node is not null && GodotObject.IsInstanceValid(node); node = node.GetParent())
        {
            if (!node.HasMeta(CellTscnWriter.FormKeyMeta)) continue;
            using var meta = node.GetMeta(CellTscnWriter.FormKeyMeta);
            if (meta.AsString() is { Length: > 0 } key)
                return new ConsoleTarget(key, Describe(key));
        }
        return null;
    }

    private static string? LoadedWorldspace()
    {
        foreach (var streamer in WorldspaceStreamer.InTree)
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree())
                return RecordKey.FormatNonZero(WorldspaceManifest.Load(streamer.ManifestPath, out _)?.FormKey);
        return null;
    }

    private PlayerController? Player() =>
        GodotObject.IsInstanceValid(owner) && owner.GetTree() is { } tree
            ? PapyrusReferenceHost.FindPlayer(tree.Root) as PlayerController
            : null;

    private (bool Applied, string Message) MoveToEntry(string label, Func<RecordSource, RadicleKey?> findCell)
    {
        if (!PlayRecordAccess.TryReadRecords(records => findCell(records) is { } cell ? EntryReference(records, cell) : null,
                out var entry, ex => GD.PushWarning($"[Console] cell read failed: {ex.Message}")) || entry is null)
            return (false, $"No cell with a placed reference: {label}");
        return MoveTo(PlayerKey, entry)
            ? (true, $"Moving to {label}. Close the console to finish.")
            : (false, $"Cannot travel to {label}: no compiled cell for it.");
    }

    private static string? EntryReference(RecordSource records, RadicleKey cell)
    {
        var env = records.Environment;
        string? door = null, any = null;
        foreach (var child in env.CellChildren(cell))
        {
            var info = env.Info(child.Record);
            if (info.Signature != "REFR" || info.Deleted) continue;
            var placed = env.PlacedReference(child.Record);
            if (placed.Position is null) continue;
            var key = RecordKey.Format(info.FormKey);
            if (placed.Base is { } baseKey && records.Winner(baseKey) is { } baseRecord && env.Info(baseRecord).EditorId == CellCompiler.CocMarkerEditorId)
                return key;
            if (placed.Teleport is not null) door ??= key;
            any ??= key;
        }
        return door ?? any;
    }
}
