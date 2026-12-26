using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Audio;

public sealed class CombatFireLoop
{
    private static readonly ConditionalWeakTable<Node3D, CombatFireLoop> Owners = new();
    private readonly FireLoopLatch _latch = new();
    private SoundLoop? _loop;

    public bool Playing => _loop is { IsPlaying: true };

    // Requires: main thread; call every tick with the weapon key while firing, null otherwise.
    public void Update(Node3D source, string? firingWeapon, System.Collections.Generic.IReadOnlyCollection<string>? activeKeywords = null)
    {
        var edge = _latch.Step(firingWeapon);
        if (edge == LoopEdge.Stop)
        {
            Stop();
            edge = _latch.Step(firingWeapon);
        }
        if (edge != LoopEdge.Start) return;
        _loop = CombatSounds.StartLoop(source, firingWeapon, activeKeywords);
        Owners.AddOrUpdate(source, this);
    }

    public static void StopOn(Node3D source)
    {
        if (Owners.TryGetValue(source, out var loop)) loop.Stop();
    }

    public void Stop()
    {
        _loop?.Stop();
        _loop = null;
        _latch.Reset();
    }
}
