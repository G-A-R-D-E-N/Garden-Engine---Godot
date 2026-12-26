using System.Collections.Concurrent;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Ui.Ba2;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public class HkxSourceGapException(string message) : Exception(message);

public readonly record struct HkxAnimationPlan(
    List<string> AllSkeletons,
    List<string> Skeletons,
    List<string> Clips);

public readonly record struct AnimWorkItem(
    string VirtualPath,
    bool IsSkeleton,
    string Entry,
    List<string>? SkeletonCandidates,
    List<string>? AllSkeletons,
    List<string>? RaceSkeletons = null);

public static class HkxAnimationPlanning
{
    public static int ComputeWorkerCount(int processorCount) => Math.Clamp(processorCount - 1, 2, 24);

    public static bool IsSourceGap(Exception ex) =>
        ex is HkxSourceGapException or RadicleException { Status: Radicle.Interop.Native.Status.NotFound };

    public static HkxAnimationPlan Plan(
        IReadOnlyList<string> entries,
        Func<string, bool> owned,
        Func<string, byte[]?> read,
        Action<string>? logErr = null,
        int workers = 0)
    {
        var hkx = entries.Where(e => e.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)).ToList();
        var kinds = new HkxItemKind[hkx.Count];
        var readLock = new object();
        if (workers <= 0) workers = ComputeWorkerCount(Environment.ProcessorCount);
        Parallel.For(0, hkx.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
        {
            byte[]? bytes;
            lock (readLock) bytes = read(hkx[i]);
            kinds[i] = HkxKindRules.Classify(hkx[i], ObjectsOf(hkx[i], bytes, logErr));
        });

        var plan = new HkxAnimationPlan([], [], []);
        for (int i = 0; i < hkx.Count; i++)
        {
            if (kinds[i] == HkxItemKind.Skeleton)
                plan.AllSkeletons.Add(hkx[i]);
            if (kinds[i] == HkxItemKind.NotAnItem || !owned(hkx[i]))
                continue;
            (kinds[i] == HkxItemKind.Skeleton ? plan.Skeletons : plan.Clips).Add(hkx[i]);
        }
        return plan;
    }

    public static List<AnimWorkItem> WorkItems(HkxAnimationPlan plan, Func<List<RaceAnimationFolders>> races)
    {
        var (allSkeletons, skeletons, clips) = plan;
        var byFolder = new Lazy<Dictionary<string, List<string>>>(() => SubgraphSkeletons.ByAnimationFolder(races(), allSkeletons));
        var items = new List<AnimWorkItem>(skeletons.Count + clips.Count);
        foreach (string entry in skeletons)
        {
            string vpath = AnimationBakerWavePlan.VirtualPath(AnimationBakerWavePlan.SkeletonScenePath(entry));
            items.Add(new AnimWorkItem(vpath, IsSkeleton: true, entry, null, null));
        }
        foreach (string entry in clips)
        {
            string vpath = AnimationBakerWavePlan.VirtualPath(Path.ChangeExtension(entry, ".res"));
            var candidates = SkeletonMatch.CandidatesWithBaseFallback(entry, allSkeletons);
            var raceSkeletons = SubgraphSkeletons.ForUnresolved(entry, candidates, byFolder);
            items.Add(new AnimWorkItem(vpath, IsSkeleton: false, entry, candidates, allSkeletons, raceSkeletons));
        }
        items.Sort((a, b) => string.CompareOrdinal(a.VirtualPath, b.VirtualPath));
        return DedupeByVirtualPath(items);
    }

    private static List<AnimWorkItem> DedupeByVirtualPath(List<AnimWorkItem> sorted)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<AnimWorkItem>(sorted.Count);
        foreach (var item in sorted)
        {
            if (seen.Add(item.VirtualPath))
                unique.Add(item);
        }
        return unique;
    }

    public static string? ChooseSkeleton(
        IReadOnlyList<string> candidates,
        IReadOnlyList<string> allSkeletons,
        byte[] clipFile,
        Func<string, SkeletonIdentity?> identityOf,
        IReadOnlyList<string>? raceSkeletons = null)
    {
        if (candidates.Count == 1)
            return candidates[0];
        var file = HkxFile.FromBytes(clipFile);
        ClipBinding binding = file.Binding is { } b
            ? new ClipBinding(b.OriginalSkeletonName, Array.ConvertAll(b.TransformTrackToBoneIndices, i => (int)i))
            : throw MissingBinding(candidates.Count == 0, file.BindingError);
        return SkeletonTieBreak.Choose(candidates, allSkeletons, binding, identityOf, raceSkeletons);
    }

    public static Exception MissingBinding(bool noCandidates, string? bindingError) =>
        noCandidates && bindingError is null
            ? new HkxSourceGapException("no skeleton shares the clip's folder and the clip has no animation binding to find one by name")
            : new InvalidDataException($"Radicle read no animation binding from the clip: {bindingError ?? "no reason given"}");

    public static SkeletonIdentity? TryReadIdentity(
        string path,
        Func<string, byte[]> skeletonFile,
        ConcurrentDictionary<string, byte> reported,
        Action<string>? logErr = null)
    {
        try
        {
            var skeleton = HkxFile.FromBytes(skeletonFile(path)).Skeleton
                ?? throw new InvalidDataException("Radicle found no skeleton in it");
            return new SkeletonIdentity(skeleton.Name, skeleton.Bones.Length);
        }
        catch (Exception ex) when (ex is RadicleException or InvalidDataException or InvalidOperationException or FileNotFoundException or HkxSourceGapException)
        {
            if (reported.TryAdd(path, 0))
                logErr?.Invoke($"skeleton candidate {path} is skipped, it cannot be read: {ex.Message}");
            return null;
        }
    }

    private static HkxObjects ObjectsOf(string entry, byte[]? bytes, Action<string>? logErr)
    {
        if (bytes is null)
            return default;
        try
        {
            var file = HkxFile.FromBytes(bytes);
            return new HkxObjects(
                file.Skeleton is not null,
                file.Animation is not null,
                file.Project is not null,
                file.Character is not null,
                file.Behavior is not null);
        }
        catch (Exception ex) when (ex is RadicleException or InvalidDataException)
        {
            logErr?.Invoke($"{entry}: Radicle could not read its objects, so its file name decides its role: {ex.Message}");
            return default;
        }
    }
}
