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

    public static string? PlayerBase(IRecordReader? reader) =>
        ByEditorId(reader, PlayerIdentity.BaseEditorId, "NPC_");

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

    public static string? PrewarBase(IRecordReader? reader, bool female)
    {
        if (reader is null) return null;
        return SpousePlacedBase(reader, female)
            ?? SpouseAliasRef(reader, female, "NPC_")
            ?? SpouseNpcWinner(reader, female);
    }

    private static string? SpousePlacedBase(IRecordReader reader, bool female)
    {
        if (SpouseRef(reader, female) is not { Length: > 0 } spouseRef) return null;
        if (reader.PlacedBase(spouseRef) is not { Length: > 0 } baseKey) return null;
        return string.Equals(reader.Signature(baseKey), "NPC_", StringComparison.Ordinal) ? baseKey : null;
    }

    public static string? SpouseRef(IRecordReader? reader, bool female)
    {
        if (reader is null) return null;
        return SpouseAliasRef(reader, female, "ACHR");
    }

    private static string? SpouseNpcWinner(IRecordReader reader, bool female)
    {
        foreach (var npcKey in reader.Winners("NPC_"))
        {
            if (!string.Equals(reader.Signature(npcKey), "NPC_", StringComparison.Ordinal)) continue;
            if (MatchesSpouseLabel(reader, reader.EditorId(npcKey), npcKey, female))
                return npcKey;
        }
        return null;
    }

    private static string? ByEditorId(IRecordReader? reader, string editorId, string signature)
    {
        if (reader is null || string.IsNullOrEmpty(editorId)) return null;
        if (reader.FindEditorId(editorId, signature) is not { Length: > 0 } found) return null;
        return string.Equals(reader.Signature(found), signature, StringComparison.Ordinal) ? found : null;
    }

    private static string? SpouseAliasRef(IRecordReader reader, bool female, string signature)
    {
        foreach (var quest in reader.Winners("QUST"))
        {
            foreach (var alias in reader.AliasDisplays(quest))
            {
                if (alias.Reference is not { Length: > 0 } reference) continue;
                if (!string.Equals(reader.Signature(reference), signature, StringComparison.Ordinal)) continue;
                if (MatchesSpouseAlias(reader, alias.Display, reference, female)) return reference;
            }
        }
        if (reader.QuestAliasBulk() is { } bulk)
            return SpouseAliasFromBulk(reader, bulk, female, signature);
        return null;
    }

    private static string? SpouseAliasFromBulk(IRecordReader reader, IReadOnlyList<QuestAliasBulkFact> bulk, bool female, string signature)
    {
        foreach (var quest in bulk)
        {
            foreach (var alias in quest.Aliases)
            {
                if (alias.FillTarget is not { Length: > 0 } target) continue;
                if (!string.Equals(reader.Signature(target), signature, StringComparison.Ordinal)) continue;
                if (MatchesSpouseLabel(reader, alias.Name, target, female)) return target;
            }
        }
        return null;
    }

    internal static bool AliasNameMatches(IRecordReader reader, string? display, string aliasName)
    {
        if (string.IsNullOrEmpty(display)) return false;
        if (string.Equals(display, aliasName, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(reader.Name(display), aliasName, StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(reader.EditorId(display), aliasName, StringComparison.OrdinalIgnoreCase);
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
        string? npcKey = string.Equals(reader.Signature(reference), "NPC_", StringComparison.Ordinal)
            ? reference
            : reader.PlacedBase(reference);
        if (string.IsNullOrEmpty(npcKey)) return false;
        string? flagsText = reader.Scalar(npcKey, "NPC_\\Flags");
        if (!string.IsNullOrEmpty(flagsText)
            && long.TryParse(flagsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long flags))
            return ((flags & 1L) != 0L) == female;
        string? editorId = reader.EditorId(npcKey);
        if (string.IsNullOrEmpty(editorId)) return false;
        if (editorId.Contains(FemaleGenderToken, StringComparison.OrdinalIgnoreCase)) return female;
        return editorId.Contains(MaleGenderToken, StringComparison.OrdinalIgnoreCase) && !female;
    }
}
