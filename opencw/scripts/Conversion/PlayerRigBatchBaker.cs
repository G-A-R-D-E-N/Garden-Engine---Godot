using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

namespace OpenCommonwealth;

public readonly record struct PlayerRigJob(
    string Name,
    string Gender,
    bool FirstPerson,
    bool Prewar,
    string OutputPath);

internal readonly record struct PlayerRigBatchCallbacks(
    Func<string, bool> IsClipsMarkerCurrent,
    Func<PlayerRigJob, bool, bool> BakeStandard,
    Func<PlayerRigJob, bool> BakePrewar,
    Func<PlayerRigJob, string> ClipDirFor);

public static class PlayerRigBatchBaker
{
    private static readonly CliOptionSet<PlayerRigBakerMain.Args> OptionSet = new CliOptionSet<PlayerRigBakerMain.Args>()
        .Flag("--all-player-rigs", a => a.AllPlayerRigs = true)
        .Flag("--first-person", a => a.FirstPerson = true)
        .Flag("--prewar", a => a.Prewar = true)
        .Flag("--skip-existing", a => a.SkipExisting = true)
        .String("--mo2", (a, v) => a.Mo2 = v, "--mo2 is missing its value.")
        .String("--profile", (a, v) => a.Profile = v, "--profile is missing its value.")
        .String("--data-folder", (a, v) => a.DataFolder = v, "--data-folder is missing its value.")
        .String("--cache-root", (a, v) => a.CacheRoot = v, "--cache-root is missing its value.")
        .String("--npc", (a, v) => a.Npc = v, "--npc is missing its value.")
        .String("--out", (a, v) => a.Output = v, "--out is missing its value.")
        .String("--out-dir", (a, v) => a.OutDir = v, "--out-dir is missing its value.")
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

    public static PlayerRigBakerMain.Args ParseArgs(string[] raw)
    {
        var a = new PlayerRigBakerMain.Args();
        a.Error = OptionSet.Parse(raw, a, onUnknown: token =>
        {
            if (token.StartsWith("--", StringComparison.Ordinal)) a.UnknownOption ??= token;
        });
        return a;
    }

    internal static bool TryConfigure(PlayerRigBakerMain.Args options, Func<string?, bool> readNpcScatterEnabled)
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
        SkinScatterBake.Enabled = options.SkinMaps && readNpcScatterEnabled(options.Npc);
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
    public static IReadOnlyList<PlayerRigJob> BuildAllJobs(
        string? outDir,
        Func<string> defaultMale,
        Func<string> defaultFemale,
        Func<string> defaultFirstPerson,
        Func<string, string> defaultPrewar)
    {
        string? normalized = string.IsNullOrWhiteSpace(outDir) ? null : outDir.TrimEnd('/', '\\');
        string PathFor(string fileName, Func<string> defaultPath) =>
            normalized != null ? $"{normalized}/{fileName}" : defaultPath();
        return
        [
            new("male", "male", FirstPerson: false, Prewar: false, PathFor("player_male.tscn", defaultMale)),
            new("female", "female", FirstPerson: false, Prewar: false, PathFor("player_female.tscn", defaultFemale)),
            new("first-person", "male", FirstPerson: true, Prewar: false, PathFor("player_male_1st.tscn", defaultFirstPerson)),
            new("pre-war male", "male", FirstPerson: false, Prewar: true, PathFor("player_male_prewar.tscn", () => defaultPrewar("male"))),
            new("pre-war female", "female", FirstPerson: false, Prewar: true, PathFor("player_female_prewar.tscn", () => defaultPrewar("female"))),
        ];
    }

    internal static int ExecuteAll(
        IReadOnlyList<PlayerRigJob> jobs,
        bool skipExisting,
        string? stamp,
        PlayerRigBatchCallbacks callbacks)
    {
        var run = new BatchRunState(skipExisting, ConvertCacheProbe.EyeRigStamp(stamp), jobs.Count, callbacks);
        bool ok = true;
        for (int i = 0; i < jobs.Count; i++)
        {
            try { ok &= run.RunOne(jobs[i], i); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PrintErr($"[PlayerRigBaker] {jobs[i].Name} failed: {ex.Message}");
                ok = false;
            }
        }
        if (!ok) return 1;
        GD.Print($"[PlayerRigBaker] All {jobs.Count} player rigs finished ({run.BakedCount} baked, {run.SkippedCount} skipped).");
        return 0;
    }

    private sealed class BatchRunState(bool skipExisting, string? wantedStamp, int total, PlayerRigBatchCallbacks callbacks)
    {
        private bool _thirdPersonClipsBaked;
        private bool _firstPersonClipsBaked;
        public int BakedCount { get; private set; }
        public int SkippedCount { get; private set; }

        public bool RunOne(PlayerRigJob job, int index)
        {
            bool sceneCurrent = wantedStamp != null && GpakRigPacks.ReadStamp(job.OutputPath) == wantedStamp;
            return job.Prewar ? RunPrewar(job, index, sceneCurrent) : RunStandard(job, index, sceneCurrent);
        }

        private bool RunPrewar(PlayerRigJob job, int index, bool sceneCurrent)
        {
            if (skipExisting && sceneCurrent)
            {
                GD.Print($"[PlayerRigBaker] ({index + 1}/{total}) {job.Name}: {job.OutputPath} already baked; skipped.");
                SkippedCount++;
                return true;
            }
            GD.Print($"[PlayerRigBaker] ({index + 1}/{total}) Baking {job.Name} -> {job.OutputPath}");
            if (!callbacks.BakePrewar(job)) return false;
            BakedCount++;
            return true;
        }

        private bool RunStandard(PlayerRigJob job, int index, bool sceneCurrent)
        {
            bool alreadyBakedClips = job.FirstPerson ? _firstPersonClipsBaked : _thirdPersonClipsBaked;
            bool clipsDone = alreadyBakedClips || callbacks.IsClipsMarkerCurrent(callbacks.ClipDirFor(job));
            var (skip, convertClips) = PlayerRigBakerMain.SkipBake(skipExisting, npc: false, sceneCurrent, clipsDone);
            if (alreadyBakedClips) convertClips = false;
            if (skip)
            {
                GD.Print($"[PlayerRigBaker] ({index + 1}/{total}) {job.Name}: {job.OutputPath} already baked; skipped.");
                SkippedCount++;
                return true;
            }

            GD.Print($"[PlayerRigBaker] ({index + 1}/{total}) Baking {job.Name} -> {job.OutputPath}");
            if (!callbacks.BakeStandard(job, convertClips)) return false;
            if (convertClips)
            {
                if (job.FirstPerson) _firstPersonClipsBaked = true;
                else _thirdPersonClipsBaked = true;
            }
            BakedCount++;
            return true;
        }
    }
}
