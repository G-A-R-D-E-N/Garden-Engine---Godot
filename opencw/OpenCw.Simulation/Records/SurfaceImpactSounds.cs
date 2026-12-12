namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Globalization;
    using global::System.Linq;
    using global::Radicle.Interop;

public sealed record FootstepSoundFacts(string Step, string? Tag, string Sound, double? SoundLevel);

public sealed record ImpactSetFacts(string MatType, string? Parent, string Sound, string Sound2, double? SoundLevel);

public interface ISurfaceImpactSounds
{
    ImpactSetFacts? ImpactSetOf(string impactDataSet, string? material);
    IReadOnlyList<FootstepSoundFacts> StepsFor(string? material, Combat.FootstepCategory category);
    string? MaterialOf(string? ltexOrMaterial);
}

public sealed class SurfaceImpactSounds : ISurfaceImpactSounds
{
    public const int MaxMaterialDepth = 8;
    public const int MaxImpactPairs = 64;
    public const int MaxFootsteps = 64;

    private readonly IRecordReader _reader;

    public SurfaceImpactSounds(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public ImpactSetFacts? ImpactSetOf(string impactSet, string? material)
    {
        if (string.IsNullOrWhiteSpace(impactSet) || _reader.Signature(impactSet) != "IPDS") return null;
        var pairs = Pairs(impactSet, out var mats, out var impacts);
        string? picked = null;
        foreach (var chain in ParentChain(material))
        {
            for (var i = 0; i < pairs; i++)
            {
                if (impacts[i] is { Length: > 0 } && chain.Equals(mats[i], StringComparison.OrdinalIgnoreCase))
                {
                    picked = impacts[i];
                    break;
                }
            }
            if (picked is not null) break;
        }
        if (picked is null && string.IsNullOrWhiteSpace(material))
            picked = DefaultImpact(mats, impacts, pairs);
        return picked is null ? null : FactsOf(picked);
    }

    public ImpactSetFacts? FactsOf(string impact)
    {
        var mat = Link(impact, "IPCT", "MaterialType");
        var parent = mat is not null ? Link(mat, "MATT", "MaterialParent") : null;
        var sound1 = Link(impact, "IPCT", "Sound1");
        if (sound1 is null) return null;
        var sound2 = Link(impact, "IPCT", "Sound2") ?? sound1;
        var level = Number(Scalar(impact, "IPCT", "SoundLevel"));
        return new ImpactSetFacts(mat ?? string.Empty, parent, sound1, sound2, level);
    }

    public IReadOnlyList<FootstepSoundFacts> StepsFor(string? material, Combat.FootstepCategory category)
    {
        var gait = FieldSchema.ForGait(category);
        var set = _reader.FindEditorId("DefaultFootstepSet", "FSTS") ?? FirstWinner("FSTS");
        if (set is null) return [];
        var steps = Links(set, "FSTS", gait);
        if (steps.Count == 0 && gait != "Walking") steps = Links(set, "FSTS", "Walking");
        var rows = new List<FootstepSoundFacts>();
        foreach (var step in steps.Take(MaxFootsteps))
        {
            if (step is null) continue;
            var fact = StepFacts(step, material);
            if (fact is not null) rows.Add(fact);
        }
        return rows;
    }

    public FootstepSoundFacts? StepFacts(string step, string? material)
    {
        if (_reader.Signature(step) != "FSTP") return null;
        var set = Link(step, "FSTP", "ImpactDataSet");
        if (set is null) return null;
        var facts = ImpactSetOf(set, material);
        return facts is null ? null : new FootstepSoundFacts(step, Scalar(step, "FSTP", "Tag"), facts.Sound, facts.SoundLevel);
    }

    public string? MaterialOf(string? ltexOrMaterial)
    {
        if (string.IsNullOrWhiteSpace(ltexOrMaterial)) return null;
        var sig = _reader.Signature(ltexOrMaterial);
        if (sig == "MATT") return ltexOrMaterial;
        if (sig == "MATO") return Link(ltexOrMaterial, "MATO", "MaterialType");
        return Link(ltexOrMaterial, "LTEX", "MaterialType");
    }

    private string? FirstWinner(string signature)
    {
        var winners = _reader.Winners(signature);
        return winners.Count > 0 ? winners[0] : null;
    }

    private int Pairs(string set, out string?[] mats, out string?[] impacts)
    {
        mats = Links(set, "IPDS", "Material").ToArray();
        impacts = Links(set, "IPDS", "Impact").ToArray();
        var count = Math.Min(Math.Min(mats.Length, impacts.Length), MaxImpactPairs);
        mats = mats.Take(count).ToArray();
        impacts = impacts.Take(count).ToArray();
        return count;
    }

    private IEnumerable<string> ParentChain(string? material)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var at = material; !string.IsNullOrWhiteSpace(at) && seen.Count < MaxMaterialDepth && seen.Add(at);)
        {
            yield return at;
            at = NextParent(at);
        }
    }

    private string? NextParent(string material)
    {
        var sig = _reader.Signature(material);
        if (sig == "MATT") return Link(material, "MATT", "MaterialParent");
        if (sig == "MATO") return Link(material, "MATO", "MaterialType");
        return null;
    }

    private static string? DefaultImpact(string?[] mats, string?[] impacts, int pairs)
    {
        for (var i = 0; i < pairs; i++)
            if (string.IsNullOrWhiteSpace(mats[i]) && impacts[i] is { Length: > 0 }) return impacts[i];
        return null;
    }

    private string? Scalar(string id, string signature, string suffix) => _reader.Scalar(id, signature + "\\" + suffix);

    private double? Number(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private string? Link(string id, string signature, string suffix) => RecordRows.Link(_reader, id, signature + "\\" + suffix);

    private IReadOnlyList<string?> Links(string id, string signature, string suffix) => FieldSchema.Links(_reader, id, signature, suffix);
}
}
