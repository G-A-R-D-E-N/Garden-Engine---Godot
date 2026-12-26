using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Dialogue;

public enum FaceEmotion
{
    Neutral,
    Happy,
    Sad,
    Angry,
    Fear,
    Disgust,
    Surprise,
}

public sealed record FaceEmotionBlend
{
    private static readonly Dictionary<FaceEmotion, string[]> MorphTokens = new()
    {
        [FaceEmotion.Happy] = ["Smile", "LipCornerPuller", "CheekRaiser"],
        [FaceEmotion.Sad] = ["LipCornerDepressor", "BrowDown", "Frown"],
        [FaceEmotion.Angry] = ["BrowDown", "Squint", "UpperLipRaiser", "Frown"],
        [FaceEmotion.Fear] = ["BrowUp", "EyeWide", "LipStretcher"],
        [FaceEmotion.Disgust] = ["NoseWrinkl", "NoseScrunch", "UpperLipRaiser", "LipCornerDepressor"],
        [FaceEmotion.Surprise] = ["BrowUp", "EyeWide"],
    };

    private static readonly (FaceEmotion Emotion, string[] Aliases)[] ParseGroups =
    [
        (FaceEmotion.Disgust, ["Disgust"]),
        (FaceEmotion.Surprise, ["Surpris", "Awed", "Zoom", "Question"]),
        (FaceEmotion.Angry, ["Angr", "Anger", "Irritat", "Stern"]),
        (FaceEmotion.Fear, ["Fear", "Afraid", "Nervous", "Worried", "Concern"]),
        (FaceEmotion.Sad, ["Sad", "Depress", "Somber"]),
        (FaceEmotion.Happy, ["Happ", "Amus", "Grateful", "Friendly", "Impress"]),
    ];

    public FaceEmotionBlend(FaceEmotion emotion, float strength, FaceEmotion mood, float moodStrength)
    {
        Emotion = emotion;
        Strength = strength;
        Mood = mood;
        MoodStrength = moodStrength;
    }

    public static readonly FaceEmotionBlend None = new(FaceEmotion.Neutral, 0f, FaceEmotion.Neutral, 0f);

    public FaceEmotion Emotion { get; init; }

    public float Strength { get; init; }

    public FaceEmotion Mood { get; init; }

    public float MoodStrength { get; init; }

    public void Deconstruct(out FaceEmotion emotion, out float strength, out FaceEmotion mood, out float moodStrength)
    {
        emotion = Emotion;
        strength = Strength;
        mood = Mood;
        moodStrength = MoodStrength;
    }

    public static FaceEmotionBlend FromNames(string? emotionName, float emotionValue, string? moodName, float moodValue) =>
        new(Parse(emotionName), Normalized(emotionValue), Parse(moodName), Normalized(moodValue));

    public static FaceEmotion Parse(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return FaceEmotion.Neutral;
        foreach (var (emotion, aliases) in ParseGroups)
        {
            foreach (string alias in aliases)
            {
                if (Contains(name, alias)) return emotion;
            }
        }
        return FaceEmotion.Neutral;
    }

    public static float Normalized(float value) =>
        float.IsFinite(value) && value > 0f ? Math.Clamp(value > 1f ? value / 100f : value, 0f, 1f) : 0f;

    public static IReadOnlyList<string> TokensFor(FaceEmotion emotion) =>
        MorphTokens.TryGetValue(emotion, out var tokens) ? tokens : [];

    public static bool Matches(string? morphName, FaceEmotion emotion) =>
        !string.IsNullOrEmpty(morphName) && TokensFor(emotion).Any(token => morphName.Contains(token, StringComparison.OrdinalIgnoreCase));

    public static bool MatchesAnyEmotion(string? morphName) =>
        Enum.GetValues<FaceEmotion>().Any(emotion => Matches(morphName, emotion));

    public float WeightFor(string? morphName)
    {
        float weight = 0f;
        if (Matches(morphName, Emotion) && float.IsFinite(Strength) && Strength > 0f) weight += Strength;
        if (Matches(morphName, Mood) && float.IsFinite(MoodStrength) && MoodStrength > 0f) weight += MoodStrength;
        return float.IsFinite(weight) ? Math.Clamp(weight, 0f, 1f) : 0f;
    }

    public int ApplyTo(IReadOnlyList<string> morphs, Span<float> weights)
    {
        ArgumentNullException.ThrowIfNull(morphs);
        int applied = 0;
        int count = Math.Min(morphs.Count, weights.Length);
        for (int i = 0; i < count; i++)
        {
            float add = WeightFor(morphs[i]);
            if (add <= 0f) continue;
            float current = float.IsFinite(weights[i]) ? weights[i] : 0f;
            weights[i] = Math.Clamp(current + add, 0f, 1f);
            applied++;
        }
        return applied;
    }

    private static bool Contains(string name, string token) => name.Contains(token, StringComparison.OrdinalIgnoreCase);
}
