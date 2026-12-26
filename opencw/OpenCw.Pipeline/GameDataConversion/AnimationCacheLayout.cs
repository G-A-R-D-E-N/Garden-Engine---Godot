namespace OpenCommonwealth.Services.GameDataConversion;

public static class AnimationCacheLayout
{
    public const string HkxPackFileName = "Fallout4 - Animations.gpak";
    public const string Ba2PackFileName = "Fallout4 - Animations_ba2.gpak";

    public static string PackFileName(string stage) =>
        string.Equals(stage, "ba2", StringComparison.OrdinalIgnoreCase) ? Ba2PackFileName : HkxPackFileName;

    public static string LooseSceneListPath(string root, string stage) =>
        Path.Combine(root, $".anim_loose_scenes_{stage}.txt");

    public static string CurrentSceneListPath(string root, string stage) =>
        Path.Combine(root, $".anim_current_scenes_{stage}.txt");

    public static void PrepareLooseFallback(string root, string stage, bool partial)
    {
        if (!partial)
        {
            File.Delete(LooseSceneListPath(root, stage));
            File.Delete(CurrentSceneListPath(root, stage));
        }
    }

    public static string LooseScenePath(string root, string virtualPath) =>
        Path.Combine(root, virtualPath.Replace('/', Path.DirectorySeparatorChar));

    public static bool IsCurrent(StageProgressData? progress, string? fingerprint) =>
        StageProgress.IsComplete(progress, fingerprint)
        || (progress is { Running: false, Scope: "all", Total: 0, Done: 0, Failed: 0 }
            && !string.IsNullOrEmpty(fingerprint) && string.Equals(progress.Fingerprint, fingerprint, StringComparison.Ordinal));

    public static string? PackedOutputProblem(string root, string stage, long done)
    {
        string currentList = CurrentSceneListPath(root, stage);
        string list = File.Exists(currentList) ? currentList : LooseSceneListPath(root, stage);
        if (!File.Exists(list))
            return "missing animation skeleton list";

        long clips = done;
#pragma warning disable GRD004 // own scene list
        foreach (string scene in File.ReadLines(list))
#pragma warning restore GRD004
        {
            if (!File.Exists(LooseScenePath(root, scene)))
                return $"missing animation skeleton scene: {scene}";
            clips--;
        }

        if (clips == 0)
            return null;
        if (clips < 0)
            return "animation skeleton list does not match stage progress";

        string packFileName = PackFileName(stage);
        if (!File.Exists(Path.Combine(root, packFileName)))
            return $"missing animation archive: {packFileName}";

        long packedClips = 0;
        foreach (string pack in GpakCacheDiscovery.PackFamily(root, packFileName))
        {
            if (!GpakArchiveInspector.Verify(pack) || GpakArchiveInspector.Inspect(pack) is not { } summary)
                return $"corrupt animation archive: {Path.GetFileName(pack)}";
            packedClips += summary.EntryCount;
        }

        return packedClips >= clips ? null : $"incomplete animation archive: {packFileName}";
    }
}
