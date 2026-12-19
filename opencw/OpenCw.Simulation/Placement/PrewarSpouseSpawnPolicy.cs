using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;


namespace OpenCommonwealth.Services.Placement;

public sealed record PrewarSpouseRefs(string? FemaleRefKey, string? MaleRefKey, string? QuestKey);

public static class PrewarSpouseSpawnPolicy
{
    public const string QuestSignature = "QUST";
    public const string PlacedBasePath = "REFR\\Base";
    public const string ConfigurationFlagsPath = "NPC_\\ConfigurationFlags";
    public const string FemaleAliasNamePart = "Female";
    public const string MaleAliasNamePart = "Male";
    public const string SpouseAliasNamePart = "Spouse";
    public const uint FemaleConfigurationBit = 1u;

    private static readonly ConditionalWeakTable<IRecordReader, PrewarSpouseRefs> ResolveCache = new();

    public static PrewarSpouseRefs Resolve(IRecordReader? reader)
    {
        if (reader is null) return Blank();
        return ResolveCache.GetValue(reader, ResolveUncached);
    }

    private static PrewarSpouseRefs ResolveUncached(IRecordReader reader)
    {
        PrewarSpouseRefs? partial = null;
        PrewarSpouseRefs? fallback = null;
        foreach (var questKey in reader.Winners(QuestSignature))
        {
            if (string.IsNullOrWhiteSpace(questKey)) continue;
            var candidate = ResolveQuest(reader, questKey);
            if (candidate.FemaleRefKey is not null && candidate.MaleRefKey is not null) return candidate;
            if (string.IsNullOrEmpty(candidate.QuestKey)) continue;
            if (candidate.FemaleRefKey is not null || candidate.MaleRefKey is not null)
                partial ??= candidate;
            else
                fallback ??= candidate;
        }
        return partial ?? fallback ?? Blank();
    }

    public static PrewarSpouseRefs Resolve(IRecordReader? reader, string questEditorId)
    {
        if (reader is null || string.IsNullOrWhiteSpace(questEditorId)) return Blank();
        if (reader.FindEditorId(questEditorId, QuestSignature) is not { Length: > 0 } questKey) return Blank();
        return ResolveQuest(reader, questKey);
    }

    public static PrewarSpouseRefs ResolveQuest(IRecordReader? reader, string? questKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(questKey)) return Blank();
        if (!string.Equals(reader.Signature(questKey), QuestSignature, StringComparison.Ordinal)) return Blank();
        string? femaleRef = null;
        string? maleRef = null;
        void Consider(string? reference, string? nameHint)
        {
            if (RecordKey.FormatNonZero(reference) is not { Length: > 0 } hit) return;
            if (SpouseSexFromHint(reader, nameHint) is null) return;
            bool? isFemale = ClassifySpouse(reader, hit, nameHint);
            if (isFemale is not { } female) return;
            if (female) femaleRef ??= hit;
            else maleRef ??= hit;
        }
        foreach (var row in SafeQuestAliases(reader, questKey))
        {
            if (row is null) continue;
            Consider(row.ForcedReference, row.Name);
        }
        if (femaleRef is null || maleRef is null)
        {
            foreach (var display in SafeAliasDisplays(reader, questKey))
            {
                if (display is null) continue;
                Consider(display.Reference, display.Display);
            }
        }
        return new PrewarSpouseRefs(femaleRef, maleRef, questKey);
    }

    public static string? ResolveAliasRef(IRecordReader reader, string questKey, string aliasEditorId)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(questKey) || string.IsNullOrWhiteSpace(aliasEditorId)) return null;
        foreach (var row in SafeQuestAliases(reader, questKey))
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Name)) continue;
            if (!string.Equals(row.Name.Trim(), aliasEditorId.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (RecordKey.FormatNonZero(row.ForcedReference) is { Length: > 0 } hit) return hit;
        }
        foreach (var display in SafeAliasDisplays(reader, questKey))
        {
            if (display is null || string.IsNullOrWhiteSpace(display.Display)) continue;
            if (!AliasDisplayMatches(reader, display.Display.Trim(), aliasEditorId.Trim())) continue;
            if (RecordKey.FormatNonZero(display.Reference) is { Length: > 0 } hit) return hit;
        }
        return null;
    }

    public static string? ActiveSpouseRef(PrewarSpouseRefs refs, bool playerIsFemale)
    {
        ArgumentNullException.ThrowIfNull(refs);
        return playerIsFemale ? refs.MaleRefKey : refs.FemaleRefKey;
    }

    public static string? ActiveSpouseRef(IRecordReader? reader, bool playerIsFemale) =>
        ActiveSpouseRef(Resolve(reader), playerIsFemale);

    public static string? ActiveSpouseRef(string? femaleRefKey, string? maleRefKey, bool playerIsFemale) =>
        playerIsFemale ? maleRefKey : femaleRefKey;

    internal static string? ResolvePlacedBaseRef(IRecordReader reader, string? placedRefKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(placedRefKey)) return null;
        return RecordKey.FormatNonZero(reader.Scalar(placedRefKey, PlacedBasePath));
    }

    private static PrewarSpouseRefs Blank() => new(null, null, null);

    private static bool IsReadFailure(Exception exception) =>
        exception is ArgumentException or InvalidOperationException or ObjectDisposedException
        || exception.GetType().FullName == "Radicle.Interop.RadicleException";

    private static IReadOnlyList<QuestAliasRef> SafeQuestAliases(IRecordReader reader, string questKey)
    {
        try { return reader.QuestAliases(questKey) ?? []; }
        catch (Exception ex) when (IsReadFailure(ex)) { return []; }
    }

    private static IReadOnlyList<AliasDisplay> SafeAliasDisplays(IRecordReader reader, string questKey)
    {
        try { return reader.AliasDisplays(questKey) ?? []; }
        catch (Exception ex) when (IsReadFailure(ex)) { return []; }
    }

    private static bool? ClassifySpouse(IRecordReader reader, string placedRefKey, string? nameHint)
    {
        string? baseKey = null;
        try { baseKey = ResolvePlacedBaseRef(reader, placedRefKey); }
        catch (Exception ex) when (IsReadFailure(ex)) { baseKey = null; }
        if (baseKey is { Length: > 0 })
        {
            string? flagsText = null;
            try { flagsText = reader.Scalar(baseKey, ConfigurationFlagsPath); }
            catch (Exception ex) when (IsReadFailure(ex)) { flagsText = null; }
            if (uint.TryParse(flagsText, out var flags)) return (flags & FemaleConfigurationBit) != 0;
        }
        if (SpouseSexFromHint(reader, nameHint) is { } hintSex) return hintSex;
        return SpouseSexFromName(SafeEditorId(reader, placedRefKey))
            ?? SpouseSexFromName(SafeName(reader, placedRefKey))
            ?? SpouseSexFromName(baseKey is { Length: > 0 } ? SafeEditorId(reader, baseKey) : null)
            ?? SpouseSexFromName(baseKey is { Length: > 0 } ? SafeName(reader, baseKey) : null);
    }

    private static bool? SpouseSexFromHint(IRecordReader reader, string? nameHint)
    {
        if (SpouseSexFromName(nameHint) is { } direct) return direct;
        if (!string.IsNullOrWhiteSpace(nameHint) && RecordKey.TryParse(nameHint.Trim(), out _, out _))
        {
            var hintKey = nameHint.Trim();
            if (SpouseSexFromName(SafeEditorId(reader, hintKey)) is { } editorSex) return editorSex;
            if (SpouseSexFromName(SafeName(reader, hintKey)) is { } nameSex) return nameSex;
        }
        return null;
    }

    private static string? SafeEditorId(IRecordReader reader, string key)
    {
        try { return reader.EditorId(key); }
        catch (Exception ex) when (IsReadFailure(ex)) { return null; }
    }

    private static string? SafeName(IRecordReader reader, string key)
    {
        try { return reader.Name(key); }
        catch (Exception ex) when (IsReadFailure(ex)) { return null; }
    }

    private static bool? SpouseSexFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var trimmed = name.Trim();
        if (!trimmed.Contains(SpouseAliasNamePart, StringComparison.OrdinalIgnoreCase)) return null;
        if (trimmed.Contains(FemaleAliasNamePart, StringComparison.OrdinalIgnoreCase)) return true;
        if (trimmed.Contains(MaleAliasNamePart, StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    private static bool AliasDisplayMatches(IRecordReader reader, string display, string aliasEditorId)
    {
        if (RecordKey.TryParse(display, out _, out _))
            return OpeningActorKeys.AliasNameMatches(reader, display, aliasEditorId)
                || string.Equals(reader.EditorId(display), aliasEditorId, StringComparison.OrdinalIgnoreCase);
        return OpeningActorKeys.AliasNameMatches(reader, display, aliasEditorId);
    }
}
