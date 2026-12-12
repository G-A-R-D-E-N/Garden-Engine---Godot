using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class ActorPerception : Node
{
    public const string NodeName = "ActorPerception";

    public PerceptionProfile Profile = PerceptionProfile.Humanoid;

    private StealthTracker _tracker = new();
    private double _sightElapsed;
    private Godot.Collections.Array<Rid>? _perceptionOwnColliders;
    private long _perceptionColliderStamp;
    private StealthTunables _tunables = StealthTunables.Default;
    private bool _remembered;
    private double _rememberedAt;
    private Vector3 _rememberedPosition;
    private string? _rememberedSubject;
    private float _lastTargetSpeed;
    private bool _subscribed;
    private TickStepClamper? _tickSteps;

    internal ITickStepService TickSteps => _tickSteps ??= new TickStepClamper { Config = UnifiedPlayRuntimeHost.ReadTickConfig() };

    public ActorIdentity Observer { get; private set; } = null!;
    public ActorCombat Combat { get; private set; } = null!;
    public double Clock { get; private set; }
    public float Awareness => _tracker.Awareness;
    public StealthState Stealth => _tracker.State;
    public StealthTunables Tunables => _tunables;
    public bool Seeing { get; private set; }
    public float PlayerLightLevel { get; private set; }
    public PerceptionSense? LastSense { get; private set; }
    public bool IsAlert => Awareness >= PerceptionMath.AlertThreshold;
    public bool HasMemory => _remembered && Clock - _rememberedAt <= Profile.MemorySeconds;
    public Vector3? LastKnownPosition => HasMemory ? _rememberedPosition : null;
    public string? LastKnownSubject => (HasMemory ? _rememberedSubject : null) ?? _tracker.Subject;

    internal static Func<ActorIdentity, float>? LightProbe { get; set; }

    internal static float ProbeLightLevel(ActorIdentity target)
    {
        if (LightProbe is { } probe)
        {
            float probed = probe(target);
            if (float.IsFinite(probed)) return Math.Clamp(probed, 0f, 1f);
        }
        return SceneLightLevel(target);
    }

    private static float SceneLightLevel(ActorIdentity target)
    {
        if (target.Node is not Node3D node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return 1f;
        Vector3 at = node.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
        float lux = AmbientLux(node) + LocalLux(node, at);
        return float.IsFinite(lux) && lux > 0f ? Math.Clamp(lux / 100f, 0f, 1f) : 0f;
    }

    private static float AmbientLux(Node3D node)
    {
        var tree = node.GetTree();
        if (tree?.Root.GetWorld3D()?.Environment is not { } environment) return 0f;
        float energy = environment.BackgroundEnergyMultiplier;
        if (!float.IsFinite(energy) || energy <= 0f) return 0f;
        return environment.AmbientLightEnergy > 0f ? 100f * energy * environment.AmbientLightEnergy : 0f;
    }

    private static float LocalLux(Node3D node, Vector3 at)
    {
        float total = 0f;
        AccumulateLocalLux(node.GetTree()?.Root, at, ref total);
        return total;
    }

    private static void AccumulateLocalLux(Node? current, Vector3 at, ref float total)
    {
        if (current is null || !GodotObject.IsInstanceValid(current)) return;
        if (current is Light3D light && light.Visible && light.LightEnergy > 0f)
            total += LightLux(light, at);
        int count = current.GetChildCount();
        for (int i = 0; i < count; i++) AccumulateLocalLux(current.GetChild(i), at, ref total);
    }

    private static float LightLux(Light3D light, Vector3 at)
    {
        if (light is DirectionalLight3D sun) return DirectionalLux(sun);
        return PointLux(light, at);
    }

    private static float DirectionalLux(DirectionalLight3D sun)
        => double.IsFinite(sun.LightEnergy) ? (float)sun.LightEnergy * 100f : 0f;

    private static float PointLux(Light3D light, Vector3 at)
    {
        if (light is not Node3D node) return 0f;
        float range = LightRange(light);
        float distance = (float)node.GlobalPosition.DistanceTo(at);
        if (range <= 0f || distance >= range) return 0f;
        float falloff = 1f - distance / range;
        float energy = double.IsFinite(light.LightEnergy) ? (float)light.LightEnergy : 0f;
        return energy * falloff * falloff * 100f;
    }

    private static float LightRange(Light3D light) => light switch
    {
        OmniLight3D omni => (float)omni.OmniRange,
        SpotLight3D spot => (float)spot.SpotRange,
        _ => 0f,
    };

    internal static bool HearingLineOfSight(Node3D self, Vector3 eye, Vector3 aim, Node3D? sourceNode, Godot.Collections.Array<Rid> own)
    {
        if (!self.IsInsideTree()) return true;
        if (sourceNode is not null && GodotObject.IsInstanceValid(sourceNode))
            return ActorDetection.CanSee(self, eye, aim, sourceNode, own);
        return ActorDetection.HasClearRay(self, eye, aim, own);
    }

    public static ActorPerception Attach(Node3D puppet, ActorIdentity observer, ActorCombat combat)
    {
        if (puppet.GetNodeOrNull<ActorPerception>(NodeName) is { } existing) return existing;
        var perception = new ActorPerception { Name = NodeName, Observer = observer, Combat = combat };
        perception._tracker = new StealthTracker(PerceptionSettings.Current);
        perception._tunables = perception._tracker.Tunables;
        perception._sightElapsed = PerceptionMath.SightInterval * NpcPuppetMeta.StaggerMillis(observer.RefKey) / 1000.0;
        puppet.AddChild(perception);
        return perception;
    }

    public override void _EnterTree()
    {
        if (!_subscribed)
        {
            _subscribed = true;
            PerceptionBus.Noise += OnNoise;
        }
        SetPhysicsProcess(true);
    }

    public override void _ExitTree()
    {
        SetPhysicsProcess(false);
        UnsubscribeNoise();
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        UnsubscribeNoise();
    }

    private void UnsubscribeNoise()
    {
        if (!_subscribed) return;
        _subscribed = false;
        PerceptionBus.Noise -= OnNoise;
    }

    public override void _PhysicsProcess(double delta) => Step(delta);

    public void Forget()
    {
        _remembered = false;
        _tracker.Reset();
        Seeing = false;
        LastSense = null;
    }

    public void Step(double delta)
    {
        if (!TickSteps.TryClamp(delta, out double clamped)) return;
        delta = clamped;
        Clock += delta;
        _tracker.Tick((float)Math.Max(0.0, delta));
        if (IsInactive())
        {
            Forget();
            return;
        }
        _sightElapsed += delta;
        if (_sightElapsed < PerceptionMath.SightInterval * PerceptionMath.IntervalScale(NpcCrowdBudget.TierOf(Observer.Node))) return;
        _sightElapsed = 0;
        SenseSight();
    }

    private bool IsInactive()
        => Observer is null || Combat is null || !GodotObject.IsInstanceValid(Observer.Node) || !ActorDetection.IsActive(Combat, Observer.Node);

    public void Notice(Vector3 position, string subject)
    {
        _tracker.Snap(subject);
        Remember(position, subject, PerceptionSense.Sight);
    }

    private void SenseSight()
    {
        var self = Observer.Node;
        if (!GodotObject.IsInstanceValid(self) || !self.IsInsideTree()) { Seeing = false; return; }
        var watched = WatchedTarget(self);
        Seeing = IsWatchable(watched, Observer) && TryObserveSight(self, watched!);
    }

    private static ActorIdentity? WatchedTarget(Node3D self)
    {
        var fighting = self.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.AggroTarget;
        return (fighting is null ? null : ActorRegistry.Find(fighting)) ?? ActorRegistry.Player;
    }

    private static bool IsWatchable(ActorIdentity? watched, ActorIdentity observer)
        => watched is not null && watched != observer && GodotObject.IsInstanceValid(watched.Node) && watched.Node.IsInsideTree() && !ActorDetection.IsDead(watched);

    private bool TryObserveSight(Node3D self, ActorIdentity watched)
    {
        Vector3 eye = self.GlobalPosition + Vector3.Up * PerceptionMath.EyeHeight;
        Vector3 aim = watched.Node.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
        bool seen = PerceptionMath.InSight(eye, -self.GlobalBasis.Z, aim, Profile) && ActorDetection.CanSee(self, eye, aim, watched.Node, PerceptionOwnColliders(self));
        float lightDistance = (float)eye.DistanceTo(aim);
        float probedLight = ProbeLightLevel(watched);
        float playerLight = watched.Kind == ActorKind.Player ? PlayerLightStealthAt(watched, lightDistance) : 0f;
        PlayerLightLevel = PerceptionMath.LightLevel(probedLight, playerLight);
        if (!seen)
        {
            _lastTargetSpeed = 0f;
            return false;
        }
        float speed = watched.Node is CharacterBody3D body ? (float)body.Velocity.Length() : _lastTargetSpeed;
        _lastTargetSpeed = speed;
        float light = PlayerLightLevel;
        _tracker.ObserveSight((float)PerceptionMath.SightInterval, watched.RefKey,
            new SightQuery(light, speed, lightDistance, Profile.SightRange, watched.Kind == ActorKind.Player, false, true));
        if (_tracker.Awareness >= _tracker.Tunables.CautionThreshold)
            Remember(watched.Node.GlobalPosition, watched.RefKey, PerceptionSense.Sight);
        if (!Seeing) PerceptionBus.Report(new PerceptionEvent(Observer.RefKey, PerceptionSense.Sight, watched.Node.GlobalPosition, watched.RefKey, null));
        return true;
    }

    private static float PlayerLightStealthAt(ActorIdentity watched, float distanceMeters)
    {
        if (watched.Node is not Node3D playerNode || !GodotObject.IsInstanceValid(playerNode)) return 0f;
        if (PlayerLightBus.Settings is not { } settings) return 0f;
        return PlayerLightProfiles.StealthLevel(PlayerLightBus.PipBoy, PlayerLightBus.Headlamp, settings, PlayerLightBus.On, PlayerLightBus.InPowerArmor, distanceMeters);
    }

    private Godot.Collections.Array<Rid> PerceptionOwnColliders(Node3D self)
    {
        long stamp = ActorDetection.SubtreeColliderStamp(self);
        if (ColliderCachePolicy.CanReuse(_perceptionOwnColliders is not null, _perceptionColliderStamp, stamp))
            return _perceptionOwnColliders!;
        _perceptionOwnColliders = ActorDetection.Colliders(self);
        _perceptionColliderStamp = stamp;
        return _perceptionOwnColliders;
    }

    private void OnNoise(NoiseEvent noise)
    {
        if (!IsActiveObserver()) return;
        if (!CanHear(noise)) return;
        if (!TryHearingGain(noise, out float gain)) return;
        _tracker.AddNoise(noise.SourceRefKey, gain);
        if (!Seeing) Remember(noise.Position, noise.SourceRefKey, PerceptionSense.Hearing);
        PerceptionBus.Report(new PerceptionEvent(Observer.RefKey, PerceptionSense.Hearing, noise.Position, noise.SourceRefKey, noise.Kind));
    }

    private bool IsActiveObserver()
        => Observer is not null && Combat is not null && GodotObject.IsInstanceValid(Observer.Node) && Observer.Node.IsInsideTree() && ActorDetection.IsActive(Combat, Observer.Node);

    private bool CanHear(NoiseEvent noise)
    {
        if (noise.SourceRefKey == Observer.RefKey || string.IsNullOrWhiteSpace(noise.SourceRefKey)) return false;
        if (NpcCrowdBudget.TierOf(Observer.Node) == CrowdTier.Hidden) return false;
        var source = ActorRegistry.Find(noise.SourceRefKey);
        if (noise.Kind == NoiseKind.Footstep && source is { Kind: ActorKind.Npc } && Observer.Kind == ActorKind.Npc)
        {
            if (_tracker.Subject is { } focused && !string.Equals(focused, source.RefKey, StringComparison.OrdinalIgnoreCase)) return false;
            var detection = Observer.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName);
            if (detection is not null && string.Equals(detection.AggroTarget, source.RefKey, StringComparison.OrdinalIgnoreCase)) return false;
            var relations = detection?.Relations ?? ActorRelations.Source;
            return relations.Between(Observer, source) == ActorRelation.Enemy;
        }
        return true;
    }

    private bool TryHearingGain(NoiseEvent noise, out float gain)
    {
        var from = Observer.Node.GlobalPosition;
        float distance = (float)from.DistanceTo(noise.Position);
        var eye = from + Vector3.Up * PerceptionMath.EyeHeight;
        var aim = noise.Position + Vector3.Up * PerceptionMath.TargetHeight;
        var source = ActorRegistry.Find(noise.SourceRefKey ?? "");
        bool lineOfSight = HearingLineOfSight(Observer.Node, eye, aim, source?.Node, PerceptionOwnColliders(Observer.Node));
        gain = _tracker.HearingGain(new HearingQuery(noise.Loudness, distance, lineOfSight, source?.Kind == ActorKind.Player));
        return gain > 0f;
    }

    private void Remember(Vector3 position, string? subject, PerceptionSense sense)
    {
        _remembered = true;
        _rememberedAt = Clock;
        _rememberedPosition = position;
        _rememberedSubject = subject;
        LastSense = sense;
    }
}
