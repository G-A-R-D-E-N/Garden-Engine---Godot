using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public partial class PlayerRigBakerMain : Node
{
    public const string SkeletonScene = ActorRigAssembly.HumanSkeletonScene;
    public static string SkeletonPath => AssetCachePaths.Resolve(SkeletonScene);
    public static string DefaultOutput => AssetCachePaths.Resolve("player/player_male.tscn");
    public static string FemaleOutput => AssetCachePaths.Resolve("player/player_female.tscn");
    public static string FirstPersonSkeletonPath => AssetCachePaths.Resolve("meshes/actors/character/_1stperson/characterassets/skeleton.tscn");
    public static string FirstPersonOutput => AssetCachePaths.Resolve("player/player_male_1st.tscn");
    public static string FirstPersonClipDir => AssetCachePaths.Resolve("meshes/actors/character/_1stperson/animations/h2h/");
    private const string AssetDir = "meshes/actors/character/characterassets";
    private const string FirstPersonDir = "meshes/actors/character/_1stperson";
    private const string ThirdPersonClipPrefix = "meshes/actors/character/animations/h2h/";
    // Constraint: the clips PlayerAnimator.Attach and FirstPersonAnimator.Attach refuse to start without.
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
        var raw = OS.GetCmdlineUserArgs();
        OpenCommonwealth.Services.GameDataConversion.ChildGuard.Start(raw);
        int exitCode;
        try
        {
            var options = ParseArgs(raw);
            if (options.Error != null)
            {
                GD.PrintErr($"[PlayerRigBaker] {options.Error}");
                GetTree().Quit(1);
                return;
            }
            string? output = options.Output, mo2 = options.Mo2, profile = options.Profile;
            string? dataFolder = options.DataFolder, cacheRoot = options.CacheRoot;
            bool skipExisting = options.SkipExisting;
            string gender = options.Gender;
            bool firstPerson = options.FirstPerson, prewar = options.Prewar;
            string? npc = options.Npc, cubeScale = options.CubeScale, nonCubeIor = options.NonCubeIor, nonCubeWeight = options.NonCubeWeight;
            string? skinWeight = options.SkinWeight;
            if (Fo4SpecularOptions.ParseCubeScale(cubeScale) is not { } scale || Fo4SpecularOptions.ParseNonCubeIor(nonCubeIor) is not { } ior
                || Fo4SpecularOptions.ParseNonCubeWeight(nonCubeWeight) is not { } capped)
            {
                GD.PrintErr("[PlayerRigBaker] --openpbr-cube-scale takes 'substance', 'literal' or 'legacy'; --openpbr-noncube-ior takes 0 or 1.5; " +
                            "--openpbr-noncube-weight takes 'full' or 'capped'.");
                GetTree().Quit(1);
                return;
            }
            NifSkinConverter.SpecularOptions = new Fo4SpecularOptions(scale, ior, capped);
            if (options.UnknownOption != null)
            {
                GD.PrintErr($"[PlayerRigBaker] unknown option {options.UnknownOption}; nothing was baked.");
                GetTree().Quit(1);
                return;
            }
            if (options.SkinWeldOff) SkinScatterBake.SeamWeld = false;
            SkinScatterBake.Enabled = options.SkinMaps && (npc == null || ProjectSettings.GetSetting("garden/skin/npc_scatter", false).AsBool());
            if (skinWeight != null)
            {
                if (!double.TryParse(skinWeight, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var weight)
                    || !double.IsFinite(weight) || weight <= 0.0 || weight > 1.0)
                {
                    GD.PrintErr("[PlayerRigBaker] --skin-weight takes a number above 0 and at most 1.");
                    GetTree().Quit(1);
                    return;
                }
                SkinScatterBake.Settings = SkinScatterBake.Settings with { Weight = weight };
            }
            if (!string.IsNullOrWhiteSpace(cacheRoot)) ProjectSettings.SetSetting("garden/assets/cache_root", ProjectSettings.GlobalizePath(cacheRoot));
            _source = GameDataSource.Resolve(mo2, profile, dataFolder, ToolPaths.Fallout4Root);
            _stamp = npc == null && ConvertFingerprint.Records(_source) is { } records ? ConvertFingerprint.Stamp(records) : null;
            var target = output ?? (firstPerson ? FirstPersonOutput : prewar ? PrewarOutput(gender) : DefaultOutput);
            var clips = firstPerson ? ($"{FirstPersonDir}/animations/h2h/", FirstPersonClipDir, FirstPersonCoreClips, true) : (ThirdPersonClipPrefix, PlayerAnimator.ClipDir, ThirdPersonCoreClips, false);
            bool clipsDone = MarkerIsCurrent(ProjectSettings.GlobalizePath(clips.Item2 + ConvertCacheProbe.ClipsMarker), _stamp);
            string scene = ProjectSettings.GlobalizePath(target);
            var (skip, convertClips) = SkipBake(skipExisting, npc != null, File.Exists(scene) && MarkerIsCurrent(scene + ConvertCacheProbe.RigStampSuffix, ConvertCacheProbe.EyeRigStamp(_stamp)), clipsDone);
            if (skip)
            {
                GD.Print($"[PlayerRigBaker] {target} already baked; skipped.");
                GetTree().Quit(0);
                return;
            }
            var bakeClips = convertClips ? clips : ((string, string, string[], bool)?)null;
            if (npc != null) exitCode = BakeNpc(npc, output) ? 0 : 1;
            else if (firstPerson)
                exitCode = Bake(gender, target, FirstPersonSkeletonPath, $"{FirstPersonDir}/characterassets/skeleton.hkx", FirstPersonParts, bakeClips) ? 0 : 1;
            else if (prewar) exitCode = BakePrewar(gender, target) ? 0 : 1;
            else
            {
                var appearance = PlayerAppearance(PlayerNpc);
                var visual = appearance?.Visual;
                var (entries, required, why) = ThirdPersonEntries(gender, visual, appearance?.HeadEntries);
                GD.Print($"[PlayerRigBaker] {gender} player: {why}; parts {string.Join(", ", entries)}");
                exitCode = Bake(gender, target, SkeletonPath, ActorRigAssembly.HumanSkeletonEntry, ThirdPersonParts, bakeClips, entries,
                    skinTint: visual?.SkinTint, hairTint: appearance?.HairTint,
                    fault: built => SceneFault(visual != null, required, built), faceGen: appearance?.FaceGen) ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PlayerRigBaker] {ex}");
            exitCode = 1;
        }
        GetTree().Quit(exitCode);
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
            try { Directory.Delete(temp, true); } catch { }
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
        var env = GameLoader.Records.Environment;
        if (env.Winner(key) is not { } record) return null;
        try { return SkeletonForEntry(env.NpcVisual(record, 1, 0).SkeletonHkxEntry); }
        catch (RadicleException) { return null; }
    }

    public static (string Entry, string Scene)? SkeletonForEntry(string? entry, Func<string, string>? resolve = null) =>
        entry != null && ActorRigAssembly.IsSafeEntry(entry) ? (entry, ActorRigAssembly.SkeletonScenePath(entry, resolve)) : null;

    private static bool ActivateRecords()
    {
        if (GameLoader.ActiveRecords != null) return true;
        if (_source == null) return false;
        try { _source.Load(); return true; }
        catch (Exception ex) { GD.PrintErr($"[PlayerRigBaker] {_source.FailureLine(ex)}"); return false; }
    }

    private static bool BakeNpc(string npcKey, string? output)
    {
        if (!GameLoader.TryParseKey(npcKey, out var key))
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
            try { Directory.Delete(temp, true); } catch { }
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
        var appearance = PlayerAppearance(npcKey);
        GD.Print($"[PlayerRigBaker] {npcKey}: {gender} {info.Race}, skeleton {skeleton.Entry}, skin tint " +
                 (info.SkinTint == null ? "none" : string.Join(",", info.SkinTint)) +
                 $", hair row {appearance?.FaceGen?.HairRemap?.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, parts {string.Join(", ", entries)}");

        return Bake(gender, target, skeleton.Scene, skeleton.Entry, Array.Empty<string>(),
            clips: null, entries, info.SkinTint, hairTint: appearance?.HairTint, faceGen: appearance?.FaceGen);
    }
}

public partial class PlayerRigBakerMain
{
    public const string PlayerNpc = "00000007:Fallout4.esm";
    public const string PartsMeta = "player_parts";
    private const uint PipboyBipedSlot = 0x40000000u;

    internal static (List<string> Entries, List<string> Required, string Why) ThirdPersonEntries(string gender, NpcVisual? visual, IReadOnlyList<string>? headEntries = null)
    {
        List<string> Entries(IEnumerable<string> parts) => parts.Select(p => $"{AssetDir}/{string.Format(p, gender)}.nif").ToList();
        var safeHead = headEntries?.Where(ActorRigAssembly.IsSafeEntry).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> Head() => safeHead is { Count: > 0 } ? safeHead : Entries(ThirdPersonHeadParts);
        List<string> BareWithHead() => Entries(["{0}body", "{0}hands"]).Concat(Head()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (visual == null) return (BareWithHead(), [], "no Player NPC_ visual; bare body");
        if (visual.Female != (gender == "female"))
            return (BareWithHead(), [], $"the Player NPC_ is {(visual.Female ? "female" : "male")}, not {gender}; bare body");
        var worn = visual.Parts.Where(p => p.Source is NpcVisualSource.Skin or NpcVisualSource.Outfit && ActorRigAssembly.IsSafeEntry(p.MeshEntry)).ToList();
        if (!worn.Any(p => p.Source == NpcVisualSource.Outfit)) return (BareWithHead(), [], "the Player NPC_ has no outfit part; bare body");
        return (worn.Select(p => p.MeshEntry).Concat(Head()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            worn.Where(p => p.Source == NpcVisualSource.Outfit && (p.BipedSlots & PipboyBipedSlot) == 0).Select(p => p.MeshEntry).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), "default outfit");
    }

    public const string PrewarMaleNpc = "000A7D34:Fallout4.esm";
    public const string PrewarFemaleNpc = "000A7D35:Fallout4.esm";

    public static string PrewarOutput(string gender) => AssetCachePaths.Resolve($"player/player_{gender}_prewar.tscn");

    public static bool CanBakeRuntimeRig() => GameLoader.HasLoadOrder && ToolPaths.Fallout4Root() is not null;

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
        if (!GameLoader.HasLoadOrder) return Fallback("load order is unavailable");
        if (ToolPaths.Fallout4Root() is not { } fo4) return Fallback("Fallout 4 installation was not found");
        string dataDir = Path.Combine(fo4, "Data");
        GameLoader.EnsureAssetRoots(dataDir);

        string npc = prewar
            ? (normalized == "female" ? PrewarFemaleNpc : PrewarMaleNpc)
            : PlayerNpc;
        (NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? appearance = PlayRecordAccess.TryReadRecords(records => ReadAppearance(records.Environment, npc,
            entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null), out var found, ex => GD.PrintErr($"[PlayerRigBaker] runtime {kind} lookup failed: {ex.Message}")) ? found : null;

        if (appearance is not { } resolved) return Fallback("player appearance could not be resolved");
        var (entries, required, why) = ThirdPersonEntries(normalized, resolved.Visual, resolved.HeadEntries);
        GD.Print($"[PlayerRigBaker] runtime {kind} player from {npc}: {why}; parts {string.Join(", ", entries)}");
        string temp = Path.Combine(Path.GetTempPath(), "OCPlayerRig_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var rig = Assemble(normalized, ActorRigAssembly.HumanSkeletonEntry, SkeletonPath, entries,
                resolved.Visual.SkinTint, dataDir, temp, TextureService.ResolveNif, resolved.HairTint, resolved.FaceGen);
            if (rig == null) return Fallback("no rig was assembled");
            string? fault = SceneFault(true, required, rig.Built);
            var scene = new PackedScene();
            var err = scene.Pack(rig.Root);
            rig.Root.Free();
            if (err != Error.Ok || fault != null) return Fallback(fault ?? $"scene packing failed: {err}");
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(output.GetBaseDir()));
            File.Delete(stampFile);
            var saveError = ResourceSaver.Save(scene, output, ResourceSaver.SaverFlags.Compress);
            if (saveError != Error.Ok) return Fallback($"scene saving failed: {saveError}");
            if (expectedStamp != null) File.WriteAllText(stampFile, expectedStamp);
            ResourceLoader.Load<PackedScene>(output, "", ResourceLoader.CacheMode.Replace);
            baked = true;
            GD.Print($"[PlayerRigBaker] Runtime-baked {output} ({rig.Skinned} skinned meshes).");
            return true;
        }
        catch (Exception ex)
        {
            return Fallback(ex.Message);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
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
        var npc = gender == "female" ? PrewarFemaleNpc : PrewarMaleNpc;
        var appearance = PlayerAppearance(npc);
        var visual = appearance?.Visual;
        var (entries, required, why) = ThirdPersonEntries(gender, visual, appearance?.HeadEntries);
        GD.Print($"[PlayerRigBaker] pre-war {gender} player from {npc}: {why}; parts {string.Join(", ", entries)}");
        if (Bake(gender, output, SkeletonPath, ActorRigAssembly.HumanSkeletonEntry, ThirdPersonParts, null, entries,
            skinTint: visual?.SkinTint, hairTint: appearance?.HairTint,
            fault: built => SceneFault(visual != null, required, built), faceGen: appearance?.FaceGen)) return true;
        try { File.Delete(ProjectSettings.GlobalizePath(output)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PrintErr($"[PlayerRigBaker] could not remove the faulted {output}: {ex.Message}"); }
        return false;
    }

    private static (NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? PlayerAppearance(string npc)
    {
        if (!ActivateRecords()) return null;
        if (_source != null) GameLoader.ApplyAssetRoots(ConvertStageMain.AssetRoots(_source));
        try
        {
            return ReadAppearance(GameLoader.Records.Environment, npc,
                entry => TextureService.FindNifData(entry) != null || TextureService.ResolveNif(entry) != null);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[PlayerRigBaker] {npc}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    internal static (NpcVisual Visual, IReadOnlyList<string> HeadEntries, float[]? HairTint, ActorFaceGenData? FaceGen)? ReadAppearance(
        RadicleEnvironment env, string npc, Func<string, bool> entryExists)
    {
        if (!GameLoader.TryParseKey(npc, out var key) || env.Winner(key) is not { } record) return null;
        var visual = env.NpcVisual(record, 1, 0);
        foreach (var stub in visual.Stubs) GD.Print($"[PlayerRigBaker] {npc}: stub, {stub}");
        var headEntries = ResolveHeadEntries(env, record, visual, entryExists);
        NpcFaceGen? decodedFaceGen = null;
        try { decodedFaceGen = env.NpcFaceGen(record, 1, 0); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException)
        {
            GD.Print($"[PlayerRigBaker] {npc}: FaceGen decode fallback ({ex.Message})");
        }
        var hairTint = NpcHeadParts.HairTintFromColorForm(decodedFaceGen?.HairColor);
        var faceGen = ActorFaceGenData.FromNpcFaceGen(decodedFaceGen);
        return (visual, headEntries, hairTint, faceGen);
    }

    internal static IReadOnlyList<string> ResolveHeadEntries(
        RadicleEnvironment env, Record npcRecord, NpcVisual visual, Func<string, bool> entryExists)
    {
        foreach (var part in visual.Parts)
        {
            if (part.Source == NpcVisualSource.FaceGen && NpcHeadParts.IsSafeEntry(part.MeshEntry) && entryExists(part.MeshEntry))
                return new[] { part.MeshEntry };
        }
        return NpcHeadParts.ResolveFallbackHeadEntries(env, npcRecord, visual, 1, 0);
    }
}
