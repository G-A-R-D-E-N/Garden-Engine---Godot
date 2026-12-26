using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Eye;

namespace OpenCommonwealth;

internal static class PlayerRigBuilder
{
    public const string ThirdPersonClipPrefix = "meshes/actors/character/animations/h2h/";

    public static string DefaultOutput => AssetCachePaths.Resolve("player/player_male.tscn");
    public static string FemaleOutput => AssetCachePaths.Resolve("player/player_female.tscn");
    public static string FirstPersonOutput => AssetCachePaths.Resolve("player/player_male_1st.tscn");
    public static string FirstPersonClipDir => AssetCachePaths.Resolve("meshes/actors/character/_1stperson/animations/h2h/");
    public static string ThirdPersonClipDir => AssetCachePaths.Resolve(ThirdPersonClipPrefix);

    internal delegate bool TryEnsureRigHandler(string gender, bool prewar, out bool baked);

    internal delegate bool TryEnsureWornRigHandler(string gender, IReadOnlyList<string> armorIds, out string path, out bool baked);

    internal static Func<bool>? CanBakeRigReader { get; set; }
    internal static TryEnsureRigHandler? EnsureRigHandler { get; set; }
    internal static TryEnsureWornRigHandler? EnsureWornRigHandler { get; set; }

    public static string PrewarOutput(string gender) => AssetCachePaths.Resolve($"player/player_{gender}_prewar.tscn");

    public static string KeyedOutput(string key) => AssetCachePaths.Resolve($"player/{key}.tscn");

    internal static bool CanBakeRuntimeRig() => CanBakeRigReader?.Invoke() == true;

    internal static bool EnsureRig(string gender, bool prewar, out bool baked)
    {
        baked = false;
        return EnsureRigHandler is { } ensure && ensure(gender, prewar, out baked);
    }

    internal static bool EnsureWornRig(string gender, IReadOnlyList<string> armorIds, out string path, out bool baked)
    {
        path = "";
        baked = false;
        return EnsureWornRigHandler is { } ensure && ensure(gender, armorIds, out path, out baked);
    }

    public static Node3D? AttachModel(Node3D body, string characterModelPath, bool forceReload, EyeAppearanceConfig eyeAppearance)
    {
        if (string.IsNullOrWhiteSpace(characterModelPath) || !ResourceLoader.Exists(characterModelPath)) return null;
        using var scene = LoadRigScene(characterModelPath, forceReload);
        if (scene?.Instantiate() is not Node3D model)
        {
            GD.PushWarning($"[Player] Could not instance character model {characterModelPath}; keeping the capsule.");
            return null;
        }
        model.Name = "Model";
        OpenCommonwealth.Services.Hkx.NifSkinConverter.HideHairStripsUnderPathTracing(model);
        body.AddChild(model);
        body.GetNodeOrNull<Node3D>("Placeholder")?.QueueFree();
        EyeBehaviorController.Attach(model, 0x504C4159u, eyeAppearance, autoTrackActiveCamera: false);
        ActorIkModifier.Attach(model);
        ActorClothHair.Attach(model);
        NpcStrandHair.Attach(model);
        return model;
    }

    public static Node3D? AttachArms(Camera3D camera, string firstPersonModelPath)
    {
        if (string.IsNullOrWhiteSpace(firstPersonModelPath) || !ResourceLoader.Exists(firstPersonModelPath)) return null;
        using var armsScene = LoadRigScene(firstPersonModelPath, forceReload: false);
        if (armsScene?.Instantiate() is not Node3D arms)
        {
            GD.PushWarning($"[Player] Could not instance first-person model {firstPersonModelPath}.");
            return null;
        }
        arms.Name = "Arms";
        camera.AddChild(arms);
        return arms;
    }

    private static PackedScene? LoadRigScene(string path, bool forceReload)
    {
        if (forceReload)
            return ResourceLoader.Load<PackedScene>(path, "", ResourceLoader.CacheMode.Replace);
        var status = ResourceLoader.LoadThreadedGetStatus(path);
        if (status is ResourceLoader.ThreadLoadStatus.Loaded or ResourceLoader.ThreadLoadStatus.InProgress)
            return ResourceLoader.LoadThreadedGet(path) as PackedScene;
        return GD.Load<PackedScene>(path);
    }
}
