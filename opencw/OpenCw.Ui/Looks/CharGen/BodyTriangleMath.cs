using System;

namespace OpenCommonwealth.Services.Ui.Looks;

public readonly record struct BodyWeights(float Thin, float Muscular, float Large)
{
    public static readonly BodyWeights Balanced = new(1f / 3f, 1f / 3f, 1f / 3f);
    public static readonly BodyWeights PureThin = new(1f, 0f, 0f);
    public static readonly BodyWeights PureMuscular = new(0f, 1f, 0f);
    public static readonly BodyWeights PureLarge = new(0f, 0f, 1f);
}

public static class BodyTriangleMath
{
    public static BodyWeights Normalize(float thin, float muscular, float large)
    {
        var t = float.IsFinite(thin) && thin > 0f ? thin : 0f;
        var m = float.IsFinite(muscular) && muscular > 0f ? muscular : 0f;
        var l = float.IsFinite(large) && large > 0f ? large : 0f;
        var sum = t + m + l;
        if (sum <= 1e-6f)
            return BodyWeights.Balanced;
        return new BodyWeights(t / sum, m / sum, l / sum);
    }

    public static BodyWeights FromPoint(
        float px,
        float py,
        float thinX,
        float thinY,
        float muscularX,
        float muscularY,
        float largeX,
        float largeY)
    {
        if (!float.IsFinite(px) || !float.IsFinite(py))
            return BodyWeights.Balanced;

        var clamped = ClosestPointOnTriangle(px, py, thinX, thinY, muscularX, muscularY, largeX, largeY);
        var v0x = muscularX - thinX;
        var v0y = muscularY - thinY;
        var v1x = largeX - thinX;
        var v1y = largeY - thinY;
        var v2x = clamped.X - thinX;
        var v2y = clamped.Y - thinY;

        var denom = v0x * v1y - v1x * v0y;
        if (MathF.Abs(denom) <= 1e-8f)
            return BodyWeights.Balanced;

        var wMuscular = (v2x * v1y - v1x * v2y) / denom;
        var wLarge = (v0x * v2y - v2x * v0y) / denom;
        var wThin = 1f - wMuscular - wLarge;
        return Normalize(wThin, wMuscular, wLarge);
    }

    public static (float X, float Y) ToPoint(
        BodyWeights weights,
        float thinX,
        float thinY,
        float muscularX,
        float muscularY,
        float largeX,
        float largeY)
    {
        var n = Normalize(weights.Thin, weights.Muscular, weights.Large);
        var x = n.Thin * thinX + n.Muscular * muscularX + n.Large * largeX;
        var y = n.Thin * thinY + n.Muscular * muscularY + n.Large * largeY;
        return (x, y);
    }

    private static (float X, float Y) ClosestPointOnTriangle(
        float px,
        float py,
        float ax,
        float ay,
        float bx,
        float by,
        float cx,
        float cy)
    {
        var abx = bx - ax;
        var aby = by - ay;
        var acx = cx - ax;
        var acy = cy - ay;
        var apx = px - ax;
        var apy = py - ay;

        var d1 = abx * apx + aby * apy;
        var d2 = acx * apx + acy * apy;
        if (d1 <= 0f && d2 <= 0f)
            return (ax, ay);

        var bpx = px - bx;
        var bpy = py - by;
        var d3 = abx * bpx + aby * bpy;
        var d4 = acx * bpx + acy * bpy;
        if (d3 >= 0f && d4 <= d3)
            return (bx, by);

        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            var v = d1 / (d1 - d3);
            return (ax + v * abx, ay + v * aby);
        }

        var cpx = px - cx;
        var cpy = py - cy;
        var d5 = abx * cpx + aby * cpy;
        var d6 = acx * cpx + acy * cpy;
        if (d6 >= 0f && d5 <= d6)
            return (cx, cy);

        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            var w = d2 / (d2 - d6);
            return (ax + w * acx, ay + w * acy);
        }

        var va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
        {
            var w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return (bx + w * (cx - bx), by + w * (cy - by));
        }

        var denom = 1f / (va + vb + vc);
        var vInside = vb * denom;
        var wInside = vc * denom;
        return (ax + abx * vInside + acx * wInside, ay + aby * vInside + acy * wInside);
    }
}
