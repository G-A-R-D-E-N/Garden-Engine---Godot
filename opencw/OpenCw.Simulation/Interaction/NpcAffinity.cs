namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
using global::Radicle.Interop;

public static class NpcAffinity
{
    public const string ActorValueSignature = "AVIF";
    public const string DefaultValuePath = "AVIF\\DefaultValue";
    public const string FlagsPath = "AVIF\\Flags";
    public const string EditorIdFragment = "affinity";
    public const string EditorId = "CA_affinity";

    private const uint DefaultToZero = 1u << 10, DefaultToOne = 1u << 11, DefaultToHundred = 1u << 12;

    public static string? Resolve(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            if (reader.FindEditorId(EditorId, ActorValueSignature) is { Length: > 0 } exact) return exact;
            string? best = null;
            foreach (var id in reader.Winners(ActorValueSignature))
            {
                if (reader.Signature(id) != ActorValueSignature) continue;
                if (reader.EditorId(id)?.Contains(EditorIdFragment, StringComparison.OrdinalIgnoreCase) != true) continue;
                if (best is null || string.Compare(id, best, StringComparison.Ordinal) < 0) best = id;
            }
            return best;
        }
        catch (RadicleException) { return null; }
    }

    public static string? EditorIdOf(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            if (Resolve(reader) is not { } id) return null;
            return reader.EditorId(id);
        }
        catch (RadicleException) { return null; }
    }

    public static double? DefaultOf(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            if (Resolve(reader) is not { } id) return null;
            if (double.TryParse(reader.Scalar(id, DefaultValuePath), NumberStyles.Float, CultureInfo.InvariantCulture, out var declared)
                && double.IsFinite(declared)) return declared;
            if (!uint.TryParse(reader.Scalar(id, FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags)) return null;
            return (flags & DefaultToHundred) != 0 ? 100.0 : (flags & DefaultToOne) != 0 ? 1.0 : (flags & DefaultToZero) != 0 ? 0.0 : null;
        }
        catch (RadicleException) { return null; }
    }
}

public static class ReviveAid
{
    public sealed record Outcome(bool Revived, float Health, string? Reason);

    public static Outcome Plan(float? currentHealth, float? maxHealth, EssentialDownSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (currentHealth is not { } health || maxHealth is not { } max || !(max > 0f) || !float.IsFinite(max) || !float.IsFinite(health))
            return new Outcome(false, currentHealth ?? 0f, "health is unproven");
        var restored = Math.Max(health, max * Math.Clamp(settings.RegainFraction, 0f, 1f));
        return float.IsFinite(restored) && restored > 0f ? new Outcome(true, restored, null) : new Outcome(false, health, "health is unproven");
    }

    public const string StimpakEditorId = "Stimpak";

    public static bool CommitRevive(Outcome plan, bool restored, PlayerItems items, string? stimpakKey)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(items);
        if (!plan.Revived || !restored) return false;
        if (string.IsNullOrWhiteSpace(stimpakKey)) return false;
        return items.Spend(stimpakKey, 1);
    }

    public const string StimpakObject = "StimpackObject_DO";
    public const string RepairKitObject = "RepairKitObject_DO";
    public const string RepairKitKeywordObject = "KeywordPlayerCanRepairKit_DO";

    public static string? ResolveStimpak(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try { return DefaultObject(reader, StimpakObject) ?? reader.FindEditorId(StimpakEditorId, "ALCH"); }
        catch (RadicleException) { return null; }
    }

    // Invariant: false without the repair-kit default objects, so nobody changes when no plugin adds them; null when they cannot be read.
    public static bool? NeedsRepairKit(IRecordReader reader, Func<string, bool> actorHas)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(actorHas);
        if (!TryDefaultObject(reader, RepairKitKeywordObject, out var keyword)) return null;
        return keyword is not null && actorHas(keyword);
    }

    // Invariant: an actor carrying the repair keyword takes the repair kit and never a stimpak.
    public static string? ResolveReviveItem(IRecordReader reader, Func<string, bool> actorHas)
    {
        return NeedsRepairKit(reader, actorHas) switch
        {
            false => ResolveStimpak(reader),
            true => TryDefaultObject(reader, RepairKitObject, out var kit) ? kit : null,
            null => null,
        };
    }

    private static bool TryDefaultObject(IRecordReader reader, string editorId, out string? value)
    {
        var failures = reader.FailureCount;
        value = null;
        try { value = DefaultObject(reader, editorId); }
        catch (RadicleException ex)
        {
            OpenCommonwealth.Core.GardenLog.Warn($"[ReviveAid] {editorId} could not be read; revive is refused: {ex.Message}");
            return false;
        }
        if (reader.FailureCount == failures) return true;
        OpenCommonwealth.Core.GardenLog.Warn($"[ReviveAid] {editorId} could not be read; revive is refused");
        value = null;
        return false;
    }

    private static string? DefaultObject(IRecordReader reader, string editorId) =>
        reader.FindEditorId(editorId, "DFOB") is { } dfob ? RecordRows.Format(reader.Scalar(dfob, "DFOB\\Object")) : null;
}
}
