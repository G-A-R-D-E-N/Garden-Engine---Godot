namespace OpenCommonwealth.Services.Offscreen;

public readonly record struct OffscreenStop(float X, float Y, float Z, string Cell, string? Worldspace, bool Jump);

public static class OffscreenTravel
{
    public static double MovementSeconds(double thenHours, double nowHours, double timeScale)
    {
        var hours = (nowHours - thenHours) % 24.0;
        if (hours < 0) hours += 24.0;
        return hours * 3600.0 / timeScale;
    }

    public static bool Within(OffscreenActor actor, OffscreenStop goal, float radius)
    {
        if (!string.Equals(actor.Worldspace ?? actor.Cell, goal.Worldspace ?? goal.Cell, StringComparison.OrdinalIgnoreCase)) return false;
        double dx = goal.X - actor.X, dy = goal.Y - actor.Y, dz = goal.Z - actor.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz) <= Math.Max(1f, radius);
    }

    public static void SetRoute(OffscreenActor actor, IEnumerable<OffscreenStop> stops, string package, float goalRadius)
    {
        actor.Route.Clear();
        actor.Route.AddRange(stops);
        actor.Step = 0;
        actor.RoutedPackage = package;
        actor.GoalRadius = goalRadius;
    }

    // Invariant: a jump stop is a door crossing and costs no distance.
    public static double Advance(OffscreenActor actor, double distance)
    {
        while (actor.Step < actor.Route.Count)
        {
            var stop = actor.Route[actor.Step];
            if (!stop.Jump)
            {
                double dx = stop.X - actor.X, dy = stop.Y - actor.Y, dz = stop.Z - actor.Z;
                var length = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                var needed = actor.Step == actor.Route.Count - 1 ? Math.Max(0.0, length - actor.GoalRadius) : length;
                if (length > 0.0) actor.Yaw = (float)Math.Atan2(-dx, dy);
                if (needed > distance || needed < length)
                {
                    var part = length > 0.0 ? (float)(Math.Min(needed, distance) / length) : 0f;
                    actor.X += (float)dx * part;
                    actor.Y += (float)dy * part;
                    actor.Z += (float)dz * part;
                    if (needed > distance) return 0.0;
                    distance -= needed;
                    actor.Cell = stop.Cell;
                    actor.Worldspace = stop.Worldspace;
                    actor.Step++;
                    continue;
                }
                distance -= length;
            }
            actor.X = stop.X;
            actor.Y = stop.Y;
            actor.Z = stop.Z;
            actor.Cell = stop.Cell;
            actor.Worldspace = stop.Worldspace;
            actor.Step++;
        }
        return distance;
    }
}
