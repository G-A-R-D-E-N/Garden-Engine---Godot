using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public interface IInfoEmotionSource
{
    string? Signature(string id);

    string? Scalar(string id, string path);

    IReadOnlyList<string>? List(string id, string path);
}

public sealed record EmotionPaths(string? EmotionType, string? EmotionValue, string? MoodType, string? MoodValue)
{
    public bool Any => EmotionType is not null || EmotionValue is not null || MoodType is not null || MoodValue is not null;
}

public static class InfoEmotionReader
{
    private const int MaxResponses = 64;

    public static FaceEmotionBlend Read(IInfoEmotionSource source, string infoId, int responseNumber) =>
        Read(source, infoId, responseNumber, static (_, _, _) => null, static (_, _) => null);

    private static FaceEmotionBlend Fallback(EmotionFields fields, int target, FaceEmotionBlend atTarget)
    {
        FaceEmotionBlend best = atTarget;
        float bestStrength = 0f;
        for (int i = 0; i < MaxResponses; i++)
        {
            if (i != target)
            {
                FaceEmotionBlend candidate = fields.At(i);
                float strength = candidate.Strength + candidate.MoodStrength;
                if (strength > bestStrength)
                {
                    best = candidate;
                    bestStrength = strength;
                    if (bestStrength >= 1f) return best;
                }
            }
            if (!fields.HasMore(i)) break;
        }
        return best;
    }

    public static FaceEmotionBlend Read(IInfoEmotionSource source, string infoId, int responseNumber,
        Func<string, string, int, string?> indexedScalar, Func<string, string, IReadOnlyList<string>?> listOf)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(indexedScalar);
        ArgumentNullException.ThrowIfNull(listOf);
        var fields = new EmotionFields(source, infoId, indexedScalar, listOf);
        int target = responseNumber > 0 ? responseNumber - 1 : 0;
        FaceEmotionBlend atTarget = fields.At(target);
        if (atTarget.Strength + atTarget.MoodStrength > 0f) return atTarget;
        return Fallback(fields, target, atTarget);
    }

    public static EmotionPaths DiscoverPaths()
    {
        string? emotionType = null;
        string? emotionValue = null;
        string? moodType = null;
        string? moodValue = null;
        foreach (var entry in RecordFieldSchemaEx.For("INFO"))
        {
            string path = entry.Path;
            if (emotionType is null && (path.Contains("EmotionType", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("\\Emotion", StringComparison.OrdinalIgnoreCase))) emotionType = path;
            if (emotionValue is null && path.Contains("EmotionValue", StringComparison.OrdinalIgnoreCase)) emotionValue = path;
            if (moodType is null && path.Contains("MoodType", StringComparison.OrdinalIgnoreCase)) moodType = path;
            if (moodValue is null && path.Contains("MoodValue", StringComparison.OrdinalIgnoreCase)) moodValue = path;
        }
        return new EmotionPaths(emotionType, emotionValue, moodType, moodValue);
    }

    public static FaceEmotionBlend FromValues(string? emotionType, string? emotionValue, string? moodType, string? moodValue)
    {
        var resolvedEmotion = ResolveSchemaName("EmotionType", emotionType);
        var resolvedMood = ResolveSchemaName("MoodType", moodType);
        float emotionStrength = emotionValue is null && FaceEmotionBlend.Parse(resolvedEmotion) != FaceEmotion.Neutral
            ? 1f
            : Number(emotionValue);
        float moodStrength = moodValue is null && FaceEmotionBlend.Parse(resolvedMood) != FaceEmotion.Neutral
            ? 1f
            : Number(moodValue);
        return FaceEmotionBlend.FromNames(resolvedEmotion, emotionStrength, resolvedMood, moodStrength);
    }

    public static string? ResolveSchemaName(string pathPart, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (Enum.TryParse<FaceEmotion>(text.Trim(), true, out _)) return text;
        string? path = DiscoverPaths().EmotionType;
        if (pathPart.Equals("MoodType", StringComparison.OrdinalIgnoreCase)) path = DiscoverPaths().MoodType;
        if (path is null) return text;
        var rows = RecordFieldSchemaEx.Values("INFO", path);
        if (rows is null) return text;
        foreach (var row in rows)
        {
            string value = Convert.ToString(row.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            if (string.Equals(value.Trim(), text.Trim(), StringComparison.OrdinalIgnoreCase)) return row.Name;
        }
        return text;
    }

    private static float Number(string? text) =>
        text is not null && float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : 0f;

    private sealed class EmotionFields
    {
        private readonly IInfoEmotionSource _source;
        private readonly string _id;
        private readonly EmotionPaths _paths;
        private readonly Func<string, string, int, string?> _indexedScalar;
        private readonly Func<string, string, IReadOnlyList<string>?> _listOf;

        public EmotionFields(IInfoEmotionSource source, string id, Func<string, string, int, string?> indexedScalar, Func<string, string, IReadOnlyList<string>?> listOf)
        {
            _source = source;
            _id = id;
            _paths = DiscoverPaths();
            _indexedScalar = indexedScalar;
            _listOf = listOf;
        }

        public FaceEmotionBlend At(int index)
        {
            string? emotionType = Field(_paths.EmotionType, index);
            string? emotionValue = Field(_paths.EmotionValue, index);
            string? moodType = Field(_paths.MoodType, index);
            string? moodValue = Field(_paths.MoodValue, index);
            return FromValues(
                ResolveSchemaName("EmotionType", emotionType),
                emotionValue,
                ResolveSchemaName("MoodType", moodType),
                moodValue);
        }

        public bool HasMore(int index)
        {
            if (_listOf(_id, _paths.EmotionType ?? _paths.MoodType ?? string.Empty) is { } list && list.Count > index + 1) return true;
            foreach (string? path in new string?[] { _paths.EmotionType, _paths.EmotionValue, _paths.MoodType, _paths.MoodValue })
            {
                if (path is not null && _indexedScalar(_id, path, index + 1) is not null) return true;
                if (path is not null && _listOf(_id, path) is { } values && values.Count > index + 1) return true;
            }
            return false;
        }

        private string? Field(string? path, int index)
        {
            if (path is null) return null;
            var list = _listOf(_id, path);
            if (list is not null) return index < list.Count ? list[index] : null;
            string? indexed = _indexedScalar(_id, path, index);
            if (indexed is not null) return indexed;
            return index == 0 ? _source.Scalar(_id, path) : null;
        }
    }
}
