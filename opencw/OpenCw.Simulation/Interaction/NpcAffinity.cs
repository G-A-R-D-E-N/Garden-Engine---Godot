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

    public static double? Adjust(double? current, double delta, double? floor)
    {
        if (!double.IsFinite(delta)) return null;
        if (current is null && floor is null) return null;
        double value = (current ?? floor!.Value) + delta;
        if (!double.IsFinite(value)) return null;
        if (floor is { } low) value = Math.Max(low, value);
        else if (value < 0) return null;
        return value;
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
        return items.Remove(stimpakKey, 1);
    }

    public static string? ResolveStimpak(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try { return reader.FindEditorId(StimpakEditorId, "ALCH"); }
        catch (RadicleException) { return null; }
    }
}
}
