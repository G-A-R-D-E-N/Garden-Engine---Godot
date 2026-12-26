using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Furniture;

public sealed record IdleMarkerRecordInfo(
    string MarkerKey,
    string BaseFormKey,
    IReadOnlyList<string> IdleKeys,
    float? IdleTimer,
    IdleMarkerFlags Flags,
    int SlotCount,
    IReadOnlyList<string> Keywords)
{
    public bool RunInSequence => (Flags & IdleMarkerFlags.RunInSequence) != 0;

    public bool DoOnce => (Flags & IdleMarkerFlags.DoOnce) != 0;

    public static IdleMarkerRecordInfo? From(IdleMarkerRecord typed, IReadOnlyList<string>? keywords = null) =>
        FurnitureRecordInfoDecoder.FromTypedIdleMarker(typed, keywords);

    public static IdleMarkerRecordInfo? From(IRecordReader reader, string markerKey) =>
        FurnitureRecordInfoDecoder.FromReaderIdleMarker(reader, markerKey);
}

public sealed record FurnitureMarkerSlotInfo(int Index, FurnitureUse Pose, string? Keyword, bool Enabled);

public sealed record FurnitureRecordInfo(
    string FormKey,
    int BenchType,
    bool IsSleepFurniture,
    bool IsPowerArmorFrame,
    FurnitureUse Use,
    IReadOnlyList<FurnitureMarkerSlotInfo> Markers,
    IReadOnlyList<string> Keywords,
    bool NoSitKeyword = false,
    bool IgnoreWorkbenchKeyword = false)
{
    public static FurnitureRecordInfo? From(FurnitureRecord typed, string formKey, IReadOnlyList<string>? keywords = null,
        bool noSitKeyword = false, bool ignoreWorkbenchKeyword = false) =>
        FurnitureRecordInfoDecoder.FromTypedFurniture(typed, formKey, keywords, noSitKeyword, ignoreWorkbenchKeyword);

    public static FurnitureRecordInfo? From(IRecordReader reader, string formKey) =>
        FurnitureRecordInfoDecoder.FromReaderFurniture(reader, formKey);
}

internal static class FurnitureRecordInfoDecoder
{
    public static IdleMarkerRecordInfo FromTypedIdleMarker(IdleMarkerRecord typed, IReadOnlyList<string>? keywords)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var idles = NonZeroKeys(typed.Idles);
        var slots = typed.AnimationCount is > 0 ? typed.AnimationCount.Value : Math.Max(1, idles.Count);
        var key = RecordKey.Format(typed.Record);
        return new IdleMarkerRecordInfo(key, key, idles, PositiveTimer(typed.IdleTimer), typed.FlagSet ?? IdleMarkerFlags.None, slots, keywords ?? []);
    }

    public static IdleMarkerRecordInfo? FromReaderIdleMarker(IRecordReader reader, string markerKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(markerKey)) return null;
        if (reader.IdleMarkerInfoOf(markerKey) is { } typedInfo) return typedInfo;
        if (reader.Signature(markerKey) != "IDLM") return null;
        var idles = FormattedLinks(reader.FormLinks(markerKey, "INAM"));
        var timer = ReadIdleTimer(reader, markerKey);
        var slots = Whole(reader.Scalar(markerKey, "IDLM\\AnimationCount")) is > 0 and { } count ? count : Math.Max(1, idles.Count);
        var flags = (IdleMarkerFlags)(Whole(reader.Scalar(markerKey, "IDLM\\Flags")) ?? 0);
        return new IdleMarkerRecordInfo(markerKey, markerKey, idles, timer, flags, slots, reader.KeywordsOf(markerKey));
    }

    public static FurnitureRecordInfo FromTypedFurniture(FurnitureRecord typed, string formKey, IReadOnlyList<string>? keywords,
        bool noSitKeyword = false, bool ignoreWorkbenchKeyword = false)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var markers = ReadTypedMarkers(typed);
        var bench = typed.BenchType ?? 0;
        var use = ResolveUse(bench, typed.IsSleepFurniture, markers, ignoreWorkbenchKeyword);
        return new FurnitureRecordInfo(formKey, bench, typed.IsSleepFurniture, typed.IsPowerArmor, use, markers, keywords ?? [], noSitKeyword, ignoreWorkbenchKeyword);
    }

    public static FurnitureRecordInfo? FromReaderFurniture(IRecordReader reader, string formKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(formKey)) return null;
        if (reader.FurnitureInfoOf(formKey) is { } typedInfo) return typedInfo;
        if (reader.Signature(formKey) != "FURN") return null;
        var bench = reader.BenchTypeOf(formKey) ?? 0;
        var keywords = reader.KeywordsOf(formKey);
        var noSit = HasNoSitKeyword(reader, keywords);
        var ignoreWorkbench = HasIgnoreWorkbenchKeyword(reader, keywords);
        return new FurnitureRecordInfo(formKey, bench, false, reader.IsPowerArmorFrame(formKey), ResolveUse(bench, false, [], ignoreWorkbench), [], keywords, noSit, ignoreWorkbench);
    }

    internal static bool HasNoSitKeyword(IRecordReader reader, IReadOnlyList<string> keywords) =>
        HasKeywordByEditorId(reader, keywords, "FurnitureNoSitKeyword");

    private static bool HasKeywordByEditorId(IRecordReader reader, IReadOnlyList<string> keywords, string editorId) =>
        reader.FindEditorId(editorId, "KYWD") is { } kw && keywords.Contains(kw, StringComparer.OrdinalIgnoreCase);

    internal static bool HasIgnoreWorkbenchKeyword(IRecordReader reader, IReadOnlyList<string> keywords)
    {
        if (reader.FindEditorId("IgnoreWorkbenchDataKeyword_DO", "DFOB") is { } dfob
            && RecordRows.Link(reader, dfob, "DFOB\\Object") is { } obj)
            return keywords.Contains(obj, StringComparer.OrdinalIgnoreCase);
        return HasKeywordByEditorId(reader, keywords, "FurnitureIgnoreWorkbenchData");
    }

    private static List<string> NonZeroKeys(IReadOnlyList<FormKey> links)
    {
        var list = new List<string>();
        foreach (var link in links)
            if (link.LocalId != 0) list.Add(RecordKey.Format(link));
        return list;
    }

    private static List<string> FormattedLinks(IReadOnlyList<string> links)
    {
        var list = new List<string>();
        foreach (var link in links)
            if (RecordKey.FormatNonZero(link) is { } formatted) list.Add(formatted);
        return list;
    }

    private static float? PositiveTimer(float? timer) =>
        timer is { } value && float.IsFinite(value) && value > 0f ? value : null;

    private static float? ReadIdleTimer(IRecordReader reader, string markerKey)
    {
        return Real(reader.Scalar(markerKey, "IDLM\\IdleTimer")) is > 0f and { } timer ? timer : null;
    }

    private static List<FurnitureMarkerSlotInfo> ReadTypedMarkers(FurnitureRecord typed)
    {
        var markers = new List<FurnitureMarkerSlotInfo>();
        var count = Math.Max(typed.MarkerParams.Count, typed.EntryPoints.Count);
        for (var slot = 0; slot < count; slot++)
        {
            var enabled = SlotEnabled(typed.MarkerFlags, slot);
            var pose = slot < typed.EntryPoints.Count ? PoseOf(typed.EntryPoints[slot].Animation) : FurnitureUse.None;
            var keyword = SlotKeyword(typed, slot);
            markers.Add(new FurnitureMarkerSlotInfo(slot, pose, keyword, enabled));
        }
        return markers;
    }

    private static string? SlotKeyword(FurnitureRecord typed, int slot) =>
        slot < typed.MarkerParams.Count && typed.MarkerParams[slot].Keyword is { LocalId: not 0 } key
            ? RecordKey.Format(key)
            : null;

    private static bool SlotEnabled(uint? mask, int slot) =>
        mask is not { } bits || (slot < 22 && ((bits >> slot) & 1) != 0);

    private static FurnitureUse ResolveUse(int bench, bool sleep, IReadOnlyList<FurnitureMarkerSlotInfo> markers,
        bool ignoreWorkbenchKeyword = false)
    {
        if (bench > 0 && !ignoreWorkbenchKeyword) return FurnitureUse.Workbench;
        if (sleep) return FurnitureUse.Lay;
        return FirstEnabledPose(markers);
    }

    private static FurnitureUse PoseOf(FurnitureAnimType animation) =>
        animation == FurnitureAnimType.Sit ? FurnitureUse.Sit
        : animation == FurnitureAnimType.Lay ? FurnitureUse.Lay
        : animation == FurnitureAnimType.Lean ? FurnitureUse.Lean
        : FurnitureUse.None;

    private static FurnitureUse FirstEnabledPose(IReadOnlyList<FurnitureMarkerSlotInfo> markers)
    {
        foreach (var marker in markers)
            if (marker.Enabled && marker.Pose != FurnitureUse.None)
                return marker.Pose;
        return FurnitureUse.None;
    }

    private static int? Whole(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static float? Real(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : null;
}
