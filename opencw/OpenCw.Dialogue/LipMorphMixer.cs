using System;
using System.Collections.Generic;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public interface ILipMorphTable
{
    int SlotCount => LipPhonemes.Count;

    IReadOnlyList<LipMorphWeight> MorphsFor(int slot);
}

public sealed class RadicleLipMorphTable : ILipMorphTable
{
    public static RadicleLipMorphTable Instance { get; } = new();
    private RadicleLipMorphTable() { }
    public IReadOnlyList<LipMorphWeight> MorphsFor(int slot) => LipPhonemes.MorphsFor(slot);
}

public sealed class LipFaceMorphTable : ILipMorphTable
{
    public static LipFaceMorphTable Instance { get; } = new();
    private LipFaceMorphTable() { }
    public int SlotCount => LipFaceMorphs.Count;
    public IReadOnlyList<LipMorphWeight> MorphsFor(int slot) => [new(LipFaceMorphs.Name(slot), 1f)];
}

public sealed class LipMorphMixer
{
    private readonly (int Morph, float Weight)[][] _slots;

    public IReadOnlyList<string> Morphs { get; }

    public int SlotCount => _slots.Length;

    public LipMorphMixer(IReadOnlySet<string> available, ILipMorphTable table)
    {
        var names = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        _slots = new (int, float)[table.SlotCount][];
        for (int slot = 0; slot < _slots.Length; slot++)
        {
            var row = new List<(int, float)>();
            foreach (var entry in table.MorphsFor(slot))
            {
                if (!available.Contains(entry.Morph)) continue;
                if (!index.TryGetValue(entry.Morph, out int morph))
                {
                    morph = names.Count;
                    index[entry.Morph] = morph;
                    names.Add(entry.Morph);
                }
                row.Add((morph, entry.Weight));
            }
            _slots[slot] = row.ToArray();
        }
        Morphs = names;
    }

    public int IndexOf(string morph)
    {
        for (int i = 0; i < Morphs.Count; i++)
            if (Morphs[i] == morph) return i;
        return -1;
    }

    public int SlotsDriving => Array.FindAll(_slots, row => row.Length != 0).Length;

    public void Mix(ReadOnlySpan<float> slots, int drivingSlots, Span<float> weights)
    {
        if (weights.Length < Morphs.Count) throw new ArgumentException("weights is shorter than the morph count", nameof(weights));
        weights[..Morphs.Count].Clear();
        if (drivingSlots != SlotCount) return;
        for (int slot = 0; slot < Math.Min(SlotCount, slots.Length); slot++)
        {
            float level = slots[slot];
            if (!(level > 0)) continue;
            foreach (var (morph, weight) in _slots[slot]) weights[morph] += level * weight;
        }
        for (int i = 0; i < Morphs.Count; i++) weights[i] = Math.Clamp(weights[i], 0f, 1f);
    }
}
