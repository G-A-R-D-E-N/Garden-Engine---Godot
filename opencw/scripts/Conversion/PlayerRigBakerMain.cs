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
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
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
    private static string? _stamp;

    internal static string? DataDir => _source?.DataFolder ?? (ToolPaths.Fallout4Root() is { } r ? Path.Combine(r, "Data") : null);

    internal sealed class Args
    {
        public bool FirstPerson;
        public bool Prewar;
        public bool SkipExisting;
        public string? Mo2;
        public string? Profile;
        public string? DataFolder;
        public string? CacheRoot;
        public string? Npc;
        public string? Output;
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

    private static readonly CliOptionSet<Args> OptionSet = new CliOptionSet<Args>()
        .Flag("--first-person", a => a.FirstPerson = true)
        .Flag("--prewar", a => a.Prewar = true)
        .Flag("--skip-existing", a => a.SkipExisting = true)
        .String("--mo2", (a, v) => a.Mo2 = v, "--mo2 is missing its value.")
        .String("--profile", (a, v) => a.Profile = v, "--profile is missing its value.")
        .String("--data-folder", (a, v) => a.DataFolder = v, "--data-folder is missing its value.")
        .String("--cache-root", (a, v) => a.CacheRoot = v, "--cache-root is missing its value.")
        .String("--npc", (a, v) => a.Npc = v, "--npc is missing its value.")
        .String("--out", (a, v) => a.Output = v, "--out is missing its value.")
        .String("--gender", (a, v) => a.Gender = v.ToLowerInvariant(), "--gender is missing its value.")
        .String("--openpbr-cube-scale", (a, v) => a.CubeScale = v, "--openpbr-cube-scale is missing its value.")
        .String("--openpbr-noncube-ior", (a, v) => a.NonCubeIor = v, "--openpbr-noncube-ior is missing its value.")
        .String("--openpbr-noncube-weight", (a, v) => a.NonCubeWeight = v, "--openpbr-noncube-weight is missing its value.")
        .Flag("--skin-maps", a => a.SkinMaps = true)
        .Flag("--skin-weld-off", a => a.SkinWeldOff = true)
        .String("--skin-weight", (a, v) => a.SkinWeight = v, "--skin-weight is missing its value.")
        .EqualsString("--skin-weight=", (a, v) => a.SkinWeight = v)
        .String("--parent-pid", (_, _) => { })
        .String("--max-memory-mb", (_, _) => { });

    internal static Args ParseArgs(string[] raw)
    {
        var a = new Args();
        a.Error = OptionSet.Parse(raw, a, onUnknown: token =>
        {
            if (token.StartsWith("--", StringComparison.Ordinal)) a.UnknownOption ??= token;
        });
        return a;
    }

    public override void _Ready()
    {
        base._Ready();
        var raw = OS.GetCmdlineUserArgs();
        OpenCommonwealth.Services.GameDataConversion.ChildGuard.Start(raw);
        int exitCode;
        try
        {
            var options = ParseArgs(raw);
            exitCode = TryConfigureRigBake(options) ? ExecuteRigBake(options) : 1;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PlayerRigBaker] {ex}");
            exitCode = 1;
        }
        GetTree()?.Quit(exitCode);
    }

    private static bool TryConfigureRigBake(Args options)
    {
        if (options.Error != null)
        {
            GD.PrintErr($"[PlayerRigBaker] {options.Error}");
            return false;
        }
        if (Fo4SpecularOptions.ParseCubeScale(options.CubeScale) is not { } scale
            || Fo4SpecularOptions.ParseNonCubeIor(options.NonCubeIor) is not { } ior
            || Fo4SpecularOptions.ParseNonCubeWeight(options.NonCubeWeight) is not { } capped)
        {
            GD.PrintErr("[PlayerRigBaker] --openpbr-cube-scale takes 'substance', 'literal' or 'legacy'; --openpbr-noncube-ior takes 0 or 1.5; " +
                        "--openpbr-noncube-weight takes 'full' or 'capped'.");
            return false;
        }
        NifSkinConverter.SpecularOptions = new Fo4SpecularOptions(scale, ior, capped);
        if (options.UnknownOption != null)
        {
            GD.PrintErr($"[PlayerRigBaker] unknown option {options.UnknownOption}; nothing was baked.");
            return false;
        }
        if (options.SkinWeldOff) SkinScatterBake.SeamWeld = false;
        SkinScatterBake.Enabled = options.SkinMaps && ReadNpcScatterEnabled(options.Npc);
        if (options.SkinWeight != null)
        {
            if (!double.TryParse(options.SkinWeight, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var weight)
                || !double.IsFinite(weight) || weight <= 0.0 || weight > 1.0)
            {
                GD.PrintErr("[PlayerRigBaker] --skin-weight takes a number above 0 and at most 1.");
                return false;
            }
            SkinScatterBake.Settings = SkinScatterBake.Settings with { Weight = weight };
        }
        if (!string.IsNullOrWhiteSpace(options.CacheRoot))
            ProjectSettings.SetSetting("garden/assets/cache_root", ProjectSettings.GlobalizePath(options.CacheRoot));
        return true;
    }

    private static bool ReadNpcScatterEnabled(string? npc)
    {
        if (npc == null) return true;
        using var setting = ProjectSettings.GetSetting("garden/skin/npc_scatter", false);
        return setting.AsBool();
    }

    private static int ExecuteRigBake(Args options)
    {
        _source = GameDataSource.Resolve(options.Mo2, options.Profile, options.DataFolder, ToolPaths.Fallout4Root);
        _stamp = options.Npc == null && ConvertFingerprint.Records(_source) is { } records ? ConvertFingerprint.Stamp(records) : null;
        var target = options.Output ?? (options.FirstPerson ? FirstPersonOutput : options.Prewar ? PrewarOutput(options.Gender) : DefaultOutput);
        var clips = options.FirstPerson
            ? ($"{FirstPersonDir}/animations/h2h/", FirstPersonClipDir, FirstPersonCoreClips, true)
            : (ThirdPersonClipPrefix, ThirdPersonClipDir, ThirdPersonCoreClips, false);
        bool clipsDone = MarkerIsCurrent(ProjectSettings.GlobalizePath(clips.Item2 + ConvertCacheProbe.ClipsMarker), _stamp);
        string scene = ProjectSettings.GlobalizePath(target);
        bool sceneCurrent = File.Exists(scene) && MarkerIsCurrent(scene + ConvertCacheProbe.RigStampSuffix, ConvertCacheProbe.EyeRigStamp(_stamp));
        var (skip, convertClips) = SkipBake(options.SkipExisting, options.Npc != null, sceneCurrent, clipsDone);
        if (skip)
        {
            GD.Print($"[PlayerRigBaker] {target} already baked; skipped.");
            return 0;
        }
        var bakeClips = convertClips ? clips : ((string, string, string[], bool)?)null;
        if (options.Npc != null) return BakeNpc(options.Npc, options.Output) ? 0 : 1;
        if (options.FirstPerson)
            return Bake(options.Gender, target, FirstPersonSkeletonPath, $"{FirstPersonDir}/characterassets/skeleton.hkx", FirstPersonParts, bakeClips) ? 0 : 1;
        if (options.Prewar) return BakePrewar(options.Gender, target) ? 0 : 1;
        return BakeThirdPersonPlayer(options.Gender, target, bakeClips) ? 0 : 1;
    }

    private static bool BakeThirdPersonPlayer(string gender, string target, (string Prefix, string Dir, string[] Core, bool AllRequired)? bakeClips)
    {
        var appearance = PlayerAppearanceByEditorId(false, gender == "female");
        var visual = appearance?.Visual;
        var (entries, required, why) = ThirdPersonEntries(gender, visual, appearance?.HeadEntries);
        GD.Print($"[PlayerRigBaker] {gender} player: {why}; parts {string.Join(", ", entries)}");
        return Bake(gender, target, SkeletonPath, ActorRigAssembly.HumanSkeletonEntry, ThirdPersonParts, bakeClips, entries,
            skinTint: visual?.SkinTint, hairTint: appearance?.HairTint,
            fault: built => SceneFault(visual != null, required, built), faceGen: appearance?.FaceGen);
    }

    private static bool Bake(string gender, string output, string skeletonPath, string skeletonEntry, string[] parts, (string Prefix, string Dir, string[] Core, bool AllRequired)? clips,
        IReadOnlyList<string>? entries = null, float[]? skinTint = null, Func<IReadOnlyList<string>, string?>? fault = null, float[]? hairTint = null, ActorFaceGenData? faceGen = null)
    {
        if (_source == null || DataDir is not { } dataDir) { GD.PrintErr("[PlayerRigBaker] Fallout 4 install not found."); return false; }
        GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(_source));
        string temp = Path.Combine(Path.GetTempPath(), "OCPlayerRig_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);

        try
        {
            var meshEntries = (entries ?? parts.Select(part => $"{AssetDir}/{string.Format(part, gender)}.nif")).ToList();
            var rig = Assemble(gender, skeletonEntry, skeletonPath, meshEntries, skinTint, dataDir, temp,
                entry => Ba2ExtractorService.ExtractEntry(entry, temp), hairTint, faceGen);
            if (rig == null) { GD.PrintErr("[PlayerRigBaker] No skinned meshes came out of the body NIFs."); return false; }
            var root = rig.Root;
            string? why = fault?.Invoke(rig.Built);
            int skinned = rig.Skinned;
            int bones = root.GetNode<Skeleton3D>("Skeleton3D").GetBoneCount();
            var scene = new PackedScene();
            var err = scene.Pack(root);
            root.Free();
            if (err != Error.Ok) { GD.PrintErr($"[PlayerRigBaker] Pack failed: {err}"); return false; }
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(output.GetBaseDir()));
            string stampFile = ProjectSettings.GlobalizePath(output) + ConvertCacheProbe.RigStampSuffix;
            File.Delete(stampFile);
            err = ResourceSaver.Save(scene, output, ResourceSaver.SaverFlags.Compress);
            if (err != Error.Ok) { GD.PrintErr($"[PlayerRigBaker] Save failed: {err}"); return false; }
            if (why != null) GD.PrintErr($"[PlayerRigBaker] {output}: {why}; no {ConvertCacheProbe.RigStampSuffix}, exit 1.");
            else if (ConvertCacheProbe.EyeRigStamp(_stamp) is { } rigStamp) File.WriteAllText(stampFile, rigStamp);
            GD.Print($"[PlayerRigBaker] Saved {output} ({skinned} skinned meshes, {bones} bones).");
            if (clips is { } c) BakeClips(rig.SkeletonFile, c.Prefix, c.Dir, c.Core, c.AllRequired);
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
            catch (RadicleException) { found = null; }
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

        return Bake(gender, target, skeleton.Scene, skeleton.Entry, Array.Empty<string>(),
            clips: null, entries, info.SkinTint, hairTint: appearance?.HairTint, faceGen: appearance?.FaceGen);
    }
}

public partial class PlayerRigBakerMain
{
    public const string PartsMeta = "player_parts";
    private const uint PipboyBipedSlot = 0x40000000u;

    internal static (List<string> Entries, List<string> Required, string Why) ThirdPersonEntries(string gender, NpcVisual? visual, IReadOnlyList<string>? headEntries = null, IReadOnlyList<NpcVisualPart>? wornParts = null)
    {
        List<string> Entries(IEnumerable<string> parts) => parts.Select(p => $"{AssetDir}/{string.Format(p, gender)}.nif").ToList();
        var safeHead = headEntries?.Where(ActorRigAssembly.IsSafeEntry).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> Head() => safeHead is { Count: > 0 } ? safeHead : Entries(ThirdPersonHeadParts);
        List<string> BareWithHead() => Entries(["{0}body", "{0}hands"]).Concat(Head()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var wornSafe = wornParts?.Where(p => ActorRigAssembly.IsSafeEntry(p.MeshEntry)).Select(p => p with { Source = NpcVisualSource.Outfit }).ToList() ?? [];
        bool fits = visual is { } v && v.Female == (gender == "female");
        if (wornSafe.Count == 0)
        {
            if (visual == null) return (BareWithHead(), [], "no Player NPC_ visual; bare body");
            if (!fits) return (BareWithHead(), [], $"the Player NPC_ is {(visual.Female ? "female" : "male")}, not {gender}; bare body");
        }
        uint covered = wornSafe.Aggregate(0u, (mask, p) => mask | (p.BipedSlots & ~PipboyBipedSlot));
        var own = fits ? visual!.Parts.Where(p => p.Source is NpcVisualSource.Skin or NpcVisualSource.Outfit && ActorRigAssembly.IsSafeEntry(p.MeshEntry) && (p.BipedSlots & covered) == 0).ToList() : new List<NpcVisualPart>();
        bool needsSkin = wornSafe.Count > 0 && (!fits || !visual!.Parts.Any(p => p.Source == NpcVisualSource.Skin));
        var skin = needsSkin ? SkinParts(gender).Where(d => (d.BipedSlots & covered) == 0 && !own.Any(p => (p.BipedSlots & d.BipedSlots) != 0)) : Enumerable.Empty<NpcVisualPart>();
        var worn = skin.Concat(own).Concat(wornSafe).ToList();
        if (!worn.Any(p => p.Source == NpcVisualSource.Outfit)) return (BareWithHead(), [], "the Player NPC_ has no outfit part; bare body");
        return (worn.Select(p => p.MeshEntry).Concat(Head()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            worn.Where(p => p.Source == NpcVisualSource.Outfit && (p.BipedSlots & PipboyBipedSlot) == 0).Select(p => p.MeshEntry).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            wornSafe.Count > 0 ? "worn outfit" : "default outfit");
    }

    internal const uint SkinBodySlots = 0x8u;
    internal const uint SkinHandSlots = 0x30u;

    internal static List<NpcVisualPart> SkinParts(string gender) =>
    [
        new($"{AssetDir}/{gender}body.nif", SkinBodySlots, NpcVisualSource.Skin),
        new($"{AssetDir}/{gender}hands.nif", SkinHandSlots, NpcVisualSource.Skin),
    ];

    internal static List<NpcVisualPart> WornParts(IEnumerable<ArmorAddons> addons) =>
        addons.SelectMany(a => a.Parts).Where(p => ActorRigAssembly.IsSafeEntry(p.MeshEntry))
            .GroupBy(p => p.MeshEntry, StringComparer.OrdinalIgnoreCase)
            .Select(g => new NpcVisualPart(g.Key, g.Aggregate(0u, (mask, p) => mask | p.BipedSlots), NpcVisualSource.Outfit)).ToList();

    internal static List<NpcVisualPart> WornParts(IRecordSource records, IEnumerable<Radicle.Interop.Record> armor, RadicleKey race, bool female) =>
        WornParts(armor.Select(a => BakerRecordFacts.ArmorAddons(records, a, race, female, false)));

    internal static List<NpcVisualPart> WornParts(IRecordReader reader, IRecordSource records, IEnumerable<string> armorIds, RadicleKey race, bool female)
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
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)), 0, 8);
        return $"player_{sex}_{hash}";
    }

    internal static string AppearanceToken(float[]? skinTint, float[]? hairTint, ActorFaceGenData? faceGen)
    {
        static string F(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        static string Tint(float[]? t) => t == null ? "-" : string.Join(',', t.Select(F));
        var text = new System.Text.StringBuilder($"skin:{Tint(skinTint)}\nhair:{Tint(hairTint)}");
        if (faceGen == null) return text.ToString();
        text.Append($"\nremap:{(faceGen.HairRemap is { } remap ? F(remap) : "-")}");
        foreach (var layer in faceGen.TintLayers)
            text.Append($"\nlayer:{layer.MaskTexture.Replace('\\', '/').ToLowerInvariant()},{F(layer.R)},{F(layer.G)},{F(layer.B)},{F(layer.Opacity)},{layer.BlendOp},{layer.UseTextureColor},{layer.AlphaMask}");
        foreach (var morph in faceGen.MorphWeights.OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.Weight))
            text.Append($"\nmorph:{morph.Name},{F(morph.Weight)}");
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

    public static bool EnsureRig(string gender, bool prewar, out bool baked)
    {
        baked = false;
        string normalized = string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase) ? "female" : "male";
        string output = prewar
            ? PrewarOutput(normalized)
            : normalized == "female" ? FemaleOutput : DefaultOutput;
        string kind = prewar ? $"pre-war {normalized}" : normalized;
        bool Fallback(string reason)
        {
            bool exists = ResourceLoader.Exists(output);
            GD.PushWarning($"[PlayerRigBaker] Runtime {kind} rig bake failed: {reason}. " +
                (exists ? $"Using existing rig at {output}." : "Using the current player rig."));
            return exists;
        }
        string sceneAbs = ProjectSettings.GlobalizePath(output);
        string stampFile = sceneAbs + ConvertCacheProbe.RigStampSuffix;
        string? expectedStamp = ConvertCacheProbe.EyeRigStamp("runtime");
        if (ResourceLoader.Exists(output) && File.Exists(stampFile) && StampIsCurrent(File.ReadAllText(stampFile)))
            return true;
        if (!PlayRecordAccess.HasRecords) return Fallback("load order is unavailable");
        if (ToolPaths.Fallout4Root() is not { } fo4) return Fallback("Fallout 4 installation was not found");
        string dataDir = Path.Combine(fo4, "Data");
        GameLoader.EnsureAssetRoots(dataDir);

        (NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? appearance = PlayRecordAccess.TryReadRecords(records => ReadAppearance(records, ResolvePlayerNpcKey(records, prewar, normalized == "female"),
            entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null), out var found, ex => GD.PrintErr($"[PlayerRigBaker] runtime {kind} lookup failed: {ex.Message}")) ? found : null;

        if (appearance is not { } resolved) return Fallback("player appearance could not be resolved");
        var (entries, required, why) = ThirdPersonEntries(normalized, resolved.Visual, resolved.HeadEntries);
        GD.Print($"[PlayerRigBaker] runtime {kind} player: {why}; parts {string.Join(", ", entries)}");
        return BakeRuntimeRig(normalized, output, stampFile, expectedStamp, dataDir, entries, required, resolved.Visual.SkinTint, resolved.HairTint, resolved.FaceGen, Fallback, out baked);
    }

    private static bool BakeRuntimeRig(string gender, string output, string stampFile, string? expectedStamp, string dataDir, IReadOnlyList<string> entries,
        IReadOnlyList<string> required, float[]? skinTint, float[]? hairTint, ActorFaceGenData? faceGen, Func<string, bool> fallback, out bool baked)
    {
        baked = false;
        string temp = Path.Combine(Path.GetTempPath(), "OCPlayerRig_" + Guid.NewGuid().ToString("N"));
        bool previousScatter = SkinScatterBake.Enabled;
        try
        {
            SkinScatterBake.Enabled = true;
            Directory.CreateDirectory(temp);
            var rig = Assemble(gender, ActorRigAssembly.HumanSkeletonEntry, SkeletonPath, entries,
                skinTint, dataDir, temp, TextureService.ResolveNif, hairTint, faceGen);
            if (rig == null) return fallback("no rig was assembled");
            string? fault = SceneFault(true, required, rig.Built);
            using var scene = new PackedScene();
            var err = scene.Pack(rig.Root);
            rig.Root.Free();
            if (err != Error.Ok || fault != null) return fallback(fault ?? $"scene packing failed: {err}");
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(output.GetBaseDir()));
            File.Delete(stampFile);
            var saveError = ResourceSaver.Save(scene, output, ResourceSaver.SaverFlags.Compress);
            if (saveError != Error.Ok) return fallback($"scene saving failed: {saveError}");
            if (expectedStamp != null) File.WriteAllText(stampFile, expectedStamp);
            using var reloaded = ResourceLoader.Load<PackedScene>(output, "", ResourceLoader.CacheMode.Replace);
            baked = true;
            GD.Print($"[PlayerRigBaker] Runtime-baked {output} ({rig.Skinned} skinned meshes).");
            return true;
        }
        catch (Exception ex)
        {
            return fallback(ex.Message);
        }
        finally
        {
            SkinScatterBake.Enabled = previousScatter;
            try { Directory.Delete(temp, true); } catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] temp cleanup failed: {ex.Message}"); }
        }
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
                var found = ReadAppearance(records, OpeningActorKeys.PlayerBase(reader), entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null);
                foreach (var id in armorIds)
                    if (!BakerRecordFacts.IsArmor(reader, id))
                        GD.PushWarning($"[PlayerRigBaker] worn armor {id} has no ARMO record; it is left out of the {normalized} rig.");
                var worn = found is { } appearance && appearance.Visual.Race is { } race ? WornParts(reader, records, armorIds, race, female) : new List<NpcVisualPart>();
                return (found, worn);
            }, out var read, ex => GD.PrintErr($"[PlayerRigBaker] worn {normalized} lookup failed: {ex.Message}")))
            return Fail("player appearance could not be read");
        if (read.found is not { } resolved) return Fail("player appearance could not be resolved");

        var (entries, required, why) = ThirdPersonEntries(normalized, resolved.Visual, resolved.HeadEntries, read.worn);
        string rigKey = RigKey(normalized, entries, AppearanceToken(resolved.Visual.SkinTint, resolved.HairTint, resolved.FaceGen));
        string output = PlayerRigBuilder.KeyedOutput(rigKey);
        string stampFile = ProjectSettings.GlobalizePath(output) + ConvertCacheProbe.RigStampSuffix;
        path = output;
        if (ResourceLoader.Exists(output) && File.Exists(stampFile) && StampIsCurrent(File.ReadAllText(stampFile))) return true;
        GD.Print($"[PlayerRigBaker] worn {normalized} player {rigKey}: {why}; parts {string.Join(", ", entries)}");
        return BakeRuntimeRig(normalized, output, stampFile, ConvertCacheProbe.EyeRigStamp("runtime"), dataDir, entries, required,
            resolved.Visual.SkinTint, resolved.HairTint, resolved.FaceGen, Fail, out baked);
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
        if (Bake(gender, output, SkeletonPath, ActorRigAssembly.HumanSkeletonEntry, ThirdPersonParts, null, entries,
            skinTint: visual?.SkinTint, hairTint: appearance?.HairTint,
            fault: built => SceneFault(visual != null, required, built), faceGen: appearance?.FaceGen)) return true;
        try { File.Delete(ProjectSettings.GlobalizePath(output)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PrintErr($"[PlayerRigBaker] could not remove the faulted {output}: {ex.Message}"); }
        return false;
    }

    private static (NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? PlayerAppearanceExplicit(string npcKey)
    {
        if (!ActivateRecords()) return null;
        if (_source != null) GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(_source));
        return PlayRecordAccess.TryReadRecords(records => ReadAppearance(records, npcKey,
                entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null),
            out var found, ex => GD.PrintErr($"[PlayerRigBaker] {npcKey}: {ex.GetType().Name}: {ex.Message}"))
            && found is not null ? found : null;
    }

    private static (NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? PlayerAppearanceByEditorId(bool prewar, bool female)
    {
        if (!ActivateRecords()) return null;
        if (_source != null) GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(_source));
        return PlayRecordAccess.TryReadRecords(records =>
                ReadAppearance(records, ResolvePlayerNpcKey(records, prewar, female),
                    entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null),
            out var found, ex => GD.PrintErr($"[PlayerRigBaker] {ex.GetType().Name}: {ex.Message}"))
            && found is not null ? found : null;
    }

    private static string? ResolvePlayerNpcKey(IRecordSource records, bool prewar, bool female)
    {
        var reader = new RadicleRecordReader(records);
        if (!prewar) return OpeningActorKeys.PlayerBase(reader);
        string? prewarNpc = OpeningActorKeys.PrewarBase(reader, female);
        if (!string.IsNullOrEmpty(prewarNpc)) return prewarNpc;
        GD.PushWarning($"[PlayerRigBaker] Prewar {(female ? "female" : "male")} NPC record could not be resolved; skipping prewar appearance.");
        return null;
    }

    internal static (NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? ReadAppearance(
        IRecordSource records, string? npcKey, Func<string, bool> entryExists)
    {
        if (ReadAppearanceRecord(records, npcKey) is not { } resolved) return null;
        var (npc, record, visual) = resolved;
        foreach (var stub in visual.Stubs) GD.Print($"[PlayerRigBaker] {npc}: stub, {stub}");
        var headEntries = ResolveHeadEntries(records, record, visual, entryExists);
        var decodedFaceGen = SafeNpcFaceGen(records, record, npc);
        var hairTint = NpcHeadParts.HairTintFromColorForm(decodedFaceGen?.HairColor);
        var faceGen = ActorFaceGenData.FromNpcFaceGen(decodedFaceGen, NpcHeadParts.TextureSetReader(records.Environment));
        return (visual, headEntries, hairTint, faceGen);
    }

    private static (string Npc, Radicle.Interop.Record Record, NpcVisual Visual)? ReadAppearanceRecord(
        IRecordSource records, string? npc)
    {
        if (string.IsNullOrEmpty(npc)
            || !PlayRecordAccess.TryParseFormKey(npc, out var key)
            || BakerRecordFacts.Winner(records, key) is not { } record
            || !string.Equals(BakerRecordFacts.Info(records, record).Signature, BakerRecordFacts.NpcSignature, StringComparison.Ordinal))
            return null;
        return (npc, record, BakerRecordFacts.NpcVisual(records, record, 1, 0));
    }

    private static NpcFaceGen? SafeNpcFaceGen(IRecordSource records, Radicle.Interop.Record record, string npc)
    {
        try { return BakerRecordFacts.NpcFaceGen(records, record, 1, 0); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException)
        {
            GD.Print($"[PlayerRigBaker] {npc}: FaceGen decode fallback ({ex.Message})");
            return null;
        }
    }

    internal static IReadOnlyList<string> ResolveHeadEntries(
        IRecordSource records, Radicle.Interop.Record npcRecord, NpcVisual visual, Func<string, bool> entryExists)
    {
        foreach (var part in visual.Parts)
        {
            if (part.Source == NpcVisualSource.FaceGen && NpcHeadParts.IsSafeEntry(part.MeshEntry) && entryExists(part.MeshEntry))
                return new[] { part.MeshEntry };
        }
        return NpcHeadParts.ResolveFallbackHeadEntries(records.Environment, npcRecord, visual, 1, 0);
    }
}
