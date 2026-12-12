using System;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Looks;

public static class CharGenMirrorSpouses
{
    public const string QuestSignature = PrewarSpouseSpawnPolicy.QuestSignature;
    public const string ReferenceSignature = "ACHR";
    public const string PlacedReferenceSignature = "REFR";

    public static string? ResolveFemale(IRecordReader? records, string? doorwayKey) =>
        Resolve(records, doorwayKey, female: true);

    public static string? ResolveMale(IRecordReader? records, string? doorwayKey) =>
        Resolve(records, doorwayKey, female: false);

    public static string? Resolve(IRecordReader? records, string? doorwayKey) =>
        Resolve(records, doorwayKey, female: true);

    public static string? Resolve(IRecordReader? records, string? doorwayKey, bool female)
    {
        if (!string.IsNullOrWhiteSpace(doorwayKey) && AcceptsDoorwayKey(records, doorwayKey))
            return doorwayKey;
        if (records is null)
            return null;
        var refs = PrewarSpouseSpawnPolicy.Resolve(records);
        if (refs.FemaleRefKey is { Length: > 0 } && refs.MaleRefKey is { Length: > 0 })
        {
            string byPolicy = female ? refs.FemaleRefKey : refs.MaleRefKey;
            if (RecordKey.TryParse(byPolicy, out _, out _))
                return byPolicy;
        }
        return ByEditorIdFallback(records, female);
    }

    public static string? Resolve(IRecordReader? records, string? doorwayKey, string aliasEditorId)
    {
        if (string.IsNullOrWhiteSpace(aliasEditorId)) return null;
        if (!string.IsNullOrWhiteSpace(doorwayKey) && AcceptsDoorwayKey(records, doorwayKey))
            return doorwayKey;
        if (records is null)
            return null;
        var questKey = PrewarSpouseSpawnPolicy.Resolve(records).QuestKey;
        if (string.IsNullOrWhiteSpace(questKey))
            return ReferenceByEditorId(records, aliasEditorId);
        return PrewarSpouseSpawnPolicy.ResolveAliasRef(records, questKey, aliasEditorId)
            ?? ReferenceByEditorId(records, aliasEditorId);
    }

    private static string? ByEditorIdFallback(IRecordReader records, bool female)
    {
        foreach (var signature in new[] { ReferenceSignature, PlacedReferenceSignature })
        {
            foreach (var key in records.Winners(signature))
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (!MatchesSpouseSex(records.EditorId(key), female) && !MatchesSpouseSex(records.Name(key), female)) continue;
                var foundSignature = records.Signature(key);
                if (foundSignature is not null && IsReferenceSignature(foundSignature)) return key;
            }
        }
        return null;
    }

    private static bool MatchesSpouseSex(string? name, bool female)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (!name.Contains(PrewarSpouseSpawnPolicy.SpouseAliasNamePart, StringComparison.OrdinalIgnoreCase)) return false;
        bool isFemale = name.Contains(PrewarSpouseSpawnPolicy.FemaleAliasNamePart, StringComparison.OrdinalIgnoreCase);
        return female
            ? isFemale
            : !isFemale && name.Contains(PrewarSpouseSpawnPolicy.MaleAliasNamePart, StringComparison.OrdinalIgnoreCase);
    }

    private static bool AcceptsDoorwayKey(IRecordReader? records, string key)
    {
        if (!RecordKey.TryParse(key, out _, out _))
            return false;
        if (records is null)
            return true;
        var signature = records.Signature(key);
        return signature is null || IsReferenceSignature(signature);
    }

    private static bool IsReferenceSignature(string signature) =>
        string.Equals(signature, ReferenceSignature, StringComparison.OrdinalIgnoreCase)
        || string.Equals(signature, PlacedReferenceSignature, StringComparison.OrdinalIgnoreCase);

    private static string? ReferenceByEditorId(IRecordReader records, string aliasEditorId)
    {
        var key = records.FindEditorId(aliasEditorId, ReferenceSignature)
            ?? records.FindEditorId(aliasEditorId, PlacedReferenceSignature);
        if (string.IsNullOrWhiteSpace(key))
            return null;
        var signature = records.Signature(key);
        return signature is not null && IsReferenceSignature(signature) ? key : null;
    }
}
