using Godot;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Physics;

public static class PlayerSolids
{
    private static readonly StringName SourceMeta = WalkThrough.SourceMeta;
    private static readonly StringName WalkMeta = WalkThrough.WalkMeta;
    private static readonly StringName FormKeyMeta = WalkThrough.FormKeyMeta;
    public static WalkThrough.List List { get; } = WalkThrough.LoadShippedList();

    public static int Apply(Node root) => Apply(root, List);

    public static int Apply(Node root, WalkThrough.List list) => list.IsEmpty ? 0 : Walk(root, list, null);

    public static int ApplyClutter(Node root, IRecordReader? reader = null) => ClutterBodies.Promote(root, reader);

    public static int ApplyAll(Node root, WalkThrough.List list, IRecordReader? reader = null)
    {
        int moved = list.IsEmpty ? 0 : Walk(root, list, null);
        return moved + ClutterBodies.Promote(root, reader);
    }

    private static int Walk(Node node, WalkThrough.List list, string? parentFormKey)
    {
        if (!GodotObject.IsInstanceValid(node)) return 0;
        int moved = 0;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child) || child is not Node3D item) continue;
            var scene = item.SceneFilePath;
            if (scene.Length == 0) moved += Walk(item, list, FormKey(item) ?? parentFormKey);
            else if (Move(item, scene, list, parentFormKey)) moved++;
        }
        return moved;
    }

    internal static bool Move(Node3D model, string scene, WalkThrough.List list, string? parentFormKey)
    {
        if (!model.HasMeta(SourceMeta) || model.HasMeta(WalkMeta)) return false;
        string source;
        using (var sourceVar = model.GetMeta(SourceMeta))
            source = sourceVar.AsString();
        if (source != WalkThrough.RenderNone) return false;
        var body = model.GetNodeOrNull<StaticBody3D>(WalkThrough.BodyName);
        if (!WalkThrough.Decide(WalkThrough.RenderNone, body != null, WalkThrough.ModelKey(scene), FormKey(model), parentFormKey, list)) return false;
        body!.CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.WalkThrough);
        body.CollisionMask = 0;
        model.SetMeta(WalkMeta, true);
        return true;
    }

    internal static string? FormKey(Node node)
    {
        if (!node.HasMeta(FormKeyMeta)) return null;
        using var meta = node.GetMeta(FormKeyMeta);
        return meta.AsString();
    }
}
