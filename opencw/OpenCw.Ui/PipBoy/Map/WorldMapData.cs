namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Papyrus.World;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed record WorldMapData(MapBounds Bounds, IReadOnlyList<MapMarker> Markers)
{
    public const double ViewWidth = 1280;
    public const double ViewHeight = 720;

    public const double OpenZoomT = 0.5;

    public static double MaxZoomFor(MapBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        var fit = Math.Min(ViewWidth / bounds.Width, ViewHeight / bounds.Height);
        var closest = ViewHeight / (WorldMapFeed.CellSize / 2);
        return Math.Max(fit, closest);
    }

    public const double LocalHalfExtent = 2 * WorldMapFeed.CellSize;

    public MapModel NewModel() => Fit(Bounds, Markers, true);

    public WorldMapData Within(MapBounds land)
    {
        var seen = new MapBounds(Math.Max(Bounds.MinX, land.MinX), Math.Max(Bounds.MinY, land.MinY), Math.Min(Bounds.MaxX, land.MaxX), Math.Min(Bounds.MaxY, land.MaxY));
        return seen.Width > 0 && seen.Height > 0 ? this with { Bounds = seen } : this;
    }

    private static MapModel Fit(MapBounds bounds, IEnumerable<MapMarker> markers, bool fill = false)
    {
        var fit = Math.Min(ViewWidth / bounds.Width, ViewHeight / bounds.Height);
        return new MapModel(bounds, ViewWidth, ViewHeight, markers, fit / 2, MaxZoomFor(bounds), fill);
    }
}

public sealed record MapTerrainGrid(int Width, int Height, float[] Heights, float Low, float High, MapBounds Rect)
{
    public (double X, double Y) Texel(double x, double y) =>
        ((x - Rect.MinX) / Rect.Width * Width - 0.5, (y - Rect.MinY) / Rect.Height * Height - 0.5);

    public double At(double x, double y)
    {
        var (u, v) = Texel(x, y);
        if (!double.IsFinite(u + v)) return 0;
        u = Math.Clamp(u, 0, Width - 1);
        v = Math.Clamp(v, 0, Height - 1);
        var (x0, y0) = ((int)u, (int)v);
        var (x1, y1) = (Math.Min(x0 + 1, Width - 1), Math.Min(y0 + 1, Height - 1));
        double Row(int row) => Heights[row * Width + x0] + (Heights[row * Width + x1] - Heights[row * Width + x0]) * (u - x0);
        return Row(y0) + (Row(y1) - Row(y0)) * (v - y0);
    }
}

public static class MapTerrain
{
    public const int MaxSide = 2048;

    public static MapTerrainGrid Rasterise(MapBounds bounds, double spacing, Func<long, long, float> sample)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentNullException.ThrowIfNull(sample);
        if (!(spacing > 0)) throw new ArgumentOutOfRangeException(nameof(spacing));
        var west = (long)Math.Round(bounds.MinX / spacing);
        var east = (long)Math.Round(bounds.MaxX / spacing);
        var north = (long)Math.Round(-bounds.MinY / spacing);
        var south = (long)Math.Round(-bounds.MaxY / spacing);
        var step = 1L;
        while (Math.Max(east - west, north - south) / step + 1 > MaxSide) step *= 2;
        var width = (int)((east - west) / step) + 1;
        var height = (int)((north - south) / step) + 1;
        var heights = new float[width * height];
        var (low, high) = (float.PositiveInfinity, float.NegativeInfinity);
        for (var py = 0; py < height; py++)
        {
            for (var px = 0; px < width; px++)
            {
                var value = sample(west + px * step, north - py * step);
                heights[py * width + px] = value;
                low = Math.Min(low, value);
                high = Math.Max(high, value);
            }
        }
        var half = step * spacing / 2;
        var rect = new MapBounds(west * spacing - half, -north * spacing - half,
                                 (west + (width - 1) * step) * spacing + half, -(north - (height - 1) * step) * spacing + half);
        return new MapTerrainGrid(width, height, heights, low, high, rect);
    }
}

public sealed record MapGroundLayout(string World, int OriginCellX, int OriginCellY, int MinSide, int MaxSide, int Texels = 512)
{
    public readonly record struct Block(int Side, int CellX, int CellY);

    public int Side(double pixelsPerUnit)
    {
        var side = MaxSide;
        while (side > MinSide && Texels / (side * WorldMapFeed.CellSize) < pixelsPerUnit) side /= 2;
        return side;
    }

    public IEnumerable<Block> Covering(int side, MapBounds area)
    {
        if (!(area.Width > 0) || !(area.Height > 0))
            yield break;
        var span = side * WorldMapFeed.CellSize;
        var west = (int)Math.Floor(area.MinX / span - (double)OriginCellX / side);
        var east = (int)Math.Ceiling(area.MaxX / span - (double)OriginCellX / side) - 1;
        var south = (int)Math.Floor(-area.MaxY / span - (double)OriginCellY / side);
        var north = (int)Math.Ceiling(-area.MinY / span - (double)OriginCellY / side) - 1;
        for (var y = north; y >= south; y--)
            for (var x = west; x <= east; x++)
                yield return new Block(side, OriginCellX + x * side, OriginCellY + y * side);
    }

    public IReadOnlyList<Block> Wanted(double pixelsPerUnit, MapBounds world, MapBounds view)
    {
        var wanted = Covering(MaxSide, world).ToList();
        var seen = new MapBounds(Math.Max(world.MinX, view.MinX), Math.Max(world.MinY, view.MinY), Math.Min(world.MaxX, view.MaxX), Math.Min(world.MaxY, view.MaxY));
        for (var side = MaxSide / 2; side >= Side(pixelsPerUnit); side /= 2)
            wanted.AddRange(Covering(side, seen));
        return wanted;
    }

    public MapBounds Rect(Block block) =>
        new(block.CellX * WorldMapFeed.CellSize, -(block.CellY + block.Side) * WorldMapFeed.CellSize,
            (block.CellX + block.Side) * WorldMapFeed.CellSize, -block.CellY * WorldMapFeed.CellSize);

    public string File(Block block) =>
        $"textures\\terrain\\{World}\\{World}.{block.Side}.{block.CellX}.{block.CellY}.dds".ToLowerInvariant();
}

public enum MapFeatureKind
{
    Road,
    Object,
}

public static class MapFeatures
{
    private static readonly string[] RoadFolders = { @"landscape\roads\", @"landscape\sidewalks\", @"landscape\rrtracks\" };

    public static MapFeatureKind? Kind(string? model, bool distantLod)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var folder = model.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
        if (folder.StartsWith(@"meshes\", StringComparison.Ordinal))
            folder = folder[7..];
        if (RoadFolders.Any(road => folder.StartsWith(road, StringComparison.Ordinal)))
            return MapFeatureKind.Road;
        return distantLod && !folder.StartsWith(@"landscape\", StringComparison.Ordinal) ? MapFeatureKind.Object : null;
    }

    public static (double X, double Y)[] Corners(double x, double y, (double X, double Y) east, (double X, double Y) north, double minX, double minY, double maxX, double maxY)
    {
        (double X, double Y) At(double across, double along) => (x + east.X * across + north.X * along, -(y + east.Y * across + north.Y * along));
        return new[] { At(minX, minY), At(maxX, minY), At(maxX, maxY), At(minX, maxY) };
    }
}

public static class MapSkyCamera
{
    public static double Size(MapModel map, double metresPerUnit) => map.ViewHeight / map.Zoom * metresPerUnit;

    public static (double X, double Z) Centre(MapModel map, double metresPerUnit) => (map.CenterX * metresPerUnit, map.CenterY * metresPerUnit);

    public static (double X, double Y) Screen(MapModel map, double x, double z, double metresPerUnit) =>
        map.WorldToScreen(x / metresPerUnit, z / metresPerUnit);

    public static double Fade(MapModel map, int loadedRadiusCells)
    {
        var loaded = 2 * loadedRadiusCells * WorldMapFeed.CellSize;
        return loaded > 0 ? Math.Clamp(4 - 4 * Math.Max(map.SpanX, map.SpanY) / map.Zoom / loaded, 0, 1) : 0;
    }
}

public static class MapHaze
{
    public const double ClearZoomT = 0.45;

    public static double Density(double zoomT) => double.IsFinite(zoomT) ? Math.Clamp(1 - zoomT / ClearZoomT, 0, 1) : 0;
}

public readonly record struct MapMarkerSwitches(bool Visible, bool CanTravelTo, bool ShowAllHidden);

public static class WorldMapFeed
{
    public const double CellSize = 4096;
    public const string MarkerType = "location";
    public const string UnnamedMarker = "Unnamed location";
    public const string NwCellXPath = "WRLD\\MapNwCellX";
    public const string NwCellYPath = "WRLD\\MapNwCellY";
    public const string SeCellXPath = "WRLD\\MapSeCellX";
    public const string SeCellYPath = "WRLD\\MapSeCellY";
    public const string MarkerIconPath = "REFR\\MapMarkerType";
    public const string MarkerFlagsPath = "REFR\\MapFlags";
    public const string WorldFlagsPath = "WRLD\\Flags";
    public const string PositionXPath = "TRNS\\PositionX";
    public const string PositionYPath = "TRNS\\PositionY";
    public const int UnknownIcon = -1;

    public static MapMarker Flagged(MapMarker marker, bool visible, bool canTravelTo, bool worldTravel) =>
        marker with { Visible = visible, CanTravelTo = canTravelTo, CanFastTravel = worldTravel && canTravelTo };

    public static WorldMapData? Read(IRecordReader records, string worldspaceId, Func<string, bool>? isDiscovered = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(worldspaceId);
        var effective = new RecordWorldspaceParents(records).EffectiveMap(worldspaceId);
        if (effective is null) return null;
        var bounds = new MapBounds(effective.NorthWestCellX * CellSize, -(effective.NorthWestCellY + 1) * CellSize,
            (effective.SouthEastCellX + 1) * CellSize, -effective.SouthEastCellY * CellSize);
        if (!(bounds.Width > 0) || !(bounds.Height > 0))
            return null;
        var canTravelWorld = records.WorldspaceAllowsFastTravel(effective.WorldspaceId)
            ?? records.WorldspaceAllowsFastTravel(worldspaceId)
            ?? !(RecordWorldspaceFastTravelBlocked(records, effective.WorldspaceId) ?? false);
        var markers = new List<MapMarker>();
        foreach (var id in records.WorldspaceMapMarkers(effective.WorldspaceId))
        {
            var marker = ReadMarker(records, effective, id, isDiscovered, canTravelWorld);
            if (marker is not null)
                markers.Add(marker);
        }
        return new WorldMapData(bounds, markers);
    }

    public static WorldMapData? Read(IRecordReader records, string worldspaceId, Func<string, MapMarkerState?> readMarker)
    {
        ArgumentNullException.ThrowIfNull(readMarker);
        return Read(records, worldspaceId, id => readMarker(id) is { Discovered: true });
    }

    private static MapMarker? ReadMarker(IRecordReader records, EffectiveMapData effective, string id, Func<string, bool>? isDiscovered, bool canTravelWorld)
    {
        var facts = records.MapMarker(id);
        if (Placement(records, id, facts) is not { } placed)
            return null;
        var (shiftedX, shiftedY) = effective.Offset.Shift(placed.X, placed.Y);
        var flags = MarkerSwitches(records, id, facts);
        var icon = facts?.Type ?? (Number(records.Scalar(id, MarkerIconPath)) is { } type ? (int)type : UnknownIcon);
        var discovered = isDiscovered is not null && isDiscovered(id);
        var marker = new MapMarker(id, MarkerName(records, id), MarkerType, shiftedX, -shiftedY,
            Discovered: discovered, Icon: icon, ShowAllHidden: flags.ShowAllHidden);
        return Flagged(marker, flags.Visible || discovered, flags.CanTravelTo, canTravelWorld);
    }

    private static (double X, double Y)? Placement(IRecordReader records, string id, MapMarkerFacts? facts)
    {
        double? x = facts?.X ?? Number(records.Scalar(id, PositionXPath));
        double? y = facts?.Y ?? Number(records.Scalar(id, PositionYPath));
        return (x, y) is ({ } placedX, { } placedY) ? (placedX, placedY) : null;
    }

    private static string MarkerName(IRecordReader records, string id) =>
        records.Name(id) is { Length: > 0 } full ? full
        : records.EditorId(id) is { Length: > 0 } editorId ? editorId
        : UnnamedMarker;

    private static MapMarkerSwitches MarkerSwitches(IRecordReader records, string id, MapMarkerFacts? facts)
    {
        var bits = Flags(records.Scalar(id, MarkerFlagsPath));
        return new MapMarkerSwitches(
            facts?.Visible ?? HasMarkerFlag(bits, MarkerFlagBit(records, "Visible", 1)),
            facts?.CanTravelTo ?? HasMarkerFlag(bits, MarkerFlagBit(records, "Can Travel To", 2)),
            facts?.ShowAllHidden ?? HasMarkerFlag(bits, MarkerFlagBit(records, "\"Show All\" Hidden", 4)));
    }

    private static bool HasMarkerFlag(long flags, long? mask) => mask is { } bit && (flags & bit) != 0;

    private static long? MarkerFlagBit(IRecordReader records, string name, long fallback)
    {
        var schema = global::Radicle.Interop.RecordFieldSchemaEx.Values("REFR", MarkerFlagsPath);
        foreach (var row in schema ?? [])
            if (row.Name.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                return row.Value;
        if (global::Radicle.Interop.RecordFieldSchemaEx.ValueOf("REFR", MarkerFlagsPath, name) is { } value)
            return value;
        return fallback;
    }

    private static bool? RecordWorldspaceFastTravelBlocked(IRecordReader records, string worldspaceId)
    {
        var bits = Number(records.Scalar(worldspaceId, WorldFlagsPath));
        if (bits is not { } flags) return null;
        var rows = global::Radicle.Interop.RecordFieldSchemaEx.Values("WRLD", WorldFlagsPath);
        if (rows is null) return null;
        foreach (var row in rows)
            if (row.Name.Contains("Fast Travel", StringComparison.OrdinalIgnoreCase) && ((long)flags & row.Value) != 0)
                return true;
        return false;
    }

    private static long Flags(string? text) => Number(text) is { } value ? (long)value : 0;

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}

public sealed class MapTravelRules : IMapTravelRules
{
    public const string NoExecutorReason = "Fast travel is not available yet";

    public const string DisabledReason = "Fast travel is disabled";

    private readonly Func<bool> _available;
    private readonly Func<MapMarker, TravelVerdict>? _eligibility;

    public MapTravelRules(bool executorAvailable)
        : this(() => executorAvailable, () => true)
    {
    }

    public MapTravelRules(Func<bool> executorAvailable, Func<bool>? travelAllowed = null, Func<MapMarker, TravelVerdict>? eligibility = null)
    {
        _available = executorAvailable ?? throw new ArgumentNullException(nameof(executorAvailable));
        TravelAllowed = travelAllowed ?? (() => true);
        _eligibility = eligibility;
    }

    public Func<bool> TravelAllowed { get; }

    public bool ExecutorAvailable => Safe(_available);

    public bool IsAllowed(MapMarker marker) => CanFastTravel(marker).Allowed;

    public TravelVerdict CanFastTravel(MapMarker marker)
    {
        if (!marker.Discovered || !marker.CanFastTravel)
            return TravelVerdict.No();
        if (!ExecutorAvailable)
            return TravelVerdict.No(NoExecutorReason);
        if (!Safe(TravelAllowed))
            return TravelVerdict.No(DisabledReason);
        return _eligibility is not null ? _eligibility(marker) : TravelVerdict.Yes;
    }

    private static bool Safe(Func<bool> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }
}

public sealed record CarryCapacitySettings(double? Base, double? Mult)
{
    public const string BaseSetting = "fAVDCarryWeightBase";
    public const string MultSetting = "fAVDCarryWeightMult";

    public static CarryCapacitySettings Read(IRecordReader records)
    {
        ArgumentNullException.ThrowIfNull(records);
        return new CarryCapacitySettings(Valid(GmstSettings.Float(records, BaseSetting, float.NaN)),
            GmstSettings.Float(records, MultSetting, float.NaN) is var mult && float.IsFinite(mult) && mult >= 0 ? mult : null);
    }

    public double? Capacity(double strength, double bonus = 0)
    {
        if (Base is not { } carryBase || Mult is not { } carryMult) return null;
        if (!double.IsFinite(carryBase + carryMult + strength + bonus) || strength < 0) return null;
        var capacity = carryBase + carryMult * strength + bonus;
        return double.IsFinite(capacity) ? Math.Max(capacity, 0) : null;
    }

    private static double? Valid(float value) => float.IsFinite(value) && value > 0 ? value : null;
}

public sealed record FastTravelParitySettings(double? SpeedMult, double? EnemyCheckDistance, double? FarTravelSpeed = null, CarryCapacitySettings? CarryCapacity = null, bool OverencumberedAllowed = false)
{
    public const string SpeedSetting = "fFastTravelSpeedMult";
    public const string EnemyCheckSetting = "fFastTravelEnemyCheckDistance";
    public const string FarTravelSetting = "fUDPFarTravelSpeed";

    public static FastTravelParitySettings Read(IRecordReader records)
    {
        ArgumentNullException.ThrowIfNull(records);
        return new FastTravelParitySettings(Positive(GmstSettings.Float(records, SpeedSetting, float.NaN)),
            Positive(GmstSettings.Float(records, EnemyCheckSetting, float.NaN)),
            Positive(GmstSettings.Float(records, FarTravelSetting, float.NaN)),
            CarryCapacitySettings.Read(records),
            GmstSettings.Int(records, FastTravelSettings.DisableWhenOverencumberedSetting) is 0);
    }

    public double? TravelHours(double distanceFo4Units, double walkFo4UnitsPerHour)
    {
        if (SpeedMult is not { } mult || mult <= 0 || !(walkFo4UnitsPerHour > 0) || !double.IsFinite(walkFo4UnitsPerHour)) return null;
        if (!double.IsFinite(distanceFo4Units) || distanceFo4Units < 0) return null;
        return distanceFo4Units / (walkFo4UnitsPerHour * mult);
    }

    public double? FarTravelHours(double walkFo4UnitsPerHour) =>
        FarTravelSpeed is { } speed && speed > 0 && walkFo4UnitsPerHour > 0 && double.IsFinite(walkFo4UnitsPerHour)
            ? 1.0 / speed
            : null;

    private static double? Positive(float value) => float.IsFinite(value) && value > 0 ? value : null;
}

public enum FastTravelBlockReason
{
    None,
    Undiscovered,
    MarkerDisabled,
    SurvivalMode,
    ScriptDisabled,
    InputDisabled,
    CellForbids,
    WorldspaceForbids,
    Airborne,
    Swimming,
    RestrainedOrInScene,
    TakingHealthDamage,
    Overencumbered,
    GuardsPursuing,
    InCombat,
    EnemiesNearby,
}

public sealed record FastTravelParityContext(bool CellForbids = false, bool InCombat = false, double? NearestEnemyDistance = null,
    double? CarryWeight = null, double? CarryCapacity = null, bool Survival = false, bool SurvivalWhitelisted = false)
{
    public bool ScriptDisabled { get; init; }
    public bool InputDisabled { get; init; }
    public bool WorldspaceForbids { get; init; }
    public bool TakingHealthDamage { get; init; }
    public bool IsAirborne { get; init; }
    public bool IsSwimming { get; init; }
    public bool IsRestrained { get; init; }
    public bool InScene { get; init; }
    public bool OverencumberedExempt { get; init; }
    public bool GuardsPursuing { get; init; }
}

public static class FastTravelEligibility
{
    public const string ScriptBlockReason = "Fast travel is currently unavailable from this location.";
    public const string DefaultReason = "You cannot fast travel at this time.";
    public const string AirborneReason = "You can't fast travel while jumping or falling.";
    public const string SwimmingReason = "You cannot fast travel while swimming.";
    public const string HealthDamageReason = "You cannot fast travel while taking health damage.";
    public const string AlarmReason = "You cannot fast travel while guards are pursuing you.";

    public static (TravelVerdict Verdict, FastTravelBlockReason Reason) Evaluate(MapMarker marker, FastTravelParityContext context, FastTravelParitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        if (!marker.Discovered) return (TravelVerdict.No(GameText.Of("sNoFastTravelUndiscovered", FastTravelEvaluator.UndiscoveredReason)), FastTravelBlockReason.Undiscovered);
        if (!marker.CanFastTravel) return (TravelVerdict.No(), FastTravelBlockReason.MarkerDisabled);
        if (context.Survival && !context.SurvivalWhitelisted && !OpenCommonwealth.Core.SurvivalGate.IsFastTravelWhitelisted(marker.Id))
            return (TravelVerdict.No(GameText.Of("sNoFastTravelSurvivalMode", FastTravelEvaluator.SurvivalReason)), FastTravelBlockReason.SurvivalMode);
        if (context.ScriptDisabled) return (TravelVerdict.No(GameText.Of("sNoFastTravelScriptBlock", ScriptBlockReason)), FastTravelBlockReason.ScriptDisabled);
        if (context.InputDisabled) return (TravelVerdict.No(GameText.Of("sNoFastTravelDefault", DefaultReason)), FastTravelBlockReason.InputDisabled);
        if (context.CellForbids) return (TravelVerdict.No(GameText.Of("sNoFastTravelCell", FastTravelEvaluator.CellReason)), FastTravelBlockReason.CellForbids);
        if (context.WorldspaceForbids) return (TravelVerdict.No(GameText.Of("sNoFastTravelCell", FastTravelEvaluator.CellReason)), FastTravelBlockReason.WorldspaceForbids);
        if (context.IsAirborne) return (TravelVerdict.No(GameText.Of("sNoFastTravelInAir", AirborneReason)), FastTravelBlockReason.Airborne);
        if (context.IsSwimming) return (TravelVerdict.No(GameText.Of("sNoFastTravelDefault", SwimmingReason)), FastTravelBlockReason.Swimming);
        if (context.IsRestrained || context.InScene) return (TravelVerdict.No(GameText.Of("sNoFastTravelDefault", DefaultReason)), FastTravelBlockReason.RestrainedOrInScene);
        if (context.TakingHealthDamage) return (TravelVerdict.No(GameText.Of("sNoFastTravelDefault", HealthDamageReason)), FastTravelBlockReason.TakingHealthDamage);
        if (!settings.OverencumberedAllowed && !context.OverencumberedExempt && FastTravelEvaluator.IsOverEncumbered(context))
            return (TravelVerdict.No(GameText.Of("sNoFastTravelOverencumbered", FastTravelEvaluator.OverEncumberedReason)), FastTravelBlockReason.Overencumbered);
        if (context.GuardsPursuing) return (TravelVerdict.No(GameText.Of("sNoFastTravelAlarm", AlarmReason)), FastTravelBlockReason.GuardsPursuing);
        if (context.InCombat) return (TravelVerdict.No(GameText.Of("sNoFastTravelCombat", FastTravelEvaluator.CombatReason)), FastTravelBlockReason.InCombat);
        if (FastTravelEvaluator.EnemyTooClose(context, settings)) return (TravelVerdict.No(GameText.Of("sNoFastTravelHostileActorsNear", FastTravelEvaluator.EnemyReason)), FastTravelBlockReason.EnemiesNearby);
        return (TravelVerdict.Yes, FastTravelBlockReason.None);
    }

    public static TravelVerdict Decide(MapMarker marker, FastTravelParityContext context, FastTravelParitySettings settings) =>
        Evaluate(marker, context, settings).Verdict;
}

public static class FastTravelEvaluator
{
    public const string ExemptValue = "FastTravelOverEncumbered";
    public const string CellReason = "You cannot fast travel from this location";
    public const string CombatReason = "You cannot fast travel during combat";
    public const string SurvivalReason = "Fast travel is unavailable in Survival mode";
    public const string OverEncumberedReason = "You are over-encumbered";
    public const string EnemyReason = "You cannot fast travel while enemies are nearby";
    public const string UndiscoveredReason = "Undiscovered location";

    public static TravelVerdict Decide(MapMarker marker, FastTravelParityContext context, FastTravelParitySettings settings) =>
        FastTravelEligibility.Decide(marker, context, settings);

    public static bool IsOverEncumbered(FastTravelParityContext context) =>
        context.CarryWeight is { } weight && context.CarryCapacity is { } capacity && capacity >= 0
        && double.IsFinite(weight) && weight > capacity;

    public static bool EnemyTooClose(FastTravelParityContext context, FastTravelParitySettings settings) =>
        settings.EnemyCheckDistance is { } check && context.NearestEnemyDistance is { } distance
        && double.IsFinite(distance) && distance <= check;

    public static double? DistanceFo4(double fromX, double fromY, double toX, double toY)
    {
        var dx = toX - fromX;
        var dy = toY - fromY;
        var squared = dx * dx + dy * dy;
        return double.IsFinite(squared) && double.IsFinite(fromX + fromY + toX + toY) ? Math.Sqrt(squared) : null;
    }
}

public sealed class ParityMapTravelRules : IMapTravelRules
{
    private readonly Func<FastTravelParityContext> _context;
    private readonly Func<FastTravelParitySettings> _settings;

    public ParityMapTravelRules(Func<FastTravelParityContext> context, Func<FastTravelParitySettings> settings)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public TravelVerdict CanFastTravel(MapMarker marker) =>
        FastTravelEvaluator.Decide(marker, _context(), _settings());
}

public sealed class MarkerDiscoveryTracker
{
    private readonly HashSet<string> _found = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _found.Count;

    public bool Contains(string id) => id is not null && _found.Contains(id);

    public void Reset() => _found.Clear();

    public bool MarkDiscovered(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        return _found.Add(id);
    }

    public MapMarker Apply(MapMarker marker) =>
        marker is not null && _found.Contains(marker.Id) ? marker with { Discovered = true } : marker;

    public IReadOnlyList<MapMarker> ApplyAll(IEnumerable<MapMarker> markers)
    {
        ArgumentNullException.ThrowIfNull(markers);
        var applied = new List<MapMarker>();
        foreach (var marker in markers)
            applied.Add(Apply(marker));
        return applied;
    }

    public IReadOnlyList<MapMarker> AdvanceAndApply(MapModel map, double x, double y, double radiusFo4Units)
    {
        ArgumentNullException.ThrowIfNull(map);
        var fresh = Advance(map.VisibleMarkers, x, y, radiusFo4Units);
        foreach (var marker in fresh)
            map.Upsert(marker);
        foreach (var marker in map.VisibleMarkers)
        {
            if (marker.Discovered) continue;
            var applied = Apply(marker);
            if (applied.Discovered) map.Upsert(applied);
        }
        return fresh;
    }

    public IReadOnlyList<MapMarker> Advance(IEnumerable<MapMarker> markers, double x, double y, double radiusFo4Units)
    {
        ArgumentNullException.ThrowIfNull(markers);
        var fresh = new List<MapMarker>();
        if (!double.IsFinite(x + y + radiusFo4Units) || radiusFo4Units < 0) return fresh;
        foreach (var marker in markers)
        {
            if (marker.Discovered)
            {
                _found.Add(marker.Id);
                continue;
            }
            if (_found.Contains(marker.Id)) continue;
            if (FastTravelEvaluator.DistanceFo4(x, y, marker.X, marker.Y) is { } distance && distance <= radiusFo4Units)
            {
                _found.Add(marker.Id);
                fresh.Add(marker with { Discovered = true });
            }
        }
        return fresh;
    }
}
}
