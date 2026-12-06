using System;
using System.Collections.Generic;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public interface ILipMorphTable
{
    IReadOnlyList<LipMorphWeight> MorphsFor(int slot);
}

public sealed class RadicleLipMorphTable : ILipMorphTable
{
    public static RadicleLipMorphTable Instance { get; } = new();
    private RadicleLipMorphTable() { }
    public IReadOnlyList<LipMorphWeight> MorphsFor(int slot) => LipPhonemes.MorphsFor(slot);
}

public sealed class LipMorphMixer
{
    public const int PhonemeSlots = LipPhonemes.Count;

    private readonly (int Morph, float Weight)[][] _slots;

    public IReadOnlyList<string> Morphs { get; }

    public LipMorphMixer(IReadOnlySet<string> available, ILipMorphTable table)
    {
        var names = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        _slots = new (int, float)[PhonemeSlots][];
        for (int slot = 0; slot < PhonemeSlots; slot++)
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

    public void Mix(ReadOnlySpan<float> slots, int phonemeCount, Span<float> weights)
    {
        if (weights.Length < Morphs.Count) throw new ArgumentException("weights is shorter than the morph count", nameof(weights));
        weights[..Morphs.Count].Clear();
        if (phonemeCount != PhonemeSlots) return;
        for (int slot = 0; slot < Math.Min(PhonemeSlots, slots.Length); slot++)
        {
            float level = slots[slot];
            if (!(level > 0)) continue;
            foreach (var (morph, weight) in _slots[slot]) weights[morph] += level * weight;
        }
        for (int i = 0; i < Morphs.Count; i++) weights[i] = Math.Clamp(weights[i], 0f, 1f);
    }
}
