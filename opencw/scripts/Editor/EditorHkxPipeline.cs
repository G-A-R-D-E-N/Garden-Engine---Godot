#if TOOLS
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;

namespace OpenCommonwealth.Editor;

internal static class EditorHkxPipeline
{
    internal sealed class HkxSkeleton(PlainSkeleton data)
    {
        internal PlainSkeleton Data { get; } = data;
        public string[] SkeletonBoneNames => Data.BoneNames;
    }

    internal sealed class HkxClip(PlainClip data)
    {
        internal PlainClip Data { get; } = data;
        public int KeyCount => Data.KeyCount;
        public float ClipSeconds => Data.Length;
        public int TrackCount => Data.Tracks.Length;
        public int EventCount => Data.Events.Length;
    }

    public static HkxSkeleton ReadSkeleton(byte[] bytes) => new(RadicleHkxPlain.Skeleton(bytes));

    public static HkxClip ReadClip(byte[] skeleton, byte[] clip) => new(RadicleHkxPlain.Clip(skeleton, clip, false));

    public static string? PickSkeleton(IReadOnlyList<string> candidates, byte[] clip, Func<string, byte[]> readSkeleton) =>
        RadicleHkxPlain.PickSkeleton(candidates, clip, readSkeleton);

    public static Skeleton3D BuildSkeleton(HkxSkeleton skeleton) => PlainRigBuilder.Skeleton(skeleton.Data);

    public static Animation BuildClip(HkxClip clip, string[] bones) => PlainRigBuilder.Clip(clip.Data, bones);

    public static string PreserveFallout4Path(string path, string target, string extension) =>
        PlainRigExport.PreserveFallout4Path(path, target, extension);

    public static string SaveSkeletonScene(HkxSkeleton skeleton, string path) => PlainRigExport.SaveSkeletonScene(skeleton.Data, path);

    public static string SaveLibrary(Animation animation, string name, string path) => PlainRigExport.SaveLibrary(animation, name, path);

    public static string SaveResource(Resource resource, string path) => PlainRigExport.SaveResource(resource, path);

    public static string? Fo4InstallRoot() => ToolPaths.Fallout4Root();

    public static bool IsDegraded(Exception exception) => exception is BehaviourConverterDegradedException;

    public static List<MeshInstance3D> ConvertNif(string nifPath, string outDirRes, string outDirAbs, bool withSkin, string dataRoot, bool audit) =>
        NifSkinConverter.ConvertNif(nifPath, outDirRes, outDirAbs, withSkin, dataRoot, audit: audit);

    public static (bool Parsed, Node? Tree, int MissingClips) BuildBehaviourTree(string path, AnimationPlayer animPlayer)
    {
        if (HkxBehaviorParser.ParseBehavior(path) == null) return (false, null, 0);
        var plan = BehaviourTreeBuilder.PlanFromHkx(path);
        var tree = BehaviourTreeBuilder.Build(plan, animPlayer);
        int missingClips = plan.Gaps.TryGetValue(BehaviourPlan.MissingClipGap, out var gaps) ? gaps.Count : 0;
        return (true, tree, missingClips);
    }
}
#endif
