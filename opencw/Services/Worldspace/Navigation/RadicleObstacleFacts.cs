using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Navigation;

public sealed class RadicleObstacleFacts
{
    private static readonly RadicleObstacleFacts None = new(string.Empty, 0f, null, false);

    private readonly NavPlacedBounds? _local;

    private RadicleObstacleFacts(string signature, float metresPerUnit, NavPlacedBounds? bounds, bool structural)
    {
        Signature = signature;
        MetresPerUnit = metresPerUnit;
        _local = bounds;
        Structural = structural;
    }

    public string Signature { get; }
    public float MetresPerUnit { get; }
    public bool Structural { get; }
    private NavPlacedBounds? Local => _local;

    public NavPlacedBounds? LocalBounds() => Local;

    public static RadicleObstacleFacts Of(string? baseKey)
    {
        if (string.IsNullOrWhiteSpace(baseKey)) return None;
        RadicleObstacleFacts? facts = null;
        PlayRecordAccess.TryReadActiveRecords(records => Of(new RadicleRecordReader(records), baseKey), out facts, ex => Godot.GD.PushWarning($"RadicleObstacleFacts.Of record read failed: {ex.Message}"));
        return facts ?? None;
    }

    public static RadicleObstacleFacts Of(IRecordReader reader, string baseKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(baseKey)) return None;
        var signature = reader.Signature(baseKey) ?? string.Empty;
        if (string.IsNullOrEmpty(signature)) return None;
        NavPlacedBounds? local = null;
        if (ClutterBodies.ObndScalarsOf(baseKey, reader) is { } values
            && ObndBounds.TryFromScalarList(values, out var obnd)
            && NavObstacleBounds.TryFromObnd(ToGodotPlacedBounds(obnd), WorldScale.Fo4ToGodot, out var placed))
            local = placed;
        bool structural = local is { } b
            && NavGeometryHarvest.IsStructuralBuild(new NavAabb(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ));
        return new RadicleObstacleFacts(signature, WorldScale.Fo4ToGodot, local, structural);
    }

    private static NavPlacedBounds ToGodotPlacedBounds(ObndBounds obnd) =>
        new(
            (float)obnd.MinX,
            (float)obnd.MinZ,
            (float)(-obnd.MaxY),
            (float)obnd.MaxX,
            (float)obnd.MaxZ,
            (float)(-obnd.MinY));
}
