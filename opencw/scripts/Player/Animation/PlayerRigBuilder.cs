using Godot;
using OpenCommonwealth.Services.Eye;

namespace OpenCommonwealth;

internal static class PlayerRigBuilder
{
    public static Node3D? AttachModel(Node3D body, string characterModelPath, bool forceReload, EyeAppearanceConfig eyeAppearance)
    {
        if (string.IsNullOrWhiteSpace(characterModelPath) || !ResourceLoader.Exists(characterModelPath)) return null;
        var scene = forceReload
            ? ResourceLoader.Load<PackedScene>(characterModelPath, "", ResourceLoader.CacheMode.Replace)
            : GD.Load<PackedScene>(characterModelPath);
        if (scene?.Instantiate() is not Node3D model)
        {
            GD.PushWarning($"[Player] Could not instance character model {characterModelPath}; keeping the capsule.");
            return null;
        }
        model.Name = "Model";
        body.AddChild(model);
        body.GetNodeOrNull<Node3D>("Placeholder")?.QueueFree();
        EyeBehaviorController.Attach(model, 0x504C4159u, eyeAppearance, autoTrackActiveCamera: false);
        return model;
    }

    public static Node3D? AttachArms(Camera3D camera, string firstPersonModelPath)
    {
        if (string.IsNullOrWhiteSpace(firstPersonModelPath) || !ResourceLoader.Exists(firstPersonModelPath)) return null;
        if (GD.Load<PackedScene>(firstPersonModelPath)?.Instantiate() is not Node3D arms)
        {
            GD.PushWarning($"[Player] Could not instance first-person model {firstPersonModelPath}.");
            return null;
        }
        arms.Name = "Arms";
        camera.AddChild(arms);
        return arms;
    }
}
