namespace OpenCommonwealth.Services.Ui.Records
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;

public static class NpcRecordRows
{
    public const string Signature = "NPC_";
    public const string TemplateFlagsPath = "NPC_\\TemplateFlags";
    public const string RacePath = "NPC_\\Race";
    public const string CrimeFactionPath = "NPC_\\CrimeFaction";

    public static uint? TemplateFlags(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.Signature(id) != Signature) return null;
        return uint.TryParse(reader.Scalar(id, TemplateFlagsPath), NumberStyles.None, CultureInfo.InvariantCulture, out var flags) ? flags : null;
    }

    public static string? Race(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.Signature(id) != Signature) return null;
        var text = reader.Scalar(id, RacePath);
        return text is { Length: > 0 } ? text : null;
    }

    public static bool TryOwnCrimeFaction(IRecordReader reader, string id, out string? faction)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.Signature(id) != Signature)
        {
            faction = null;
            return false;
        }
        faction = RecordKey.FormatNonZero(reader.Scalar(id, CrimeFactionPath));
        return true;
    }

    public static IReadOnlyDictionary<string, int>? Factions(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.Signature(id) != Signature) return null;
        if (RecordRows.NpcFactions(reader, id) is not { } memberships) return null;
        var factions = new Dictionary<string, int>();
        foreach (var (faction, rank) in memberships)
            factions[faction] = rank;
        return factions;
    }

    public static IReadOnlyList<string>? Keywords(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (reader.Signature(id) is null) return null;
        var keywords = new List<string>();
        foreach (var keyword in reader.KeywordsOf(id))
            if (RecordKey.FormatNonZero(keyword) is { } key) keywords.Add(key);
        return keywords;
    }
}
}
