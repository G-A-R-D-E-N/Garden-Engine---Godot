using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class ActorFaceExpression
{
    internal const string ArchetypeMeta = "papyrus_face_archetype";

    internal static void Reapply(Node3D actor)
    {
        if (!GodotObject.IsInstanceValid(actor)) return;
        using var meta = actor.GetMeta(ArchetypeMeta, "");
        if (meta.AsString() is { Length: > 0 } face)
            Apply(actor, KeywordLabel(face));
    }

    internal static int Apply(Node3D actorNode, string archetypeLabel)
    {
        if (!GodotObject.IsInstanceValid(actorNode)) return 0;
        var weights = FaceArchetypeMorphs.Weights(archetypeLabel);
        int applied = 0;
        ApplyRecursive(actorNode, weights, ref applied);
        return applied;
    }

    private static void ApplyRecursive(Node node, IReadOnlyList<(string Token, float Weight)> weights, ref int applied)
    {
        int childCount = node.GetChildCount();
        for (int c = 0; c < childCount; c++)
        {
            var child = node.GetChild(c);
            if (child is MeshInstance3D mesh && mesh.Mesh is ArrayMesh arrayMesh)
            {
                int count = mesh.GetBlendShapeCount();
                for (int i = 0; i < count; i++)
                {
                    if (FaceArchetypeMorphs.ShapeWeight(arrayMesh.GetBlendShapeName(i).ToString(), weights) is not { } weight)
                        continue;
                    mesh.SetBlendShapeValue(i, weight);
                    applied++;
                }
            }
            ApplyRecursive(child, weights, ref applied);
        }
    }

    internal static string KeywordLabel(string? keyword) =>
        PlayRecordAccess.TryReadRecords(records => KeywordLabels.Label(new RadicleRecordReader(records), keyword), out var label,
            ex => GD.PushWarning($"[ActorPresentation] Keyword lookup failed for {keyword}: {ex.Message}"))
            ? label
            : string.IsNullOrWhiteSpace(keyword) ? "Neutral" : keyword;
}
