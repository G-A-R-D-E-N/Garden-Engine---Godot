using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Hlod;

public enum ObjectTreeLodKind : byte
{
    Object,
    Tree,
}

public readonly record struct ObjectTreeLodDecision(int Tier, int NextTier, double Fade)
{
    public const int FullTier = 0;
    public const int CulledTier = -1;

    public bool CrossFades => Fade > 0 && Fade < 1;

    public bool IsCulled => Tier == CulledTier;

    public double CurrentOpacity => Tier == CulledTier ? 0 : 1 - Fade;

    public double NextOpacity => Tier == CulledTier ? 0 : Fade;
}

public sealed class ObjectTreeLodPolicy
{
    public const double DefaultFadeFraction = 0.1;
    public const double DefaultHysteresis = 0.05;

    public static ObjectTreeLodPolicy Empty { get; } = new(Array.Empty<double>(), Array.Empty<double>(), 0, DefaultFadeFraction);

    public IReadOnlyList<double> ObjectBoundariesFo4 { get; }
    public IReadOnlyList<double> TreeBoundariesFo4 { get; }
    public double FadeWidthFo4 { get; }
    public double FadeFraction { get; }
    public double Hysteresis { get; }
    public bool CullBeyondLast { get; }

    public ObjectTreeLodPolicy(IReadOnlyList<double> objectBoundariesFo4, IReadOnlyList<double> treeBoundariesFo4,
                               double fadeWidthFo4 = 0, double fadeFraction = DefaultFadeFraction,
                               double hysteresis = DefaultHysteresis, bool cullBeyondLast = true)
    {
        ObjectBoundariesFo4 = Normalize(objectBoundariesFo4);
        TreeBoundariesFo4 = Normalize(treeBoundariesFo4);
        FadeWidthFo4 = Positive(fadeWidthFo4);
        FadeFraction = fadeFraction > 0 && double.IsFinite(fadeFraction) ? fadeFraction : DefaultFadeFraction;
        Hysteresis = hysteresis > 0 && double.IsFinite(hysteresis) ? hysteresis : 0;
        CullBeyondLast = cullBeyondLast;
    }

    public bool HasDistances => ObjectBoundariesFo4.Count > 0 || TreeBoundariesFo4.Count > 0;

    public IReadOnlyList<double> BoundariesFor(ObjectTreeLodKind kind) =>
        kind == ObjectTreeLodKind.Tree ? TreeBoundariesFo4 : ObjectBoundariesFo4;

    public ObjectTreeLodPolicy Scale(double multiplier)
    {
        if (!(multiplier > 0) || !double.IsFinite(multiplier)) return this;
        return new(ObjectBoundariesFo4.Select(v => v * multiplier).ToArray(),
                   TreeBoundariesFo4.Select(v => v * multiplier).ToArray(),
                   FadeWidthFo4 * multiplier, FadeFraction, Hysteresis, CullBeyondLast);
    }

    public int SwitchCount(ObjectTreeLodKind kind, int lodMeshCount)
    {
        if (lodMeshCount <= 0) return 0;
        return Math.Min(BoundariesFor(kind).Count, lodMeshCount);
    }

    public int TierFor(ObjectTreeLodKind kind, double distanceFo4, int lodMeshCount)
    {
        int switches = SwitchCount(kind, lodMeshCount);
        if (switches == 0 || !(distanceFo4 > 0) || !double.IsFinite(distanceFo4)) return ObjectTreeLodDecision.FullTier;
        var bounds = BoundariesFor(kind);
        for (int i = 0; i < switches; i++)
            if (distanceFo4 <= bounds[i]) return i;
        if (CullBeyondLast && lodMeshCount >= bounds.Count) return ObjectTreeLodDecision.CulledTier;
        return switches;
    }

    public int TierFor(ObjectTreeLodKind kind, double distanceFo4, int lodMeshCount, int previousTier)
    {
        int raw = TierFor(kind, distanceFo4, lodMeshCount);
        if (previousTier < 0 || previousTier == raw) return raw;
        return Sticky(kind, distanceFo4, lodMeshCount, previousTier, raw);
    }

    public ObjectTreeLodDecision Evaluate(ObjectTreeLodKind kind, double distanceFo4, int lodMeshCount) =>
        Evaluate(kind, distanceFo4, lodMeshCount, -999);

    public ObjectTreeLodDecision Evaluate(ObjectTreeLodKind kind, double distanceFo4, int lodMeshCount, int previousTier)
    {
        int tier = TierFor(kind, distanceFo4, lodMeshCount, previousTier);
        int switches = SwitchCount(kind, lodMeshCount);
        if (switches == 0 || tier == ObjectTreeLodDecision.CulledTier) return new(tier, tier, 0);
        if (tier >= switches) return new(tier, tier, 0);
        double boundary = BoundariesFor(kind)[tier];
        int next = tier + 1;
        int raw = TierFor(kind, distanceFo4, lodMeshCount);
        if (tier != raw) return new(tier, raw, 0);
        double width = FadeWidthAt(boundary);
        if (width <= 0 || distanceFo4 < boundary - width || distanceFo4 >= boundary) return new(tier, next, 0);
        double t = Math.Clamp((distanceFo4 - (boundary - width)) / width, 0, 1);
        double smooth = t * t * (3 - 2 * t);
        return new(tier, next, smooth);
    }

    public double FadeWidthAt(double boundaryFo4) =>
        FadeWidthFo4 > 0 ? FadeWidthFo4 : Math.Max(0, boundaryFo4) * FadeFraction;

    public static ObjectTreeLodPolicy ParseIni(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var state = new IniState();
        foreach (var raw in lines) state.Read(raw ?? "");
        return new(Build(state.ObjectEntries), Build(state.TreeEntries), state.FadeWidth, state.FadeFraction);
    }

    public static IReadOnlyList<double> Normalize(IEnumerable<double>? values)
    {
        if (values == null) return Array.Empty<double>();
        var list = values.Where(v => v > 0 && double.IsFinite(v)).OrderBy(v => v).ToList();
        var result = new List<double>(list.Count);
        foreach (double v in list)
            if (result.Count == 0 || v - result[^1] > 1e-6) result.Add(v);
        return result;
    }

    private int Sticky(ObjectTreeLodKind kind, double distanceFo4, int lodMeshCount, int previousTier, int raw)
    {
        int switches = SwitchCount(kind, lodMeshCount);
        if (switches == 0 || Hysteresis <= 0) return raw;
        double boundary = TransitionBoundary(kind, switches, previousTier, raw);
        if (!(boundary > 0)) return raw;
        if (raw > previousTier && distanceFo4 < boundary * (1 + Hysteresis)) return previousTier;
        if (raw < previousTier && distanceFo4 > boundary * (1 - Hysteresis)) return previousTier;
        return raw;
    }

    private double TransitionBoundary(ObjectTreeLodKind kind, int switches, int previousTier, int raw)
    {
        var bounds = BoundariesFor(kind);
        if (raw > previousTier) return previousTier < switches ? BoundsAt(bounds, previousTier) : 0;
        return BoundsAt(bounds, Math.Clamp(previousTier - 1, 0, switches - 1));
    }

    private static double BoundsAt(IReadOnlyList<double> bounds, int index) =>
        bounds.Count == 0 ? 0 : bounds[Math.Clamp(index, 0, bounds.Count - 1)];

    private static double Positive(double value) => value > 0 && double.IsFinite(value) ? value : 0;

    private static bool TryPair(string line, out string key, out double value)
    {
        key = "";
        value = 0;
        int eq = line.IndexOf('=');
        if (eq <= 0 || line.StartsWith(';')) return false;
        key = line[..eq].Trim();
        string text = line[(eq + 1)..].Trim();
        return key.Length > 0 && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               && double.IsFinite(value) && value > 0;
    }

    private static int TrailingIndex(string key, int order)
    {
        int start = key.Length;
        while (start > 0 && char.IsDigit(key[start - 1])) start--;
        if (start == key.Length) return order;
        return int.TryParse(key.AsSpan(start), NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot) ? slot : order;
    }

    private static IReadOnlyList<double> Build(List<(int Slot, int Order, double Value)> entries)
    {
        if (entries.Count == 0) return Array.Empty<double>();
        var sorted = entries.OrderBy(e => e.Slot).ThenBy(e => e.Order).ToList();
        int min = sorted[0].Slot;
        int max = sorted[^1].Slot;
        var values = new double[max - min + 1];
        double carry = sorted[0].Value;
        int at = 0;
        for (int i = 0; i < values.Length; i++)
        {
            while (at < sorted.Count && sorted[at].Slot - min == i) carry = sorted[at++].Value;
            values[i] = carry;
        }
        return Normalize(values);
    }

    private sealed class IniState
    {
        public readonly List<(int Slot, int Order, double Value)> ObjectEntries = new();
        public readonly List<(int Slot, int Order, double Value)> TreeEntries = new();
        public double FadeWidth;
        public double FadeFraction = DefaultFadeFraction;
        private bool _inLod;
        private int _order;

        public void Read(string raw)
        {
            string line = raw.Trim();
            if (line.StartsWith('['))
            {
                _inLod = line.Equals("[LOD]", StringComparison.OrdinalIgnoreCase);
                return;
            }
            if (!_inLod || !TryPair(line, out string key, out double value)) return;
            ReadPair(key, value);
        }

        private void ReadPair(string key, double value)
        {
            if (key.Contains("Mult", StringComparison.OrdinalIgnoreCase))
            {
                if (value > 0 && value < 1) FadeFraction = value;
                return;
            }
            if (key.Contains("FadeOut", StringComparison.OrdinalIgnoreCase) || key.Contains("Fade", StringComparison.OrdinalIgnoreCase) && !key.Contains("LOD", StringComparison.OrdinalIgnoreCase))
            {
                FadeWidth = Math.Max(FadeWidth, value);
                return;
            }
            if (!key.Contains("LOD", StringComparison.OrdinalIgnoreCase)) return;
            int slot = TrailingIndex(key, _order++);
            if (key.Contains("Tree", StringComparison.OrdinalIgnoreCase)) TreeEntries.Add((slot, _order - 1, value));
            else if (key.Contains("Object", StringComparison.OrdinalIgnoreCase)) ObjectEntries.Add((slot, _order - 1, value));
        }
    }
}
