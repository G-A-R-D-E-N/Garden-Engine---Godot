using System.Text;
using Radicle.Interop;
using System.Security.Cryptography;

namespace OpenCommonwealth.Services.GameDataConversion;

public interface IRigHairRecordDoorway
{
    ArmorAddons ReadArmorAddons(Record armor, FormKey race, bool female);

    NpcFaceGen? TryReadNpcFaceGen(Record npcRecord, ushort level = 1, ulong seed = 0);

    TextureSetInfo? ReadTextureSet(FormKey key);

    bool TryReadNpcVisual(FormKey npcKey, out Record record, out NpcVisual visual);

    string? ResolveSkeletonEntry(FormKey npcKey, ushort level = 1, ulong seed = 0);

    string? ResolveDisplayName(StringTables? strings, FormKey key);

    string? BehaviourRigEntry(NpcVisual visual, Func<string, byte[]?> read);

    string? BehaviourRigEntry(NpcVisual visual, Func<string, byte[]?> read, AssetResolver? assets) =>
        BehaviourRigEntry(visual, read);
}

public sealed class RadicleRigHairRecordDoorway : IRigHairRecordDoorway
{
    private readonly RadicleEnvironment _env;

    private RadicleRigHairRecordDoorway(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
    }

    public static IRigHairRecordDoorway Create(RadicleEnvironment env) => new RadicleRigHairRecordDoorway(env);

    public string? BehaviourRigEntry(NpcVisual visual, Func<string, byte[]?> read) =>
        BehaviourRigEntry(visual, read, null);

    public string? BehaviourRigEntry(NpcVisual visual, Func<string, byte[]?> read, AssetResolver? assets) =>
        ProjectRigEntry(visual, read, assets) ?? RigHairRecordResolver.NifSkeletonEntry(visual.SkeletonHkxEntry, read);

    private string? ProjectRigEntry(NpcVisual visual, Func<string, byte[]?> read, AssetResolver? assets)
    {
        if (visual.Race is not { } race || _env.Winner(race) is not { } record) return null;
        var projects = new List<string>();
        for (int i = 0; _env.GetField(record, RigHairRecordResolver.RaceModelPathField, i) is { } model; i++)
            if (model.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)) projects.Add(RigHairRecordResolver.NormalizeMeshEntry(RigHairRecordResolver.StripBuildPath(model)));
        if (projects.Count == 0) return null;
        string project = projects[visual.Female && projects.Count > 1 ? 1 : 0];
        if (assets is not null)
        {
            var chain = HkxProjectChain.Resolve(assets, project);
            var skeleton = chain.LinkOf("skeleton");
            if (skeleton is { Exists: true, Blocked: false, Resolved.Length: > 0 })
            {
                string resolved = RigHairRecordResolver.NormalizeMeshEntry(skeleton.Resolved);
                return RigHairRecordResolver.IsSafeEntry(resolved) ? resolved : null;
            }
            return null;
        }
        string folder = project[..(project.LastIndexOf('/') + 1)];
        byte[]? Asset(string entry) => RigHairRecordResolver.IsSafeEntry(entry) ? read(entry) : null;
        if (Asset(project) is not { } projectBytes || HkxFile.FromBytes(projectBytes).Project?.CharacterFilenames.FirstOrDefault() is not { Length: > 0 } character) return null;
        if (Asset(RigHairRecordResolver.NormalizeMeshEntry(folder + character)) is not { } characterBytes || HkxFile.FromBytes(characterBytes).Character?.RigName is not { Length: > 0 } rigName) return null;
        string rig = RigHairRecordResolver.NormalizeMeshEntry(folder + Path.ChangeExtension(rigName, ".hkx"));
        return RigHairRecordResolver.IsSafeEntry(rig) ? rig : null;
    }

    public ArmorAddons ReadArmorAddons(Record armor, FormKey race, bool female) =>
        _env.ArmorAddons(armor, race, female, false);

    public NpcFaceGen? TryReadNpcFaceGen(Record npcRecord, ushort level = 1, ulong seed = 0)
    {
        try
        {
            return _env.NpcFaceGen(npcRecord, level, seed);
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException)
        {
            return null;
        }
    }

    public TextureSetInfo? ReadTextureSet(FormKey key) =>
        _env.Winner(key) is { } record && _env.Info(record).Signature == RigHairRecordResolver.TextureSetSignature
            ? _env.TextureSet(record)
            : null;

    public bool TryReadNpcVisual(FormKey npcKey, out Record record, out NpcVisual visual)
    {
        record = default;
        visual = default!;
        if (_env.Winner(npcKey) is not { } winner)
            return false;
        if (!string.Equals(_env.Info(winner).Signature, RigHairRecordResolver.NpcSignature, StringComparison.Ordinal))
            return false;
        record = winner;
        visual = _env.NpcVisual(winner, 1, 0);
        return true;
    }

    public string? ResolveSkeletonEntry(FormKey npcKey, ushort level = 1, ulong seed = 0)
    {
        if (_env.Winner(npcKey) is not { } record)
            return null;
        if (!string.Equals(_env.Info(record).Signature, RigHairRecordResolver.NpcSignature, StringComparison.Ordinal))
            return null;
        try
        {
            string? entry = _env.NpcVisual(record, level, seed).SkeletonHkxEntry;
            return entry != null && RigHairRecordResolver.IsSafeEntry(entry) ? entry : null;
        }
        catch (RadicleException)
        {
            return null;
        }
    }

    public string? ResolveDisplayName(StringTables? strings, FormKey key)
    {
        if (_env.Winner(key) is not { } record)
            return null;
        if (_env.Info(record).Signature == RigHairRecordResolver.NpcSignature)
        {
            var source = _env.NpcTemplateSource(record, Radicle.Interop.Native.NpcTemplateSlot.BaseData);
            if (source.Reason is Radicle.Interop.Native.NpcTemplateReason.Own or Radicle.Interop.Native.NpcTemplateReason.TemplateNpc
                && _env.Winner(source.Source) is { } owner
                && ReadFullName(strings, owner) is { Length: > 0 } ownerName)
                return ownerName;
        }
        return ReadFullName(strings, record);
    }

    private string? ReadFullName(StringTables? strings, Record record)
    {
        string? name = strings?.ResolveName(record) is { } bytes ? DecodeNameBytes(bytes) : _env.Info(record).NameText;
        if (!string.IsNullOrWhiteSpace(name))
            return name.Trim();
        return ReadShortName(strings, record);
    }

    private string? ReadShortName(StringTables? strings, Record record)
    {
        var shortName = _env.ShortName(record);
        if (shortName.Kind == Radicle.Interop.Native.NameKind.Inline)
            return !string.IsNullOrWhiteSpace(shortName.Text) ? shortName.Text.Trim() : null;
        if (shortName.Kind != Radicle.Interop.Native.NameKind.StringId || strings == null || shortName.StringId == 0)
            return null;
        var info = _env.Info(record);
        byte[]? bytes = strings.Lookup(info.PluginIndex, StringTables.SourceFor(info.Signature, "SHRT"), shortName.StringId);
        if (bytes == null)
            return null;
        string localized = DecodeNameBytes(bytes).Trim();
        return localized.Length > 0 ? localized : null;
    }

    private static string DecodeNameBytes(byte[] bytes)
    {
        int len = Array.IndexOf(bytes, (byte)0);
        if (len < 0)
            len = bytes.Length;
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(bytes, 0, len);
    }
}

public readonly record struct ThirdPersonEntryRequest(
    string Gender,
    NpcVisual? Visual,
    IReadOnlyList<string>? HeadEntries = null,
    IReadOnlyList<NpcVisualPart>? WornParts = null);

public readonly record struct ThirdPersonEntryPlan(
    List<string> Entries,
    List<string> Required,
    string Reason);

public readonly record struct HeadEntryRequest(
    IRigHairRecordDoorway Doorway,
    Record NpcRecord,
    NpcVisual Visual,
    ushort Level = 1,
    ulong Seed = 0,
    Func<string, bool>? EntryExists = null,
    Action<string>? OnUnsafeEntry = null);

public sealed record ResolvedHeadPartTextures(string? Diffuse, string? Normal);

public sealed record ResolvedHeadPartAssets(
    IReadOnlyDictionary<string, string> TriEntriesByMesh,
    IReadOnlyDictionary<string, ResolvedHeadPartTextures> TextureSets);

public readonly record struct HairRampSample(byte[] RgbaPixels, int Width, int Height);

public static class RigHairRecordResolver
{
    public static string? NifSkeletonEntry(string? hkxEntry, Func<string, byte[]?> read)
    {
        if (string.IsNullOrWhiteSpace(hkxEntry)) return null;
        string nif = Path.ChangeExtension(hkxEntry, ".nif");
        return IsSafeEntry(nif) && read(nif) is { Length: > 0 } ? nif : null;
    }

    public const string CharacterAssetDir = "meshes/actors/character/characterassets";
    public const string NpcSignature = "NPC_";
    public const string ArmorSignature = "ARMO";
    public const string OutfitSignature = "OTFT";
    public const string TextureSetSignature = "TXST";
    public const string HairRampFieldPath = "RACE\\HairColorLookupTexture";
    public const string RaceModelPathField = "RACE\\ModelPath";
    public const uint SkinBodySlots = 0x8u;
    public const uint SkinHandSlots = 0x30u;
    public const uint PipboyBipedSlot = 0x40000000u;
    public const float HairRampMidGrey = 0.5f;

    private static readonly string[] ThirdPersonHeadParts =
    [
        "base{0}head",
        "faceparts/{0}headrear",
        "faceparts/{0}eyes",
        "faceparts/{0}mouth",
    ];

    public static bool IsSafeEntry(string entry) =>
        entry.Length > 0 && !Path.IsPathRooted(entry) && !entry.Contains(':') && !entry.Split('/', '\\').Contains("..");

    public static bool NamesNoBody(int partCount, IReadOnlyList<string> stubs) =>
        partCount == 0 && stubs.All(stub => stub.StartsWith("no idle mapped for race ", StringComparison.Ordinal)
            || stub.StartsWith("armor addon ", StringComparison.Ordinal)
            && (stub.EndsWith(" has no male model", StringComparison.Ordinal) || stub.EndsWith(" has no female model", StringComparison.Ordinal)));

    public static string NormalizeMeshEntry(string modelPath)
    {
        var normalized = modelPath.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (normalized.Length == 0)
            return string.Empty;
        return normalized.StartsWith("meshes/", StringComparison.Ordinal) ? normalized : "meshes/" + normalized;
    }

    // Constraint: some shipped model paths are build-machine paths; the game reads them from Data\ on.
    public static string StripBuildPath(string entry)
    {
        string normalized = entry.Replace('\\', '/');
        int data = normalized.LastIndexOf("/data/meshes/", StringComparison.OrdinalIgnoreCase);
        return data >= 0 && normalized.Contains(':') ? normalized[(data + "/data/".Length)..] : entry;
    }

    public static string NormalizeTextureEntry(string path)
    {
        var rel = path.Replace('\\', '/').Trim().TrimStart('/');
        if (!rel.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) || !IsSafeEntry(rel))
            return string.Empty;
        return rel.StartsWith("textures/", StringComparison.OrdinalIgnoreCase) ? rel : "textures/" + rel;
    }

    public static string? CleanMaterialPath(string? path)
    {
        string? trimmed = path?.TrimEnd('\0').Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    public static string NormalizeBgsmPath(string? path)
    {
        string? cleaned = CleanMaterialPath(path);
        if (cleaned == null)
            return string.Empty;
        string rel = cleaned.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (!IsSafeEntry(rel))
            return string.Empty;
        bool isMat = rel.EndsWith(".bgsm", StringComparison.Ordinal) || rel.EndsWith(".bgem", StringComparison.Ordinal);
        if (!isMat)
            return string.Empty;
        return rel.StartsWith("materials/", StringComparison.Ordinal) ? rel : "materials/" + rel;
    }

    public static string? ResolveBgsmOverride(string? overridePath, string? materialPath)
    {
        string normalizedOverride = NormalizeBgsmPath(overridePath);
        if (normalizedOverride.Length > 0)
            return normalizedOverride;
        string normalizedBase = NormalizeBgsmPath(materialPath);
        return normalizedBase.Length > 0 ? normalizedBase : null;
    }

    public static bool IsInternalNodeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        string trimmed = name.Trim();
        return trimmed.EndsWith("_esm", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("_esp", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("_esl", StringComparison.OrdinalIgnoreCase);
    }

    public static string FaceGenEntry(string plugin, uint localId) =>
        $"meshes/actors/character/facegendata/facegeom/{plugin.ToLowerInvariant()}/{localId:X8}.nif";

    public static string RigKey(string gender, IEnumerable<string> entries, string? appearance = null)
    {
        string sex = string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase) ? "female" : "male";
        var sorted = entries.Select(e => e.Replace('\\', '/').ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal);
        string text = sex + "\n" + string.Join('\n', sorted) + (appearance == null ? string.Empty : "\n--\n" + appearance);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8);
        return $"player_{sex}_{hash}";
    }

    public static List<NpcVisualPart> SkinParts(string gender) =>
    [
        new($"{CharacterAssetDir}/{gender}body.nif", SkinBodySlots, NpcVisualSource.Skin),
        new($"{CharacterAssetDir}/{gender}hands.nif", SkinHandSlots, NpcVisualSource.Skin),
    ];

    public static List<NpcVisualPart> WornParts(IEnumerable<ArmorAddons> addons) =>
        addons.SelectMany(a => a.Parts)
            .Where(p => IsSafeEntry(p.MeshEntry))
            .GroupBy(p => p.MeshEntry, StringComparer.OrdinalIgnoreCase)
            .Select(g => new NpcVisualPart(g.Key, g.Aggregate(0u, (mask, p) => mask | p.BipedSlots), NpcVisualSource.Outfit))
            .ToList();

    public static List<NpcVisualPart> WornPartsFromArmors(
        IRigHairRecordDoorway doorway,
        IEnumerable<Record> armors,
        FormKey race,
        bool female) =>
        WornParts(armors.Select(a => doorway.ReadArmorAddons(a, race, female)));

    public static ThirdPersonEntryPlan ResolveThirdPersonEntries(in ThirdPersonEntryRequest request)
    {
        string gender = request.Gender;
        NpcVisual? visual = request.Visual;
        var head = ResolveThirdPersonHeadList(gender, request.HeadEntries);
        var bare = FormatAssetParts(["{0}body", "{0}hands"], gender).Concat(head).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var wornSafe = request.WornParts?
            .Where(p => IsSafeEntry(p.MeshEntry))
            .Select(p => p with { Source = NpcVisualSource.Outfit })
            .ToList() ?? [];
        bool fits = visual is { } v && v.Female == (gender == "female");
        if (wornSafe.Count == 0 && visual == null)
            return new ThirdPersonEntryPlan(bare, [], "no Player NPC_ visual; bare body");
        if (wornSafe.Count == 0 && !fits)
            return new ThirdPersonEntryPlan(bare, [], $"the Player NPC_ is {(visual!.Female ? "female" : "male")}, not {gender}; bare body");

        uint covered = wornSafe.Aggregate(0u, (mask, p) => mask | (p.BipedSlots & ~PipboyBipedSlot));
        var own = fits
            ? visual!.Parts.Where(p => p.Source is NpcVisualSource.Skin or NpcVisualSource.Outfit && IsSafeEntry(p.MeshEntry) && (p.BipedSlots & covered) == 0).ToList()
            : new List<NpcVisualPart>();
        bool needsSkin = wornSafe.Count > 0 && (!fits || !visual!.Parts.Any(p => p.Source == NpcVisualSource.Skin));
        var skin = needsSkin
            ? SkinParts(gender).Where(d => (d.BipedSlots & covered) == 0 && !own.Any(p => (p.BipedSlots & d.BipedSlots) != 0))
            : Enumerable.Empty<NpcVisualPart>();
        var worn = skin.Concat(own).Concat(wornSafe).ToList();
        if (!worn.Any(p => p.Source == NpcVisualSource.Outfit))
            return new ThirdPersonEntryPlan(bare, [], "the Player NPC_ has no outfit part; bare body");

        var entries = worn.Select(p => p.MeshEntry).Concat(head).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var required = worn
            .Where(p => p.Source == NpcVisualSource.Outfit && (p.BipedSlots & PipboyBipedSlot) == 0)
            .Select(p => p.MeshEntry)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ThirdPersonEntryPlan(entries, required, wornSafe.Count > 0 ? "worn outfit" : "default outfit");
    }

    public static List<string> ResolveHeadEntries(in HeadEntryRequest request)
    {
        var entries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exists = request.EntryExists ?? (_ => false);
        var state = new HeadEntryAccumulator(exists, entries, seen);
        foreach (var part in request.Visual.Parts)
            AppendResolvedHeadPart(request, part, state);
        return entries;
    }

    public static IReadOnlyList<string> ResolveFallbackHeadEntries(
        IRigHairRecordDoorway doorway,
        Record npcRecord,
        ushort level,
        ulong seed)
    {
        NpcFaceGen? faceGen = TryReadNpcFaceGen(doorway, npcRecord, level, seed);
        if (faceGen == null)
            return Array.Empty<string>();
        var entries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in faceGen.HeadParts)
        {
            string normalized = NormalizeMeshEntry(part.ModelEntry);
            if (normalized.Length > 0 && seen.Add(normalized))
                entries.Add(normalized);
        }
        return entries;
    }

    public static TextureSetInfo? ReadTextureSet(IRigHairRecordDoorway doorway, FormKey key) =>
        doorway.ReadTextureSet(key);

    public static Func<FormKey, TextureSetInfo?> TextureSetReader(IRigHairRecordDoorway doorway) =>
        key => doorway.ReadTextureSet(key);

    public static ResolvedHeadPartTextures? ReadHeadPartTextures(TextureSetInfo set)
    {
        ArgumentNullException.ThrowIfNull(set);
        string? diffuse = CleanMaterialPath(set.Textures.ElementAtOrDefault(0));
        string? normal = CleanMaterialPath(set.Textures.ElementAtOrDefault(1));
        return diffuse == null && normal == null ? null : new ResolvedHeadPartTextures(diffuse, normal);
    }

    public static string? SelectHeadPartTri(IReadOnlyList<HeadPartTri> triParts)
    {
        if (triParts.Count == 0)
            return null;
        HeadPartTri? chosen = triParts.FirstOrDefault(t => t.PartType == 2 && !string.IsNullOrWhiteSpace(t.MeshEntry))
            ?? triParts.FirstOrDefault(t => t.PartType == 1 && !string.IsNullOrWhiteSpace(t.MeshEntry))
            ?? triParts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.MeshEntry));
        return chosen?.MeshEntry;
    }

    public static ResolvedHeadPartAssets CollectHeadPartAssets(
        IReadOnlyList<HeadPart> headParts,
        Func<FormKey, TextureSetInfo?>? readTextureSet)
    {
        var triByMesh = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var textureSets = new Dictionary<string, ResolvedHeadPartTextures>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in headParts)
        {
            if (string.IsNullOrWhiteSpace(part.ModelEntry))
                continue;
            string meshKey = NormalizeMeshEntry(part.ModelEntry);
            if (part.TextureSet is { } setKey && readTextureSet?.Invoke(setKey) is { } set
                && ReadHeadPartTextures(set) is { } textures)
                textureSets.TryAdd(meshKey, textures);
            if (SelectHeadPartTri(part.TriParts) is { } triEntry)
                triByMesh[meshKey] = NormalizeMeshEntry(triEntry);
        }
        return new ResolvedHeadPartAssets(triByMesh, textureSets);
    }

    public static float[]? HairTintFromColorForm(ColorForm? color, Func<float, float[]?>? hairRamp)
    {
        if (color == null)
            return null;
        if (color.IsRemappingIndex)
            return float.IsFinite(color.RemappingIndex) ? hairRamp?.Invoke(color.RemappingIndex) : null;
        if (color.Rgba is not { Length: >= 3 } rgba)
            return null;
        if (rgba[0] == 0 && rgba[1] == 0 && rgba[2] == 0)
            return null;
        return [rgba[0] / 255f, rgba[1] / 255f, rgba[2] / 255f, 1f];
    }

    public static float[]? SampleHairRampRow(in HairRampSample ramp, float row, float grey = HairRampMidGrey)
    {
        if (ramp.Width <= 0 || ramp.Height <= 0 || ramp.RgbaPixels.Length < ramp.Width * ramp.Height * 4)
            return null;
        if (!float.IsFinite(row) || !float.IsFinite(grey))
            return null;
        double u = Math.Clamp(grey, 0f, 1f);
        double v = Math.Clamp(row, 0f, 1f);
        var taps = new BilinearTaps(ClampTaps(u, ramp.Width), ClampTaps(v, ramp.Height));
        byte r = SampleChannel(ramp, taps, 0);
        byte g = SampleChannel(ramp, taps, 1);
        byte b = SampleChannel(ramp, taps, 2);
        return [r / 255f, g / 255f, b / 255f, 1f];
    }

    public static bool TryReadNpcVisual(IRigHairRecordDoorway doorway, FormKey npcKey, out Record record, out NpcVisual visual) =>
        doorway.TryReadNpcVisual(npcKey, out record, out visual);

    public static NpcFaceGen? TryReadNpcFaceGen(IRigHairRecordDoorway doorway, Record npcRecord, ushort level = 1, ulong seed = 0) =>
        doorway.TryReadNpcFaceGen(npcRecord, level, seed);

    public static string? ResolveSkeletonEntry(IRigHairRecordDoorway doorway, FormKey npcKey, ushort level = 1, ulong seed = 0) =>
        doorway.ResolveSkeletonEntry(npcKey, level, seed);

    public static string? ResolveDisplayName(IRigHairRecordDoorway doorway, StringTables? strings, FormKey key) =>
        doorway.ResolveDisplayName(strings, key);

    private readonly record struct HeadEntryAccumulator(Func<string, bool> Exists, List<string> Entries, HashSet<string> Seen);

    private readonly record struct BilinearTaps((int I0, int I1, double F) X, (int I0, int I1, double F) Y);

    private static void AppendResolvedHeadPart(in HeadEntryRequest request, NpcVisualPart part, in HeadEntryAccumulator state)
    {
        string entry = StripBuildPath(part.MeshEntry);
        if (!IsSafeEntry(entry))
        {
            request.OnUnsafeEntry?.Invoke(entry);
            return;
        }
        if (part.Source != NpcVisualSource.FaceGen || state.Exists(entry))
        {
            if (state.Seen.Add(entry))
                state.Entries.Add(entry);
            return;
        }
        foreach (string named in ResolveFallbackHeadEntries(request.Doorway, request.NpcRecord, request.Level, request.Seed))
        {
            string fallback = StripBuildPath(named);
            if (!IsSafeEntry(fallback))
                request.OnUnsafeEntry?.Invoke(fallback);
            else if (state.Seen.Add(fallback))
                state.Entries.Add(fallback);
        }
    }

    private static List<string> ResolveThirdPersonHeadList(string gender, IReadOnlyList<string>? headEntries)
    {
        var safe = headEntries?.Where(IsSafeEntry).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return safe is { Count: > 0 } ? safe : FormatAssetParts(ThirdPersonHeadParts, gender);
    }

    private static List<string> FormatAssetParts(IEnumerable<string> patterns, string gender) =>
        patterns.Select(p => $"{CharacterAssetDir}/{string.Format(p, gender)}.nif").ToList();

    private static (int I0, int I1, double F) ClampTaps(double t, int n)
    {
        double s = t * n - 0.5;
        int i = (int)Math.Floor(s);
        return (Math.Clamp(i, 0, n - 1), Math.Clamp(i + 1, 0, n - 1), s - i);
    }

    private static byte SampleChannel(in HairRampSample ramp, in BilinearTaps taps, int c)
    {
        int x0 = taps.X.I0;
        int x1 = taps.X.I1;
        double fx = taps.X.F;
        int y0 = taps.Y.I0;
        int y1 = taps.Y.I1;
        double fy = taps.Y.F;
        double p00 = ramp.RgbaPixels[(y0 * ramp.Width + x0) * 4 + c] / 255.0;
        double p10 = ramp.RgbaPixels[(y0 * ramp.Width + x1) * 4 + c] / 255.0;
        double p01 = ramp.RgbaPixels[(y1 * ramp.Width + x0) * 4 + c] / 255.0;
        double p11 = ramp.RgbaPixels[(y1 * ramp.Width + x1) * 4 + c] / 255.0;
        double r0 = p00 * (1.0 - fx) + p10 * fx;
        double r1 = p01 * (1.0 - fx) + p11 * fx;
        return (byte)Math.Clamp(Math.Round((r0 * (1.0 - fy) + r1 * fy) * 255.0), 0, 255);
    }
}
