using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public partial class PlayerRigBakerMain : Node
{
    public const string SkeletonScene = ActorRigAssembly.HumanSkeletonScene;
    public static string SkeletonPath => AssetCachePaths.Resolve(SkeletonScene);
    public static string DefaultOutput => PlayerRigBuilder.DefaultOutput;
    public static string FemaleOutput => PlayerRigBuilder.FemaleOutput;
    public static string FirstPersonSkeletonPath => AssetCachePaths.Resolve("meshes/actors/character/_1stperson/characterassets/skeleton.tscn");
    public static string FirstPersonOutput => PlayerRigBuilder.FirstPersonOutput;
    public static string FirstPersonClipDir => PlayerRigBuilder.FirstPersonClipDir;
    public static string ThirdPersonClipDir => PlayerRigBuilder.ThirdPersonClipDir;
    private const string AssetDir = "meshes/actors/character/characterassets";
    private const string FirstPersonDir = "meshes/actors/character/_1stperson";
    private const string ThirdPersonClipPrefix = PlayerRigBuilder.ThirdPersonClipPrefix;
    private static readonly string[] ThirdPersonCoreClips = { "idle.res", "sneakidle.res", "walkforward.res", "runforward.res" };
    private static readonly string[] FirstPersonCoreClips = { "idle.res" };
    private static readonly string[] ThirdPersonHeadParts = { "base{0}head", "faceparts/{0}headrear", "faceparts/{0}eyes", "faceparts/{0}mouth" };
    private static readonly string[] ThirdPersonParts = ["{0}body", "{0}hands", .. ThirdPersonHeadParts];
    private static readonly string[] FirstPersonParts = { "1stperson{0}hands", "1stperson{0}body" };

    private static GameDataSource? _source;
    private static GameDataSource? _appliedAssetRootsSource;
    private static string? _stamp;

    internal static string? DataDir => _source?.DataFolder ?? (ToolPaths.Fallout4Root() is { } r ? Path.Combine(r, "Data") : null);

    public sealed class Args
    {
        public bool AllPlayerRigs;
        public bool FirstPerson;
        public bool Prewar;
        public bool SkipExisting;
        public string? Mo2;
        public string? Profile;
        public string? DataFolder;
        public string? CacheRoot;
        public string? Npc;
        public string? Output;
        public string? OutDir;
        public string Gender = "male";
        public string? CubeScale;
        public string? NonCubeIor;
        public string? NonCubeWeight;
        public bool SkinMaps;
        public bool SkinWeldOff;
        public string? SkinWeight;
        public string? UnknownOption;
        public string? Error;
    }

    public static Args ParseArgs(string[] raw) => PlayerRigBatchBaker.ParseArgs(raw);

    public override void _Ready()
    {
        base._Ready();
        var raw = OS.GetCmdlineUserArgs();
        OpenCommonwealth.Services.GameDataConversion.ChildGuard.Start(raw);
        int exitCode;
        try
        {
            var options = ParseArgs(raw);
            exitCode = PlayerRigBatchBaker.TryConfigure(options, ReadNpcScatterEnabled) ? ExecuteRigBake(options) : 1;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PlayerRigBaker] {ex}");
            exitCode = 1;
        }
        if (GetTree() is { } tree)
        {
            tree.Quit(exitCode);
            return;
        }
        GD.PrintErr($"[PlayerRigBaker] scene tree unavailable; exiting the process with code {exitCode}.");
        System.Environment.Exit(exitCode);
    }

    private static bool ReadNpcScatterEnabled(string? npc)
    {
        if (npc == null) return true;
        using var setting = ProjectSettings.GetSetting("garden/skin/npc_scatter", false);
        return setting.AsBool();
    }

    public static IReadOnlyList<PlayerRigJob> BuildAllPlayerRigJobs(string? outDir) =>
        PlayerRigBatchBaker.BuildAllJobs(outDir, () => DefaultOutput, () => FemaleOutput, () => FirstPersonOutput, PrewarOutput);

    private static int ExecuteAllPlayerRigs(Args options) =>
        PlayerRigBatchBaker.ExecuteAll(
            BuildAllPlayerRigJobs(options.OutDir),
            options.SkipExisting,
            _stamp,
            new PlayerRigBatchCallbacks(
                clipDir => MarkerIsCurrent(ProjectSettings.GlobalizePath(clipDir + ConvertCacheProbe.ClipsMarker), _stamp),
                (job, convertClips) =>
                {
                    var clips = job.FirstPerson
                        ? ($"{FirstPersonDir}/animations/h2h/", FirstPersonClipDir, FirstPersonCoreClips, true)
                        : (ThirdPersonClipPrefix, ThirdPersonClipDir, ThirdPersonCoreClips, false);
                    var bakeClips = convertClips ? clips : ((string, string, string[], bool)?)null;
                    return job.FirstPerson
                        ? Bake(new BakeRequest { Gender = job.Gender, Output = job.OutputPath, SkeletonPath = FirstPersonSkeletonPath, SkeletonEntry = $"{FirstPersonDir}/characterassets/skeleton.hkx", Parts = FirstPersonParts, Clips = bakeClips })
                        : BakeThirdPersonPlayer(job.Gender, job.OutputPath, bakeClips);
                },
                job => BakePrewar(job.Gender, job.OutputPath),
                job => job.FirstPerson ? FirstPersonClipDir : ThirdPersonClipDir));

    private static void ApplyAssetRootsOnce()
    {
        if (_source == null || ReferenceEquals(_appliedAssetRootsSource, _source)) return;
        GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(_source));
        _appliedAssetRootsSource = _source;
    }

    private static int ExecuteRigBake(Args options)
    {
        _source = GameDataSource.Resolve(options.Mo2, options.Profile, options.DataFolder, ToolPaths.Fallout4Root);
        _appliedAssetRootsSource = null;
        _stamp = options.Npc == null && ConvertFingerprint.Records(_source) is { } records ? ConvertFingerprint.Stamp(records) : null;
        if (options.AllPlayerRigs)
        {
            if (options.Npc != null)
            {
                GD.PrintErr("[PlayerRigBaker] --all-player-rigs cannot be combined with --npc.");
                return 1;
            }
            return ExecuteAllPlayerRigs(options);
        }
        var target = options.Output ?? (options.FirstPerson ? FirstPersonOutput : options.Prewar ? PrewarOutput(options.Gender) : DefaultOutput);
        var clips = options.FirstPerson
            ? ($"{FirstPersonDir}/animations/h2h/", FirstPersonClipDir, FirstPersonCoreClips, true)
            : (ThirdPersonClipPrefix, ThirdPersonClipDir, ThirdPersonCoreClips, false);
        bool clipsDone = MarkerIsCurrent(ProjectSettings.GlobalizePath(clips.Item2 + ConvertCacheProbe.ClipsMarker), _stamp);
        bool sceneCurrent = ConvertCacheProbe.EyeRigStamp(_stamp) is { } wanted && GpakRigPacks.ReadStamp(target) == wanted;
        var (skip, convertClips) = SkipBake(options.SkipExisting, options.Npc != null, sceneCurrent, clipsDone);
        if (skip)
        {
            GD.Print($"[PlayerRigBaker] {target} already baked; skipped.");
            return 0;
        }
        var bakeClips = convertClips ? clips : ((string, string, string[], bool)?)null;
        if (options.Npc != null) return BakeNpc(options.Npc, options.Output) ? 0 : 1;
        if (options.FirstPerson)
            return Bake(new BakeRequest { Gender = options.Gender, Output = target, SkeletonPath = FirstPersonSkeletonPath, SkeletonEntry = $"{FirstPersonDir}/characterassets/skeleton.hkx", Parts = FirstPersonParts, Clips = bakeClips }) ? 0 : 1;
        if (options.Prewar) return BakePrewar(options.Gender, target) ? 0 : 1;
        return BakeThirdPersonPlayer(options.Gender, target, bakeClips) ? 0 : 1;
    }

    private static bool BakeThirdPersonPlayer(string gender, string target, (string Prefix, string Dir, string[] Core, bool AllRequired)? bakeClips)
    {
        var appearance = PlayerAppearanceByEditorId(false, gender == "female");
        var visual = appearance?.Visual;
        var (entries, required, why) = ThirdPersonEntries(gender, visual, appearance?.HeadEntries);
        GD.Print($"[PlayerRigBaker] {gender} player: {why}; parts {string.Join(", ", entries)}");
        return Bake(new BakeRequest
        {
            Gender = gender, Output = target, SkeletonPath = SkeletonPath, SkeletonEntry = ActorRigAssembly.HumanSkeletonEntry,
            Parts = ThirdPersonParts, Clips = bakeClips, Entries = entries, SkinTint = visual?.SkinTint,
            HairTint = appearance?.HairTint, Fault = built => SceneFault(visual != null, required, built), FaceGen = appearance?.FaceGen,
        });
    }

    private sealed class BakeRequest
    {
        public required string Gender { get; init; }
        public required string Output { get; init; }
        public required string SkeletonPath { get; init; }
        public required string SkeletonEntry { get; init; }
        public required string[] Parts { get; init; }
        public (string Prefix, string Dir, string[] Core, bool AllRequired)? Clips { get; init; }
        public IReadOnlyList<string>? Entries { get; init; }
        public float[]? SkinTint { get; init; }
        public Func<IReadOnlyList<string>, string?>? Fault { get; init; }
        public float[]? HairTint { get; init; }
        public ActorFaceGenData? FaceGen { get; init; }
        public bool PublishFaulted { get; init; } = true;
    }

    private static bool Bake(BakeRequest request)
    {
        if (_source == null || DataDir is not { } dataDir) { GD.PrintErr("[PlayerRigBaker] Fallout 4 install not found."); return false; }
        ApplyAssetRootsOnce();
        string temp = Path.Combine(Path.GetTempPath(), "OCPlayerRig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);

        try
        {
            var meshEntries = (request.Entries ?? request.Parts.Select(part => $"{AssetDir}/{string.Format(part, request.Gender)}.nif")).ToList();
            var rig = Assemble(request.Gender, request.SkeletonEntry, request.SkeletonPath, meshEntries, request.SkinTint, dataDir, temp,
                entry => Ba2ExtractorService.ExtractEntry(entry, temp), request.HairTint, request.FaceGen);
            if (rig == null) { GD.PrintErr("[PlayerRigBaker] No skinned meshes came out of the body NIFs."); return false; }
            var root = rig.Root;
            string? why = request.Fault?.Invoke(rig.Built);
            int skinned = rig.Skinned;
            int bones = root.GetNode<Skeleton3D>("Skeleton3D").GetBoneCount();
            var scene = new PackedScene();
            var err = scene.Pack(root);
            root.Free();
            if (err != Error.Ok) { GD.PrintErr($"[PlayerRigBaker] Pack failed: {err}"); return false; }
            if (why != null && !request.PublishFaulted) { GD.PrintErr($"[PlayerRigBaker] {request.Output}: {why}; not saved, exit 1."); return false; }
            err = GpakRigPacks.Save(scene, request.Output, why == null ? ConvertCacheProbe.EyeRigStamp(_stamp) : null);
            if (err != Error.Ok) { GD.PrintErr($"[PlayerRigBaker] Save failed: {err}"); return false; }
            if (why != null) GD.PrintErr($"[PlayerRigBaker] {request.Output}: {why}; no {ConvertCacheProbe.RigStampSuffix}, exit 1.");
            GD.Print($"[PlayerRigBaker] Saved {request.Output} ({skinned} skinned meshes, {bones} bones).");
            if (request.Clips is { } c) BakeClips(rig.SkeletonFile, c.Prefix, c.Dir, c.Core, c.AllRequired);
            return why == null;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] temp cleanup failed: {ex.Message}"); }
        }
    }

    internal static string? ClipResName(string entry, string prefix) =>
        entry.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && entry.IndexOf('/', prefix.Length) < 0
            ? Path.GetFileNameWithoutExtension(entry).ToLowerInvariant() + ".res" : null;

    internal static bool MarkerIsCurrent(string marker, string? stamp)
    {
        try { return stamp != null && File.Exists(marker) && File.ReadAllText(marker) == stamp; }
        catch (IOException) { return false; }
    }

    internal static (bool Skip, bool ConvertClips) SkipBake(bool skipExisting, bool npc, bool sceneCurrent, bool clipsDone) =>
        (skipExisting && !npc && sceneCurrent && clipsDone, !(skipExisting && clipsDone));

    internal static string? SceneFault(bool visualFound, IEnumerable<string> required, IReadOnlyList<string> built)
    {
        if (!visualFound) return "no Player NPC_ visual";
        var req = required as IReadOnlyList<string> ?? required.ToList();
        if (req.Count == 0) return null;
        var missing = req.Where(r => !built.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        return missing.Count > 0 ? $"outfit part(s) {string.Join(", ", missing)} did not build" : null;
    }

    internal static string? ClipFailure(IEnumerable<string> core, bool allRequired, ICollection<string> saved, IReadOnlyCollection<string> failed)
    {
        var missing = core.Where(c => !saved.Contains(c)).ToList();
        if (missing.Count > 0) return $"core clip(s) {string.Join(", ", missing)} did not convert; the player would not animate.";
        return allRequired && failed.Count > 0 ? $"{failed.Count} clip(s) did not convert and every clip here is required: {string.Join(", ", failed)}" : null;
    }

    private static void BakeClips(byte[] skeletonFile, string prefix, string clipDir, string[] core, bool allRequired)
    {
        string marker = ProjectSettings.GlobalizePath(clipDir + ConvertCacheProbe.ClipsMarker);
        if (File.Exists(marker)) File.Delete(marker);
        string[] boneNames = RadicleHkxPlain.Skeleton(skeletonFile).BoneNames;
        var saved = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        var failed = new System.Collections.Generic.List<string>();
        foreach (var rel in TextureService.ListArchiveFiles(prefix, ".hkx").Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ClipResName(rel, prefix) is not { } name) continue;
            try
            {
                var anim = PlainRigBuilder.Clip(RadicleHkxPlain.Clip(skeletonFile, Ba2ExtractorService.ReadEntry(rel), false), boneNames);
                PlainRigExport.SaveResource(anim, clipDir + name);
                saved.Add(name);
            }
            catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] {rel}: {ex.Message}"); failed.Add(rel); }
        }
        if (failed.Count > 0) GD.PrintErr($"[PlayerRigBaker] {failed.Count} clip(s) under {prefix} failed to convert: {string.Join(", ", failed)}");
        if (ClipFailure(core, allRequired, saved, failed) is { } why) throw new InvalidDataException($"{prefix}: {why}");
        if (failed.Count > 0) return;
        if (_stamp == null) { GD.PrintErr($"[PlayerRigBaker] The load-order stamp could not be computed; {clipDir} gets no {ConvertCacheProbe.ClipsMarker} marker."); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, _stamp);
        GD.Print($"[PlayerRigBaker] Saved {saved.Count} clips from {prefix} to {clipDir}.");
    }
}

public partial class PlayerRigBakerMain
{
    public static string FaceGenEntry(string plugin, uint localId) =>
        $"meshes/actors/character/facegendata/facegeom/{plugin.ToLowerInvariant()}/{localId:X8}.nif";

    public static (string Entry, string Scene)? SkeletonForNpc(RadicleKey key)
    {
        var id = RecordKey.Format(key);
        (string Entry, string Scene)? found = null;
        var ok = PlayRecordAccess.TryReadRecords<bool>(records =>
        {
            var reader = new RadicleRecordReader(records);
            if (!BakerRecordFacts.IsKnown(reader, id) || !BakerRecordFacts.IsNpc(reader, id)) return false;
            if (records.Winner(key) is not { } record) return false;
            try { found = SkeletonForEntry(BakerRecordFacts.NpcVisual(records, record, 1, 0).SkeletonHkxEntry); }
            catch (Radicle.Interop.RadicleException) { found = null; }
            return true;
        }, out _, _ => { });
        return ok ? found : null;
    }

    public static (string Entry, string Scene)? SkeletonForEntry(string? entry, Func<string, string>? resolve = null) =>
        entry != null && ActorRigAssembly.IsSafeEntry(entry) ? (entry, ActorRigAssembly.SkeletonScenePath(entry, resolve)) : null;

    private static bool ActivateRecords()
    {
        if (PlayRecordAccess.HasRecords) return true;
        if (_source == null) return false;
        try { _source.Load(); return true; }
        catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] {_source.FailureLine(ex)}"); return false; }
    }

    private static bool BakeNpc(string npcKey, string? output)
    {
        if (!PlayRecordAccess.TryParseFormKey(npcKey, out var key))
        {
            GD.PrintErr($"[PlayerRigBaker] --npc takes a form key like 000A0E33:Fallout4.esm, not '{npcKey}'.");
            return false;
        }
        if (_source == null || DataDir is not { } dataDir) { GD.PrintErr("[PlayerRigBaker] Fallout 4 install not found."); return false; }
        if (!ActivateRecords()) return false;
        GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(_source));
        string faceGen = FaceGenEntry(key.Plugin, key.LocalId);
        string temp = Path.Combine(Path.GetTempPath(), "OCNpcRig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        NifSkinConverter.FaceGenInfo info;
        try
        {
            info = NifSkinConverter.ReadFaceGen(Ba2ExtractorService.ExtractEntry(faceGen, temp));
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PlayerRigBaker] no FaceGen head for {npcKey} ({faceGen}): {ex.Message}");
            return false;
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] temp cleanup failed: {ex.Message}"); }
        }

        string target = output ?? AssetCachePaths.Resolve($"npc/{key.LocalId:X8}_{key.Plugin.ToLowerInvariant()}.tscn");
        if (SkeletonForNpc(key) is not { } skeleton)
        {
            string why = info.Race == null
                ? $"the Face shape name in {faceGen} has no race beyond Female/Male/Head"
                : $"Radicle returned no skeleton for the race of {npcKey} ({info.Race})";
            GD.PrintErr($"[PlayerRigBaker] {npcKey}: {why}. Nothing was baked: a FaceGen head binds to its own race's " +
                        "skeleton, not the human one." +
                        (ResourceLoader.Exists(target) ? $" An older scene is still at {target}; this run did not replace it." : ""));
            return false;
        }

        string gender = info.Female ? "female" : "male";
        var entries = new List<string> { faceGen };
        if (info.Race == "Human")
        {
            entries.Add($"{AssetDir}/{gender}body.nif");
            entries.Add($"{AssetDir}/{gender}hands.nif");
        }
        else GD.Print($"[PlayerRigBaker] {npcKey} is {info.Race}: only its FaceGen head is built.");
        var appearance = PlayerAppearanceExplicit(npcKey);
        GD.Print($"[PlayerRigBaker] {npcKey}: {gender} {info.Race}, skeleton {skeleton.Entry}, skin tint " +
                 (info.SkinTint == null ? "none" : string.Join(",", info.SkinTint)) +
                 $", hair row {appearance?.FaceGen?.HairRemap?.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, parts {string.Join(", ", entries)}");

        return Bake(new BakeRequest
        {
            Gender = gender, Output = target, SkeletonPath = skeleton.Scene, SkeletonEntry = skeleton.Entry,
            Parts = Array.Empty<string>(), Entries = entries, SkinTint = info.SkinTint, HairTint = appearance?.HairTint, FaceGen = appearance?.FaceGen,
        });
    }
}

public partial class PlayerRigBakerMain
{
    public static readonly string PlayerNpc = PlayerIdentity.PlayerBaseKey;

    public const string PartsMeta = "player_parts";
    private const uint PipboyBipedSlot = 0x40000000u;

    internal static (List<string> Entries, List<string> Required, string Why) ThirdPersonEntries(string gender, Radicle.Interop.NpcVisual? visual, IReadOnlyList<string>? headEntries = null, IReadOnlyList<Radicle.Interop.NpcVisualPart>? wornParts = null)
    {
        List<string> Entries(IEnumerable<string> parts) => parts.Select(p => $"{AssetDir}/{string.Format(p, gender)}.nif").ToList();
        var safeHead = headEntries?.Where(ActorRigAssembly.IsSafeEntry).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> Head() => safeHead is { Count: > 0 } ? safeHead : Entries(ThirdPersonHeadParts);
        List<string> BareWithHead() => Entries(["{0}body", "{0}hands"]).Concat(Head()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var wornSafe = wornParts?.Where(p => ActorRigAssembly.IsSafeEntry(p.MeshEntry)).Select(p => p with { Source = Radicle.Interop.NpcVisualSource.Outfit }).ToList() ?? [];
        bool fits = visual is { } v && v.Female == (gender == "female");
        if (wornSafe.Count == 0)
        {
            if (visual == null) return (BareWithHead(), [], "no Player NPC_ visual; bare body");
            if (!fits) return (BareWithHead(), [], $"the Player NPC_ is {(visual.Female ? "female" : "male")}, not {gender}; bare body");
        }
        uint covered = wornSafe.Aggregate(0u, (mask, p) => mask | (p.BipedSlots & ~PipboyBipedSlot));
        var own = fits ? visual!.Parts.Where(p => p.Source is Radicle.Interop.NpcVisualSource.Skin or Radicle.Interop.NpcVisualSource.Outfit && ActorRigAssembly.IsSafeEntry(p.MeshEntry) && (p.BipedSlots & covered) == 0).ToList() : new List<Radicle.Interop.NpcVisualPart>();
        bool needsSkin = wornSafe.Count > 0 && (!fits || !visual!.Parts.Any(p => p.Source == Radicle.Interop.NpcVisualSource.Skin));
        var skin = needsSkin ? SkinParts(gender).Where(d => (d.BipedSlots & covered) == 0 && !own.Any(p => (p.BipedSlots & d.BipedSlots) != 0)) : Enumerable.Empty<Radicle.Interop.NpcVisualPart>();
        var worn = skin.Concat(own).Concat(wornSafe).ToList();
        if (!worn.Any(p => p.Source == Radicle.Interop.NpcVisualSource.Outfit)) return (BareWithHead(), [], "the Player NPC_ has no outfit part; bare body");
        return (worn.Select(p => p.MeshEntry).Concat(Head()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            worn.Where(p => p.Source == Radicle.Interop.NpcVisualSource.Outfit && (p.BipedSlots & PipboyBipedSlot) == 0).Select(p => p.MeshEntry).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            wornSafe.Count > 0 ? "worn outfit" : "default outfit");
    }

    internal const uint SkinBodySlots = 0x8u;
    internal const uint SkinHandSlots = 0x30u;

    internal static List<Radicle.Interop.NpcVisualPart> SkinParts(string gender) =>
    [
        new($"{AssetDir}/{gender}body.nif", SkinBodySlots, Radicle.Interop.NpcVisualSource.Skin),
        new($"{AssetDir}/{gender}hands.nif", SkinHandSlots, Radicle.Interop.NpcVisualSource.Skin),
    ];

    internal static List<Radicle.Interop.NpcVisualPart> WornParts(IEnumerable<Radicle.Interop.ArmorAddons> addons) =>
        addons.SelectMany(a => a.Parts).Where(p => ActorRigAssembly.IsSafeEntry(p.MeshEntry))
            .GroupBy(p => p.MeshEntry, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Radicle.Interop.NpcVisualPart(g.Key, g.Aggregate(0u, (mask, p) => mask | p.BipedSlots), Radicle.Interop.NpcVisualSource.Outfit)).ToList();

    internal static List<Radicle.Interop.NpcVisualPart> WornParts(IRecordSource records, IEnumerable<Radicle.Interop.Record> armor, RadicleKey race, bool female) =>
        WornParts(armor.Select(a => BakerRecordFacts.ArmorAddons(records, a, race, female, false)));

    internal static List<Radicle.Interop.NpcVisualPart> WornParts(IRecordReader reader, IRecordSource records, IEnumerable<string> armorIds, RadicleKey race, bool female)
    {
        var armors = new List<Radicle.Interop.Record>();
        foreach (var id in BakerRecordFacts.ArmorIds(reader, armorIds))
            if (RecordKey.TryParse(id, out var plugin, out var local) && BakerRecordFacts.Winner(records, new RadicleKey(plugin, local)) is { } record)
                armors.Add(record);
        return WornParts(records, armors, race, female);
    }

    internal static string RigKey(string gender, IEnumerable<string> entries, string? appearance = null)
    {
        string sex = string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase) ? "female" : "male";
        var sorted = entries.Select(e => e.Replace('\\', '/').ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal);
        string text = sex + "\n" + string.Join('\n', sorted) + (appearance == null ? "" : "\n--\n" + appearance);
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)), 0, 8);
        return $"player_{sex}_{hash}";
    }

    internal static string AppearanceToken(float[]? skinTint, float[]? hairTint, ActorFaceGenData? faceGen)
    {
        static string F(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        static string Tint(float[]? t) => t == null ? "-" : string.Join(',', t.Select(F));
        var text = new System.Text.StringBuilder($"skin:{Tint(skinTint)}\nhair:{Tint(hairTint)}");
        if (faceGen == null) return text.ToString();
        text.Append($"\nremap:{(faceGen.HairRemap is { } remap ? F(remap) : "-")}");
        text.Append($"\nfacialHair:{Tint(faceGen.FacialHairTint)}");
        text.Append($"\nfmin:{F(faceGen.FacialMorphIntensity)}\nrace:{faceGen.RaceEditorId ?? "-"},{faceGen.Female}");
        foreach (var layer in faceGen.TintLayers)
            text.Append($"\nlayer:{layer.MaskTexture.Replace('\\', '/').ToLowerInvariant()},{F(layer.R)},{F(layer.G)},{F(layer.B)},{F(layer.Opacity)},{layer.BlendOp},{layer.UseTextureColor},{layer.AlphaMask}");
        foreach (var morph in faceGen.MorphWeights.OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.Weight))
            text.Append($"\nmorph:{morph.Name},{F(morph.Weight)}");
        foreach (var bone in faceGen.FaceBoneMorphs)
            text.Append($"\nfmrs:{bone.RegionIndex},{Tint(bone.Position)},{Tint(bone.Rotation)},{F(bone.Scale)}");
        foreach (var (mesh, tri) in faceGen.TriEntriesByMesh.OrderBy(t => t.Key, StringComparer.Ordinal))
            text.Append($"\ntri:{mesh}={tri}");
        foreach (var (mesh, set) in faceGen.TextureSets.OrderBy(t => t.Key, StringComparer.Ordinal))
            text.Append($"\ntxst:{mesh}={set.Diffuse},{set.Normal}");
        return text.ToString();
    }

    public static string PrewarOutput(string gender) => PlayerRigBuilder.PrewarOutput(gender);

    [ModuleInitializer]
    internal static void InstallRigHooks()
    {
        PlayerRigBuilder.CanBakeRigReader = CanBakeRuntimeRig;
        PlayerRigBuilder.EnsureRigHandler = EnsureRig;
        PlayerRigBuilder.EnsureWornRigHandler = EnsureWornRig;
    }

    public static bool CanBakeRuntimeRig() => PlayRecordAccess.HasRecords && ToolPaths.Fallout4Root() is not null;

    public static bool EnsurePrewarRig(string gender) => EnsureRig(gender, prewar: true);

    public static bool EnsureRig(string gender, bool prewar) => EnsureRig(gender, prewar, out _);

    internal static bool StampIsCurrent(string? stampText) =>
        stampText != null && ConvertCacheProbe.EyeRigStamp("") is { } version && stampText.EndsWith(version, StringComparison.Ordinal);

    internal readonly record struct RuntimeRigRequest(
        string Gender,
        bool Prewar,
        string Output,
        string? ExpectedStamp)
    {
        public string Kind => Prewar ? $"pre-war {Gender}" : Gender;
    }

    internal sealed record PreparedRuntimeRig(
        RuntimeRigRequest Request,
        ActorRig? Rig,
        string? Fault,
        string? FailureReason,
        bool AlreadyCurrent);

    internal static RuntimeRigRequest CreateRuntimeRigRequest(string gender, bool prewar)
    {
        string normalized = string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase) ? "female" : "male";
        string output = prewar
            ? PrewarOutput(normalized)
            : normalized == "female" ? FemaleOutput : DefaultOutput;
        return new RuntimeRigRequest(normalized, prewar, output, ConvertCacheProbe.EyeRigStamp("runtime"));
    }

    public static bool IsRigCurrent(string gender, bool prewar)
    {
        var request = CreateRuntimeRigRequest(gender, prewar);
        return IsBakedRigCurrent(request.Output);
    }

    private static bool IsBakedRigCurrent(string output) =>
        StampIsCurrent(GpakRigPacks.ReadStamp(output)) && ResourceLoader.Exists(output);

    public static bool EnsureRig(string gender, bool prewar, out bool baked)
    {
        baked = false;
        var request = CreateRuntimeRigRequest(gender, prewar);
        if (IsBakedRigCurrent(request.Output))
            return true;
        var prepared = PrepareRuntimeRig(request);
        return CommitPreparedRig(prepared, out baked);
    }

    internal readonly record struct RigAssemblyInput(
        string DataDir,
        IReadOnlyList<string> Entries,
        IReadOnlyList<string> Required,
        float[]? SkinTint,
        float[]? HairTint,
        ActorFaceGenData? FaceGen);

    internal static PreparedRuntimeRig PrepareRuntimeRig(RuntimeRigRequest request)
    {
        if (!PlayRecordAccess.HasRecords) return FailPrepared(request, "load order is unavailable");
        if (ToolPaths.Fallout4Root() is not { } fo4) return FailPrepared(request, "Fallout 4 installation was not found");
        string dataDir = Path.Combine(fo4, "Data");
        GameLoader.EnsureAssetRoots(dataDir);

        (Radicle.Interop.NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? appearance = PlayRecordAccess.TryReadRecords(
            records => ReadAppearance(records, ResolvePlayerNpcKey(records, request.Prewar, request.Gender == "female"),
                entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null),
            out var found, ex => GD.PrintErr($"[PlayerRigBaker] runtime {request.Kind} lookup failed: {ex.Message}")) ? found : null;

        if (appearance is not { } resolved) return FailPrepared(request, "player appearance could not be resolved");
        var (entries, required, why) = ThirdPersonEntries(request.Gender, resolved.Visual, resolved.HeadEntries);
        GD.Print($"[PlayerRigBaker] runtime {request.Kind} player: {why}; parts {string.Join(", ", entries)}");
        return AssemblePreparedRig(request, new RigAssemblyInput(dataDir, entries, required, resolved.Visual.SkinTint, resolved.HairTint, resolved.FaceGen));
    }

    internal static PreparedRuntimeRig FailPrepared(RuntimeRigRequest request, string reason) =>
        new(request, null, null, reason, false);

    private static PreparedRuntimeRig AssemblePreparedRig(RuntimeRigRequest request, RigAssemblyInput input)
    {
        string temp = Path.Combine(Path.GetTempPath(), "OCPlayerRig_" + Guid.NewGuid().ToString("N"));
        bool previousScatter = SkinScatterBake.Enabled;
        try
        {
            SkinScatterBake.Enabled = true;
            Directory.CreateDirectory(temp);
            var rig = Assemble(request.Gender, ActorRigAssembly.HumanSkeletonEntry, SkeletonPath, input.Entries,
                input.SkinTint, input.DataDir, temp, TextureService.ResolveNif, input.HairTint, input.FaceGen);
            if (rig == null) return FailPrepared(request, "no rig was assembled");
            string? fault = SceneFault(true, input.Required, rig.Built);
            return new PreparedRuntimeRig(request, rig, fault, null, false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return FailPrepared(request, ex.Message);
        }
        finally
        {
            SkinScatterBake.Enabled = previousScatter;
            try { Directory.Delete(temp, true); } catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] temp cleanup failed: {ex.Message}"); }
        }
    }

    internal static bool CommitPreparedRig(PreparedRuntimeRig prepared, out bool baked)
    {
        baked = false;
        var request = prepared.Request;
        bool Fallback(string reason)
        {
            bool exists = ResourceLoader.Exists(request.Output);
            GD.PushWarning($"[PlayerRigBaker] Runtime {request.Kind} rig bake failed: {reason}. " +
                (exists ? $"Using existing rig at {request.Output}." : "Using the current player rig."));
            return exists;
        }
        if (prepared.AlreadyCurrent) return true;
        if (prepared.FailureReason != null || prepared.Rig == null)
            return Fallback(prepared.FailureReason ?? "no rig was assembled");
        return SaveCommittedRig(prepared.Rig, prepared.Fault, request, Fallback, out baked);
    }

    private static bool SaveCommittedRig(ActorRig rig, string? fault, RuntimeRigRequest request, Func<string, bool> fallback, out bool baked)
    {
        baked = false;
        try
        {
            using var scene = new PackedScene();
            var err = scene.Pack(rig.Root);
            rig.Root.Free();
            if (err != Error.Ok || fault != null) return fallback(fault ?? $"scene packing failed: {err}");
            var saveError = GpakRigPacks.Save(scene, request.Output, request.ExpectedStamp);
            if (saveError != Error.Ok) return fallback($"scene saving failed: {saveError}");
            using var reloaded = ResourceLoader.Load<PackedScene>(request.Output, "", ResourceLoader.CacheMode.Replace);
            baked = true;
            GD.Print($"[PlayerRigBaker] Runtime-baked {request.Output} ({rig.Skinned} skinned meshes).");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (GodotObject.IsInstanceValid(rig.Root)) rig.Root.Free();
            return fallback(ex.Message);
        }
    }

    private static bool BakeRuntimeRig(RuntimeRigRequest request, RigAssemblyInput input, Func<string, bool> fallback, out bool baked)
    {
        var prepared = AssemblePreparedRig(request, input);
        if (prepared.FailureReason != null || prepared.Rig == null)
        {
            baked = false;
            return fallback(prepared.FailureReason ?? "no rig was assembled");
        }
        return SaveCommittedRig(prepared.Rig, prepared.Fault, request, fallback, out baked);
    }

    public static bool EnsureWornRig(string gender, IReadOnlyList<string> armorIds, out string path, out bool baked)
    {
        baked = false;
        path = "";
        string normalized = string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase) ? "female" : "male";
        bool Fail(string reason)
        {
            GD.PushWarning($"[PlayerRigBaker] Worn {normalized} rig unavailable: {reason}. Keeping the current player body.");
            return false;
        }
        if (!PlayRecordAccess.HasRecords) return Fail("load order is unavailable");
        if (ToolPaths.Fallout4Root() is not { } fo4) return Fail("Fallout 4 installation was not found");
        string dataDir = Path.Combine(fo4, "Data");
        GameLoader.EnsureAssetRoots(dataDir);

        bool female = normalized == "female";
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                var found = ReadAppearance(records, PlayerIdentity.BaseKeyOrFallback(reader), entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null);
                foreach (var id in armorIds)
                    if (!BakerRecordFacts.IsArmor(reader, id))
                        GD.PushWarning($"[PlayerRigBaker] worn armor {id} has no ARMO record; it is left out of the {normalized} rig.");
                var worn = found is { } appearance && appearance.Visual.Race is { } race ? WornParts(reader, records, armorIds, race, female) : new List<Radicle.Interop.NpcVisualPart>();
                return (found, worn);
            }, out var read, ex => GD.PrintErr($"[PlayerRigBaker] worn {normalized} lookup failed: {ex.Message}")))
            return Fail("player appearance could not be read");
        if (read.found is not { } resolved) return Fail("player appearance could not be resolved");

        var (entries, required, why) = ThirdPersonEntries(normalized, resolved.Visual, resolved.HeadEntries, read.worn);
        string rigKey = RigKey(normalized, entries, AppearanceToken(resolved.Visual.SkinTint, resolved.HairTint, resolved.FaceGen));
        string output = PlayerRigBuilder.KeyedOutput(rigKey);
        path = output;
        if (IsBakedRigCurrent(output)) return true;
        GD.Print($"[PlayerRigBaker] worn {normalized} player {rigKey}: {why}; parts {string.Join(", ", entries)}");
        var wornRequest = new RuntimeRigRequest(normalized, false, output, ConvertCacheProbe.EyeRigStamp("runtime"));
        var wornInput = new RigAssemblyInput(dataDir, entries, required, resolved.Visual.SkinTint, resolved.HairTint, resolved.FaceGen);
        return BakeRuntimeRig(wornRequest, wornInput, Fail, out baked);
    }

    private static ActorRig? Assemble(string gender, string skeletonEntry, string skeletonPath, IReadOnlyList<string> meshEntries,
        float[]? skinTint, string dataDir, string temp, Func<string, string?> findMesh, float[]? hairTint, ActorFaceGenData? faceGen = null)
    {
        var rig = ActorRigAssembly.Build($"Player_{gender}", skeletonEntry, skeletonPath, meshEntries, skinTint, dataDir, temp, findMesh, hairTint, faceGen);
        rig?.Root.SetMeta(PartsMeta, string.Join('\n', rig.Built));
        return rig;
    }

    private static bool BakePrewar(string gender, string output)
    {
        var appearance = PlayerAppearanceByEditorId(true, gender == "female");
        var visual = appearance?.Visual;
        var (entries, required, why) = ThirdPersonEntries(gender, visual, appearance?.HeadEntries);
        GD.Print($"[PlayerRigBaker] pre-war {gender} player: {why}; parts {string.Join(", ", entries)}");
        if (Bake(new BakeRequest
        {
            Gender = gender, Output = output, SkeletonPath = SkeletonPath, SkeletonEntry = ActorRigAssembly.HumanSkeletonEntry,
            Parts = ThirdPersonParts, Entries = entries, SkinTint = visual?.SkinTint, HairTint = appearance?.HairTint,
            Fault = built => SceneFault(visual != null, required, built), FaceGen = appearance?.FaceGen, PublishFaulted = false,
        })) return true;
        try { GpakRigPacks.RemoveUnstamped(output); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PrintErr($"[PlayerRigBaker] could not remove the faulted {output}: {ex.Message}"); }
        return false;
    }

    private static (Radicle.Interop.NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? PlayerAppearanceExplicit(string npcKey)
    {
        if (!ActivateRecords()) return null;
        ApplyAssetRootsOnce();
        return PlayRecordAccess.TryReadRecords(records => ReadAppearance(records, npcKey,
                entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null),
            out var found, ex => GD.PrintErr($"[PlayerRigBaker] {npcKey}: {ex.GetType().Name}: {ex.Message}"))
            && found is not null ? found : null;
    }

    private static (Radicle.Interop.NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? PlayerAppearanceByEditorId(bool prewar, bool female)
    {
        if (!ActivateRecords()) return null;
        ApplyAssetRootsOnce();
        return PlayRecordAccess.TryReadRecords(records =>
                ReadAppearance(records, ResolvePlayerNpcKey(records, prewar, female),
                    entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null),
            out var found, ex => GD.PrintErr($"[PlayerRigBaker] {ex.GetType().Name}: {ex.Message}"))
            && found is not null ? found : null;
    }

    private static string? ResolvePlayerNpcKey(IRecordSource records, bool prewar, bool female)
    {
        var reader = new RadicleRecordReader(records);
        if (!prewar) return PlayerIdentity.BaseKeyOrFallback(reader);
        string? prewarNpc = OpeningActorKeys.PrewarBase(reader, female);
        if (!string.IsNullOrEmpty(prewarNpc)) return prewarNpc;
        GD.PushWarning($"[PlayerRigBaker] Prewar {(female ? "female" : "male")} NPC record could not be resolved; skipping prewar appearance.");
        return null;
    }

    internal static (Radicle.Interop.NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? ReadAppearance(
        IRecordSource records, string? npcKey, Func<string, bool> entryExists)
    {
        if (ReadAppearanceRecord(records, npcKey) is not { } resolved) return null;
        var (npc, record, visual) = resolved;
        foreach (var stub in visual.Stubs) GD.Print($"[PlayerRigBaker] {npc}: stub, {stub}");
        var headEntries = ResolveHeadEntries(records, record, visual, entryExists);
        var decodedFaceGen = SafeNpcFaceGen(records, record, npc);
        var hairRamp = HairColorRamp.Reader(records);
        var hairTint = NpcHeadParts.HairTintFromColorForm(decodedFaceGen?.HairColor, hairRamp);
        var faceGen = ActorFaceGenData.FromNpcFaceGen(decodedFaceGen, NpcHeadParts.TextureSetReader(records.Environment), hairRamp);
        return (visual, headEntries, hairTint, faceGen);
    }

    private static (string Npc, Radicle.Interop.Record Record, Radicle.Interop.NpcVisual Visual)? ReadAppearanceRecord(
        IRecordSource records, string? npc)
    {
        if (string.IsNullOrEmpty(npc)
            || !PlayRecordAccess.TryParseFormKey(npc, out var key)
            || BakerRecordFacts.Winner(records, key) is not { } record
            || !string.Equals(BakerRecordFacts.Info(records, record).Signature, BakerRecordFacts.NpcSignature, StringComparison.Ordinal))
            return null;
        return (npc, record, BakerRecordFacts.NpcVisual(records, record, 1, 0));
    }

    private static Radicle.Interop.NpcFaceGen? SafeNpcFaceGen(IRecordSource records, Radicle.Interop.Record record, string npc)
    {
        try { return BakerRecordFacts.NpcFaceGen(records, record, 1, 0); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            GD.Print($"[PlayerRigBaker] {npc}: FaceGen decode fallback ({ex.Message})");
            return null;
        }
    }

    internal static IReadOnlyList<string> ResolveHeadEntries(
        IRecordSource records, Radicle.Interop.Record npcRecord, Radicle.Interop.NpcVisual visual, Func<string, bool> entryExists)
    {
        foreach (var part in visual.Parts)
        {
            if (part.Source == Radicle.Interop.NpcVisualSource.FaceGen && NpcHeadParts.IsSafeEntry(part.MeshEntry) && entryExists(part.MeshEntry))
                return new[] { part.MeshEntry };
        }
        return NpcHeadParts.ResolveFallbackHeadEntries(records.Environment, npcRecord, visual, 1, 0);
    }
}
