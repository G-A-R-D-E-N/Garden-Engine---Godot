using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PlayerAppearanceRecords
{
    private static readonly Dictionary<(bool Female, bool Prewar), ActorFaceGenData?> BaseFaceGenCache = new();
    private static int _baseFaceGenSession = -1;

    internal static float[]? TryReadColorForm(string formKeyText) =>
        !GameLoader.HasLoadOrder || !GameLoader.TryParseKey(formKeyText, out var key) ? null
        : PlayRecordAccess.TryReadRecords(records =>
            records.Winner(key) is { } rec && records.Environment.ColorForm(rec) is { } color
                ? NpcHeadParts.HairTintFromColorForm(color, HairColorRamp.Reader(records))
                : null, out var rgba) ? rgba : null;

    internal static (List<string> Entries, ActorFaceGenData? FaceGen) ResolveHeadPartAssets(
        string formKeyText,
        CharGenHeadPartOption option,
        bool female = false,
        bool prewar = true)
    {
        var entries = new List<string>();
        if (!string.IsNullOrWhiteSpace(option.MeshEntry))
            entries.Add(NpcHeadParts.NormalizeMeshEntry(option.MeshEntry));
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(formKeyText, out var key))
            return (entries, null);
        if (!PlayRecordAccess.TryReadRecords(records => ReadHeadPartBundle(records, key, option.MeshEntry, female, prewar), out var resolved))
            return (entries, null);
        foreach (var e in resolved.Extras)
            if (!entries.Contains(e, StringComparer.OrdinalIgnoreCase)) entries.Add(e);
        return (entries, resolved.FaceGen);
    }

    internal static ActorFaceGenData? MergeBaseFaceGen(
        ActorFaceGenData? baseFaceGen,
        IReadOnlyDictionary<string, HeadPartTextures> texSets)
    {
        if (baseFaceGen is null)
            return texSets.Count > 0 ? new ActorFaceGenData([], [], new Dictionary<string, string>()) { TextureSets = texSets } : null;
        return new ActorFaceGenData([], baseFaceGen.MorphWeights, baseFaceGen.TriEntriesByMesh)
        {
            FaceBoneMorphs = baseFaceGen.FaceBoneMorphs,
            FacialMorphIntensity = baseFaceGen.FacialMorphIntensity,
            RaceEditorId = baseFaceGen.RaceEditorId,
            Female = baseFaceGen.Female,
            TextureSets = texSets,
        };
    }

    private static ActorFaceGenData? ReadBaseFaceGenCached(RecordSource records, bool female, bool prewar)
    {
        int session = PlayRecordAccess.RecordSessionId;
        lock (BaseFaceGenCache)
        {
            if (session != _baseFaceGenSession)
            {
                BaseFaceGenCache.Clear();
                _baseFaceGenSession = session;
            }
            if (BaseFaceGenCache.TryGetValue((female, prewar), out var cached))
                return cached;
        }
        var loaded = ReadBaseFaceGen(records, female, prewar);
        lock (BaseFaceGenCache)
        {
            if (session == _baseFaceGenSession)
                BaseFaceGenCache[(female, prewar)] = loaded;
        }
        return loaded;
    }

    private static ActorFaceGenData? ReadBaseFaceGen(RecordSource records, bool female, bool prewar)
    {
        var reader = new RadicleRecordReader(records);
        string? npcKey = prewar ? OpeningActorKeys.PrewarBase(reader, female) : PlayerIdentity.BaseKeyOrFallback(reader);
        var decoded = DecodeNpcFaceGen(records, npcKey);
        if (!prewar && (decoded is null || decoded.Female != female))
            decoded = DecodeNpcFaceGen(records, OpeningActorKeys.PrewarBase(reader, female));
        if (decoded is null || decoded.Female != female)
            return null;
        return ActorFaceGenData.FromNpcFaceGen(decoded, NpcHeadParts.TextureSetReader(records.Environment), HairColorRamp.Reader(records));
    }

    private static Radicle.Interop.NpcFaceGen? DecodeNpcFaceGen(RecordSource records, string? npcKey)
    {
        if (string.IsNullOrEmpty(npcKey) || !GameLoader.TryParseKey(npcKey, out var key))
            return null;
        if (records.Winner(key) is not { } rec)
            return null;
        if (!string.Equals(records.Environment.Info(rec).Signature, "NPC_", StringComparison.Ordinal))
            return null;
        try { return records.Environment.NpcFaceGen(rec, 1, 0); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException) { return null; }
    }

    private static (string[] Extras, ActorFaceGenData? FaceGen) ReadHeadPartBundle(
        RecordSource records,
        Radicle.Interop.FormKey key,
        string primaryMesh,
        bool female,
        bool prewar)
    {
        if (records.Winner(key) is not { } hdpt) return (Array.Empty<string>(), null);
        var texSets = new Dictionary<string, HeadPartTextures>(StringComparer.OrdinalIgnoreCase);
        var txReader = NpcHeadParts.TextureSetReader(records.Environment);
        CaptureTextureSet(records, txReader, hdpt, primaryMesh, texSets);
        var extras = new List<string>();
        foreach (var extraKey in records.FormLinks(hdpt, "HNAM"))
        {
            if (records.Winner(extraKey) is not { } extraRec) continue;
            if (records.GetField(extraRec, "HDPT\\Model") is not { Length: > 0 } model) continue;
            var norm = NpcHeadParts.NormalizeMeshEntry(model);
            extras.Add(norm);
            CaptureTextureSet(records, txReader, extraRec, norm, texSets);
        }
        var baseFaceGen = ReadBaseFaceGenCached(records, female, prewar);
        return (extras.ToArray(), MergeBaseFaceGen(baseFaceGen, texSets));
    }

    private static void CaptureTextureSet(
        RecordSource records,
        Func<Radicle.Interop.FormKey, Radicle.Interop.TextureSetInfo?> txReader,
        Radicle.Interop.Record rec,
        string mesh,
        Dictionary<string, HeadPartTextures> texSets)
    {
        if (string.IsNullOrWhiteSpace(mesh)) return;
        var txLinks = records.FormLinks(rec, "TNAM");
        if (txLinks.Count > 0 && txReader(txLinks[0]) is { } info && HeadPartTextures.From(info) is { } tex)
            texSets.TryAdd(ActorFaceGenData.NormalizeMeshKey(mesh), tex);
    }
}
