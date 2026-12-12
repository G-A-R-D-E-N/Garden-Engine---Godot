using Godot;
using OpenCommonwealth.Services.Gameplay;

namespace OpenCommonwealth;

internal static class ClutterPhysicsLive
{
    internal static void WakeBumped(CharacterBody3D player)
    {
        if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return;
        double impulse = player.Velocity.LengthSquared();
        for (int i = 0; i < player.GetSlideCollisionCount(); i++)
        {
            var collision = player.GetSlideCollision(i);
            if (collision.GetCollider() is not Node collider) continue;
            if (collider is Node3D holder) WakeHolder(holder, impulse);
        }
    }

    private static void WakeHolder(Node3D holder, double impulse)
    {
        Node? current = holder;
        for (int depth = 0; depth < 4 && GodotObject.IsInstanceValid(current); depth++)
        {
            if (current is Node3D candidate && candidate.HasMeta(ClutterBodies.SpecMeta))
            {
                ClutterBodies.WakeForBump(candidate, impulse);
                return;
            }
            current = current.GetParent();
        }
    }
}
