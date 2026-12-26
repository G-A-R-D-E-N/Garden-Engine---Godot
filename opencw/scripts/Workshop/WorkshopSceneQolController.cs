namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Workshop;

internal sealed record WorkshopQolHost(
    Node3D Owner,
    CharacterBody3D Player,
    Node3D Bench,
    CameraRig CameraRig,
    Func<bool> IsTop,
    Func<Vector3, bool> Area,
    Func<WorkshopTarget?> Aimed,
    Func<Node3D?> AimedNode,
    Func<Node3D?> Cell,
    Func<Node3D?> Ghost,
    Func<Node3D?> Held,
    Func<Godot.Collections.Array<Rid>> HeldExclude,
    Action InvalidateAim);

internal sealed class WorkshopSceneQolController
{
    private static readonly Color TintValid = new(0.25f, 1.0f, 0.35f, 0.55f);
    private static readonly Color TintOverride = new(1.0f, 0.72f, 0.2f, 0.55f);
    private static readonly Color TintBlocked = new(1.0f, 0.25f, 0.25f, 0.55f);
    private static readonly Color TintGroup = new(0.2f, 0.85f, 1.0f, 0.38f);

    private readonly WorkshopQolHost _host;
    private readonly WorkshopBuildOptions _options;
    private readonly WorkshopGhostTransform _transform;
    private readonly Action<string>? _notify;
    private readonly Func<bool>? _onUndo;
    private readonly Func<bool>? _onRedo;
    private readonly Func<string, bool>? _onClone;
    private readonly Dictionary<Key, Func<InputEventKey, bool>> _hotkeys;
    private readonly Stack<(BuiltObject Built, Node3D Cell)> _placedHistory = new();
    private readonly Stack<(BuiltObject Built, Node3D Cell)> _redoHistory = new();
    private readonly StandardMaterial3D _ghostMaterial = new()
    {
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        AlbedoColor = TintValid,
    };
    private readonly StandardMaterial3D _groupMaterial = new()
    {
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        AlbedoColor = TintGroup,
    };

    private bool _flycamActive;
    private Vector2 _flycamLook;
    private (DateOnly Epoch, double Hours, double TimeScale, double DaysPassed, bool Paused)? _savedClock;
    private bool _daylightApplied;
    private WorkshopSnapshot? _snapshot;
    private int _settlerTeleportIndex;

    public WorkshopSceneQolController(WorkshopQolHost host, WorkshopSceneOptions options)
    {
        _host = host;
        _options = options.QolOptions ?? new WorkshopBuildOptions();
        _transform = options.QolTransform ?? new WorkshopGhostTransform();
        _notify = options.QolNotify;
        _onUndo = options.QolOnUndo;
        _onRedo = options.QolOnRedo;
        _onClone = options.QolOnClone;
        _hotkeys = BuildHotkeys();
    }

    public WorkshopBuildOptions Options => _options;

    public WorkshopGhostTransform Transform => _transform;

    public WorkshopSelectionGroup SelectionGroup { get; } = new();

    public bool FlycamActive => _flycamActive;

    public void OnReady()
    {
        _options.Changed += OnOptionsChanged;
        if (_options.Flycam) SetFlycam(true);
        SyncEnvironmentOverrides();
        ApplyLayerVisibility();
    }

    public void OnExitTree()
    {
        _options.Changed -= OnOptionsChanged;
        ClearGroupHighlights();
        SelectionGroup.Clear();
        RestoreEnvironmentOverrides();
        RestoreAllLayerVisibility();
        SetFlycam(false);
    }

    public void RecordPlaced(BuiltObject built, Node3D cell)
    {
        _placedHistory.Push((built, cell));
        _redoHistory.Clear();
    }

    public void AccumulateFlycamLook(Vector2 relative) => _flycamLook += relative;

    public void SetFlycam(bool enabled)
    {
        if (_flycamActive == enabled) return;
        _flycamActive = enabled;
        _options.Flycam = enabled;
        if (GodotObject.IsInstanceValid(_host.CameraRig))
        {
            if (enabled && _host.CameraRig.Mode != CameraMode.Free) _host.CameraRig.ToggleFree();
            else if (!enabled && _host.CameraRig.Mode == CameraMode.Free) _host.CameraRig.ToggleFree();
        }
    }

    public void TickFlycam(double delta, bool shift)
    {
        if (!_flycamActive || !_host.IsTop()) return;
        var move = Vector2.Zero;
        if (Input.IsKeyPressed(Key.W)) move.Y += 1f;
        if (Input.IsKeyPressed(Key.S)) move.Y -= 1f;
        if (Input.IsKeyPressed(Key.D)) move.X += 1f;
        if (Input.IsKeyPressed(Key.A)) move.X -= 1f;
        var elevate = 0f;
        if (Input.IsKeyPressed(Key.Space) || Input.IsKeyPressed(Key.E)) elevate += 1f;
        if (Input.IsKeyPressed(Key.C)) elevate -= 1f;
        var intent = new MovementIntent
        {
            Move = move,
            Look = _flycamLook,
            Elevate = elevate,
            WantSprint = shift,
        };
        _flycamLook = Vector2.Zero;
        _host.CameraRig.TickFree(intent, (float)delta);
    }

    public bool HandleHotkey(InputEventKey key) =>
        _hotkeys.TryGetValue(key.Keycode, out var handler) && handler(key);

    public void ApplyGhostTint(PlacementStatus rawStatus)
    {
        var effective = WorkshopPlacementPolicy.Effective(rawStatus, _options);
        _ghostMaterial.AlbedoColor = effective != PlacementStatus.Valid
            ? TintBlocked
            : WorkshopPlacementPolicy.IsOverridden(rawStatus, _options) ? TintOverride : TintValid;
    }

    public void ApplyGhostOverlay(Node node)
    {
        if (node is GeometryInstance3D mesh) mesh.MaterialOverlay = _ghostMaterial;
        foreach (var child in node.GetChildren()) ApplyGhostOverlay(child);
    }

    public bool UndoLast()
    {
        while (_placedHistory.Count > 0)
        {
            var (built, cell) = _placedHistory.Pop();
            if (!BuiltObjectLedger.Current.Contains(built.Token)) continue;
            var host = GodotObject.IsInstanceValid(cell) ? cell : _host.Cell();
            RemoveBuiltToken(built.Token, host);
            if (host is not null) _redoHistory.Push((built, host));
            return true;
        }
        return false;
    }

    public bool RedoLast()
    {
        while (_redoHistory.Count > 0)
        {
            var (saved, cell) = _redoHistory.Pop();
            if (!GodotObject.IsInstanceValid(cell)) continue;
            var rebuilt = BuiltObjectLedger.Current.Add(
                saved.Cell, saved.Recipe, saved.Base, saved.X, saved.Y, saved.Z, saved.Yaw,
                saved.Pitch, saved.Roll, saved.Scale, saved.Layer, saved.Locked, saved.StaticPhysics);
            if (BuiltObjectSpawner.SpawnBuiltObject(cell, rebuilt) is not null)
            {
                _placedHistory.Push((rebuilt, cell));
                ApplyLayerVisibility();
                return true;
            }
            BuiltObjectLedger.Current.Remove(rebuilt.Token);
        }
        return false;
    }

    public void ApplyLayerVisibility()
    {
        var tree = _host.Owner.GetTree();
        if (tree is null) return;
        var held = _host.Held();
        foreach (var node in tree.GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
        {
            if (node is not Node3D spatial || !GodotObject.IsInstanceValid(spatial) || spatial == held) continue;
            var token = spatial.GetMeta("fo4_form_key", "").AsString();
            var layer = BuiltObjectLedger.Current.Find(token)?.Layer ?? BuiltObjectLedger.DefaultLayer;
            spatial.Visible = !_options.IsLayerHidden(layer);
        }
    }

    public string ExportBlueprint()
    {
        var cell = WorkshopScene.CellOf(_host.Bench);
        if (cell is null) return "Cannot export: settlement cell not found.";
        var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var count = BuiltObjectLedger.Current.InCell(cellKey).Count();
        if (count == 0) return "Nothing built in this settlement to export.";
        var blueprint = SettlementBlueprint.Export(BuiltObjectLedger.Current, cellKey, _host.Bench.Name.ToString());
        DirAccess.MakeDirRecursiveAbsolute("user://workshop_blueprints");
        var safeCell = cellKey.Replace(':', '_').Replace('/', '_').Replace('\\', '_');
        var path = $"user://workshop_blueprints/{safeCell}.json";
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file is null) return "Could not write blueprint file.";
        file.StoreString(blueprint.ToJson());
        return $"Exported {count} object(s) to {path}";
    }

    public string ImportBlueprint()
    {
        var cell = WorkshopScene.CellOf(_host.Bench);
        if (cell is null) return "Cannot import: settlement cell not found.";
        var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var safeCell = cellKey.Replace(':', '_').Replace('/', '_').Replace('\\', '_');
        var path = $"user://workshop_blueprints/{safeCell}.json";
        if (!FileAccess.FileExists(path)) return $"No blueprint found at {path}";
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (file is null) return "Could not read blueprint file.";
        if (!SettlementBlueprint.TryFromJson(file.GetAsText(), out var blueprint, out var error) || blueprint is null)
            return $"Blueprint invalid: {error}";
        var added = SettlementBlueprint.ImportObjects(BuiltObjectLedger.Current, cellKey, blueprint);
        var spawned = 0;
        foreach (var built in added)
        {
            if (BuiltObjectSpawner.SpawnBuiltObject(cell, built) is not null)
            {
                _placedHistory.Push((built, cell));
                spawned++;
            }
        }
        ApplyLayerVisibility();
        return $"Imported {spawned}/{added.Count} object(s) from blueprint.";
    }

    public string ToggleAimedInGroup()
    {
        if (_host.Aimed() is not { } target || _host.AimedNode() is not { } node || !node.HasMeta(BuiltObjectSpawner.BuiltMeta))
            return "Aim at a built object and press G to select it into a group.";
        var added = SelectionGroup.Toggle(target.Id);
        ApplyGroupHighlight(node, added);
        return added
            ? $"Added {target.Name} to group ({SelectionGroup.Count} selected)."
            : $"Removed {target.Name} from group ({SelectionGroup.Count} selected).";
    }

    public void ClearGroup()
    {
        ClearGroupHighlights();
        SelectionGroup.Clear();
    }

    public string CloneSelectedGroup()
    {
        if (SelectionGroup.IsEmpty) return "Select objects with G first to clone a group.";
        var cell = WorkshopScene.CellOf(_host.Bench);
        if (cell is null) return "Cannot clone group: settlement cell not found.";
        var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var forward = -_host.CameraRig.Camera.GlobalTransform.Basis.Z;
        var offset = new Vector3(forward.X, 0f, forward.Z).Normalized() * 2f;
        var clones = SelectionGroup.CloneGroup(BuiltObjectLedger.Current, cellKey, offset.X, 0, offset.Z);
        var spawned = 0;
        foreach (var built in clones)
        {
            if (BuiltObjectSpawner.SpawnBuiltObject(cell, built) is not null)
            {
                _placedHistory.Push((built, cell));
                spawned++;
            }
        }
        ApplyLayerVisibility();
        return $"Cloned {spawned} object(s) from group.";
    }

    public string SaveSelectionAsPrefab()
    {
        var items = SelectionGroup.Resolve(BuiltObjectLedger.Current);
        if (items.Count == 0) return "Select built objects with G first to save a prefab.";
        var prefab = WorkshopPrefabStamp.FromGroup("Custom Prefab", items);
        DirAccess.MakeDirRecursiveAbsolute("user://workshop_prefabs");
        const string path = "user://workshop_prefabs/last_prefab.json";
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        if (file is null) return "Could not save prefab file.";
        file.StoreString(prefab.ToJson());
        return $"Saved prefab ({items.Count} pieces) to {path}";
    }

    public string StampPrefabAtAim()
    {
        const string path = "user://workshop_prefabs/last_prefab.json";
        if (!FileAccess.FileExists(path)) return "No saved prefab yet. Select objects with G and click Save Prefab.";
        var cell = WorkshopScene.CellOf(_host.Bench);
        if (cell is null) return "Cannot stamp prefab: settlement cell not found.";
        try
        {
            using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
            if (file is null) return "Could not read prefab file.";
            var prefab = WorkshopPrefabStamp.Parse(file.GetAsText());
            var camera = _host.CameraRig.Camera.GlobalTransform;
            var from = camera.Origin;
            var reach = (float)_transform.EffectiveReach(_options);
            var query = PhysicsRayQueryParameters3D.Create(from, from - camera.Basis.Z * reach);
            query.Exclude = _host.HeldExclude();
            query.CollisionMask = PhysicsLayers.FlightMask;
            var hit = _host.Owner.GetWorld3D().DirectSpaceState.IntersectRay(query);
            var worldPoint = hit.Count > 0 ? (Vector3)hit["position"] : from - camera.Basis.Z * Math.Min(reach, 8f);
            var local = cell.ToLocal(worldPoint);
            var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
            var stamped = WorkshopPrefabStamp.StampInto(BuiltObjectLedger.Current, cellKey, prefab,
                local.X, local.Y + _transform.HeightOffset, local.Z, _transform.YawOffset, _options.ActiveLayer);
            var spawned = 0;
            foreach (var built in stamped)
            {
                if (BuiltObjectSpawner.SpawnBuiltObject(cell, built) is not null)
                {
                    _placedHistory.Push((built, cell));
                    spawned++;
                }
            }
            ApplyLayerVisibility();
            return $"Stamped prefab ({spawned}/{stamped.Count} pieces).";
        }
        catch (FormatException ex)
        {
            return $"Prefab invalid: {ex.Message}";
        }
    }

    public string TakeSnapshot()
    {
        var cell = WorkshopScene.CellOf(_host.Bench);
        if (cell is null) return "Cannot snapshot: settlement cell not found.";
        var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        _snapshot = WorkshopSnapshot.Capture(BuiltObjectLedger.Current, cellKey);
        return $"Snapshot saved ({_snapshot.Objects.Count} object(s)).";
    }

    public string RestoreSnapshot()
    {
        if (_snapshot is null) return "No snapshot saved yet. Click Snapshot first.";
        var cell = WorkshopScene.CellOf(_host.Bench);
        if (cell is null) return "Cannot rollback: settlement cell not found.";
        ClearGroup();
        var (removed, restored) = WorkshopSnapshot.Restore(BuiltObjectLedger.Current, _snapshot);
        BuiltObjectSpawner.RestoreBuilt(cell, rebuild: true);
        ApplyLayerVisibility();
        return $"Rolled back settlement ({removed.Count} replaced -> {restored.Count} restored).";
    }

    public string TeleportToBench()
    {
        if (!GodotObject.IsInstanceValid(_host.Bench)) return "Workshop bench unavailable.";
        var target = _host.Bench.GlobalPosition + Vector3.Up * 1.0f + _host.Bench.GlobalTransform.Basis.Z * 1.8f;
        if (_flycamActive)
            _host.CameraRig.Camera.GlobalPosition = target + Vector3.Up * 1.5f;
        else
        {
            _host.Player.GlobalPosition = target;
            _host.Player.Velocity = Vector3.Zero;
        }
        return "Teleported to workshop bench.";
    }

    public string TeleportToNextSettler()
    {
        var tree = _host.Owner.GetTree();
        if (tree is null) return "No settlers found.";
        var settlers = new List<Node3D>();
        foreach (var node in tree.GetNodesInGroup("actors"))
        {
            if (node is Node3D actor && GodotObject.IsInstanceValid(actor) && !actor.IsQueuedForDeletion()
                && _host.Area(actor.GlobalPosition) && SettlerCommands.CanCommand(actor))
                settlers.Add(actor);
        }
        if (settlers.Count == 0) return "No settlers found in this settlement.";
        var chosen = settlers[_settlerTeleportIndex++ % settlers.Count];
        var target = chosen.GlobalPosition + Vector3.Up * 0.5f + chosen.GlobalTransform.Basis.Z * 1.8f;
        if (_flycamActive)
            _host.CameraRig.Camera.GlobalPosition = target + Vector3.Up * 1.8f;
        else
        {
            _host.Player.GlobalPosition = target;
            _host.Player.Velocity = Vector3.Zero;
        }
        return $"Teleported to settler: {chosen.Name}";
    }

    private Dictionary<Key, Func<InputEventKey, bool>> BuildHotkeys() => new()
    {
        [Key.F1] = _ => { _options.PlaceInRed = !_options.PlaceInRed; _notify?.Invoke(_options.PlaceInRed ? "Place in Red: ON" : "Place in Red: OFF"); return true; },
        [Key.F2] = _ => { _options.UnlimitedBuildLimit = !_options.UnlimitedBuildLimit; _notify?.Invoke(_options.UnlimitedBuildLimit ? "Unlimited Build Size: ON" : "Unlimited Build Size: OFF"); return true; },
        [Key.F3] = _ => { _options.SnapToGrid = !_options.SnapToGrid; _notify?.Invoke(_options.SnapToGrid ? "Grid Snap: ON" : "Grid Snap: OFF"); return true; },
        [Key.F4] = _ => { _options.AllowOutsideArea = !_options.AllowOutsideArea; _notify?.Invoke(_options.AllowOutsideArea ? "Build Outside Area: ON" : "Build Outside Area: OFF"); return true; },
        [Key.F5] = _ => { SetFlycam(!_flycamActive); _notify?.Invoke(_flycamActive ? "Build Flycam: ON (WASD + Space/C, Right-Click Look)" : "Build Flycam: OFF"); return true; },
        [Key.F6] = _ => { _notify?.Invoke(TryCloneAimed(out var name) ? $"Cloned: {name}" : "Aim at a built object to clone it."); return true; },
        [Key.F7] = _ => { _options.AlignToSurface = !_options.AlignToSurface; _notify?.Invoke(_options.AlignToSurface ? "Align to Surface: ON" : "Align to Surface: OFF"); return true; },
        [Key.F8] = _ => { var size = _options.CycleGridSize(); _notify?.Invoke($"Grid Snap: {size:0.##}m"); return true; },
        [Key.F9] = _ => { _options.ScrapAnything = !_options.ScrapAnything; _host.InvalidateAim(); _notify?.Invoke(_options.ScrapAnything ? "Scrap Anything: ON" : "Scrap Anything: OFF"); return true; },
        [Key.F10] = _ => { _options.BuildDaylight = !_options.BuildDaylight; _notify?.Invoke(_options.BuildDaylight ? "Daylight Builder: ON" : "Daylight Builder: OFF"); return true; },
        [Key.L] = _ => { _notify?.Invoke(ToggleLockAimed()); return true; },
        [Key.P] = _ => { _notify?.Invoke(ToggleStaticPhysicsAimed()); return true; },
        [Key.M] = _ => { _notify?.Invoke(MatchAimedTransform()); return true; },
        [Key.G] = HandleGroupKey,
        [Key.Bracketleft] = k => RotateYawOrGroup(k, -1),
        [Key.Kp4] = k => RotateYawOrGroup(k, -1),
        [Key.Bracketright] = k => RotateYawOrGroup(k, 1),
        [Key.Kp6] = k => RotateYawOrGroup(k, 1),
        [Key.Kp1] = k => { _transform.RotatePitch(-1, k.AltPressed, _options); return true; },
        [Key.Kp3] = k => { _transform.RotatePitch(1, k.AltPressed, _options); return true; },
        [Key.Kp7] = k => { _transform.RotateRoll(-1, k.AltPressed, _options); return true; },
        [Key.Kp9] = k => { _transform.RotateRoll(1, k.AltPressed, _options); return true; },
        [Key.Home] = k => NudgeHeightOrGroup(k, 1),
        [Key.Kp8] = k => NudgeHeightOrGroup(k, 1),
        [Key.End] = k => NudgeHeightOrGroup(k, -1),
        [Key.Kp2] = k => NudgeHeightOrGroup(k, -1),
        [Key.Insert] = k => { _transform.NudgeDistance(1, k.AltPressed); return true; },
        [Key.Delete] = k => { _transform.NudgeDistance(-1, k.AltPressed); return true; },
        [Key.Equal] = k => { _transform.AdjustScale(1, k.AltPressed); return true; },
        [Key.KpAdd] = k => { _transform.AdjustScale(1, k.AltPressed); return true; },
        [Key.Minus] = k => { _transform.AdjustScale(-1, k.AltPressed); return true; },
        [Key.KpSubtract] = k => { _transform.AdjustScale(-1, k.AltPressed); return true; },
        [Key.Backspace] = _ => { _transform.Reset(); _notify?.Invoke("Placement transform reset."); return true; },
        [Key.Kp0] = _ => { _transform.Reset(); _notify?.Invoke("Placement transform reset."); return true; },
        [Key.Z] = k => { if (!k.CtrlPressed) return false; var ok = _onUndo is not null ? _onUndo() : UndoLast(); _notify?.Invoke(ok ? "Undid last placed object." : "Nothing to undo."); return true; },
        [Key.Y] = k => { if (!k.CtrlPressed) return false; var ok = _onRedo is not null ? _onRedo() : RedoLast(); _notify?.Invoke(ok ? "Redid placed object." : "Nothing to redo."); return true; },
    };

    private bool HandleGroupKey(InputEventKey key)
    {
        if (key.ShiftPressed)
        {
            ClearGroup();
            _notify?.Invoke("Selection group cleared.");
            return true;
        }
        if (key.AltPressed)
        {
            _notify?.Invoke(CloneSelectedGroup());
            return true;
        }
        _notify?.Invoke(ToggleAimedInGroup());
        return true;
    }

    private bool RotateYawOrGroup(InputEventKey key, int dir)
    {
        if (!SelectionGroup.IsEmpty && _host.Ghost() is null && _host.Held() is null)
        {
            var deg = key.ShiftPressed ? WorkshopBuildOptions.QuickRotationStepDegrees : key.AltPressed ? _options.FineRotationStepDegrees : _options.RotationStepDegrees;
            if (SelectionGroup.RotateAroundCenter(BuiltObjectLedger.Current, dir * deg * Math.PI / 180.0) > 0)
                SyncGroupNodes();
            return true;
        }
        _transform.RotateYaw(dir, key.AltPressed, _options, quick90: key.ShiftPressed);
        return true;
    }

    private bool NudgeHeightOrGroup(InputEventKey key, int dir)
    {
        if (!SelectionGroup.IsEmpty && _host.Ghost() is null && _host.Held() is null)
        {
            var step = key.AltPressed ? WorkshopGhostTransform.FineHeightStep : WorkshopGhostTransform.HeightStep;
            if (SelectionGroup.ApplyOffset(BuiltObjectLedger.Current, 0, dir * step, 0) > 0)
                SyncGroupNodes();
            return true;
        }
        _transform.NudgeHeight(dir, key.AltPressed);
        return true;
    }

    private void OnOptionsChanged()
    {
        SyncEnvironmentOverrides();
        ApplyLayerVisibility();
    }

    private void SyncEnvironmentOverrides()
    {
        var clock = Lighting.EnvironmentController.Active?.Clock;
        if (clock is null) return;
        if ((_options.FreezeTime || _options.BuildDaylight) && _savedClock is null)
            _savedClock = (clock.Epoch, clock.TotalHours, clock.TimeScale, clock.DaysPassed, clock.Paused);
        if (_options.BuildDaylight)
        {
            if (!_daylightApplied)
            {
                var baseDay = Math.Floor(clock.TotalHours / 24.0) * 24.0;
                OpenCommonwealth.Services.Lighting.GameClockSave.Restore(clock, (clock.Epoch, baseDay + 12.0, clock.TimeScale, clock.DaysPassed));
                _daylightApplied = true;
            }
            clock.Paused = true;
            return;
        }
        if (_daylightApplied && _savedClock is { } saved)
        {
            OpenCommonwealth.Services.Lighting.GameClockSave.Restore(clock, (saved.Epoch, saved.Hours, saved.TimeScale, saved.DaysPassed));
            _daylightApplied = false;
        }
        if (_options.FreezeTime)
            clock.Paused = true;
        else if (_savedClock is { } restore)
            clock.Paused = restore.Paused;
    }

    private void RestoreEnvironmentOverrides()
    {
        if (_savedClock is not { } saved) return;
        var clock = Lighting.EnvironmentController.Active?.Clock;
        if (clock is not null)
        {
            if (_daylightApplied)
                OpenCommonwealth.Services.Lighting.GameClockSave.Restore(clock, (saved.Epoch, saved.Hours, saved.TimeScale, saved.DaysPassed));
            clock.Paused = saved.Paused;
        }
        _savedClock = null;
        _daylightApplied = false;
    }

    private void RestoreAllLayerVisibility()
    {
        var tree = _host.Owner.GetTree();
        if (tree is null) return;
        foreach (var node in tree.GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
            if (node is Node3D spatial && GodotObject.IsInstanceValid(spatial))
                spatial.Visible = true;
    }

    private bool TryCloneAimed(out string name)
    {
        name = string.Empty;
        if (_onClone is null || _host.Aimed() is not { } target || _host.AimedNode() is not { } node || !node.HasMeta(BuiltObjectSpawner.BuiltMeta))
            return false;
        if (BuiltObjectLedger.Current.Find(target.Id) is not { } built) return false;
        _transform.LoadFromBuilt(built.Pitch, built.Roll, built.Scale);
        if (!_onClone(built.Recipe)) return false;
        name = target.Name;
        return true;
    }

    private string ToggleLockAimed()
    {
        if (_host.Aimed() is not { } target || _host.AimedNode() is not { } node || !node.HasMeta(BuiltObjectSpawner.BuiltMeta))
            return "Aim at a built object to lock/unlock it.";
        if (BuiltObjectLedger.Current.Find(target.Id) is not { } built) return "Aim at a built object to lock/unlock it.";
        var next = !built.Locked;
        BuiltObjectLedger.Current.SetLocked(built.Token, next);
        _host.InvalidateAim();
        return next ? $"Locked: {target.Name}" : $"Unlocked: {target.Name}";
    }

    private string ToggleStaticPhysicsAimed()
    {
        if (_host.Aimed() is not { } target || _host.AimedNode() is not { } node || !node.HasMeta(BuiltObjectSpawner.BuiltMeta))
            return "Aim at a built object to freeze/unfreeze physics.";
        if (BuiltObjectLedger.Current.Find(target.Id) is not { } built) return "Aim at a built object to freeze/unfreeze physics.";
        var next = !built.StaticPhysics;
        BuiltObjectLedger.Current.SetStaticPhysics(built.Token, next);
        BuiltObjectSpawner.ApplyStaticPhysics(node, next);
        return next ? $"Static Physics ON: {target.Name}" : $"Static Physics OFF: {target.Name}";
    }

    private string MatchAimedTransform()
    {
        if (_host.Aimed() is not { } target || _host.AimedNode() is not { } node || !node.HasMeta(BuiltObjectSpawner.BuiltMeta))
            return "Aim at a built object to copy its tilt & scale.";
        if (BuiltObjectLedger.Current.Find(target.Id) is not { } built) return "Aim at a built object to copy its tilt & scale.";
        _transform.LoadFromBuilt(built.Pitch, built.Roll, built.Scale);
        return $"Matched transform from {target.Name} ({Math.Round(built.Scale * 100)}%).";
    }

    private void SyncGroupNodes()
    {
        var tree = _host.Owner.GetTree();
        if (tree is null) return;
        foreach (var node in tree.GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
        {
            if (node is not Node3D spatial || !GodotObject.IsInstanceValid(spatial)) continue;
            var token = spatial.GetMeta("fo4_form_key", "").AsString();
            if (!SelectionGroup.Contains(token) || BuiltObjectLedger.Current.Find(token) is not { } built) continue;
            spatial.Position = new Vector3((float)built.X, (float)built.Y, (float)built.Z);
            spatial.Rotation = new Vector3((float)built.Pitch, (float)built.Yaw, (float)built.Roll);
        }
    }

    private void ApplyGroupHighlight(Node node, bool highlighted)
    {
        if (node is GeometryInstance3D mesh)
            mesh.MaterialOverlay = highlighted ? _groupMaterial : (mesh.MaterialOverlay == _groupMaterial ? null : mesh.MaterialOverlay);
        foreach (var child in node.GetChildren())
            ApplyGroupHighlight(child, highlighted);
    }

    private void ClearGroupHighlights()
    {
        var tree = _host.Owner.GetTree();
        if (tree is null) return;
        foreach (var node in tree.GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
            if (node is Node3D spatial && GodotObject.IsInstanceValid(spatial))
                ApplyGroupHighlight(spatial, false);
    }

    private static void RemoveBuiltToken(string token, Node3D? host)
    {
        Node3D? spawned = null;
        var cellKey = string.Empty;
        if (host is not null && GodotObject.IsInstanceValid(host))
        {
            cellKey = host.GetMeta(CellCompiler.CellFormKeyMetadata, "").AsString();
            spawned = host.GetNodeOrNull<Node3D>(new NodePath("Built_" + token[BuiltObjectLedger.TokenPrefix.Length..]));
        }
        if (spawned is not null)
        {
            var bounds = NavObstacleBinder.MeasureWorldBounds(spawned);
            if (bounds is { } worldBounds)
                NavService.NotifyObjectRemoved(spawned, token, cellKey, worldBounds, NavGeometryHarvest.IsStructuralBuild(worldBounds));
        }
        BuiltObjectLedger.Current.Remove(token);
        WorkshopPowerGrid.Current.ObjectGone(token);
        SettlerAssignments.Current.ObjectGone(token);
        spawned?.QueueFree();
    }
}
}
