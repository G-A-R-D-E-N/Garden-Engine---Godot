using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Interaction;

public static class StartupImageSpaceDispatch
{
    public static void Change(ImageSpaceModifierBlender modifiers, string? modifier, bool active, double seconds)
    {
        if (active)
        {
            if (!string.IsNullOrWhiteSpace(modifier))
                modifiers.ApplyCrossFade(modifier, seconds);
            return;
        }
        if (modifier is null)
        {
            modifiers.RemoveCrossFade(seconds);
            return;
        }
        if (!string.IsNullOrWhiteSpace(modifier))
            modifiers.Remove(modifier);
    }

    public static void Pop(ImageSpaceModifierBlender modifiers, string from, string? target, double strength)
    {
        if (string.IsNullOrWhiteSpace(from)) return;
        modifiers.PopTo(from, target, strength);
    }
}

public readonly record struct PreloadTargetPlan(
    string ReferenceKey,
    string? CellKey,
    bool IsInterior,
    double X,
    double Y,
    double Z,
    bool HasCoordinates);

public static class StartupPreloadPlanner
{
    public static PreloadTargetPlan Plan(
        string reference,
        string? cellKey,
        bool isInterior,
        (double X, double Y, double Z)? position)
    {
        var key = PlayTravelRouter.NormalizeKey(reference);
        return position is { } at
            ? new PreloadTargetPlan(key, cellKey, isInterior, at.X, at.Y, at.Z, true)
            : new PreloadTargetPlan(key, cellKey, isInterior, 0.0, 0.0, 0.0, false);
    }

    public static IReadOnlyList<(int X, int Y)> ExteriorRing(int centerX, int centerY, int radius = 1)
    {
        var r = Math.Max(0, radius);
        var cells = new List<(int X, int Y)>((2 * r + 1) * (2 * r + 1));
        for (int dy = -r; dy <= r; dy++)
        {
            for (int dx = -r; dx <= r; dx++)
                cells.Add((centerX + dx, centerY + dy));
        }
        cells.Sort((a, b) =>
        {
            int da = (a.X - centerX) * (a.X - centerX) + (a.Y - centerY) * (a.Y - centerY);
            int db = (b.X - centerX) * (b.X - centerX) + (b.Y - centerY) * (b.Y - centerY);
            int cmp = da.CompareTo(db);
            if (cmp != 0) return cmp;
            cmp = a.X.CompareTo(b.X);
            return cmp != 0 ? cmp : a.Y.CompareTo(b.Y);
        });
        return cells;
    }

    public static bool Execute(
        string reference,
        Action<string>? notifyWorldMutation,
        Func<string, PreloadTargetPlan?> resolveTarget,
        Action<PreloadTargetPlan>? requestScenePreload)
    {
        if (string.IsNullOrWhiteSpace(reference)) return false;
        notifyWorldMutation?.Invoke(reference);
        var plan = resolveTarget(reference);
        if (plan is null) return false;
        requestScenePreload?.Invoke(plan.Value);
        return true;
    }
}

public readonly record struct PathStamp(bool Exists, long LastWriteUtcTicks, long SizeOrCount);

public sealed class StampedResourceCache<TValue> where TValue : class
{
    private string? _path;
    private PathStamp _stamp;
    private bool _populated;
    private TValue? _value;

    public TValue? GetOrLoad(
        string path,
        PathStamp stamp,
        Func<string, (TValue? Value, string? Error)> loader,
        Action<string>? onError = null)
    {
        if (_populated && string.Equals(_path, path, StringComparison.OrdinalIgnoreCase) && _stamp == stamp)
            return _value;

        var (value, error) = loader(path);
        _path = path;
        _stamp = stamp;
        _value = value;
        _populated = true;
        if (value is null && !string.IsNullOrWhiteSpace(error))
            onError?.Invoke(error);
        return _value;
    }
}

public readonly record struct LosPoint(double X, double Y, double Z);

public readonly record struct LosSubject(string Key, LosPoint Origin, bool IsActor, bool IsInMemory);

public enum LosHitKind
{
    Clear,
    Target,
    Obstruction,
}

public static class DirectLosEvaluator
{
    public const double ActorEyeHeight = 1.6;
    public const double ActorTargetHeight = 1.2;
    public const double CoincidentDistanceSquared = 1e-6;

    public static bool Evaluate(
        LosSubject? viewer,
        LosSubject? target,
        string sourceNode,
        string targetNode,
        Func<string, string, LosPoint?> resolveNamedNode,
        Func<LosPoint, LosPoint, LosHitKind> castRay)
    {
        if (viewer is null || target is null || !viewer.Value.IsInMemory || !target.Value.IsInMemory)
            return false;
        if (string.Equals(PlayTravelRouter.NormalizeKey(viewer.Value.Key), PlayTravelRouter.NormalizeKey(target.Value.Key), StringComparison.OrdinalIgnoreCase))
            return true;
        var from = ResolveEndpoint(viewer.Value, sourceNode, isSource: true, resolveNamedNode);
        var to = ResolveEndpoint(target.Value, targetNode, isSource: false, resolveNamedNode);
        if (!IsFinite(from) || !IsFinite(to))
            return false;
        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        double dz = to.Z - from.Z;
        if (dx * dx + dy * dy + dz * dz <= CoincidentDistanceSquared)
            return true;
        return castRay(from, to) is LosHitKind.Clear or LosHitKind.Target;
    }

    public static LosPoint ResolveEndpoint(
        LosSubject subject,
        string nodeName,
        bool isSource,
        Func<string, string, LosPoint?> resolveNamedNode)
    {
        if (!string.IsNullOrWhiteSpace(nodeName) && resolveNamedNode(subject.Key, nodeName) is { } named)
            return named;
        if (!subject.IsActor)
            return subject.Origin;
        double lift = isSource ? ActorEyeHeight : ActorTargetHeight;
        return new LosPoint(subject.Origin.X, subject.Origin.Y + lift, subject.Origin.Z);
    }

    private static bool IsFinite(LosPoint p) =>
        double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
}
