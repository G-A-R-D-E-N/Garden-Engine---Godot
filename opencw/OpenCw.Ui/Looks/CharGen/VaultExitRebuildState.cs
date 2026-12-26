using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed record PerkSpecialRequirement(string PerkId, string StatId, int MinimumValue);

public sealed record RebuildPerkValidationResult(
    IReadOnlyList<string> InvalidPerkIds,
    int RefundedPerkPoints);

public sealed class VaultExitRebuildState
{
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, int> Special { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string AppearancePreset { get; set; } = CharGenDefaults.DefaultPresetId;
    public string Sex { get; set; } = CharGenDefaults.Male;

    public bool NameEdited { get; private set; }
    public bool SpecialEdited { get; private set; }
    public bool AppearanceEdited { get; private set; }

    public VaultExitRebuildState(string name, IReadOnlyDictionary<string, int> special, string appearancePreset, string sex)
    {
        Name = name ?? string.Empty;
        AppearancePreset = string.IsNullOrWhiteSpace(appearancePreset) ? CharGenDefaults.DefaultPresetId : appearancePreset;
        Sex = string.IsNullOrWhiteSpace(sex) ? CharGenDefaults.Male : sex;
        if (special is not null)
        {
            foreach (var (k, v) in special)
                Special[k] = v;
        }
    }

    public void ApplyNameEdit(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        Name = name.Trim();
        NameEdited = true;
    }

    public void ApplySpecialEdit(IReadOnlyDictionary<string, int> updatedSpecial)
    {
        ArgumentNullException.ThrowIfNull(updatedSpecial);
        foreach (var (stat, value) in updatedSpecial)
            Special[stat] = value;
        SpecialEdited = true;
    }

    public void ApplyAppearanceEdit(string presetId, string sex)
    {
        if (!string.IsNullOrWhiteSpace(presetId))
            AppearancePreset = presetId;
        if (!string.IsNullOrWhiteSpace(sex))
            Sex = sex;
        AppearanceEdited = true;
    }

    public RebuildPerkValidationResult ValidateAndPrunePerks(
        IReadOnlyDictionary<string, int> ownedPerkRanks,
        IReadOnlyList<PerkSpecialRequirement> requirements,
        Action<string>? removePerk = null)
    {
        var invalid = new List<string>();
        var refunded = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var req in requirements)
        {
            if (!ownedPerkRanks.TryGetValue(req.PerkId, out var rank) || rank <= 0) continue;
            if (!Special.TryGetValue(req.StatId, out var statValue)) continue;
            if (statValue >= req.MinimumValue) continue;
            if (!seen.Add(req.PerkId)) continue;
            invalid.Add(req.PerkId);
            refunded += rank;
            removePerk?.Invoke(req.PerkId);
        }

        return new RebuildPerkValidationResult(invalid, refunded);
    }
}
