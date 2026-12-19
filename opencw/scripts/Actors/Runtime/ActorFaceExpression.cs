using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class ActorFaceExpression
{
    internal const string ArchetypeMeta = "papyrus_face_archetype";
    internal const string MoodMeta = "papyrus_face_mood";
    internal const string MoodStrengthMeta = "papyrus_face_mood_strength";

    internal static void Reapply(Node3D actor)
    {
        if (!GodotObject.IsInstanceValid(actor)) return;
        Apply(actor, ReadCombined(actor));
    }

    internal static int Apply(Node3D actorNode, string archetypeLabel) =>
        Apply(actorNode, FaceEmotionBlend.FromNames(archetypeLabel, 1f, null, 0f));

    internal static int Apply(Node3D actorNode, FaceEmotionBlend emotion)
    {
        if (!GodotObject.IsInstanceValid(actorNode)) return 0;
        int applied = 0;
        ApplyRecursive(actorNode, emotion, ref applied);
        return applied;
    }

    internal static bool SetMood(Node3D actorNode, int moodIndex, double strength)
    {
        if (!GodotObject.IsInstanceValid(actorNode)) return false;
        var emotion = FaceEmotionBlend.FromNames(MoodName(moodIndex), FaceEmotionBlend.Normalized((float)strength), null, 0f);
        actorNode.SetMeta(MoodMeta, emotion.Emotion.ToString());
        actorNode.SetMeta(MoodStrengthMeta, emotion.Strength);
        return Apply(actorNode, ReadCombined(actorNode)) > 0;
    }

    internal static bool ClearMood(Node3D actorNode)
    {
        if (!GodotObject.IsInstanceValid(actorNode)) return false;
        actorNode.SetMeta(MoodMeta, FaceEmotion.Neutral.ToString());
        actorNode.SetMeta(MoodStrengthMeta, 0f);
        Apply(actorNode, ReadEmotion(actorNode));
        return true;
    }

    internal static FaceEmotionBlend ReadEmotion(Node3D actor)
    {
        using var faceVar = actor.GetMeta(ArchetypeMeta, "");
        return FaceEmotionBlend.FromNames(KeywordLabel(faceVar.AsString()), 1f, null, 0f);
    }

    internal static FaceEmotionBlend ReadCombined(Node3D actor)
    {
        using var moodVar = actor.GetMeta(MoodMeta, "");
        using var strengthVar = actor.GetMeta(MoodStrengthMeta, 0f);
        string mood = moodVar.AsString();
        float strength = mood.Length > 0 ? (float)strengthVar.AsDouble() : 0f;
        var archetype = ReadEmotion(actor);
        return FaceEmotionBlend.FromNames(
            archetype.Emotion.ToString(), archetype.Strength,
            mood.Length > 0 ? mood : null, strength);
    }

    internal static FaceEmotionBlend MoodBlend(int moodIndex, double strength) =>
        FaceEmotionBlend.FromNames(MoodName(moodIndex), FaceEmotionBlend.Normalized((float)strength), null, 0f);

    internal static string MoodName(int index) => index switch
    {
        0 => "Neutral",
        1 => "Angry",
        2 => "Disgust",
        3 => "Fear",
        4 => "Happy",
        5 => "Sad",
        6 => "Surprise",
        _ => "Neutral",
    };

    private static void ApplyRecursive(Node node, FaceEmotionBlend emotion, ref int applied)
    {
        int childCount = node.GetChildCount();
        for (int c = 0; c < childCount; c++)
        {
            var child = node.GetChild(c);
            if (child is MeshInstance3D mesh && mesh.Mesh is ArrayMesh arrayMesh)
                applied += ApplyMesh(mesh, arrayMesh, emotion);
            ApplyRecursive(child, emotion, ref applied);
        }
    }

    private static int ApplyMesh(MeshInstance3D mesh, ArrayMesh arrayMesh, FaceEmotionBlend emotion)
    {
        int applied = 0;
        int count = mesh.GetBlendShapeCount();
        for (int i = 0; i < count; i++)
        {
            string shapeName = arrayMesh.GetBlendShapeName(i).ToString();
            if (!FaceEmotionBlend.MatchesAnyEmotion(shapeName)) continue;
            mesh.SetBlendShapeValue(i, emotion.WeightFor(shapeName));
            applied++;
        }
        return applied;
    }

    internal static string KeywordLabel(string? keyword) =>
        PlayRecordAccess.TryReadRecords(records => ReadKeywordLabel(new RadicleRecordReader(records), keyword), out var label,
            ex => GD.PushWarning($"[ActorPresentation] Keyword lookup failed for {keyword}: {ex.Message}"))
            ? label
            : string.IsNullOrWhiteSpace(keyword) ? "Neutral" : keyword;

    private static string ReadKeywordLabel(RadicleRecordReader reader, string? keyword)
    {
        var label = KeywordLabels.Label(reader, keyword);
        if (reader.FailureCount > 0)
            GD.PushWarning($"[ActorPresentation] Keyword lookup failed for {keyword}: record read error, using {label}");
        return label;
    }
}
