using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Interaction;

public sealed record ImageSpaceTriggerRule(string ModifierKey, string? ConditionEditorId, string? GmstEditorId);

public sealed record ImageSpaceTriggerSettings(double LowHealthFraction, double HighRads);

public sealed class RecordImageSpaceTriggers
{
    public const string LowHealthModifierGmst = "sLowHealthImageSpaceModifier";
    public const string HighRadsModifierGmst = "sHighRadsImageSpaceModifier";
    public const string LowHealthThresholdGmst = "fLowHealthThreshold";
    public const string RadsThresholdGmst = "fRadsThreshold";
    public const string HitModifierGmst = "sHitImageSpaceModifier";
    public const string ChemConditionGmst = "sActiveChemImageSpaceModifier";
    public const string MagicEffectImageSpaceModifierPath = "MGEF\\ImageSpaceModifier";

    private static readonly string[] LowHealthEditorIds = ["LowHealthImod", "PlayerLowHealthImod", "IMod_LowHealth", "ImageSpaceLowHealth", "LowHealth"];
    private static readonly string[] HighRadsEditorIds = ["HighRadsImod", "RadDamageImod", "RadsHitImod", "RadiationHitImod", "IMod_RadiationHit", "ImageSpaceRadiation"];
    private static readonly string[] RadHitEditorIds = ["RadDamageImod", "RadsHitImod", "RadiationHitImod", "IMod_RadiationHit", "RadiationDamageImod"];
    private static readonly string[] HitEditorIds = ["GetHitImod", "PlayerGetHitImod", "IMod_GetHit", "ImageSpaceGetHit", "HitImod"];
    private static readonly string[] ConcussionEditorIds = ["ImageSpaceConcussion", "ConcussionImod", "HeadCrippledImod", "CrippledHeadImod", "IMod_Concussion"];
    private static readonly string[] VatsTargetingEditorIds = ["VatsImod", "VATSImod", "VatsTargetingImod", "ImageSpaceVATS", "IMod_VATSTargeting"];
    private static readonly string[] PowerArmorVisorEditorIds = ["IMod_PowerArmorHud_DO", "PowerArmorHudImod", "PowerArmorVisorImod"];
    private static readonly string[] PowerArmorNightVisionEditorIds = ["IMod_PowerArmorNightVision_DO", "PowerArmorNightVisionImod", "NightVisionImod"];
    private static readonly string[] ReconScopeEditorIds = ["IMod_ReconScope_DO", "ReconScopeImod", "ScopeNightVisionImod"];

    private readonly IRecordReader _reader;
    private readonly Dictionary<string, ImageSpaceTriggerRule?> _resolved = new(StringComparer.OrdinalIgnoreCase);
    private ImageSpaceTriggerSettings? _settingsCache;

    public RecordImageSpaceTriggers(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public ImageSpaceTriggerSettings Settings => _settingsCache ??= new ImageSpaceTriggerSettings(
        Float(LowHealthThresholdGmst, 0.25),
        Float(RadsThresholdGmst, 750.0));

    public ImageSpaceTriggerRule? LowHealthRule => Rule(LowHealthModifierGmst, LowHealthThresholdGmst, LowHealthEditorIds);
    public ImageSpaceTriggerRule? HighRadsRule => Rule(HighRadsModifierGmst, RadsThresholdGmst, HighRadsEditorIds);
    public ImageSpaceTriggerRule? RadHitRule => RuleByEditorIds("RadHit", RadHitEditorIds);
    public ImageSpaceTriggerRule? HitRule => Rule(HitModifierGmst, null, HitEditorIds);
    public ImageSpaceTriggerRule? ChemRule => Rule(ChemConditionGmst, null, []);
    public ImageSpaceTriggerRule? ConcussionRule => RuleByEditorIds("Concussion", ConcussionEditorIds);
    public ImageSpaceTriggerRule? VatsTargetingRule => RuleByEditorIds("VatsTargeting", VatsTargetingEditorIds);
    public ImageSpaceTriggerRule? PowerArmorVisorRule => RuleByEditorIds("PowerArmorVisor", PowerArmorVisorEditorIds);
    public ImageSpaceTriggerRule? PowerArmorNightVisionRule => RuleByEditorIds("PowerArmorNightVision", PowerArmorNightVisionEditorIds);
    public ImageSpaceTriggerRule? ReconScopeRule => RuleByEditorIds("ReconScope", ReconScopeEditorIds);

    public string? ImadOfMagicEffect(string effectKey)
    {
        if (_reader.Signature(effectKey) != "MGEF") return null;
        return LinkImad(RecordRows.Link(_reader, effectKey, MagicEffectImageSpaceModifierPath));
    }

    private ImageSpaceTriggerRule? Rule(string gmstEditorId, string? thresholdGmst, IReadOnlyList<string> fallbackEditorIds)
    {
        if (_resolved.TryGetValue(gmstEditorId, out var cached)) return cached;
        var resolved = Resolve(gmstEditorId, thresholdGmst) ?? ResolveFallbackEditorIds(thresholdGmst, fallbackEditorIds);
        _resolved[gmstEditorId] = resolved;
        return resolved;
    }

    private ImageSpaceTriggerRule? RuleByEditorIds(string cacheKey, IReadOnlyList<string> editorIds)
    {
        if (_resolved.TryGetValue(cacheKey, out var cached)) return cached;
        var resolved = ResolveFallbackEditorIds(null, editorIds);
        _resolved[cacheKey] = resolved;
        return resolved;
    }

    private ImageSpaceTriggerRule? ResolveFallbackEditorIds(string? thresholdGmst, IReadOnlyList<string> editorIds)
    {
        for (int i = 0; i < editorIds.Count; i++)
        {
            var id = editorIds[i];
            if (_reader.FindEditorId(id, "IMAD") is { } foundImad && LinkImad(RecordRows.Format(foundImad)) is { } modifier)
                return new ImageSpaceTriggerRule(modifier, null, thresholdGmst);
            if (_reader.FindEditorId(id, "MGEF") is { } foundMgef && ImadOfMagicEffect(foundMgef) is { } linked)
                return new ImageSpaceTriggerRule(linked, foundMgef, thresholdGmst);
        }
        return null;
    }

    private ImageSpaceTriggerRule? Resolve(string gmstEditorId, string? thresholdGmst)
    {
        string? text = TextOfGmst(gmstEditorId);
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (!RecordKey.TryParse(text, out _, out _))
        {
            if (_reader.FindEditorId(text, "IMAD") is { } foundImad) text = foundImad;
            else if (_reader.FindEditorId(text, "MGEF") is { } foundMgef) text = foundMgef;
        }
        var modifier = LinkImad(RecordRows.Format(text));
        if (modifier is null && _reader.Signature(text) == "MGEF")
        {
            var linked = ImadOfMagicEffect(text);
            return linked is not null ? new ImageSpaceTriggerRule(linked, text, thresholdGmst) : null;
        }
        if (modifier is null) return null;
        return new ImageSpaceTriggerRule(modifier, null, thresholdGmst);
    }

    private string? LinkImad(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return _reader.Signature(key) == "IMAD" ? key : null;
    }

    private string? TextOfGmst(string editorId) => GmstSettings.Text(_reader, editorId);

    private double Float(string editorId, double fallback)
    {
        if (_reader.FindEditorId(editorId, "GMST") is not { } id) return fallback;
        var text = _reader.Scalar(id, GmstSettings.FloatPath);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    }
}
