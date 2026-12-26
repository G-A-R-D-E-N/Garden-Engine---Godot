using System.Numerics;

namespace OpenCommonwealth.Services.Combat;

public readonly record struct TracerColor(float R, float G, float B)
{
    public static readonly TracerColor Neutral = new(1f, 1f, 1f);

    public static TracerColor FromLightBytes(byte red, byte green, byte blue) =>
        new(red / 255f, green / 255f, blue / 255f);
}

public static class MuzzleOrigin
{
    public const float Forward = 0.45f;

    public const float Right = 0.12f;

    public const float Down = 0.10f;

    public static readonly string[] BoneNames = ["Weapon", "WEAPON", "RArm_Hand"];

    public static Vector3 Compute(Vector3 cameraOrigin, Vector3 forward, Vector3 right, Vector3 up) =>
        cameraOrigin + forward * Forward + right * Right - up * Down;

    public static int ResolveBoneIndex(Func<string, int> findBone)
    {
        ArgumentNullException.ThrowIfNull(findBone);
        foreach (var name in BoneNames)
        {
            var index = findBone(name);
            if (index >= 0) return index;
        }
        return -1;
    }
}

public sealed class TracerPoolState
{
    public const int DefaultCapacity = 24;

    public const float DefaultLifetime = 0.06f;

    private readonly float[] _age;
    private readonly float[] _life;
    private readonly bool[] _active;
    private int _next;

    public TracerPoolState(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _age = new float[capacity];
        _life = new float[capacity];
        _active = new bool[capacity];
    }

    public int Capacity => _active.Length;

    public int ActiveCount { get; private set; }

    public bool IsActive(int slot) => _active[slot];

    public float Alpha(int slot) => _active[slot] ? 1f - _age[slot] / _life[slot] : 0f;

    public int Spawn(float lifetime = DefaultLifetime)
    {
        var slot = _next;
        for (var i = 0; i < _active.Length; i++)
        {
            var candidate = (_next + i) % _active.Length;
            if (_active[candidate]) continue;
            slot = candidate;
            break;
        }
        if (!_active[slot]) ActiveCount++;
        _active[slot] = true;
        _age[slot] = 0f;
        _life[slot] = lifetime > 0f ? lifetime : DefaultLifetime;
        _next = (slot + 1) % _active.Length;
        return slot;
    }

    public void Advance(float deltaSeconds)
    {
        if (ActiveCount == 0 || !float.IsFinite(deltaSeconds) || deltaSeconds < 0f) return;
        for (var i = 0; i < _active.Length; i++)
        {
            if (!_active[i]) continue;
            _age[i] += deltaSeconds;
            if (_age[i] < _life[i]) continue;
            _active[i] = false;
            ActiveCount--;
        }
    }
}
