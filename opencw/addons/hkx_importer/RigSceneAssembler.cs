#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Core.Hkx;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.Addons.HkxImporter;

internal static class RigSceneAssembler
{
    internal const string CharacterAssetsDir = "meshes/actors/character/characterassets";

    internal static readonly (string Name, string Body, string Hands, string Scene)[] PlayerGenders =
    {
        ("Male", $"{CharacterAssetsDir}/malebody.nif", $"{CharacterAssetsDir}/malehands.nif", "player/test_player_male.tscn"),
        ("Female", $"{CharacterAssetsDir}/femalebody.nif", $"{CharacterAssetsDir}/femalehands.nif", "player/test_player_female.tscn"),
    };

    internal const string AssetsSubfolder = "characterassets";
    internal const string HumanoidActorFolder = "character";

    internal static bool IsHumanoidActorFolder(string folder) =>
        string.Equals(folder, HumanoidActorFolder, StringComparison.OrdinalIgnoreCase);

    internal static bool IsAssetsSubfolder(string folder) =>
        string.Equals(folder, AssetsSubfolder, StringComparison.OrdinalIgnoreCase);

    private sealed record SceneAssembly(string RootName, string SkeletonResPath, string ScenePath, string BodyOutDirRes,
        IReadOnlyList<string> NifPaths, string DataDir, Dictionary<string, AnimationLibrary> AnimLibs, string BehaviorPath);
    internal static void AssembleActorScenes(string actor, EditorHkxPipeline.HkxSkeleton plainSkel, IReadOnlyList<(string extractedPath, string entryPath)> meshPairs,
        string behaviorPath, Dictionary<string, AnimationLibrary> animLibs, string dataDir, RigBuildReport report, Action<string> log)
    {
        string skeletonResPath = EditorAssetCache.Resolve($"meshes/actors/{actor}/{AssetsSubfolder}/skeleton.tscn");
        string bodyOutDirRes = EditorAssetCache.Resolve($"meshes/actors/{actor}/{AssetsSubfolder}");
        try
        {
            SaveRigSkeleton(plainSkel, skeletonResPath);
            log($"  Saved skeleton to: {skeletonResPath}");
        }
        catch (Exception ex)
        {
            report.Problem($"{actor}: skeleton scene was not saved: {ex.Message}");
            log($"[color=#ff7777]  Skeleton scene failed for '{actor}': {ex.Message}[/color]");
            return;
        }
        if (IsHumanoidActorFolder(actor))
        {
            foreach (var gender in PlayerGenders)
            {
                var nifs = meshPairs
                    .Where(p => p.entryPath.Equals(gender.Body, StringComparison.OrdinalIgnoreCase) || p.entryPath.Equals(gender.Hands, StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.extractedPath)
                    .ToList();
                BuildScene(new SceneAssembly($"TestPlayer_{gender.Name}", skeletonResPath, EditorAssetCache.Resolve(gender.Scene), bodyOutDirRes,
                    nifs, dataDir, animLibs, behaviorPath), report, log);
            }
            return;
        }
        BuildScene(new SceneAssembly($"Test_{actor}", skeletonResPath, EditorAssetCache.Resolve($"player/test_{actor}.tscn"), bodyOutDirRes,
            meshPairs.Select(p => p.extractedPath).ToList(), dataDir, animLibs, behaviorPath), report, log);
    }

    private static void BuildScene(SceneAssembly plan, RigBuildReport report, Action<string> log)
    {
        if (plan.NifPaths.Count == 0)
        {
            report.Problem($"{plan.RootName}: no body mesh was extracted, scene built without one");
            log($"[color=#ff7777]  {plan.RootName}: no body mesh was extracted, scene built without one.[/color]");
        }
        try
        {
            AssembleScene(plan, report);
            report.ItemBuilt();
            log($"  [color=#a8e6a3]Saved scene to: {plan.ScenePath}[/color]");
        }
        catch (Exception ex)
        {
            report.Problem($"{plan.RootName}: assembly failed: {ex.Message}");
            log($"[color=#ff7777]  Assembly failed for '{plan.RootName}': {ex.Message}[/color]");
        }
    }

    private static void AssembleScene(SceneAssembly plan, RigBuildReport report)
    {
        using var skeletonScene = ResourceLoader.Load<PackedScene>(plan.SkeletonResPath, "", ResourceLoader.CacheMode.Replace)
            ?? throw new IOException($"Skeleton scene {plan.SkeletonResPath} could not be loaded");
        var rootNode = new Node3D { Name = plan.RootName };
        try
        {
            var skelInstance = skeletonScene.Instantiate<Skeleton3D>();
            rootNode.AddChild(skelInstance);
            skelInstance.Owner = rootNode;
            string bodyOutDirAbs = ProjectSettings.GlobalizePath(plan.BodyOutDirRes);
            foreach (string nifPath in plan.NifPaths)
            {
                var meshes = EditorHkxPipeline.ConvertNif(nifPath, plan.BodyOutDirRes, bodyOutDirAbs, withSkin: true, dataRoot: plan.DataDir, audit: true);
                if (meshes.Count == 0) report.Problem($"{plan.RootName}: {Path.GetFileName(nifPath)} produced no meshes");
                foreach (var mInst in meshes)
                {
                    if (mInst.Skin != null)
                    {
                        skelInstance.AddChild(mInst);
                        mInst.Owner = rootNode;
                        mInst.Skeleton = new NodePath("..");
                    }
                    else
                    {
                        rootNode.AddChild(mInst);
                        mInst.Owner = rootNode;
                    }
                }
            }
            var animPlayer = new AnimationPlayer { Name = "AnimationPlayer" };
            rootNode.AddChild(animPlayer);
            animPlayer.Owner = rootNode;
            foreach (var pair in plan.AnimLibs)
            {
                Error libError = animPlayer.AddAnimationLibrary(pair.Key, pair.Value);
                if (libError != Error.Ok) report.Problem($"{plan.RootName}: animation library '{pair.Key}' was not added ({libError})");
            }
            animPlayer.RootMotionTrack = new NodePath("Skeleton3D:Root");
            if (!string.IsNullOrEmpty(plan.BehaviorPath) && File.Exists(plan.BehaviorPath))
            {
                var (parsed, animTree, missingClips) = EditorHkxPipeline.BuildBehaviourTree(plan.BehaviorPath, animPlayer);
                if (parsed)
                {
                    if (missingClips > 0)
                        report.Problem($"{plan.RootName}: {missingClips} behavior clip(s) name an animation that was not converted into the scene");
                    if (animTree != null)
                    {
                        rootNode.AddChild(animTree);
                        animTree.Owner = rootNode;
                    }
                    else
                    {
                        report.Problem($"{plan.RootName}: the behavior graph produced no animation tree");
                    }
                }
                else
                {
                    report.Problem($"{plan.RootName}: the behavior file could not be parsed, scene built without an animation tree");
                }
            }
            else if (!string.IsNullOrEmpty(plan.BehaviorPath))
            {
                report.Problem($"{plan.RootName}: the extracted behavior file {plan.BehaviorPath} is missing, scene built without an animation tree");
            }
            using var packed = new PackedScene();
            Error packError = packed.Pack(rootNode);
            if (packError != Error.Ok) throw new IOException($"Failed to pack {plan.ScenePath}: {packError}");
            EditorHkxPipeline.SaveResource(packed, plan.ScenePath);
        }
        finally
        {
            rootNode.Free();
        }
    }

    private static void SaveRigSkeleton(EditorHkxPipeline.HkxSkeleton plainSkel, string skeletonResPath)
    {
        var skeletonNode = EditorHkxPipeline.BuildSkeleton(plainSkel);
        try
        {
            using var scene = new PackedScene();
            Error packError = scene.Pack(skeletonNode);
            if (packError != Error.Ok) throw new IOException($"Failed to pack skeleton scene {skeletonResPath}: {packError}");
            EditorHkxPipeline.SaveResource(scene, skeletonResPath);
        }
        finally
        {
            skeletonNode.Free();
        }
    }
}
#endif
