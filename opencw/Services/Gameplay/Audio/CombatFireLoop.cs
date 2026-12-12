using Godot;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Audio;

public sealed class CombatFireLoop
{
    private readonly FireLoopLatch _latch = new();
    private SoundLoop? _loop;

    public bool Playing => _loop is { IsPlaying: true };

    // Requires: main thread; call every tick with the weapon key while firing, null otherwise.
    public void Update(Node3D source, string? firingWeapon)
    {
        var edge = _latch.Step(firingWeapon);
        if (edge == LoopEdge.Stop)
        {
            Stop();
            edge = _latch.Step(firingWeapon);
        }
        if (edge == LoopEdge.Start) _loop = CombatSounds.StartLoop(source, firingWeapon);
    }

    public void Stop()
    {
        _loop?.Stop();
        _loop = null;
        _latch.Reset();
    }
}
