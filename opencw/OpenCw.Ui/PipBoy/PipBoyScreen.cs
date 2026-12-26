using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public readonly record struct PipBoyScreenInset(double Left, double Top, double Right, double Bottom)
{
    public double Width => 1 - Left - Right;

    public double Height => 1 - Top - Bottom;
}

public static class PipBoyScreen
{
    public const string ShapeName = "Screen_0";

    public const string GlowPrefix = "ScreenGlowEffect";

    private const int MaxTexture = 4096;

    private const int InsetSteps = 100;

    private const double HiddenEdge = 0.02;

    public static bool IsScreenShape(string nodeName) => string.Equals(nodeName, ShapeName, StringComparison.OrdinalIgnoreCase);

    public static bool IsGlowShape(string nodeName) => nodeName.StartsWith(GlowPrefix, StringComparison.OrdinalIgnoreCase);

    public static double TexelAspect(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector2> uvs, IReadOnlyList<int> indices)
    {
        double width = 0, height = 0;
        foreach (var (a, b, c) in Triangles(indices, positions.Count, Math.Min(positions.Count, uvs.Count)))
        {
            Vector3 e1 = positions[b] - positions[a], e2 = positions[c] - positions[a];
            Vector2 t1 = uvs[b] - uvs[a], t2 = uvs[c] - uvs[a];
            var det = t1.X * t2.Y - t2.X * t1.Y;
            if (Math.Abs(det) < 1e-12)
                continue;
            var area = Vector3.Cross(e1, e2).Length();
            width += area * ((e1 * t2.Y - e2 * t1.Y) / det).Length();
            height += area * ((e2 * t1.X - e1 * t2.X) / det).Length();
        }
        return width > 0 && height > 0 ? width / height : 1;
    }

    public static Vector2? UvAlong(Vector3 origin, Vector3 direction, IReadOnlyList<Vector3> positions, IReadOnlyList<Vector2> uvs, IReadOnlyList<int> indices)
    {
        Vector2? uv = null;
        var nearest = float.MaxValue;
        foreach (var (a, b, c) in Triangles(indices, positions.Count, Math.Min(positions.Count, uvs.Count)))
        {
            if (Hit(origin, direction, positions[a], positions[b], positions[c]) is not { } hit || hit.T >= nearest)
                continue;
            nearest = hit.T;
            uv = uvs[a] + (uvs[b] - uvs[a]) * hit.U + (uvs[c] - uvs[a]) * hit.V;
        }
        return uv;
    }

    public static PipBoyScreenInset VisibleInset(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector2> uvs, IReadOnlyList<int> indices, IReadOnlyList<Vector3> bezel)
    {
        if (bezel.Count < 3 || positions.Count < 3)
            return default;
        var normal = OutwardNormal(positions, indices, bezel);
        var cells = new Dictionary<(int, int), bool?>();
        int left = 0, top = 0, right = 0, bottom = 0;
        while (left + right < InsetSteps - 1 && top + bottom < InsetSteps - 1)
        {
            double l = Hidden(left, true), r = Hidden(InsetSteps - 1 - right, true);
            double t = Hidden(top, false), b = Hidden(InsetSteps - 1 - bottom, false);
            var worst = Math.Max(Math.Max(l, r), Math.Max(t, b));
            if (worst <= HiddenEdge)
                break;
            if (worst == l)
                left++;
            else if (worst == r)
                right++;
            else if (worst == t)
                top++;
            else
                bottom++;
        }
        const double step = 1.0 / InsetSteps;
        return left + right < InsetSteps - 1 && top + bottom < InsetSteps - 1
            ? new PipBoyScreenInset(left * step, top * step, right * step, bottom * step)
            : default;

        double Hidden(int line, bool column)
        {
            int from = column ? top : left, to = InsetSteps - (column ? bottom : right), seen = 0, hidden = 0;
            for (var i = from; i < to; i++)
            {
                var (x, y) = column ? (line, i) : (i, line);
                if (!cells.TryGetValue((x, y), out var covered))
                {
                    var uv = new Vector2((x + 0.5f) / InsetSteps, (y + 0.5f) / InsetSteps);
                    cells[(x, y)] = covered = Locate(uv, uvs, indices, Math.Min(positions.Count, uvs.Count)) is { } at
                        ? Blocked(positions[at.A] + (positions[at.B] - positions[at.A]) * at.U + (positions[at.C] - positions[at.A]) * at.V, normal, bezel)
                        : null;
                }
                if (covered is null)
                    continue;
                seen++;
                if (covered.Value)
                    hidden++;
            }
            return seen == 0 ? 0 : (double)hidden / seen;
        }
    }

    private static IEnumerable<(int A, int B, int C)> Triangles(IReadOnlyList<int> indices, int unindexed, int vertices)
    {
        var count = indices.Count > 0 ? indices.Count : unindexed;
        for (var i = 0; i + 2 < count; i += 3)
        {
            int a = At(i), b = At(i + 1), c = At(i + 2);
            if (Math.Max(a, Math.Max(b, c)) < vertices)
                yield return (a, b, c);
        }

        int At(int i) => indices.Count > 0 ? indices[i] : i;
    }

    private static (int A, int B, int C, float U, float V)? Locate(Vector2 point, IReadOnlyList<Vector2> flat, IReadOnlyList<int> indices, int vertices)
    {
        foreach (var (a, b, c) in Triangles(indices, flat.Count, vertices))
        {
            Vector2 e1 = flat[b] - flat[a], e2 = flat[c] - flat[a], p = point - flat[a];
            var det = e1.X * e2.Y - e2.X * e1.Y;
            if (Math.Abs(det) < 1e-9)
                continue;
            var u = (p.X * e2.Y - e2.X * p.Y) / det;
            var v = (e1.X * p.Y - p.X * e1.Y) / det;
            if (u >= 0 && v >= 0 && u + v <= 1)
                return (a, b, c, u, v);
        }
        return null;
    }

    private static Vector3 OutwardNormal(IReadOnlyList<Vector3> positions, IReadOnlyList<int> indices, IReadOnlyList<Vector3> bezel)
    {
        var normal = Vector3.Zero;
        foreach (var (a, b, c) in Triangles(indices, positions.Count, positions.Count))
            normal += Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
        var outward = Centre(positions) - Centre(bezel);
        return Vector3.Normalize(Vector3.Dot(outward, normal) < 0 ? -normal : normal);

        static Vector3 Centre(IReadOnlyList<Vector3> points)
        {
            var sum = Vector3.Zero;
            foreach (var point in points)
                sum += point;
            return sum / points.Count;
        }
    }

    private static bool Blocked(Vector3 origin, Vector3 direction, IReadOnlyList<Vector3> bezel)
    {
        for (var i = 0; i + 2 < bezel.Count; i += 3)
        {
            if (Hit(origin, direction, bezel[i], bezel[i + 1], bezel[i + 2]) is not null)
                return true;
        }
        return false;
    }

    private static (float T, float U, float V)? Hit(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a;
        var p = Vector3.Cross(direction, e2);
        var det = Vector3.Dot(e1, p);
        if (Math.Abs(det) < 1e-14f)
            return null;
        var offset = origin - a;
        var u = Vector3.Dot(offset, p) / det;
        if (u < 0 || u > 1)
            return null;
        var q = Vector3.Cross(offset, e1);
        var v = Vector3.Dot(direction, q) / det;
        var t = Vector3.Dot(e2, q) / det;
        return v >= 0 && u + v <= 1 && t > 1e-6f ? (t, u, v) : null;
    }

    public static (int Width, int Height) TextureSize(double stageWidth, double stageHeight, int fallbackWidth, int fallbackHeight, double texelAspect, PipBoyScreenInset inset)
    {
        var known = stageWidth >= 1 && stageHeight >= 1 && double.IsFinite(stageWidth) && double.IsFinite(stageHeight);
        double width = known ? stageWidth : Math.Max(1, fallbackWidth), height = known ? stageHeight : Math.Max(1, fallbackHeight);
        var aspect = texelAspect > 0 && double.IsFinite(texelAspect) ? texelAspect : 1;
        var fw = Math.Clamp(inset.Width, 0.05, 1);
        var fh = Math.Clamp(inset.Height, 0.05, 1);
        var textureHeight = Math.Max(height / fh, width / (fw * aspect));
        var textureWidth = textureHeight * aspect;
        var scale = Math.Min(1, MaxTexture / Math.Max(textureWidth, textureHeight));
        return (Math.Max(1, (int)Math.Ceiling(textureWidth * scale)), Math.Max(1, (int)Math.Ceiling(textureHeight * scale)));
    }
}

public sealed class PipBoyLifecycle
{
    public const string HumSoundEditorId = "UIPipBoyHumLP";

    public const double DefaultHumFadeSeconds = 0.5;

    public const double HumSilentDb = -40.0;

    private bool _wasPipboyLightActive;
    private bool _examineMode;
    private bool _humFadingIn;
    private double _humFadeProgress;

    public bool WasPipBoyLightActive => _wasPipboyLightActive;

    public bool ExamineMode => _examineMode;

    public double HumFadeProgress => _humFadeProgress;

    public bool HumFadingIn => _humFadingIn;

    public bool HumFadedOut => !_humFadingIn && _humFadeProgress <= 0;

    public bool OnOpen(bool isPipBoyLightOn, bool inPowerArmor, Action<bool>? setLight)
    {
        _wasPipboyLightActive = !inPowerArmor && isPipBoyLightOn;
        if (_wasPipboyLightActive)
            setLight?.Invoke(false);
        _examineMode = false;
        _humFadingIn = true;
        _humFadeProgress = 0;
        return _wasPipboyLightActive;
    }

    public void BeginClose()
    {
        _humFadingIn = false;
        _examineMode = false;
    }

    public bool OnClose(Action<bool>? setLight)
    {
        var restore = _wasPipboyLightActive;
        _wasPipboyLightActive = false;
        _examineMode = false;
        _humFadingIn = false;
        _humFadeProgress = 0;
        if (restore)
            setLight?.Invoke(true);
        return restore;
    }

    public bool ToggleExamineMode(bool projected)
    {
        if (!projected)
        {
            _examineMode = false;
            return false;
        }
        _examineMode = !_examineMode;
        return true;
    }

    public void SetExamineMode(bool on, bool projected) => _examineMode = projected && on;

    public double StepHumVolumeDb(double deltaSeconds, double targetVolumeDb, double fadeSeconds = DefaultHumFadeSeconds)
    {
        var target = _humFadingIn ? 1.0 : 0.0;
        if (!(fadeSeconds > 0) || !double.IsFinite(fadeSeconds))
        {
            _humFadeProgress = target;
        }
        else if (deltaSeconds > 0 && double.IsFinite(deltaSeconds))
        {
            var step = deltaSeconds / fadeSeconds;
            _humFadeProgress = _humFadingIn
                ? Math.Min(1.0, _humFadeProgress + step)
                : Math.Max(0.0, _humFadeProgress - step);
        }
        var safeTarget = double.IsFinite(targetVolumeDb) ? targetVolumeDb : 0.0;
        return HumSilentDb + (safeTarget - HumSilentDb) * _humFadeProgress;
    }
}
