using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.UI;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class PerceptionFootsteps : Node
{
    public const string NodeName = "PerceptionFootsteps";
    public const float StrideMetres = PerceptionFootstepTracker.StrideMetres;
    public const float SneakSpeed = PerceptionFootstepTracker.SneakSpeed;
    public const float RunSpeed = PerceptionFootstepTracker.RunSpeed;
    public const float MaxFrameDistance = PerceptionFootstepTracker.MaxFrameDistance;

    private readonly PerceptionFootstepTracker _tracker = new();

    public string? SourceRefKey { get; set; }

    public static PerceptionFootsteps? Attach(Node3D mover, string? sourceRefKey)
    {
        if (!GodotObject.IsInstanceValid(mover)) return null;
        if (mover.GetNodeOrNull<PerceptionFootsteps>(NodeName) is { } existing) return existing;
        var steps = new PerceptionFootsteps { Name = NodeName, SourceRefKey = sourceRefKey };
        mover.AddChild(steps);
        return steps;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        SetPhysicsProcess(true);
    }

    public override void _ExitTree()
    {
        SetPhysicsProcess(false);
        _tracker.Reset();
        base._ExitTree();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (GetParent() is Node3D mover && GodotObject.IsInstanceValid(mover) && mover.IsInsideTree()) Step(mover.GlobalPosition, delta);
    }

    public bool Step(Vector3 position, double delta)
    {
        if (!_tracker.Step((float)position.X, (float)position.Z, delta, out float speed)) return false;
        bool sneaking = GetParent() is IUiPlayer { HudSneaking: true };
        float loudness = sneaking
            ? PerceptionBus.SneakFootstepLoudness
            : PerceptionFootstepTracker.SelectLoudness(
                speed,
                PerceptionBus.SneakFootstepLoudness,
                PerceptionBus.FootstepLoudness,
                PerceptionBus.RunFootstepLoudness);
        PerceptionBus.EmitNoise(new NoiseEvent(position, loudness, NoiseKind.Footstep, SourceRefKey));
        return true;
    }

    public bool Edge(FootstepCategory category, Vector3 position)
    {
        float loudness = category switch
        {
            FootstepCategory.Jumping => PerceptionBus.SneakFootstepLoudness,
            FootstepCategory.Landing => PerceptionBus.RunFootstepLoudness,
            _ => PerceptionBus.FootstepLoudness,
        };
        if (loudness <= 0f) return false;
        PerceptionBus.EmitNoise(new NoiseEvent(position, loudness, NoiseKind.Footstep, SourceRefKey));
        CellAudio.Current?.PlayEdge(category, position);
        return true;
    }
}
