using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

public partial class DoorToggle : Node
{
    private const string LayerMeta = "door_collision_layer";

    private const string HiddenMeta = "door_hidden_by_toggle";

    public const string OpenMeta = "fo4_door_open";
    public const string FormKeyMeta = "fo4_form_key";

    public static bool SwingEnabled
    {
        get => DoorSwingPlayer.PlaybackEnabled;
        set
        {
            DoorSwingPlayer.PlaybackEnabled = value;
            DoorVisual.SwingReplacesPlaceholder = value;
        }
    }

    public void Activate(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference) || !reference.IsInGroup("doors") || reference.IsInGroup("teleport_doors")) return;
        if (reference.HasMeta(OpenMeta))
        {
            using var openMeta = reference.GetMeta(OpenMeta);
            if (openMeta.AsBool() != IsOpen(reference)) Toggle(reference);
        }
        else if (DoorVisual.TogglesWithoutRecords(GameLoader.HasLoadOrder, UiRecordSources.Current() != null)) Toggle(reference);
    }

    public static bool IsOpen(Node3D door) => GodotObject.IsInstanceValid(door) && !door.Visible;

    public static void Apply(Node3D door, bool open)
    {
        if (!GodotObject.IsInstanceValid(door)) return;
        bool teleport = door.IsInGroup("teleport_doors");
        if (!teleport) NavDoorCarve.CarveDoor(door, NavDoorCarve.ShouldCarve(door, open));
        if (DoorVisual.ShouldToggle(teleport, open, door.Visible, door.HasMeta(HiddenMeta))) Toggle(door);
    }

    public static void Toggle(Node3D door)
    {
        if (!GodotObject.IsInstanceValid(door)) return;
        bool open = door.Visible;
        door.Visible = !open;
        if (open) door.SetMeta(HiddenMeta, true);
        else door.RemoveMeta(HiddenMeta);
        if (door is CollisionObject3D root) SetLayer(root, open);
        SetColliderLayersRecursive(door, open);
        if (!door.IsInGroup("teleport_doors")) NavDoorCarve.CarveDoor(door, NavDoorCarve.ShouldCarve(door, open));
    }

    private static void SetColliderLayersRecursive(Node node, bool open)
    {
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is CollisionObject3D collider) SetLayer(collider, open);
            SetColliderLayersRecursive(child, open);
        }
    }

    private static void SetLayer(CollisionObject3D collider, bool open)
    {
        if (!GodotObject.IsInstanceValid(collider)) return;
        if (open)
        {
            collider.SetMeta(LayerMeta, collider.CollisionLayer);
            if (collider.CollisionLayer != 0) collider.CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.OpenDoor);
        }
        else if (collider.HasMeta(LayerMeta))
        {
            using var layerMeta = collider.GetMeta(LayerMeta);
            collider.CollisionLayer = layerMeta.AsUInt32();
        }
    }
}
