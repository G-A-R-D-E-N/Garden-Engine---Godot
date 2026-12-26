using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;

namespace OpenCommonwealth;

[Tool]
public partial class PlayerWaterVolume : Area3D
{
    [Export] public float LocalSurfaceHeight;
    [Export] public string WaterFormKey = "";
    public double SurfaceHeight => ToGlobal(Vector3.Up * LocalSurfaceHeight).Y;

    public override void _Ready()
    {
        if (Engine.IsEditorHint()) return;
        BodyEntered += OnBodyEntered;
        BodyExited += OnBodyExited;
    }

    public override void _ExitTree()
    {
        if (Engine.IsEditorHint()) return;
        foreach (var body in GetOverlappingBodies())
            PlayerWaterTracker.Of(body)?.Exit(this);
        BodyEntered -= OnBodyEntered;
        BodyExited -= OnBodyExited;
    }

    private void OnBodyEntered(Node3D body)
    {
        PlayerWaterTracker.Of(body)?.Enter(this);
    }

    private void OnBodyExited(Node3D body)
    {
        PlayerWaterTracker.Of(body)?.Exit(this);
    }
}

internal sealed class PlayerWaterTracker
{
    private static readonly ConditionalWeakTable<Node, PlayerWaterTracker> Trackers = new();
    private readonly HashSet<PlayerWaterVolume> _volumes = new();
    private WaterActor? _actor;
    private Vector3 _lastDrySamplePos;
    private ulong _lastDrySampleMs;
    private bool _hasDrySample;

    public double Surface { get; private set; }
    public bool IsSwimming { get; private set; }
    public string WaterTypeKey { get; private set; } = "";
    public bool InWater { get; private set; }

    public static PlayerWaterTracker? Of(Node body) => Trackers.TryGetValue(body, out var tracker) ? tracker : null;

    public void Bind(Node owner) => Trackers.AddOrUpdate(owner, this);

    public void Enter(PlayerWaterVolume volume) { _volumes.Add(volume); _hasDrySample = false; }

    public void Exit(PlayerWaterVolume volume) { _volumes.Remove(volume); _hasDrySample = false; }

    public void EnsureRegistered(Node3D owner, float standHeight)
    {
        if (!GodotObject.IsInstanceValid(owner) || _actor is not null and { Registered: true }) return;
        _actor = GameWater.Register(owner, WaterClass.Player,
            new WaterShape { Height = standHeight, Radius = 0.3f, Eye = standHeight * 0.9f, Mass = 80f });
        GameWater.SetFocus(owner);
    }

    public void Dispose(Node3D owner)
    {
        _actor?.Dispose();
        _actor = null;
        _hasDrySample = false;
        GameWater.ClearFocus(owner);
    }

    public bool Update(Vector3 globalPosition, float standHeight, bool inPowerArmor = false)
    {
        if (_volumes.Count == 0 && !InWater && !IsSwimming && _hasDrySample
            && globalPosition.DistanceSquaredTo(_lastDrySamplePos) < 0.0025
            && Time.GetTicksMsec() - _lastDrySampleMs < 200UL)
        {
            return false;
        }
        Surface = double.NegativeInfinity;
        if (_volumes.Count > 0)
        {
            _volumes.RemoveWhere(static volume => !GodotObject.IsInstanceValid(volume));
            foreach (var volume in _volumes)
                Surface = Math.Max(Surface, volume.SurfaceHeight);
        }
        var column = GameWater.Sample(globalPosition);
        WaterTypeKey = ResolveWaterFormKey(column);
        InWater = _volumes.Count > 0 || (column.Valid && column.InWater);
        if (column.Valid && !float.IsNaN(column.SurfaceY))
            Surface = Math.Max(Surface, column.SurfaceY);
        bool legacyDepth = globalPosition.Y + standHeight * 0.55f < Surface;
        bool actorSwimming = GameWater.Available && _actor is { Registered: true, Swimming: true };
        bool swimming = !inPowerArmor && (legacyDepth || actorSwimming);
        if (_volumes.Count == 0 && !column.Valid && !swimming)
        {
            _lastDrySamplePos = globalPosition;
            _lastDrySampleMs = Time.GetTicksMsec();
            _hasDrySample = true;
        }
        else
        {
            _hasDrySample = false;
        }
        if (swimming == IsSwimming) return false;
        IsSwimming = swimming;
        return true;
    }

    private string ResolveWaterFormKey(WaterSample column)
    {
        foreach (var volume in _volumes)
        {
            if (!GodotObject.IsInstanceValid(volume)) continue;
            if (!string.IsNullOrWhiteSpace(volume.WaterFormKey)) return volume.WaterFormKey.Trim();
        }
        return column.Valid ? column.WaterTypeKey ?? "" : "";
    }
}
