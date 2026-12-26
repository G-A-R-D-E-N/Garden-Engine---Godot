using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.Assets;

public sealed record HkxEventMarker(float TimeSec, string Text, string TrackName);

public sealed record HkxClipSummary(
    string Name,
    float DurationSec,
    int BoneCount,
    int FrameCount,
    IReadOnlyList<HkxEventMarker> Events,
    IReadOnlyList<string> BoneNames)
{
    public IReadOnlyList<HkxEventMarker> EventsNear(float timeSec, float windowSec = 0.05f) =>
        Events.Where(e => Math.Abs(e.TimeSec - timeSec) <= windowSec).ToList();

    public static HkxClipSummary FromRadicle(string name, HkxAnimation animation, HkxSkeleton? skeleton = null)
    {
        ArgumentNullException.ThrowIfNull(animation);
        var events = animation.AnnotationTracks
            .SelectMany(track => track.Annotations.Select(a => new HkxEventMarker(a.Time, a.Text, track.Name)))
            .OrderBy(e => e.TimeSec)
            .ToList();
        var bones = skeleton?.Bones.Select(b => b.Name).ToArray() ?? [];
        return new HkxClipSummary(
            name,
            animation.Duration,
            bones.Length > 0 ? bones.Length : animation.Tracks.Length,
            animation.FrameCount,
            events,
            bones);
    }
}

public sealed record SwfInspectSummary(
    string Path,
    int FrameCount,
    float FrameRate,
    int TagCount,
    bool ActionScript3,
    IReadOnlyList<string> TimelineSymbols,
    IReadOnlyList<string> ScriptClasses,
    IReadOnlyList<string> FrameLabels)
{
    public static SwfInspectSummary FromRadicle(string path, SwfFile swf)
    {
        ArgumentNullException.ThrowIfNull(swf);
        var symbols = swf.Symbols.Select(s => s.Name).Distinct(StringComparer.Ordinal).ToList();
        var classes = swf.AbcBlocks
            .SelectMany(block => block.Classes.Select(c => c.Name))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var labels = swf.FrameLabels.Select(l => l.Name).Distinct(StringComparer.Ordinal).ToList();

        return new SwfInspectSummary(
            AssetDrawerModel.NormalizePath(path),
            swf.Info.FrameCount,
            swf.Info.FrameRate,
            swf.Info.TagCount,
            swf.Info.ActionScript3,
            symbols,
            classes,
            labels);
    }
}

public enum Ba2ArchiveFormat
{
    General,
    Textures,
}

public sealed record Ba2PackEntry(string VirtualPath, string SourcePath, ulong SizeBytes);

public sealed record Ba2PackValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

public sealed class Ba2PackPlan
{
    public string ArchiveName { get; set; } = string.Empty;
    public Ba2ArchiveFormat Format { get; set; } = Ba2ArchiveFormat.General;
    public bool Compression { get; set; } = true;
    public uint Version { get; set; } = 1;
    public List<Ba2PackEntry> Entries { get; } = [];

    public ulong TotalSizeBytes => Entries.Aggregate(0UL, (sum, e) => sum + e.SizeBytes);

    public void AddEntry(string virtualPath, string sourcePath, ulong sizeBytes)
    {
        Entries.Add(new Ba2PackEntry(AssetDrawerModel.NormalizePath(virtualPath), sourcePath ?? string.Empty, sizeBytes));
    }

    public bool RemoveEntry(string virtualPath)
    {
        string normalized = AssetDrawerModel.NormalizePath(virtualPath);
        int index = Entries.FindIndex(e => string.Equals(e.VirtualPath, normalized, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;
        Entries.RemoveAt(index);
        return true;
    }

    public Ba2PackValidationResult Validate()
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(ArchiveName))
            errors.Add("Archive name is required.");
        else if (!ArchiveName.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase))
            warnings.Add("Archive name should end with '.ba2'.");

        if (Entries.Count == 0)
            errors.Add("Archive must contain at least one entry.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.VirtualPath))
            {
                errors.Add("An entry has an empty virtual path.");
                continue;
            }

            if (!seen.Add(entry.VirtualPath))
                errors.Add($"Duplicate virtual path: '{entry.VirtualPath}'.");

            string ext = Path.GetExtension(entry.VirtualPath).ToLowerInvariant();
            if (Format == Ba2ArchiveFormat.Textures && ext != ".dds")
                errors.Add($"Textures (DX10) archive only accepts .dds files, found '{entry.VirtualPath}'.");

            if (Format == Ba2ArchiveFormat.General && ext == ".dds")
                warnings.Add($"Texture '{entry.VirtualPath}' is packed in a General (GNRL) archive; prefer a Textures (DX10) archive.");
        }

        if (Format == Ba2ArchiveFormat.Textures &&
            !string.IsNullOrWhiteSpace(ArchiveName) &&
            !ArchiveName.Contains("Textures", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Textures archive name should typically include '- Textures.ba2'.");
        }

        return new Ba2PackValidationResult(errors.Count == 0, errors, warnings);
    }
}

public enum AudioFormat
{
    Wav,
    Xwma,
    Fuz,
    Lip,
    Unknown,
}

public sealed record AudioAssetItem(
    string Path,
    AudioFormat Format,
    float DurationSec,
    ulong SizeBytes = 0,
    int SampleRateHz = 44100,
    bool HasLipData = false)
{
    public static AudioFormat DetectFormat(string path)
    {
        string ext = System.IO.Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        if (ext == ".wav") return AudioFormat.Wav;
        if (ext is ".xwm" or ".xwma") return AudioFormat.Xwma;
        if (ext == ".fuz") return AudioFormat.Fuz;
        if (ext == ".lip") return AudioFormat.Lip;
        return AudioFormat.Unknown;
    }
}

/// <summary>
/// Aggregate pure C# model holding HKX animation clips, SWF/AS3 summaries,
/// BA2 packing plans, and audio pipeline items.
/// </summary>
public sealed class MediaPipelineModel
{
    public List<HkxClipSummary> Clips { get; } = [];
    public List<SwfInspectSummary> Interfaces { get; } = [];
    public Ba2PackPlan PackPlan { get; } = new();
    public List<AudioAssetItem> AudioItems { get; } = [];
    public float TimelineCursorSec { get; private set; }

    public void SetTimelineCursor(float seconds, HkxClipSummary? activeClip = null)
    {
        float max = activeClip?.DurationSec ?? float.MaxValue;
        TimelineCursorSec = Math.Clamp(seconds, 0f, Math.Max(0f, max));
    }
}
