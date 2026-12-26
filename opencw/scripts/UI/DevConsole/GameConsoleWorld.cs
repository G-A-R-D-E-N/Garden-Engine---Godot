using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Graphics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.UI.Bootstrap;
using OpenCommonwealth.UI.Hud;
using System;
using System.Collections.Generic;
using System.Linq;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.UI.DevConsole;

internal sealed class GameConsoleWorld(Node owner) : IConsoleWorld
{
    private const float PickRange = 200f;

    internal static bool AiDisabled { get; set; }
    internal static bool CombatAiDisabled { get; set; }
    internal static bool DetectionDisabled { get; set; }

    public IEngineServices? Services => PapyrusRuntime.Find(owner)?.Session?.Services;

    public string PlayerKey => PlayerIdentity.PlayerRefKey;

    public IRecordReader? Records => UiRecordSources.Current()?.Records;

    public double? ClockGlobal(string editorId)
    {
        if (EnvironmentController.Active?.Clock is not { } clock) return null;
        foreach (var (id, value) in GameCalendar.Following(clock).Globals())
            if (id.Equals(editorId, StringComparison.OrdinalIgnoreCase)) return value;
        return null;
    }

    public bool? SetClockGlobal(string editorId, double value)
    {
        if (!GameCalendar.GlobalIds.Contains(editorId, StringComparer.OrdinalIgnoreCase)) return null;
        if (EnvironmentController.Active is not { } environment) return false;
        if (editorId.Equals(GameCalendar.TimeScaleId, StringComparison.OrdinalIgnoreCase) && value >= GameClock.MinTimeScale)
        {
            environment.TimeScale = value;
            return true;
        }
        if (!editorId.Equals(GameCalendar.HourId, StringComparison.OrdinalIgnoreCase) || value is < 0 or >= 24) return false;
        return environment.Clock.SetTimeOfDay(value);
    }

    public string? Resolve(string name)
    {
        if (PapyrusRuntime.Find(owner)?.Session?.QuestStages.IsKnown(name) == true || RecordKey.TryParse(name, out _, out _)) return name;
        return UiRecordSources.Current()?.Records.FindEditorId(name);
    }

    public string Describe(string key) =>
        UiRecordSources.Current()?.Records.EditorId(key) is { Length: > 0 } editorId ? $"{editorId} ({key})" : key;

    public bool MoveTo(string mover, string target)
    {
        if (mover == PlayerKey && Player() is { } player && NodeOf(target) is { } node && node.IsInsideTree() && WorkshopNodeMotion.InPlayerSpace(node))
        {
            PapyrusReferenceMovementHost.TeleportPlayer(player, node.GlobalPosition, (float)node.GlobalRotation.Y);
            return true;
        }
        return PapyrusRuntime.Find(owner)?.References.MoveReference(mover, target, new double[3]) == true;
    }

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
        return (true, PlayerHealth.GodMode ? "God Mode enabled." : "God Mode disabled.");
    }

    public (bool Applied, string Message) ToggleImmortal()
    {
        PlayerHealth.Immortal = !PlayerHealth.Immortal;
        return (true, PlayerHealth.Immortal ? "Immortal Mode enabled." : "Immortal Mode disabled.");
    }

    private bool _freeCameraFrozeWorld;

    public (bool Applied, string Message) ToggleFreeCamera() => ToggleFreeCamera(false);

    public (bool Applied, string Message) ToggleFreeCamera(bool freezeWorld)
    {
        if (Player()?.GetNodeOrNull<CameraRig>("CameraRig") is not { } rig || rig.Mode is CameraMode.Dialogue or CameraMode.Vats or CameraMode.CharGen)
            return (false, "The camera cannot be freed now.");
        rig.ToggleFree();
        if (rig.Mode == CameraMode.Free && freezeWorld && GodotObject.IsInstanceValid(owner) && owner.GetTree() is { } tree)
        {
            if (!OpenCommonwealth.Net.Session.MultiplayerPausePolicy.ShouldAllowWorldPause(NetSessionController.Active is { IsNetworked: true }))
                return (true, "Free camera: on (world freeze disabled in multiplayer)");
            tree.Paused = true;
            _freeCameraFrozeWorld = true;
            return (true, "Free camera: on (world frozen)");
        }
        if (rig.Mode != CameraMode.Free && _freeCameraFrozeWorld && GodotObject.IsInstanceValid(owner) && owner.GetTree() is { } unfreezeTree)
        {
            unfreezeTree.Paused = false;
            _freeCameraFrozeWorld = false;
        }
        return (true, rig.Mode == CameraMode.Free ? "Free camera: on" : "Free camera: off");
    }

    public (bool Applied, string Message) SetGlobalTimeMultiplier(double multiplier)
    {
        if (NetSessionController.Active is { IsNetworked: true })
            return (false, "Global time multiplier cannot be changed during multiplayer.");
        Engine.TimeScale = Math.Clamp(multiplier, 0.01, 100.0);
        return (true, FormattableString.Invariant($"Global time multiplier: {Engine.TimeScale:0.###}"));
    }

    public (bool Applied, string Message) SetScale(string reference, double scale)
    {
        if (NodeOf(reference) is not { } node || !GodotObject.IsInstanceValid(node))
            return (false, $"Node not found: {reference}");
        float s = (float)Math.Clamp(scale, 0.01, 100.0);
        node.Scale = new Vector3(s, s, s);
        return (true, FormattableString.Invariant($"Scale of {reference} set to {s:0.###}"));
    }

    public (bool Applied, string Message) ToggleHud()
    {
        if (GameUI.Current?.Hud is not { } hud) return (false, "No HUD.");
        hud.Visible = !hud.Visible;
        return (true, hud.Visible ? "HUD: shown" : "HUD: hidden");
    }

    public (bool Applied, string Message) SetFieldOfView(double degrees)
    {
        CameraPoses.BaseFov = (float)GraphicsOptions.VerticalFov(degrees);
        Player()?.GetNodeOrNull<CameraRig>("CameraRig")?.ApplyFreeFov();
        return (true, FormattableString.Invariant($"Field of view: {degrees}"));
    }

    public (bool Applied, string Message) ToggleAi()
    {
        AiDisabled = !AiDisabled;
        if (PapyrusRuntime.Find(owner)?.ActorRuntimeOverlay is { } overlay)
        {
            foreach (var npc in ActorRegistry.Npcs())
                overlay.SetAiEnabled(npc.RefKey, !AiDisabled);
        }
        return (true, AiDisabled ? "AI processing: off" : "AI processing: on");
    }

    public (bool Applied, string Message) ToggleCombatAi()
    {
        CombatAiDisabled = !CombatAiDisabled;
        return (true, CombatAiDisabled ? "Combat AI processing: off" : "Combat AI processing: on");
    }

    public (bool Applied, string Message) ToggleDetection()
    {
        DetectionDisabled = !DetectionDisabled;
        return (true, DetectionDisabled ? "Actor detection: off" : "Actor detection: on");
    }

    public (bool Applied, string Message) ToggleMapMarkers(bool show, bool fastTravel)
    {
        if (PapyrusRuntime.Find(owner)?.Session?.FastTravel is not { } travel)
            return (false, "No fast travel state.");
        var keys = new HashSet<string>(travel.KnownMarkerKeys, StringComparer.OrdinalIgnoreCase);
        if (show && LoadedWorldspace() is { Length: > 0 } worldspace && Records is { } records)
        {
            foreach (var id in records.WorldspaceMapMarkers(worldspace))
                if (!string.IsNullOrWhiteSpace(id)) keys.Add(id);
        }
        travel.SetAllMarkerVisibility(keys, show, fastTravel);
        return (true, show
            ? (fastTravel ? $"Map markers: shown with fast travel ({keys.Count})." : $"Map markers: shown ({keys.Count}).")
            : $"Map markers: hidden ({keys.Count}).");
    }

    public (bool Applied, string Message) ShowLooksMenu(string reference)
    {
        if (PapyrusRuntime.Find(owner)?.Session?.Services?.ScriptHostState is not { } hostState)
            return (false, "No active Papyrus session.");
        try
        {
            hostState.ShowRaceMenu(0);
            return (true, $"Opened LooksMenu for {(string.IsNullOrWhiteSpace(reference) ? PlayerKey : reference)}.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not open LooksMenu: {ex.Message}");
        }
    }

    public (bool Applied, string Message) ScrapAll()
    {
        if (!GodotObject.IsInstanceValid(owner) || owner.GetTree() is not { } tree || Player() is not { } player)
            return (false, "No player in the world.");
        if (WorkshopBenches.NearestBench(tree, player.GlobalPosition) is not { } bench)
            return (false, "No workshop nearby.");
        var area = WorkshopBenches.AreaOf(bench);
        var benchKey = bench.HasMeta("fo4_form_key") ? bench.GetMeta("fo4_form_key").AsString() : "";
        var sources = UiRecordSources.Current();
        if (sources is null) return (false, "No record sources loaded.");
        var rules = new OpenCommonwealth.Services.Ui.Workshop.WorkshopScrapRules(sources.Records, WorkshopBenches.PrimitiveKeywordEditorIds);
        var benchItems = OpenCommonwealth.Services.Ui.Trade.ContainerLedger.Current.Find(benchKey);
        int scrapped = 0;
        var candidates = new List<(Node3D Node, string RefKey, string BaseKey, bool Built)>();
        foreach (var raw in tree.GetNodesInGroup("activatables"))
        {
            if (raw is not Node3D node || !GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion() || ReferenceEquals(node, bench)) continue;
            if (!node.HasMeta("fo4_form_key") || !node.HasMeta("fo4_base_form_key")) continue;
            if (!area(node.GlobalPosition)) continue;
            var refKey = node.GetMeta("fo4_form_key").AsString();
            var baseKey = node.GetMeta("fo4_base_form_key").AsString();
            bool built = refKey.StartsWith(OpenCommonwealth.Services.Ui.Workshop.BuiltObjectLedger.TokenPrefix, StringComparison.Ordinal);
            candidates.Add((node, refKey, baseKey, built));
        }
        foreach (var (node, refKey, baseKey, built) in candidates)
        {
            if (rules.TargetFor(refKey, baseKey, blocked: false, built: built) is not { Scrappable: true } target) continue;
            if (benchItems is not null)
            {
                foreach (var yield in target.Yield)
                    if (yield.Needed > 0) benchItems.Add(yield.Id, yield.Needed);
            }
            OpenCommonwealth.Services.Ui.Workshop.WorkshopScrapRelease.Release(refKey, built, () =>
            {
                if (GodotObject.IsInstanceValid(node)) node.QueueFree();
            });
            scrapped++;
        }
        return (true, $"Scrapped {scrapped} workshop items.");
    }

    public (bool Applied, string Message) SetWeather(string key, bool instant)
    {
        if (EnvironmentController.Active is not { LiveWeather: not null } environment) return (false, "No sky in the world.");
        environment.ForceWeather(key, instant, locked: instant);
        return (true, $"Weather: {Describe(key)}");
    }

    public IReadOnlyList<string> HostileActors() => ActorRegistry.Player is not { } player ? [] : ActorRegistry.Npcs()
        .Where(npc => GodotObject.IsInstanceValid(npc.Node) && npc.Node.IsInsideTree() && ActorCombat.Of(npc.Node)?.State.IsDead != true && HudQuestMarkerPush.IsHostile(npc, player))
        .Select(npc => npc.RefKey)
        .ToList();

    public IReadOnlyList<(string Label, string Key)> QuestTargets()
    {
        if (Player() is not { } player || ScriptRuntimeAccess.Of(player) is not { Session: { } session, QuestAliases: { } aliases }) return [];
        var targets = new List<(string Label, string Key)>();
        foreach (var (quest, objective) in session.QuestStages.ActiveObjectives())
        {
            if (!session.QuestStages.IsActive(quest)) continue;
            foreach (var alias in RadicleFormLookup.QuestObjectiveAliases(quest, objective) ?? [])
                if (aliases.Inspect(quest, alias) is { Length: > 0 } key && key != PlayerKey)
                    targets.Add(($"{Describe(quest)}: {Describe(key)}", key));
        }
        return targets;
    }

    public bool SetPosition(string key, int axis, double value)
    {
        if (!float.IsFinite((float)value)) return false;
        if (PapyrusRuntime.Find(owner) is not { } runtime || runtime.References.ReferencePosition(key) is not { } at) return false;
        var offsets = new double[3];
        offsets[axis] = value - (axis == 0 ? at.X : axis == 1 ? at.Y : at.Z);
        if (key != PlayerKey) return runtime.References.MoveReference(key, key, offsets);
        if (Player() is not { } player) return false;
        var offset = new Vector3((float)offsets[0], (float)offsets[2], -(float)offsets[1]) * WorldScale.Fo4ToGodot;
        PapyrusReferenceMovementHost.TeleportPlayer(player, player.GlobalPosition + offset, (float)player.GlobalRotation.Y);
        return true;
    }

    public double? Heading(string key) =>
        NodeOf(key) is { } node ? Mathf.PosMod(-Mathf.RadToDeg(node.GlobalRotation.Y), 360f) : null;

    public bool SetHeading(string key, double degrees)
    {
        if (NodeOf(key) is not { } node) return false;
        var yaw = -Mathf.DegToRad((float)degrees);
        if (!float.IsFinite(yaw)) return false;
        if (node is PlayerController player)
        {
            player.GetNodeOrNull<CameraRig>("CameraRig")?.Reanchor(yaw);
            player.FaceYaw(yaw);
        }
        else WorkshopNodeMotion.Move(key, node, node.GlobalPosition, yaw);
        return true;
    }

    private Node3D? NodeOf(string key) =>
        key == PlayerKey ? Player() : ActorRegistry.Find(key)?.Node ?? ReferenceEnable.Find(key);

    public (bool Applied, string Message) ToggleNoClip()
    {
        if (Player() is not { } player) return (false, "No player in the world.");
        player.NoClip = !player.NoClip;
        return (true, player.NoClip ? "Collision: off" : "Collision: on");
    }

    public (bool Applied, string Message) EnablePlayerControls()
    {
        PlayerControlLock.Current.ResetAllLayers();
        return (true, "Player controls enabled.");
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
        if (PlayerHealth.Current is { Health: <= 0 })
            return (false, GameConsoleHost.TravelRefusalMessage(label, playerDead: true, isTraveling: false));
        if (!MoveTo(PlayerKey, entry))
            return (false, GameConsoleHost.TravelRefusalMessage(label, playerDead: false, isTraveling: PlayTravelHost.IsTraveling));
        CharGenCamera.ClearAfterTravel(PlayTravelHost.IsTraveling, PlayerController.IsAnyCharGenCameraActive, PlayerController.ClearAnyCharGenCameraImmediate);
        CharGenMenuCoordinator.SetCharGenHudMode(0);
        return (true, $"Moving to {label}. Close the console to finish.");
    }

    private static string? EntryReference(RecordSource records, RadicleKey cell)
    {
        var env = records.Environment;
        var candidates = new System.Collections.Generic.List<CocEntryCandidate>();
        if (env.Winner(cell) is { } cellRecord
            && env.Cell(cellRecord).Grid is { } grid
            && env.Container(cellRecord).Worldspace is { LocalId: not 0 } worldspace
            && WorldspaceService.EffectiveTopCellKeyFor(env, worldspace, new RadicleRecordReader(records)) is { } topCell
            && !topCell.Equals(cell))
        {
            if (CollectEntryCandidates(records, topCell, (grid.X, grid.Y), candidates) is { } persistentCoc)
                return persistentCoc;
        }
        if (CollectEntryCandidates(records, cell, null, candidates) is { } tempCoc)
            return tempCoc;
        return CocEntrySelector.Pick(candidates);
    }

    private static string? CollectEntryCandidates(
        RecordSource records,
        RadicleKey cell,
        (int X, int Y)? bounds,
        System.Collections.Generic.List<CocEntryCandidate> candidates)
    {
        var env = records.Environment;
        foreach (var child in env.CellChildren(cell))
        {
            var info = env.Info(child.Record);
            if (info.Signature != "REFR" || info.Deleted) continue;
            var placed = env.PlacedReference(child.Record);
            if (placed.Position is not { } pos) continue;
            if (bounds is { } g && !CocEntrySelector.IsInCellBounds(pos.X, pos.Y, g.X, g.Y)) continue;
            string? baseEditorId = null;
            string? baseSignature = null;
            if (placed.Base is { } baseKey && records.Winner(baseKey) is { } baseRecord)
            {
                var baseInfo = env.Info(baseRecord);
                baseEditorId = baseInfo.EditorId;
                baseSignature = baseInfo.Signature;
            }
            var candidate = new CocEntryCandidate(
                RecordKey.Format(info.FormKey),
                baseEditorId,
                baseSignature,
                placed.Teleport is not null,
                pos.X,
                pos.Y);
            if (CocEntrySelector.Priority(candidate) == 0)
                return candidate.Key;
            candidates.Add(candidate);
        }
        return null;
    }
}
