using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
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
        float loudness = PerceptionFootstepTracker.SelectLoudness(
            speed,
            PerceptionBus.SneakFootstepLoudness,
            PerceptionBus.FootstepLoudness,
            PerceptionBus.RunFootstepLoudness);
        loudness = FootstepRules.ScaledLoudness(loudness, SurfaceLevelAt(position));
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
        loudness = FootstepRules.ScaledLoudness(loudness, SurfaceLevelAt(position));
        if (loudness <= 0f) return false;
        PerceptionBus.EmitNoise(new NoiseEvent(position, loudness, NoiseKind.Footstep, SourceRefKey));
        CellAudio.Current?.PlayEdge(category, position);
        return true;
    }

    private static double? SurfaceLevelAt(Vector3 position)
    {
        if (CellAudio.SurfaceAt(position) is not { } material) return null;
        var rows = FootstepSets.WithLevelOf(material, FootstepCategory.Walking);
        return rows is { Count: > 0 } ? rows[0].SoundLevel : null;
    }
}
