using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services.Ui.Records;

public static class OpeningActorKeys
{
    public const string FemaleSpouseEditorId = "SpouseFemale";
    public const string MaleSpouseEditorId = "SpouseMale";
    public const string FemaleSpouseAliasName = FemaleSpouseEditorId;
    public const string MaleSpouseAliasName = MaleSpouseEditorId;

    private const string SpouseRoleToken = "Spouse";
    private const string FemaleGenderToken = "Female";
    private const string MaleGenderToken = "Male";
    private const string ConfigurationFlagsPath = "NPC_\\ConfigurationFlags";
    private const ulong FemaleFlagBit = 1UL;
    private const ulong GhostFlagBit = 0x2000_0000UL;

    public static string? PlayerBase(IRecordReader? reader) =>
        reader is not null
        && PlayerIdentity.ResolveBaseKey(reader) is { Length: > 0 } found
        && string.Equals(reader.Signature(found), PlayerIdentity.BaseSignature, StringComparison.Ordinal)
            ? found
            : null;

    public static string? PlayableRace(IRecordReader? reader)
    {
        if (reader is null) return null;
        if (PlayerBase(reader) is { Length: > 0 } playerKey)
        {
            foreach (var raceKey in reader.FormLinks(playerKey, "RNAM"))
                if (string.Equals(reader.Signature(raceKey), "RACE", StringComparison.Ordinal))
                    return raceKey;
        }
        string? fallbackRace = null;
        foreach (var raceKey in reader.Winners("RACE"))
        {
            if (reader.FormLinks(raceKey, "RPRM").Count > 0 || reader.FormLinks(raceKey, "RPRF").Count > 0)
                return raceKey;
            fallbackRace ??= raceKey;
        }
        return fallbackRace;
    }

    public static string? PlayableRaceScalar(IRecordReader reader, string path) =>
        PlayableRace(reader) is { } race ? reader.Scalar(race, path) : null;

    private readonly record struct ScoredCandidate(string? Key, int Score)
    {
        public static readonly ScoredCandidate None = new(null, int.MinValue);

        public ScoredCandidate Better(ScoredCandidate other) =>
            !string.IsNullOrEmpty(other.Key) && other.Score > Score ? other : this;
    }

    public static string? PrewarBase(IRecordReader? reader, bool female)
    {
        if (reader is null) return null;
        var bulk = reader.QuestAliasBulk();
        return SpousePlacedBase(reader, bulk, female)
            .Better(Best(SpouseAliasCandidates(reader, bulk, female, "NPC_")))
            .Better(SpouseNpcWinner(reader, bulk, female))
            .Key;
    }

    private static ScoredCandidate SpousePlacedBase(IRecordReader reader, IReadOnlyList<QuestAliasBulkFact>? bulk, bool female)
    {
        var best = ScoredCandidate.None;
        foreach (var spouse in SpouseAliasCandidates(reader, bulk, female, "ACHR"))
        {
            if (reader.PlacedBase(spouse.Key!) is not { Length: > 0 } baseKey) continue;
            if (string.Equals(reader.Signature(baseKey), "NPC_", StringComparison.Ordinal))
                best = best.Better(spouse with { Key = baseKey });
        }
        return best;
    }

    public static string? SpouseRef(IRecordReader? reader, bool female) => SpouseRef(reader, female, static _ => true);

    public static string? SpouseRef(IRecordReader? reader, bool female, Func<string, bool> isLoaded)
    {
        ArgumentNullException.ThrowIfNull(isLoaded);
        if (reader is null) return null;
        var best = ScoredCandidate.None;
        foreach (var spouse in SpouseAliasCandidates(reader, reader.QuestAliasBulk(), female, "ACHR"))
            if (isLoaded(spouse.Key!)) best = best.Better(spouse);
        return best.Key;
    }

    private static ScoredCandidate SpouseNpcWinner(IRecordReader reader, IReadOnlyList<QuestAliasBulkFact>? bulk, bool female)
    {
        var best = ScoredCandidate.None;
        foreach (var npcKey in reader.Winners("NPC_"))
        {
            if (!string.Equals(reader.Signature(npcKey), "NPC_", StringComparison.Ordinal)) continue;
            if (!MatchesSpouseLabel(reader, reader.EditorId(npcKey), npcKey, female)) continue;
            string? filled = FilledSpouseAlias(bulk, npcKey, female);
            best = best.Better(new ScoredCandidate(npcKey, ScoreSpouseCandidate(reader, npcKey, filled, female)));
        }
        return best;
    }

    private static string? FilledSpouseAlias(IReadOnlyList<QuestAliasBulkFact>? bulk, string npcKey, bool female)
    {
        if (bulk is null) return null;
        string expected = female ? FemaleSpouseAliasName : MaleSpouseAliasName;
        foreach (var quest in bulk)
        {
            foreach (var alias in quest.Aliases)
            {
                if (string.Equals(alias.FillTarget, npcKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(alias.Name?.Trim(), expected, StringComparison.OrdinalIgnoreCase))
                    return alias.Name;
            }
        }
        return null;
    }

    private static string? ByEditorId(IRecordReader? reader, string editorId, string signature)
    {
        if (reader is null || string.IsNullOrEmpty(editorId)) return null;
        if (reader.FindEditorId(editorId, signature) is not { Length: > 0 } found) return null;
        return string.Equals(reader.Signature(found), signature, StringComparison.Ordinal) ? found : null;
    }

    private static List<ScoredCandidate> SpouseAliasCandidates(
        IRecordReader reader,
        IReadOnlyList<QuestAliasBulkFact>? bulk,
        bool female,
        string signature)
    {
        var found = new List<ScoredCandidate>();
        ScanDisplayAliases(reader, female, signature, found);
        if (bulk is not null)
            ScanBulkAliases(reader, bulk, female, signature, found);
        return found;
    }

    private static ScoredCandidate Best(List<ScoredCandidate> candidates)
    {
        var best = ScoredCandidate.None;
        foreach (var candidate in candidates)
            best = best.Better(candidate);
        return best;
    }

    private static void ScanDisplayAliases(IRecordReader reader, bool female, string signature, List<ScoredCandidate> found)
    {
        foreach (var quest in reader.Winners("QUST"))
        {
            foreach (var alias in reader.AliasDisplays(quest))
            {
                if (alias.Reference is not { Length: > 0 } reference) continue;
                if (!string.Equals(reader.Signature(reference), signature, StringComparison.Ordinal)) continue;
                if (!MatchesSpouseAlias(reader, alias.Display, reference, female)) continue;
                int score = ScoreSpouseCandidate(reader, reference, ResolveDisplayLabel(reader, alias.Display), female);
                found.Add(new ScoredCandidate(reference, score));
            }
        }
    }

    private static void ScanBulkAliases(
        IRecordReader reader,
        IReadOnlyList<QuestAliasBulkFact> bulk,
        bool female,
        string signature,
        List<ScoredCandidate> found)
    {
        foreach (var quest in bulk)
        {
            foreach (var alias in quest.Aliases)
            {
                if (alias.FillTarget is not { Length: > 0 } target) continue;
                if (!string.Equals(reader.Signature(target), signature, StringComparison.Ordinal)) continue;
                if (!MatchesSpouseLabel(reader, alias.Name, target, female)) continue;
                found.Add(new ScoredCandidate(target, ScoreSpouseCandidate(reader, target, alias.Name, female)));
            }
        }
    }

    internal static bool AliasNameMatches(IRecordReader reader, string? display, string aliasName)
    {
        if (string.IsNullOrEmpty(display)) return false;
        if (string.Equals(display, aliasName, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(reader.Name(display), aliasName, StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(reader.EditorId(display), aliasName, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveDisplayLabel(IRecordReader reader, string? display)
    {
        if (string.IsNullOrEmpty(display)) return null;
        if (display.Contains(SpouseRoleToken, StringComparison.OrdinalIgnoreCase)) return display;
        string? name = reader.Name(display);
        if (!string.IsNullOrEmpty(name) && name.Contains(SpouseRoleToken, StringComparison.OrdinalIgnoreCase)) return name;
        return reader.EditorId(display);
    }

    private static bool MatchesSpouseAlias(IRecordReader reader, string? display, string reference, bool female)
    {
        if (string.IsNullOrEmpty(display)) return false;
        return MatchesSpouseLabel(reader, display, reference, female)
            || MatchesSpouseLabel(reader, reader.Name(display), reference, female)
            || MatchesSpouseLabel(reader, reader.EditorId(display), reference, female);
    }

    private static bool MatchesSpouseLabel(IRecordReader reader, string? label, string reference, bool female)
    {
        if (string.IsNullOrEmpty(label) || !label.Contains(SpouseRoleToken, StringComparison.OrdinalIgnoreCase))
            return false;
        if (label.Contains(FemaleGenderToken, StringComparison.OrdinalIgnoreCase))
            return female;
        if (label.Contains(MaleGenderToken, StringComparison.OrdinalIgnoreCase))
            return !female;
        return NpcMatchesGender(reader, reference, female);
    }

    private static bool NpcMatchesGender(IRecordReader reader, string reference, bool female)
    {
        string? npcKey = ResolveNpcKey(reader, reference);
        if (string.IsNullOrEmpty(npcKey)) return false;
        if (TryReadNpcFlags(reader, npcKey, out ulong flags))
            return ((flags & FemaleFlagBit) != 0UL) == female;
        string? editorId = reader.EditorId(npcKey);
        if (string.IsNullOrEmpty(editorId)) return false;
        if (editorId.Contains(FemaleGenderToken, StringComparison.OrdinalIgnoreCase)) return female;
        return editorId.Contains(MaleGenderToken, StringComparison.OrdinalIgnoreCase) && !female;
    }

    private static int ScoreSpouseCandidate(IRecordReader reader, string reference, string? aliasLabel, bool female)
    {
        int score = ScoreNpcRecord(reader, ResolveNpcKey(reader, reference));
        string expectedAlias = female ? FemaleSpouseAliasName : MaleSpouseAliasName;
        if (!string.IsNullOrEmpty(aliasLabel) && string.Equals(aliasLabel.Trim(), expectedAlias, StringComparison.OrdinalIgnoreCase))
            score += 20;
        return score;
    }

    private static int ScoreNpcRecord(IRecordReader reader, string? npcKey)
    {
        int score = 10;
        if (string.IsNullOrEmpty(npcKey)) return score;
        if (IsGhostNpc(reader, npcKey)) score -= 100;
        if (reader.FormLinks(npcKey, "DOFT").Count > 0) score += 10;
        return score;
    }

    private static bool IsGhostNpc(IRecordReader reader, string npcKey) =>
        TryReadNpcFlags(reader, npcKey, out ulong flags) && (flags & GhostFlagBit) != 0UL;

    private static string? ResolveNpcKey(IRecordReader reader, string reference) =>
        string.Equals(reader.Signature(reference), "NPC_", StringComparison.Ordinal)
            ? reference
            : reader.PlacedBase(reference);

    private static bool TryReadNpcFlags(IRecordReader reader, string npcKey, out ulong flags)
    {
        string? flagsText = reader.Scalar(npcKey, ConfigurationFlagsPath);
        if (!string.IsNullOrEmpty(flagsText)
            && ulong.TryParse(flagsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out flags))
            return true;
        flags = 0UL;
        return false;
    }
}
