using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Papyrus.Events;

[Flags] public enum TelevisionScreenMode
{
    Off = 0,
    Commercial = 1,
    NewsAnchor = 2,
    Finale = 4,
    IndianHead = 8,
    StaticNoise = 16,
}

public readonly record struct TelevisionFlipbookFrame(
    string MeshName,
    float OffsetU,
    float OffsetV,
    bool Looping);

public static class TelevisionPlaybackPlan
{
    public const string CommercialMeshName = "ScreenAnimCommercial";
    public const string NewsAnchorMeshName = "ScreenAnim";
    public const string FinaleMeshName = "ScreenAnimFinale";
    public const string NoiseMeshName = "ScreenAnimnoise";

    public const int FlipbookColumns = 8;
    public const int FlipbookRows = 16;
    public const int FlipbookFrameCount = FlipbookColumns * FlipbookRows;
    public const double FlipbookFps = 12.0;

    public const int LoopCycle = 1;
    public const string EndEventSuffix = "End";

    public static readonly string[] ScreenMeshNames =
    [
        NewsAnchorMeshName,
        CommercialMeshName,
        FinaleMeshName,
        NoiseMeshName,
    ];

    public sealed record ScreenClip(TelevisionScreenMode Mode, bool Loops, string? EndEvent = null);

    public static ScreenClip? Classify(IEnumerable<string> controlledNodes, int cycle, IReadOnlyList<AnimationKey> keys, float seconds)
    {
        var nodes = controlledNodes?.Where(node => !string.IsNullOrWhiteSpace(node)).ToArray() ?? [];
        if (nodes.Length == 0) return null;
        var mode = TelevisionScreenMode.Off;
        foreach (var node in nodes)
        {
            if (IsMesh(node, NoiseMeshName)) mode |= TelevisionScreenMode.StaticNoise;
            else if (IsMesh(node, FinaleMeshName)) mode |= TelevisionScreenMode.Finale;
            else if (IsMesh(node, CommercialMeshName)) mode |= TelevisionScreenMode.Commercial;
            else if (IsMesh(node, NewsAnchorMeshName)) mode |= TelevisionScreenMode.NewsAnchor;
        }
        if (mode == TelevisionScreenMode.Off) return null;
        if ((mode & (mode - 1)) != 0) mode = TelevisionScreenMode.Off;
        var loops = cycle == LoopCycle;
        string? endEvent = null;
        if (!loops && keys is not null && seconds > 0 && float.IsFinite(seconds))
        {
            var atEnd = keys
                .Where(key => float.IsFinite(key.Time) && Math.Abs(key.Time - seconds) <= 0.001f && !string.IsNullOrWhiteSpace(key.Text))
                .Select(key => key.Text)
                .FirstOrDefault();
            endEvent = atEnd;
        }
        return new ScreenClip(mode, loops, endEvent);
    }

    public static AnimationClip? ResolveClip(AnimationClip? clip, ScreenClip? screen)
    {
        if (clip is null) return null;
        if (screen is null) return clip;
        var keys = clip.Keys;
        if (screen.EndEvent is { } endEvent && !keys.Any(key => string.Equals(key.Text, endEvent, StringComparison.OrdinalIgnoreCase)))
            keys = keys.Concat([new AnimationKey(clip.Seconds, endEvent)]).ToArray();
        return clip.Loops == screen.Loops && ReferenceEquals(keys, clip.Keys) && ReferenceEquals(clip.Screen, screen)
            ? clip
            : new AnimationClip(clip.Name, clip.Seconds, keys, clip.Root, clip.PoseBlocked, screen.Loops, screen);
    }

    public static TelevisionScreenMode ModeForClip(AnimationClip clip) => clip.Screen?.Mode ?? TelevisionScreenMode.Off;

    public static TelevisionScreenMode ModeForMesh(string meshName)
    {
        foreach (var name in ScreenMeshNames)
            if (IsMesh(meshName, name))
                return name == NoiseMeshName ? TelevisionScreenMode.StaticNoise
                    : name == FinaleMeshName ? TelevisionScreenMode.Finale
                    : name == CommercialMeshName ? TelevisionScreenMode.Commercial
                    : TelevisionScreenMode.NewsAnchor;
        return TelevisionScreenMode.Off;
    }

    private static bool IsMesh(string node, string mesh) =>
        string.Equals(node, mesh, StringComparison.OrdinalIgnoreCase)
        || (node.StartsWith(mesh, StringComparison.OrdinalIgnoreCase) && node.Length > mesh.Length && !char.IsLetterOrDigit(node[mesh.Length]));

    public static TelevisionFlipbookFrame SampleFlipbook(TelevisionScreenMode mode, double seconds)
    {
        var t = double.IsFinite(seconds) && seconds > 0 ? seconds : 0.0;
        if (mode == TelevisionScreenMode.IndianHead)
            return new TelevisionFlipbookFrame(FinaleMeshName, 0.0f, 0.0f, false);
        if (mode == TelevisionScreenMode.StaticNoise)
            return new TelevisionFlipbookFrame(NoiseMeshName, (float)((t * 0.73) % 1.0), (float)((t * 1.17) % 1.0), true);
        var mesh = mode == TelevisionScreenMode.Commercial ? CommercialMeshName
            : mode == TelevisionScreenMode.NewsAnchor ? NewsAnchorMeshName
            : mode == TelevisionScreenMode.Finale ? FinaleMeshName
            : null;
        if (mesh is null)
            return new TelevisionFlipbookFrame(string.Empty, 0.0f, 0.0f, false);
        var frame = ((int)Math.Floor(t * FlipbookFps)) % FlipbookFrameCount;
        return new TelevisionFlipbookFrame(mesh, frame % FlipbookColumns / (float)FlipbookColumns, frame / FlipbookColumns / (float)FlipbookRows, true);
    }
}
