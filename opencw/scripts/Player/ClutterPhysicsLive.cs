using Godot;
using OpenCommonwealth.Services.Gameplay;

namespace OpenCommonwealth;

internal static class ClutterPhysicsLive
{
    internal static void WakeBumped(CharacterBody3D player, Vector3 approach)
    {
        if (!GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return;
        for (int i = 0; i < player.GetSlideCollisionCount(); i++)
        {
            var collision = player.GetSlideCollision(i);
            if (collision.GetCollider() is not Node collider) continue;
            if (collider is Node3D holder) WakeHolder(holder, approach, -collision.GetNormal());
        }
    }

    private static void WakeHolder(Node3D holder, Vector3 approach, Vector3 into)
    {
        Node? current = holder;
        for (int depth = 0; depth < 4 && GodotObject.IsInstanceValid(current); depth++)
        {
            if (current is Node3D candidate && candidate.HasMeta(ClutterBodies.SpecMeta))
            {
                if (ClutterBodies.WakeForBump(candidate, approach.LengthSquared()))
                    Push(candidate, approach.Dot(into), into);
                return;
            }
            current = current.GetParent();
        }
    }

    private static void Push(Node3D holder, double speed, Vector3 into)
    {
        if (speed <= 0f || ClutterBodies.FindRigid(holder) is not { } rigid) return;
        var missing = speed - rigid.LinearVelocity.Dot(into);
        if (missing > 0f) rigid.LinearVelocity += into * missing;
    }
}
