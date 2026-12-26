using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Effects;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

/// <summary>
/// Applies resting <c>NiVisController</c> visibility from archive NIF sequences to
/// placed scene instances so sequence-driven helper geometry (such as shaft sky domes)
/// starts in its resting hidden state while remaining present for sequence playback.
/// </summary>
internal static class NifVisibilityRestStateApplier
{
    private const int MaxHiddenPerModel = 64;
    private static int _cacheSession = int.MinValue;
    private static readonly ConcurrentDictionary<string, IReadOnlyList<string>> HiddenByModel = new(StringComparer.Ordinal);
    private static ShaderMaterial? _hiddenSurface;

    private static ShaderMaterial HiddenSurface => _hiddenSurface ??= new ShaderMaterial
    {
        Shader = new Shader
        {
            Code = "shader_type spatial;\nrender_mode unshaded, cull_disabled, shadows_disabled;\nvoid vertex() {\n\tPOSITION = vec4(0.0, 0.0, 2.0, 1.0);\n}\nvoid fragment() {\n\tdiscard;\n}\n",
        },
    };

    public static int Apply(Node root)
    {
        if (!GameLoader.HasLoadOrder || !GodotObject.IsInstanceValid(root))
            return 0;

        int session = GameLoader.SessionId;
        if (session != _cacheSession)
        {
            _cacheSession = session;
            HiddenByModel.Clear();
        }

        int hiddenCount = 0;
        Visit(root, ref hiddenCount);
        return hiddenCount;
    }

    private static void Visit(Node node, ref int hiddenCount)
    {
        if (node is CollisionShape3D or Light3D or AudioStreamPlayer3D or MultiMeshInstance3D or OccluderInstance3D or ReflectionProbe or NavigationRegion3D)
            return;

        if (node is Node3D node3D && NifVisibilityRestState.IsModelScenePath(node3D.SceneFilePath))
        {
            var hiddenNames = HiddenNamesForScene(node3D.SceneFilePath);
            if (hiddenNames.Count > 0)
            {
                int applied = HideMatchingDescendants(node3D, hiddenNames);
                if (applied > 0)
                    GD.Print($"[NifVisRest] hid {applied} node/surface(s) on {node3D.Name} ({FxBinder.ModelKey(node3D.SceneFilePath)})");
                hiddenCount += applied;
            }
            return;
        }

        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            Visit(node.GetChild(i), ref hiddenCount);
    }

    private static IReadOnlyList<string> HiddenNamesForScene(string scenePath)
    {
        string key = FxBinder.ModelKey(scenePath);
        int swap = key.LastIndexOf(FxBinder.SwapMark, StringComparison.Ordinal);
        if (swap > key.LastIndexOf('/'))
            key = key[..swap];
        if (key.Length == 0)
            return Array.Empty<string>();

        if (HiddenByModel.TryGetValue(key, out var cached))
            return cached;

        IReadOnlyList<string> computed = Array.Empty<string>();
        try
        {
            if (NifAnimationClipSource.ReadMesh($"meshes/{key}.nif") is { Length: > 0 } bytes)
            {
                var found = NifVisibilityRestState.HiddenAtRestNodeNames(bytes);
                if (found.Count > 0 && found.Count <= MaxHiddenPerModel)
                {
                    computed = found;
                    GD.Print($"[NifVisRest] {key}: hiding [{string.Join(", ", found)}] at rest");
                }
            }
        }
        catch (Exception ex)
        {
            DebugLog.Exception($"NifVisRest:{key}", ex);
        }
        return HiddenByModel[key] = computed;
    }

    private static int HideMatchingDescendants(Node3D instanceRoot, IReadOnlyList<string> hiddenNames)
    {
        int hiddenCount = 0;
        if (instanceRoot is MeshInstance3D rootMesh)
            HideMatchingSurfaces(rootMesh, hiddenNames, ref hiddenCount);
        for (int i = 0, count = instanceRoot.GetChildCount(); i < count; i++)
            HideRecursive(instanceRoot.GetChild(i), hiddenNames, ref hiddenCount);
        return hiddenCount;
    }

    private static void HideRecursive(Node node, IReadOnlyList<string> hiddenNames, ref int hiddenCount)
    {
        if (node is Node3D { Visible: true } spatial && MatchesHiddenName(spatial.Name.ToString(), hiddenNames))
        {
            spatial.Visible = false;
            hiddenCount++;
            return;
        }
        if (node is MeshInstance3D meshInstance)
            HideMatchingSurfaces(meshInstance, hiddenNames, ref hiddenCount);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            HideRecursive(node.GetChild(i), hiddenNames, ref hiddenCount);
    }

    private static void HideMatchingSurfaces(MeshInstance3D meshInstance, IReadOnlyList<string> hiddenNames, ref int hiddenCount)
    {
        if (meshInstance.Mesh is not ArrayMesh arrayMesh)
            return;
        for (int s = 0, surfaceCount = arrayMesh.GetSurfaceCount(); s < surfaceCount; s++)
        {
            string surfaceName = arrayMesh.SurfaceGetName(s);
            if (surfaceName.Length == 0 || !MatchesHiddenName(surfaceName, hiddenNames))
                continue;
            if (ReferenceEquals(meshInstance.GetSurfaceOverrideMaterial(s), HiddenSurface))
                continue;
            meshInstance.SetSurfaceOverrideMaterial(s, HiddenSurface);
            hiddenCount++;
        }
    }

    private static bool MatchesHiddenName(string nodeName, IReadOnlyList<string> hiddenNames)
    {
        for (int i = 0; i < hiddenNames.Count; i++)
        {
            string target = hiddenNames[i];
            if (string.Equals(nodeName, target, StringComparison.OrdinalIgnoreCase))
                return true;
            if (nodeName.Length > target.Length
                && nodeName[target.Length] == ':'
                && nodeName.StartsWith(target, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
