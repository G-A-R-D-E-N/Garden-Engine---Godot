using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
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
    public const double ClipStepQuietSeconds = 1.0;

    private readonly PerceptionFootstepTracker _tracker = new();
    private ClipFootstepConsumer? _clipConsumer;
    private AnimationEventRouter? _eventRouter;
    private double _lastClipStepSeconds = double.NegativeInfinity;
    private double _lastEdgeStepSeconds = double.NegativeInfinity;
    private double _elapsedSeconds;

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
        EnsureEventConsumerAttached();
        SetPhysicsProcess(true);
    }

    private void EnsureEventConsumerAttached()
    {
        if (_eventRouter is not null) return;
        var router = ScriptRuntimeAccess.Of(this)?.AnimationEvents;
        if (router is null) return;
        _eventRouter = router;
        _clipConsumer ??= new ClipFootstepConsumer(this);
        _eventRouter.Add(_clipConsumer);
    }

    public override void _ExitTree()
    {
        SetPhysicsProcess(false);
        if (_eventRouter is not null && _clipConsumer is not null)
            _eventRouter.Remove(_clipConsumer);
        _eventRouter = null;
        _tracker.Reset();
        _lastClipStepSeconds = double.NegativeInfinity;
        _lastEdgeStepSeconds = double.NegativeInfinity;
        _elapsedSeconds = 0.0;
        base._ExitTree();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (delta > 0.0 && double.IsFinite(delta))
            _elapsedSeconds += delta;
        EnsureEventConsumerAttached();
        if (GetParent() is Node3D mover && GodotObject.IsInstanceValid(mover) && mover.IsInsideTree()) Step(mover.GlobalPosition, delta);
    }

    public bool ClipStep(string tag, Vector3 position)
    {
        if (!AnimationEventNames.IsFootstep(tag)) return false;
        _lastClipStepSeconds = _elapsedSeconds;
        _tracker.Reset();
        bool isEdgeTag = tag.Contains("Jump", System.StringComparison.OrdinalIgnoreCase)
            || tag.Contains("Land", System.StringComparison.OrdinalIgnoreCase);
        if (isEdgeTag && _elapsedSeconds - _lastEdgeStepSeconds < ClipStepQuietSeconds)
            return false;
        float loudness = ResolveClipLoudness(tag);
        if (loudness <= 0f) return false;
        if (isEdgeTag) _lastEdgeStepSeconds = _elapsedSeconds;
        float armorWeight = GetParent() is PlayerController player ? player.PlayerWornArmorWeight() : 0f;
        PerceptionBus.EmitNoise(new NoiseEvent(position, loudness, NoiseKind.Footstep, SourceRefKey, ArmorWeight: armorWeight));
        return true;
    }

    public bool Step(Vector3 position, double delta)
    {
        if (_elapsedSeconds - _lastClipStepSeconds < ClipStepQuietSeconds)
        {
            _tracker.Reset();
            return false;
        }
        if (!_tracker.Step((float)position.X, (float)position.Z, delta, out float speed)) return false;
        bool sneaking = GetParent() is IUiPlayer { HudSneaking: true };
        float loudness = sneaking
            ? PerceptionBus.SneakFootstepLoudness
            : PerceptionFootstepTracker.SelectLoudness(
                speed,
                PerceptionBus.SneakFootstepLoudness,
                PerceptionBus.FootstepLoudness,
                PerceptionBus.RunFootstepLoudness);
        float armorWeight = GetParent() is PlayerController player ? player.PlayerWornArmorWeight() : 0f;
        PerceptionBus.EmitNoise(new NoiseEvent(position, loudness, NoiseKind.Footstep, SourceRefKey, ArmorWeight: armorWeight));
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
        _lastEdgeStepSeconds = _elapsedSeconds;
        float armorWeight = GetParent() is PlayerController player ? player.PlayerWornArmorWeight() : 0f;
        PerceptionBus.EmitNoise(new NoiseEvent(position, loudness, NoiseKind.Footstep, SourceRefKey, ArmorWeight: armorWeight));
        CellAudio.Current?.PlayEdge(category, position);
        return true;
    }

    private float ResolveClipLoudness(string tag)
    {
        if (tag.Contains("Jump", System.StringComparison.OrdinalIgnoreCase))
            return PerceptionBus.SneakFootstepLoudness;
        if (tag.Contains("Land", System.StringComparison.OrdinalIgnoreCase))
            return PerceptionBus.RunFootstepLoudness;
        if (GetParent() is PlayerController player)
        {
            if (player.PlayerSneaking) return PerceptionBus.SneakFootstepLoudness;
            if (player.IsSprinting || player.IsRunning) return PerceptionBus.RunFootstepLoudness;
            return PerceptionBus.FootstepLoudness;
        }
        if (GetParent() is IUiPlayer { HudSneaking: true }) return PerceptionBus.SneakFootstepLoudness;
        if (tag.Contains("Sneak", System.StringComparison.OrdinalIgnoreCase)) return PerceptionBus.SneakFootstepLoudness;
        if (tag.Contains("Sprint", System.StringComparison.OrdinalIgnoreCase)
            || tag.Contains("Run", System.StringComparison.OrdinalIgnoreCase)) return PerceptionBus.RunFootstepLoudness;
        return PerceptionBus.FootstepLoudness;
    }

    private bool MatchesActor(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey)
        && ((SourceRefKey is { Length: > 0 } source && string.Equals(refKey, source, System.StringComparison.OrdinalIgnoreCase))
            || (GetParent() is PlayerController && string.Equals(refKey, PlayerIdentity.PlayerRefKey, System.StringComparison.OrdinalIgnoreCase)));

    private sealed class ClipFootstepConsumer(PerceptionFootsteps owner) : IAnimationEventConsumer
    {
        public void Handle(ClassifiedAnimationEvent raised)
        {
            if (!GodotObject.IsInstanceValid(owner) || !owner.MatchesActor(raised.RefKey)) return;
            if (owner.GetParent() is Node3D mover && GodotObject.IsInstanceValid(mover) && mover.IsInsideTree())
                owner.ClipStep(raised.Name, mover.GlobalPosition);
        }
    }
}
