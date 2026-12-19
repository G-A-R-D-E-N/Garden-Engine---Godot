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

    public ImageSpaceTriggerRule? LowHealthRule => Rule(LowHealthModifierGmst, LowHealthThresholdGmst);
    public ImageSpaceTriggerRule? HighRadsRule => Rule(HighRadsModifierGmst, RadsThresholdGmst);
    public ImageSpaceTriggerRule? HitRule => Rule(HitModifierGmst, null);
    public ImageSpaceTriggerRule? ChemRule => Rule(ChemConditionGmst, null);

    public string? ImadOfMagicEffect(string effectKey)
    {
        if (_reader.Signature(effectKey) != "MGEF") return null;
        return LinkImad(RecordRows.Link(_reader, effectKey, MagicEffectImageSpaceModifierPath));
    }

    private ImageSpaceTriggerRule? Rule(string gmstEditorId, string? thresholdGmst)
    {
        if (_resolved.TryGetValue(gmstEditorId, out var cached)) return cached;
        var resolved = Resolve(gmstEditorId, thresholdGmst);
        _resolved[gmstEditorId] = resolved;
        return resolved;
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
