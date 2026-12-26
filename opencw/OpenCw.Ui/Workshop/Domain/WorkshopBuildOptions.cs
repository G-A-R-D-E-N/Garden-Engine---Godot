namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;

public sealed class WorkshopBuildOptions
{
    public const double DefaultGridSize = 0.5;
    public const double MinGridSize = 0.1;
    public const double MaxGridSize = 4.0;
    public const double DefaultRotationStepDegrees = 15.0;
    public const double DefaultFineRotationStepDegrees = 5.0;
    public const double QuickRotationStepDegrees = 90.0;
    public static readonly double[] GridPresets = [0.25, 0.5, 1.0, 2.0];
    public static readonly string[] LayerPresets = [BuiltObjectLedger.DefaultLayer, "Structure", "Lighting", "Defense", "Decor"];

    private bool _placeInRed;
    private bool _unlimitedBuildLimit;
    private bool _allowOutsideArea;
    private bool _freeBuild;
    private bool _extendedReach;
    private bool _snapToGrid;
    private bool _alignToSurface;
    private bool _scrapAnything;
    private bool _flycam;
    private bool _freezeTime;
    private bool _buildDaylight;
    private bool _wirelessPower;
    private bool _longWires;
    private string _activeLayer = BuiltObjectLedger.DefaultLayer;
    private readonly HashSet<string> _hiddenLayers = new(StringComparer.OrdinalIgnoreCase);
    private double _gridSize = DefaultGridSize;

    public event Action? Changed;

    public bool PlaceInRed
    {
        get => _placeInRed;
        set { if (_placeInRed != value) { _placeInRed = value; Changed?.Invoke(); } }
    }

    public bool UnlimitedBuildLimit
    {
        get => _unlimitedBuildLimit;
        set { if (_unlimitedBuildLimit != value) { _unlimitedBuildLimit = value; Changed?.Invoke(); } }
    }

    public bool AllowOutsideArea
    {
        get => _allowOutsideArea;
        set { if (_allowOutsideArea != value) { _allowOutsideArea = value; Changed?.Invoke(); } }
    }

    public bool FreeBuild
    {
        get => _freeBuild;
        set { if (_freeBuild != value) { _freeBuild = value; Changed?.Invoke(); } }
    }

    public bool ExtendedReach
    {
        get => _extendedReach;
        set { if (_extendedReach != value) { _extendedReach = value; Changed?.Invoke(); } }
    }

    public bool SnapToGrid
    {
        get => _snapToGrid;
        set { if (_snapToGrid != value) { _snapToGrid = value; Changed?.Invoke(); } }
    }

    public bool AlignToSurface
    {
        get => _alignToSurface;
        set { if (_alignToSurface != value) { _alignToSurface = value; Changed?.Invoke(); } }
    }

    public bool ScrapAnything
    {
        get => _scrapAnything;
        set { if (_scrapAnything != value) { _scrapAnything = value; Changed?.Invoke(); } }
    }

    public bool Flycam
    {
        get => _flycam;
        set { if (_flycam != value) { _flycam = value; Changed?.Invoke(); } }
    }

    public bool FreezeTime
    {
        get => _freezeTime;
        set { if (_freezeTime != value) { _freezeTime = value; Changed?.Invoke(); } }
    }

    public bool BuildDaylight
    {
        get => _buildDaylight;
        set { if (_buildDaylight != value) { _buildDaylight = value; Changed?.Invoke(); } }
    }

    public bool WirelessPower
    {
        get => _wirelessPower;
        set { if (_wirelessPower != value) { _wirelessPower = value; Changed?.Invoke(); } }
    }

    public bool LongWires
    {
        get => _longWires;
        set { if (_longWires != value) { _longWires = value; Changed?.Invoke(); } }
    }

    public string ActiveLayer
    {
        get => _activeLayer;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? BuiltObjectLedger.DefaultLayer : value.Trim();
            if (!string.Equals(_activeLayer, next, StringComparison.Ordinal)) { _activeLayer = next; Changed?.Invoke(); }
        }
    }

    public IReadOnlySet<string> HiddenLayers => _hiddenLayers;

    public bool IsLayerHidden(string layer) => _hiddenLayers.Contains(layer);

    public string CycleLayer()
    {
        var index = Array.FindIndex(LayerPresets, preset => string.Equals(preset, _activeLayer, StringComparison.OrdinalIgnoreCase));
        var next = LayerPresets[(index + 1) % LayerPresets.Length];
        _activeLayer = next;
        Changed?.Invoke();
        return next;
    }

    public bool ToggleLayerHidden(string? layer = null)
    {
        var target = string.IsNullOrWhiteSpace(layer) ? _activeLayer : layer.Trim();
        var hidden = _hiddenLayers.Add(target);
        if (!hidden) _hiddenLayers.Remove(target);
        Changed?.Invoke();
        return hidden;
    }

    public double CycleGridSize()
    {
        var index = Array.FindIndex(GridPresets, preset => Math.Abs(preset - _gridSize) < 0.01);
        var next = GridPresets[(index + 1) % GridPresets.Length];
        _snapToGrid = true;
        _gridSize = next;
        Changed?.Invoke();
        return next;
    }

    public double GridSize
    {
        get => _gridSize;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, MinGridSize, MaxGridSize) : DefaultGridSize;
            if (!clamped.Equals(_gridSize)) { _gridSize = clamped; Changed?.Invoke(); }
        }
    }

    public double RotationStepDegrees { get; set; } = DefaultRotationStepDegrees;

    public double FineRotationStepDegrees { get; set; } = DefaultFineRotationStepDegrees;

    public bool HasAnyOverride => _placeInRed || _unlimitedBuildLimit || _allowOutsideArea || _freeBuild || _extendedReach || _snapToGrid || _alignToSurface || _scrapAnything || _flycam || _freezeTime || _buildDaylight || _wirelessPower || _longWires || _hiddenLayers.Count > 0;

    public string FormatStatus(WorkshopGhostTransform? transform = null)
    {
        var tags = new List<string>();
        if (_placeInRed) tags.Add("Place in Red");
        if (_unlimitedBuildLimit) tags.Add("Unlimited Size");
        if (_allowOutsideArea) tags.Add("Outside Area");
        if (_freeBuild) tags.Add("Free Build");
        if (_flycam) tags.Add("Flycam");
        if (_wirelessPower) tags.Add("Wireless Power");
        else if (_longWires) tags.Add("Long Wires");
        if (_buildDaylight) tags.Add("Daylight");
        else if (_freezeTime) tags.Add("Time Frozen");
        if (_alignToSurface) tags.Add("Surface Align");
        if (_scrapAnything) tags.Add("Scrap Anything");
        if (!string.Equals(_activeLayer, BuiltObjectLedger.DefaultLayer, StringComparison.Ordinal))
            tags.Add("Layer: " + _activeLayer);
        if (_snapToGrid) tags.Add("Snap " + _gridSize.ToString("0.##", CultureInfo.InvariantCulture) + "m");
        if (transform is not null && Math.Abs(transform.Scale - 1.0) > 0.001)
            tags.Add("Scale " + ((int)Math.Round(transform.Scale * 100)).ToString(CultureInfo.InvariantCulture) + "%");
        if (transform is not null && Math.Abs(transform.HeightOffset) > 0.001)
            tags.Add("Height " + transform.HeightOffset.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + "m");
        return tags.Count == 0 ? string.Empty : string.Join(" | ", tags);
    }

    public string Signature() =>
        $"{_placeInRed}|{_unlimitedBuildLimit}|{_allowOutsideArea}|{_freeBuild}|{_extendedReach}|{_snapToGrid}|{_alignToSurface}|{_scrapAnything}|{_flycam}|{_freezeTime}|{_buildDaylight}|{_wirelessPower}|{_longWires}|{_activeLayer}|{_hiddenLayers.Count}|{_gridSize.ToString("R", CultureInfo.InvariantCulture)}";
}

public static class WorkshopPlacementPolicy
{
    public static PlacementStatus Effective(PlacementStatus raw, WorkshopBuildOptions? options)
    {
        if (options is null || raw == PlacementStatus.Valid)
            return raw;
        if (raw == PlacementStatus.BudgetFull && options.UnlimitedBuildLimit)
            return PlacementStatus.Valid;
        if (raw == PlacementStatus.OutsideArea && options.AllowOutsideArea)
            return PlacementStatus.Valid;
        if (raw == PlacementStatus.WireTooLong && (options.LongWires || options.WirelessPower))
            return PlacementStatus.Valid;
        return PlaceEverywherePolicy.ResolvePlacement(raw, options.PlaceInRed, options.AllowOutsideArea);
    }

    public static bool IsPowered(bool hasWiredPower, int settlementPowerProduced, int settlementPowerNeeded, WorkshopBuildOptions? options) =>
        hasWiredPower || (options?.WirelessPower == true && settlementPowerProduced > 0 && settlementPowerProduced >= settlementPowerNeeded);

    public static bool IsOverridden(PlacementStatus raw, WorkshopBuildOptions? options) =>
        raw != PlacementStatus.Valid && Effective(raw, options) == PlacementStatus.Valid;

    public static WorkshopItemStatus EffectiveItemStatus(WorkshopItemStatus status, WorkshopBuildOptions? options)
    {
        if (options is null || status == WorkshopItemStatus.Available)
            return status;
        if (status == WorkshopItemStatus.BudgetFull && options.UnlimitedBuildLimit)
            return WorkshopItemStatus.Available;
        if (options.FreeBuild && status is WorkshopItemStatus.LackingMaterials or WorkshopItemStatus.PerkRequired)
            return WorkshopItemStatus.Available;
        return status;
    }
}

public sealed class WorkshopGhostTransform
{
    public const double DefaultReach = 8.0;
    public const double ExtendedReachDistance = 24.0;
    public const double MinScale = 0.25;
    public const double MaxScale = 3.0;
    public const double ScaleStep = 0.1;
    public const double FineScaleStep = 0.05;
    public const double HeightStep = 0.25;
    public const double FineHeightStep = 0.05;
    public const double MinHeightOffset = -10.0;
    public const double MaxHeightOffset = 20.0;
    public const double DistanceStep = 0.5;
    public const double FineDistanceStep = 0.15;
    public const double MinDistanceOffset = -6.0;
    public const double MaxDistanceOffset = 16.0;

    public double YawOffset { get; private set; }

    public double Pitch { get; private set; }

    public double Roll { get; private set; }

    public double HeightOffset { get; private set; }

    public double DistanceOffset { get; private set; }

    public double Scale { get; private set; } = 1.0;

    public bool IsModified =>
        Math.Abs(YawOffset) > 1e-4
        || Math.Abs(Pitch) > 1e-4
        || Math.Abs(Roll) > 1e-4
        || Math.Abs(HeightOffset) > 1e-4
        || Math.Abs(DistanceOffset) > 1e-4
        || Math.Abs(Scale - 1.0) > 1e-4;

    public void RotateYaw(int direction, bool fine = false, WorkshopBuildOptions? options = null, bool quick90 = false) =>
        YawOffset = WrapAngle(YawOffset + direction * (quick90 ? WorkshopBuildOptions.QuickRotationStepDegrees * Math.PI / 180.0 : StepRadians(fine, options)));

    public void LoadFromBuilt(double pitch, double roll, double scale)
    {
        YawOffset = 0.0;
        Pitch = double.IsFinite(pitch) ? WrapAngle(pitch) : 0.0;
        Roll = double.IsFinite(roll) ? WrapAngle(roll) : 0.0;
        HeightOffset = 0.0;
        DistanceOffset = 0.0;
        Scale = double.IsFinite(scale) && scale > 0 ? Math.Clamp(scale, MinScale, MaxScale) : 1.0;
    }

    public void RotatePitch(int direction, bool fine = false, WorkshopBuildOptions? options = null) =>
        Pitch = WrapAngle(Pitch + direction * StepRadians(fine, options));

    public void RotateRoll(int direction, bool fine = false, WorkshopBuildOptions? options = null) =>
        Roll = WrapAngle(Roll + direction * StepRadians(fine, options));

    public void NudgeHeight(int direction, bool fine = false) =>
        HeightOffset = Math.Clamp(HeightOffset + direction * (fine ? FineHeightStep : HeightStep), MinHeightOffset, MaxHeightOffset);

    public void NudgeDistance(int direction, bool fine = false) =>
        DistanceOffset = Math.Clamp(DistanceOffset + direction * (fine ? FineDistanceStep : DistanceStep), MinDistanceOffset, MaxDistanceOffset);

    public void AdjustScale(int direction, bool fine = false) =>
        Scale = Math.Round(Math.Clamp(Scale + direction * (fine ? FineScaleStep : ScaleStep), MinScale, MaxScale), 3);

    public void Reset()
    {
        YawOffset = 0.0;
        Pitch = 0.0;
        Roll = 0.0;
        HeightOffset = 0.0;
        DistanceOffset = 0.0;
        Scale = 1.0;
    }

    public double EffectiveReach(WorkshopBuildOptions? options)
    {
        var baseReach = options?.ExtendedReach == true ? ExtendedReachDistance : DefaultReach;
        return Math.Clamp(baseReach + DistanceOffset, 1.5, ExtendedReachDistance + MaxDistanceOffset);
    }

    public static (double X, double Y, double Z) SnapPosition(double x, double y, double z, double gridSize)
    {
        if (!double.IsFinite(gridSize) || gridSize <= 0)
            return (x, y, z);
        return (
            Math.Round(x / gridSize) * gridSize,
            y,
            Math.Round(z / gridSize) * gridSize
        );
    }

    private static double StepRadians(bool fine, WorkshopBuildOptions? options)
    {
        var degrees = fine
            ? options?.FineRotationStepDegrees ?? WorkshopBuildOptions.DefaultFineRotationStepDegrees
            : options?.RotationStepDegrees ?? WorkshopBuildOptions.DefaultRotationStepDegrees;
        return degrees * Math.PI / 180.0;
    }

    private static double WrapAngle(double radians)
    {
        const double twoPi = Math.PI * 2.0;
        var wrapped = radians % twoPi;
        if (wrapped > Math.PI) wrapped -= twoPi;
        else if (wrapped < -Math.PI) wrapped += twoPi;
        return wrapped;
    }
}
}
