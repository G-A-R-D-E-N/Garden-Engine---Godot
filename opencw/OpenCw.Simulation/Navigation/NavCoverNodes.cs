using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Navigation;

public enum CoverHeight
{
    Low,
    High,
    Ledge,
}

public readonly record struct NavCoverPoint(float X, float Y, float Z);

public readonly record struct NavCoverThreat(float X, float Z);

public readonly record struct NavCoverEdge(float Ax, float Ay, float Az, float Bx, float By, float Bz)
{
    public (float X, float Y, float Z) Midpoint => ((Ax + Bx) * 0.5f, (Ay + By) * 0.5f, (Az + Bz) * 0.5f);

    public NavCoverEdge Scaled(float scale) => new(Ax * scale, Ay * scale, Az * scale, Bx * scale, By * scale, Bz * scale);

    public NavCoverEdge Moved(float x, float y, float z) => new(Ax + x, Ay + y, Az + z, Bx + x, By + y, Bz + z);
}

public readonly record struct NavCoverNode(
    string Navmesh,
    int Triangle,
    NavCoverEdge Edge,
    byte Flags,
    CoverHeight Height)
{
    public const byte LedgeFlag = 0x01;
    public const byte HighFlag = 0x04;

    public float Ax => Edge.Ax;
    public float Ay => Edge.Ay;
    public float Az => Edge.Az;
    public float Bx => Edge.Bx;
    public float By => Edge.By;
    public float Bz => Edge.Bz;

    public (float X, float Y, float Z) Midpoint => Edge.Midpoint;

    public (float X, float Y, float Z) StandPosition(float threatX, float threatZ, float standOffMeters)
    {
        var (mx, my, mz) = Midpoint;
        float nx = 0f, nz = 1f;
        float ex = Edge.Bx - Edge.Ax, ez = Edge.Bz - Edge.Az;
        float lenSq = ex * ex + ez * ez;
        if (lenSq > 1e-9f && float.IsFinite(standOffMeters))
        {
            float inv = 1f / MathF.Sqrt(lenSq);
            float px = -ez * inv, pz = ex * inv;
            if (px * (mx - threatX) + pz * (mz - threatZ) < 0f) { px = -px; pz = -pz; }
            nx = px; nz = pz;
        }
        float off = float.IsFinite(standOffMeters) && standOffMeters > 0f ? standOffMeters : 0f;
        return (mx + nx * off, my, mz + nz * off);
    }
}

public readonly record struct NavCoverSettings(float MinFacingDot, float StandOffMeters, float MaxSearchMeters, float HighBonusMeters, float LedgeBonusMeters, float ReservedPenaltyMeters)
{
    public const string MinFacingDotSetting = "fNavCoverMinFacingDot";
    public const string StandOffSetting = "fNavCoverStandOffMeters";
    public const string MaxSearchSetting = "fNavCoverMaxSearchMeters";
    public const string HighBonusSetting = "fNavCoverHighBonusMeters";
    public const string LedgeBonusSetting = "fNavCoverLedgeBonusMeters";
    public const string ReservedPenaltySetting = "fNavCoverReservedPenaltyMeters";

    public const float UnsetReservedPenaltyMeters = float.NaN;

    public static readonly NavCoverSettings Default = new(float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, UnsetReservedPenaltyMeters);

    public static NavCoverSettings From(IRecordReader reader) => NavCoverSettingsReader.From(reader);

    public static NavCoverSettings From(Func<string, float?> readFloat) => NavCoverSettingsReader.From(readFloat);

    public static NavCoverSettings? Read(IRecordReader reader) => NavCoverSettingsReader.Read(reader);
}

public static class NavCoverSettingsReader
{
    public static NavCoverSettings From(IRecordReader reader) => Read(reader) ?? NavCoverSettings.Default;

    public static NavCoverSettings From(Func<string, float?> readFloat) => ReadValue(name => Pick(readFloat, name)) ?? NavCoverSettings.Default;

    public static NavCoverSettings? Read(IRecordReader reader) =>
        ReadValue(name => ReadRequired(reader, name));

    private static NavCoverSettings? ReadValue(Func<string, float?> readValue) =>
        ReadFacing(readValue) is { } facing
        && ReadSearch(readValue) is { } search
        && ReadBonuses(readValue) is { } bonuses
            ? new NavCoverSettings(facing, search.StandOff, search.MaxSearch, bonuses.High, bonuses.Ledge, ReadPenalty(readValue))
            : null;

    private static float? ReadFacing(Func<string, float?> readValue)
    {
        if (readValue(NavCoverSettings.MinFacingDotSetting) is not { } facing) return null;
        return facing is >= 0f and <= 1f ? facing : null;
    }

    private static (float StandOff, float MaxSearch)? ReadSearch(Func<string, float?> readValue)
    {
        if (readValue(NavCoverSettings.StandOffSetting) is not { } standOff) return null;
        if (readValue(NavCoverSettings.MaxSearchSetting) is not { } maxSearch) return null;
        return (standOff, maxSearch);
    }

    private static (float High, float Ledge)? ReadBonuses(Func<string, float?> readValue)
    {
        if (readValue(NavCoverSettings.HighBonusSetting) is not { } high) return null;
        if (readValue(NavCoverSettings.LedgeBonusSetting) is not { } ledge) return null;
        return (high, ledge);
    }

    private static float ReadPenalty(Func<string, float?> readValue) =>
        readValue(NavCoverSettings.ReservedPenaltySetting) is { } penalty && float.IsFinite(penalty) && penalty >= 0f ? penalty : NavCoverSettings.UnsetReservedPenaltyMeters;

    private static float? ReadRequired(IRecordReader reader, string editorId)
    {
        float value = GmstSettings.Float(reader, editorId, float.NaN);
        return float.IsFinite(value) && value >= 0f ? value : null;
    }

    private static float? Pick(Func<string, float?> readFloat, string name)
    {
        try
        {
            var value = readFloat(name);
            return value is { } v && float.IsFinite(v) && v >= 0f ? v : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public readonly record struct NavCoverQuery(NavCoverPoint Self, NavCoverThreat Threat, NavCoverSettings Settings)
{
    public NavCoverQuery(NavCoverPoint self, NavCoverThreat threat)
        : this(self, threat, NavCoverSettings.Default) { }
}

public readonly record struct NavCoverScoreInput(NavCoverQuery Query, bool ReservedByOther);

public static class NavCoverMeta
{
    public static NavCoverNode? Parse(string? meta)
    {
        if (string.IsNullOrWhiteSpace(meta)) return null;
        var parts = meta.Split('|');
        if (parts.Length != 5 || string.IsNullOrWhiteSpace(parts[0]) || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int triangle) || triangle < 0) return null;
        if (!TryVec(parts[2], out float ax, out float ay, out float az) || !TryVec(parts[3], out float bx, out float by, out float bz)) return null;
        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int flags) || flags < 0 || flags > 255) return null;
        byte f = (byte)flags;
        return new NavCoverNode(parts[0], triangle, new NavCoverEdge(ax, ay, az, bx, by, bz), f, NavCoverRules.HeightOf(f));
    }

    private static bool TryVec(string s, out float x, out float y, out float z)
    {
        x = y = z = 0f;
        var p = s.Split(',');
        return p.Length == 3
            && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) && float.IsFinite(x)
            && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) && float.IsFinite(y)
            && float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z) && float.IsFinite(z);
    }
}



public static class NavCoverRules
{
    public static readonly NavCoverSettings NoSettings = new(float.NaN, float.NaN, float.NaN, 0f, 0f, NavCoverSettings.UnsetReservedPenaltyMeters);

    public const float DefaultMaxSearchMeters = 30f;
    public const float DefaultStandOffMeters = 0.45f;
    public const float MinFacingDot = 0.25f;
    public const float HighBonusMeters = 4f;
    public const float LedgeBonusMeters = 2f;

    public static CoverHeight HeightOf(byte flags) =>
        (flags & NavCoverNode.LedgeFlag) != 0 ? CoverHeight.Ledge
        : (flags & NavCoverNode.HighFlag) != 0 ? CoverHeight.High
        : CoverHeight.Low;

    public static float EffectiveMaxSearchMeters(float maxSearchMeters) =>
        float.IsNaN(maxSearchMeters) || maxSearchMeters <= 0f && !float.IsPositiveInfinity(maxSearchMeters) ? DefaultMaxSearchMeters : maxSearchMeters;

    public static float FacingDot(in NavCoverNode cover, float threatX, float threatZ)
    {
        var (mx, _, mz) = cover.Midpoint;
        if (!IsFinitePair(mx, mz) || !IsFinitePair(threatX, threatZ)) return 0f;
        float ex = cover.Bx - cover.Ax, ez = cover.Bz - cover.Az;
        float tx = mx - threatX, tz = mz - threatZ;
        float elenSq = ex * ex + ez * ez;
        float tlenSq = tx * tx + tz * tz;
        if (elenSq <= 1e-9f || tlenSq <= 1e-9f) return 0f;
        float inv = 1f / MathF.Sqrt(elenSq * tlenSq);
        float dot = (-ez * tx + ex * tz) * inv;
        return float.IsFinite(dot) ? MathF.Abs(dot) : 0f;
    }

    public static float Score(in NavCoverNode cover, in NavCoverScoreInput input)
    {
        var query = input.Query;
        if (!IsScoreable(cover, query)) return float.PositiveInfinity;
        var (mx, my, mz) = cover.Midpoint;
        float dist = Distance(query.Self, mx, my, mz);
        float max = EffectiveMaxSearchMeters(query.Settings.MaxSearchMeters);
        if (float.IsNaN(max) || max <= 0f) return float.PositiveInfinity;
        if (max != float.PositiveInfinity && dist > max) return float.PositiveInfinity;
        float score = dist - HeightBonus(cover.Height, query.Settings) + ReservedPenalty(input, query.Settings, dist);
        return float.IsFinite(score) ? score : float.PositiveInfinity;
    }

    private static float ReservedPenalty(in NavCoverScoreInput input, in NavCoverSettings settings, float dist)
    {
        if (!input.ReservedByOther) return 0f;
        float penalty = settings.ReservedPenaltyMeters;
        if (!float.IsFinite(penalty) || penalty < 0f) return float.PositiveInfinity;
        double headroom = (double)float.MaxValue - penalty;
        return dist > headroom ? float.PositiveInfinity : penalty;
    }

    public static NavCoverNode? Best(
        IReadOnlyList<NavCoverNode> covers,
        in NavCoverQuery query,
        Func<NavCoverNode, bool>? reservedByOther = null)
    {
        NavCoverNode? best = null;
        float bestScore = float.PositiveInfinity;
        for (int i = 0; i < covers.Count; i++)
        {
            var cover = covers[i];
            float score = Score(cover, new NavCoverScoreInput(query, reservedByOther?.Invoke(cover) == true));
            if (score < bestScore) { bestScore = score; best = cover; }
        }
        return best;
    }

    // Constraint: NVNM tail = u32 count + 8-byte covers (u16 a, u16 b, 4 data), u32 count + 4-byte map rows (u16 triangle*4+edge, u16 cover); Radicle src/navmesh/mesh.cpp.
    public static NavCoverNode[] ParseTail(string navmesh, ReadOnlySpan<byte> tail, ReadOnlySpan<float> vertices)
    {
        if (!TryTable(ref tail, 8, out var covers) || !TryTable(ref tail, 4, out var map)) return [];
        var nodes = new List<NavCoverNode>(map.Length / 4);
        for (int i = 0; i < map.Length; i += 4)
        {
            int triangle = BinaryPrimitives.ReadUInt16LittleEndian(map[i..]) >> 2;
            int cover = BinaryPrimitives.ReadUInt16LittleEndian(map[(i + 2)..]) * 8;
            if (cover >= covers.Length) continue;
            int a = BinaryPrimitives.ReadUInt16LittleEndian(covers[cover..]), b = BinaryPrimitives.ReadUInt16LittleEndian(covers[(cover + 2)..]);
            if (a == b || a * 3 + 2 >= vertices.Length || b * 3 + 2 >= vertices.Length) continue;
            byte flags = covers[cover + 4];
            nodes.Add(new NavCoverNode(navmesh, triangle, EdgeAt(vertices, a, b), flags, HeightOf(flags)));
        }
        return nodes.ToArray();
    }

    private static bool TryTable(ref ReadOnlySpan<byte> tail, int stride, out ReadOnlySpan<byte> rows)
    {
        rows = default;
        if (tail.Length < 4) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(tail);
        if (count > (uint)((tail.Length - 4) / stride)) return false;
        rows = tail.Slice(4, (int)count * stride);
        tail = tail[(4 + rows.Length)..];
        return true;
    }

    private static bool IsFinitePair(float x, float z) => float.IsFinite(x) && float.IsFinite(z);

    private static bool IsScoreable(in NavCoverNode cover, in NavCoverQuery query)
    {
        var (mx, my, mz) = cover.Midpoint;
        bool finiteMidpoint = float.IsFinite(mx) && float.IsFinite(my) && float.IsFinite(mz);
        bool finiteSelf = float.IsFinite(query.Self.X) && float.IsFinite(query.Self.Y) && float.IsFinite(query.Self.Z);
        bool finiteThreat = IsFinitePair(query.Threat.X, query.Threat.Z);
        return finiteMidpoint && finiteSelf && finiteThreat
            && FacingDot(cover, query.Threat.X, query.Threat.Z) >= EffectiveMinFacingDot(query.Settings.MinFacingDot);
    }

    private static float Distance(in NavCoverPoint self, float mx, float my, float mz)
    {
        float dx = mx - self.X, dy = my - self.Y, dz = mz - self.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static float EffectiveMinFacingDot(float minFacingDot) =>
        float.IsFinite(minFacingDot) ? Math.Clamp(minFacingDot, 0f, 1f) : MinFacingDot;

    private static float HeightBonus(CoverHeight height, in NavCoverSettings settings) => height switch
    {
        CoverHeight.High => IsScoreableBonus(settings.HighBonusMeters) ? settings.HighBonusMeters : HighBonusMeters,
        CoverHeight.Ledge => IsScoreableBonus(settings.LedgeBonusMeters) ? settings.LedgeBonusMeters : LedgeBonusMeters,
        _ => 0f,
    };

    private static bool IsScoreableBonus(float bonusMeters) => float.IsFinite(bonusMeters) && bonusMeters >= 0f;

    private static NavCoverEdge EdgeAt(ReadOnlySpan<float> vertices, int a, int b) => new(
        vertices[a * 3], vertices[a * 3 + 1], vertices[a * 3 + 2],
        vertices[b * 3], vertices[b * 3 + 1], vertices[b * 3 + 2]);
}

public sealed class NavCoverReservations
{
    private readonly Dictionary<string, string> _holders = new(StringComparer.Ordinal);

    public static string Key(in NavCoverNode cover) =>
        FormattableString.Invariant($"{cover.Navmesh}|{cover.Triangle}|{cover.Ax:F2},{cover.Ay:F2},{cover.Az:F2}>{cover.Bx:F2},{cover.By:F2},{cover.Bz:F2}");

    public bool TryReserve(string actorKey, in NavCoverNode cover)
    {
        if (string.IsNullOrEmpty(actorKey)) return false;
        string key = Key(cover);
        if (_holders.TryGetValue(key, out var holder) && holder != actorKey) return false;
        Release(actorKey);
        _holders[key] = actorKey;
        return true;
    }

    public bool IsReservedByOther(string actorKey, in NavCoverNode cover) =>
        _holders.TryGetValue(Key(cover), out var holder) && holder != actorKey;

    public void Release(string actorKey)
    {
        if (string.IsNullOrEmpty(actorKey)) return;
        string? found = null;
        foreach (var pair in _holders)
            if (pair.Value == actorKey) { found = pair.Key; break; }
        if (found is not null) _holders.Remove(found);
    }
}
