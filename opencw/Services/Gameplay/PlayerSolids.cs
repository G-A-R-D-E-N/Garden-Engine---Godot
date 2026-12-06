using Godot;

namespace OpenCommonwealth.Services.Physics;

public static class PlayerSolids
{
    private static readonly StringName SourceMeta = WalkThrough.SourceMeta;
    private static readonly StringName WalkMeta = WalkThrough.WalkMeta;
    private static readonly StringName FormKeyMeta = WalkThrough.FormKeyMeta;
    public static WalkThrough.List List { get; } = WalkThrough.LoadShippedList();

    public static int Apply(Node root) => Apply(root, List);

    public static int Apply(Node root, WalkThrough.List list) => list.IsEmpty ? 0 : Walk(root, list, null);

    private static int Walk(Node node, WalkThrough.List list, string? parentFormKey)
    {
        int moved = 0;
        foreach (var child in node.GetChildren())
        {
            if (child is not Node3D item) continue;
            var scene = item.SceneFilePath;
            if (scene.Length == 0) moved += Walk(item, list, FormKey(item) ?? parentFormKey);
            else if (Move(item, scene, list, parentFormKey)) moved++;
        }
        return moved;
    }

    internal static bool Move(Node3D model, string scene, WalkThrough.List list, string? parentFormKey)
    {
        if (model.GetMeta(SourceMeta, "").AsString() != WalkThrough.RenderNone || model.HasMeta(WalkMeta)) return false;
        var body = model.GetNodeOrNull<StaticBody3D>(WalkThrough.BodyName);
        if (!WalkThrough.Decide(WalkThrough.RenderNone, body != null, WalkThrough.ModelKey(scene), FormKey(model), parentFormKey, list)) return false;
        body!.CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.WalkThrough);
        body.CollisionMask = 0;
        model.SetMeta(WalkMeta, true);
        return true;
    }

    internal static string? FormKey(Node node) => node.HasMeta(FormKeyMeta) ? node.GetMeta(FormKeyMeta).AsString() : null;
}
