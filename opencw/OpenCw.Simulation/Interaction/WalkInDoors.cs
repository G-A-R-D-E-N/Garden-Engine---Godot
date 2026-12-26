using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Interaction;

public sealed class WalkInDoors
{
    public const float Radius = 192f, Top = 192f, Below = 128f, TeleportStep = 256f;

    private readonly HashSet<ulong> _armed = [];
    private Vector3? _last;

    public ulong? Step(Vector3 feet, IReadOnlyList<(ulong Id, Vector3 At)> doors)
    {
        if (!IsFinite(feet)) return null;
        BeginStep(feet);
        ulong? entered = null;
        for (int i = 0; i < doors.Count; i++)
        {
            var (id, at) = doors[i];
            StepDoor(feet, id, at, ref entered);
        }
        return entered;
    }

    public ulong? Step(Vector3 feet, IEnumerable<(ulong Id, Vector3 At)> doors)
    {
        if (!IsFinite(feet)) return null;
        if (doors is IReadOnlyList<(ulong Id, Vector3 At)> list)
            return Step(feet, list);
        BeginStep(feet);
        ulong? entered = null;
        foreach (var (id, at) in doors)
            StepDoor(feet, id, at, ref entered);
        return entered;
    }

    private void BeginStep(Vector3 feet)
    {
        if (_last is { } last && Vector3.Distance(last, feet) > TeleportStep) _armed.Clear();
        _last = feet;
    }

    private void StepDoor(Vector3 feet, ulong id, Vector3 at, ref ulong? entered)
    {
        if (!IsFinite(at)) return;
        var offset = feet - at;
        var inside = offset.X * offset.X + offset.Z * offset.Z <= Radius * Radius && offset.Y <= Top && offset.Y >= -Below;
        if (!inside) _armed.Add(id);
        else if (_armed.Remove(id)) entered ??= id;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
