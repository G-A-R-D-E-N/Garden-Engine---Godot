using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;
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
    private string? _latchedAlertSubject;
    private bool _ignoringCombat;
    private bool _subscribed;
    private TickStepClamper? _tickSteps;
    private ActorDetection? _cachedDetection;
    private PackageRunner? _cachedPackages;
    internal static readonly CombatGroups Groups = new();
    private string? _fightKey;
    private static SceneTree? _trackedLightTree;
    private static long _colliderTreeVersion = 1L;
    private static readonly List<Light3D> TrackedLights = new();
    private static readonly HashSet<ulong> TrackedLightIds = new();
    private static ulong _sceneLightCacheFrame = ulong.MaxValue;
    private static readonly Dictionary<ulong, float> SceneLightCache = new();

    internal ITickStepService TickSteps => _tickSteps ??= new TickStepClamper { Config = UnifiedPlayRuntimeHost.ReadTickConfig() };

    public ActorIdentity Observer { get; private set; } = null!;
    public ActorCombat Combat { get; private set; } = null!;
    public double Clock { get; private set; }
    public float Awareness => _tracker.Awareness;
    public StealthState Stealth => _tracker.State;
    public StealthTunables Tunables => _tunables;
    public bool Seeing { get; private set; }
    private string? _seenSubject;
    internal bool IsSeeing(string subjectRefKey)
        => Seeing && string.Equals(_seenSubject, subjectRefKey, StringComparison.OrdinalIgnoreCase);
    public float PlayerLightLevel { get; private set; }
    public PerceptionSense? LastSense { get; private set; }
    public bool IsAlert => Awareness >= PerceptionMath.AlertThreshold;
    public bool HasMemory => _remembered
        && (PerceptionSettings.CombatMemory is { } rules
            ? Clock - _rememberedAt <= rules.StateExpireSeconds
                || (Fight is not null && string.Equals(_fightKey, _rememberedSubject, StringComparison.OrdinalIgnoreCase))
            : _tracker.Subject is { } held && string.Equals(held, _rememberedSubject, StringComparison.OrdinalIgnoreCase));
    private CombatTargetMemory? Fight => _fightKey is null ? null : Groups.Find(Observer.RefKey, _fightKey);
    public Vector3? LastKnownPosition => Fight is { } fight ? ToGodot(fight.LastKnownPosition) : HasMemory ? _rememberedPosition : null;
    public string? LastKnownSubject => (HasMemory ? _rememberedSubject : null) ?? _tracker.Subject;
    internal string? TrackedSubject => _tracker.Subject;
    internal bool RemembersSubject(string subjectRefKey) =>
        HasMemory && string.Equals(_rememberedSubject, subjectRefKey, StringComparison.OrdinalIgnoreCase);
    internal bool HasNoticed(string subjectRefKey) =>
        RemembersSubject(subjectRefKey)
        || (Stealth != StealthState.Hidden && string.Equals(TrackedSubject, subjectRefKey, StringComparison.OrdinalIgnoreCase));

    internal static Func<ActorIdentity, float>? LightProbe { get; set; }
    internal static Func<ActorIdentity, bool>? SneakProbe { get; set; }
    internal static Func<Node3D, bool>? ExteriorProbe { get; set; }

    private static readonly StringName CellFormKeyMeta = new(CellCompiler.CellFormKeyMetadata);
    private static readonly StringName WorldspaceFormKeyMeta = new(CompiledCellFormat.WorldspaceFormKeyMetadata);

    internal static bool IsTargetSneaking(ActorIdentity target)
    {
        if (SneakProbe is { } probe) return probe(target);
        return target.Node is IUiPlayer uiPlayer && uiPlayer.HudSneaking;
    }

    internal static bool IsExteriorLocation(Node3D node)
    {
        if (ExteriorProbe is { } probe) return probe(node);
        for (Node? cur = node; cur is not null && GodotObject.IsInstanceValid(cur); cur = cur.GetParent())
        {
            if (!cur.HasMeta(CellFormKeyMeta)) continue;
            return cur.HasMeta(WorldspaceFormKeyMeta);
        }
        return true;
    }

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
        ulong frame = Engine.GetPhysicsFrames();
        ulong id = node.GetInstanceId();
        if (_sceneLightCacheFrame != frame)
        {
            _sceneLightCacheFrame = frame;
            SceneLightCache.Clear();
        }
        else if (SceneLightCache.TryGetValue(id, out float cached))
        {
            return cached;
        }
        Vector3 at = node.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
        float ambient = AmbientLux(node);
        float lux = ambient >= 100f ? ambient : ambient + LocalLux(node, at, 100f - ambient);
        float level = float.IsFinite(lux) && lux > 0f ? Math.Clamp(lux / 100f, 0f, 1f) : 0f;
        SceneLightCache[id] = level;
        return level;
    }

    private static float AmbientLux(Node3D node)
    {
        var tree = node.GetTree();
        if (tree?.Root.GetWorld3D()?.Environment is not { } environment) return 0f;
        float energy = environment.BackgroundEnergyMultiplier;
        if (!float.IsFinite(energy) || energy <= 0f) return 0f;
        return environment.AmbientLightEnergy > 0f ? 100f * energy * environment.AmbientLightEnergy : 0f;
    }

    private static float LocalLux(Node3D node, Vector3 at, float maxNeeded)
    {
        var tree = node.GetTree();
        if (tree is null || !GodotObject.IsInstanceValid(tree)) return 0f;
        EnsureLightTracker(tree);
        Godot.Collections.Array<Rid> exclude = node.IsInsideTree() ? ActorDetection.Colliders(node) : [];
        float total = 0f;
        for (int i = TrackedLights.Count - 1; i >= 0; i--)
        {
            var light = TrackedLights[i];
            if (!GodotObject.IsInstanceValid(light) || !light.IsInsideTree())
            {
                TrackedLights.RemoveAt(i);
                continue;
            }
            if (light.Visible && light.LightEnergy > 0f)
            {
                total += LightLux(light, at, node, exclude);
                if (total >= maxNeeded) break;
            }
        }
        return total;
    }

    internal static long CurrentColliderVersion(Node node)
    {
        if (GodotObject.IsInstanceValid(node) && node.GetTree() is { } tree && GodotObject.IsInstanceValid(tree))
        {
            EnsureLightTracker(tree);
            return _colliderTreeVersion;
        }
        return ActorDetection.SubtreeColliderStamp(node);
    }

    private static void EnsureLightTracker(SceneTree tree)
    {
        if (ReferenceEquals(_trackedLightTree, tree)) return;
        if (_trackedLightTree is { } old && GodotObject.IsInstanceValid(old))
        {
            old.NodeAdded -= OnLightNodeAdded;
            old.NodeRemoved -= OnLightNodeRemoved;
        }
        _trackedLightTree = tree;
        _colliderTreeVersion++;
        TrackedLights.Clear();
        TrackedLightIds.Clear();
        tree.NodeAdded += OnLightNodeAdded;
        tree.NodeRemoved += OnLightNodeRemoved;
        CollectExistingLights(tree.Root);
    }

    private static void CollectExistingLights(Node? current)
    {
        if (current is null || !GodotObject.IsInstanceValid(current)) return;
        if (current is Light3D light && TrackedLightIds.Add(light.GetInstanceId()))
            TrackedLights.Add(light);
        int count = current.GetChildCount();
        for (int i = 0; i < count; i++) CollectExistingLights(current.GetChild(i));
    }

    private static void OnLightNodeAdded(Node node)
    {
        if (node is CollisionObject3D) _colliderTreeVersion++;
        if (node is Light3D light && GodotObject.IsInstanceValid(light) && TrackedLightIds.Add(light.GetInstanceId()))
            TrackedLights.Add(light);
    }

    private static void OnLightNodeRemoved(Node node)
    {
        if (node is CollisionObject3D) _colliderTreeVersion++;
        if (node is Light3D light && TrackedLightIds.Remove(light.GetInstanceId()))
            TrackedLights.Remove(light);
    }

    private const float SunShadowRayMeters = 100f;

    internal static float SpotConeFactor(Vector3 lightForward, Vector3 toTarget, float spotAngleDegrees, float attenuation = 1f)
    {
        if (!float.IsFinite(spotAngleDegrees) || spotAngleDegrees <= 0f) return 0f;
        float fwdLen = (float)lightForward.LengthSquared();
        float dirLen = (float)toTarget.LengthSquared();
        if (fwdLen <= 1e-6f || dirLen <= 1e-6f) return 0f;
        float cosAngle = (float)lightForward.Normalized().Dot(toTarget.Normalized());
        float cosOuter = MathF.Cos(Mathf.DegToRad(Math.Clamp(spotAngleDegrees, 0f, 89.9f)));
        if (cosAngle <= cosOuter) return 0f;
        float span = 1f - cosOuter;
        float t = span > 1e-5f ? Math.Clamp((cosAngle - cosOuter) / span, 0f, 1f) : 1f;
        float exp = float.IsFinite(attenuation) && attenuation > 0f ? attenuation : 1f;
        return MathF.Pow(t, exp);
    }

    private static float LightLux(Light3D light, Vector3 at, Node3D? target = null, Godot.Collections.Array<Rid>? exclude = null)
    {
        if (light is DirectionalLight3D sun) return DirectionalLux(sun, at, target, exclude);
        return PointLux(light, at, target, exclude);
    }

    private static float DirectionalLux(DirectionalLight3D sun, Vector3 at, Node3D? target, Godot.Collections.Array<Rid>? exclude)
    {
        if (!double.IsFinite(sun.LightEnergy) || sun.LightEnergy <= 0) return 0f;
        if (sun.ShadowEnabled && target is not null && target.IsInsideTree())
        {
            Vector3 toSun = sun.GlobalBasis.Z.Normalized();
            if (!ActorDetection.HasClearRay(target, at, at + toSun * SunShadowRayMeters, exclude ?? ActorDetection.Colliders(target)))
                return 0f;
        }
        return (float)sun.LightEnergy * 100f;
    }

    private static float PointLux(Light3D light, Vector3 at, Node3D? target, Godot.Collections.Array<Rid>? exclude)
    {
        if (light is not Node3D node) return 0f;
        float range = LightRange(light);
        Vector3 offset = at - node.GlobalPosition;
        float distance = (float)offset.Length();
        if (range <= 0f || distance >= range) return 0f;
        float cone = 1f;
        if (light is SpotLight3D spot)
        {
            cone = SpotConeFactor(-spot.GlobalBasis.Z, offset, (float)spot.SpotAngle, (float)spot.SpotAngleAttenuation);
            if (cone <= 0f) return 0f;
        }
        if (target is not null && target.IsInsideTree() && distance > 0.05f
            && !ActorDetection.HasClearRay(target, node.GlobalPosition, at, exclude ?? ActorDetection.Colliders(target)))
            return 0f;
        float falloff = 1f - distance / range;
        float energy = double.IsFinite(light.LightEnergy) ? (float)light.LightEnergy : 0f;
        return energy * falloff * falloff * cone * 100f;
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
        SetPhysicsProcess(false);
        NpcTickDispatcher.Register(this);
    }

    public override void _ExitTree()
    {
        NpcTickDispatcher.Unregister(this);
        SetPhysicsProcess(false);
        UnsubscribeNoise();
        EndFight();
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        UnsubscribeNoise();
        ReleaseOwnColliders();
    }

    private void ReleaseOwnColliders()
    {
        ((Godot.Collections.Array?)_perceptionOwnColliders)?.Dispose();
        _perceptionOwnColliders = null;
    }

    private void UnsubscribeNoise()
    {
        if (!_subscribed) return;
        _subscribed = false;
        PerceptionBus.Noise -= OnNoise;
    }

    public void Forget()
    {
        EndFight();
        _remembered = false;
        _latchedAlertSubject = null;
        _tracker.Reset();
        Seeing = false;
        LastSense = null;
    }

    internal bool ConsumeAlertFor(string subjectRefKey)
    {
        if (string.IsNullOrWhiteSpace(subjectRefKey)) return false;
        if ((_tracker.IsAlert && string.Equals(_tracker.Subject, subjectRefKey, StringComparison.OrdinalIgnoreCase))
            || string.Equals(_latchedAlertSubject, subjectRefKey, StringComparison.OrdinalIgnoreCase))
        {
            _latchedAlertSubject = null;
            return true;
        }
        return false;
    }

    internal static PackageRunner? CachedPackagesOf(Node3D self, ref PackageRunner? cache)
    {
        if (cache is { } cached && GodotObject.IsInstanceValid(cached))
            return cached;
        cache = self.GetNodeOrNull<PackageRunner>(PackageRunner.NodePath);
        return cache;
    }

    private bool IgnoringCombat => Observer?.Node is { } self && CachedPackagesOf(self, ref _cachedPackages) is { Current.IgnoreCombat: true };

    private void SyncLatchedAlert()
    {
        if (_tracker.IsAlert && _tracker.Subject is { Length: > 0 } subject && !IgnoringCombat)
            _latchedAlertSubject = subject;
        else if (_latchedAlertSubject is not null
            && (_tracker.Subject is null || !string.Equals(_tracker.Subject, _latchedAlertSubject, StringComparison.OrdinalIgnoreCase)))
            _latchedAlertSubject = null;
    }

    public void Step(double delta)
    {
        if (Combat is { State.Life: ActorLife.Dead })
        {
            if (Seeing || _remembered || Groups.Contains(Observer.RefKey) || _latchedAlertSubject is not null || _tracker.IsAlert
                || _tracker.Subject is not null || _tracker.Awareness > 0f || LastSense is not null)
                Forget();
            return;
        }
        if (!TickSteps.TryClamp(delta, out double clamped)) return;
        delta = clamped;
        Clock += delta;
        Groups.Advance(Engine.GetPhysicsFrames(), delta);
        if (IsInactive())
        {
            Forget();
            return;
        }
        bool ignoring = IgnoringCombat;
        if (_ignoringCombat && !ignoring)
        {
            _latchedAlertSubject = null;
            _tracker.Reset();
        }
        _ignoringCombat = ignoring;
        if (!Seeing)
        {
            _tracker.Tick((float)Math.Max(0.0, delta));
            SyncLatchedAlert();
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
        SyncLatchedAlert();
        Remember(position, subject, PerceptionSense.Sight);
        Groups.Sighted(Observer.RefKey, subject, ToNumerics(position), string.Equals(_fightKey, subject, StringComparison.OrdinalIgnoreCase));
    }

    internal CombatMemoryState FightState(string? targetKey, bool fleeing)
    {
        if (targetKey is null || FightTarget(targetKey) is not { } foe || !FightWith(targetKey))
            return CombatMemoryState.Untracked;
        if (ActorCombat.Of(foe.Node) is { State.Unconscious: true }) return CombatMemoryState.Dropped;
        return Groups.State(Observer.RefKey, targetKey, fleeing);
    }

    internal void ReportEnemyEvent(string sourceKey, Vector3 position) =>
        Groups.Find(Observer.RefKey, sourceKey)?.Report(ToNumerics(position), Groups.Now);

    internal void EndFight()
    {
        _fightKey = null;
        if (Observer is { } self) Groups.Leave(self.RefKey);
    }

    private ActorIdentity? FightTarget(string key) =>
        ActorRegistry.Find(key) is { } foe && IsWatchable(foe, Observer) ? foe : null;

    private bool FightWith(string key)
    {
        if (PerceptionSettings.CombatMemory is not { } rules || FightTarget(key) is not { } foe) return false;
        var seed = RemembersSubject(key) ? _rememberedPosition : foe.Node.GlobalPosition;
        Groups.Track(Observer.RefKey, key, rules, ToNumerics(seed));
        _fightKey = key;
        return true;
    }

    private void TrackFight(Node3D self)
    {
        var detection = DetectionOf(self);
        var key = detection?.AggroTarget ?? detection?.ForcedTarget ?? detection?.ParkedTarget;
        if (key is null || FightTarget(key) is not { } foe)
        {
            EndFight();
            return;
        }
        bool sees = Seeing && string.Equals(_seenSubject, key, StringComparison.OrdinalIgnoreCase);
        if (FightWith(key)) Groups.Update(Observer.RefKey, key, ToNumerics(self.GlobalPosition), ToNumerics(foe.Node.GlobalPosition), sees);
    }

    private static System.Numerics.Vector3 ToNumerics(Vector3 value) => new((float)value.X, (float)value.Y, (float)value.Z);

    private static Vector3 ToGodot(System.Numerics.Vector3 value) => new(value.X, value.Y, value.Z);

    private void SenseSight()
    {
        var self = Observer.Node;
        if (!GodotObject.IsInstanceValid(self) || !self.IsInsideTree()) { Seeing = false; return; }
        var watched = WatchedTarget(self);
        Seeing = IsWatchable(watched, Observer) && TryObserveSight(self, watched!);
        _seenSubject = watched?.RefKey;
        TrackFight(self);
    }

    private ActorDetection? DetectionOf(Node3D self)
    {
        if (_cachedDetection is { } cached && GodotObject.IsInstanceValid(cached))
            return cached;
        _cachedDetection = self.GetNodeOrNull<ActorDetection>(ActorDetection.NodePath);
        return _cachedDetection;
    }

    private ActorIdentity? WatchedTarget(Node3D self)
    {
        var fighting = DetectionOf(self)?.AggroTarget;
        return (fighting is null ? null : ActorRegistry.Find(fighting)) ?? ActorRegistry.Player;
    }

    private static bool IsWatchable(ActorIdentity? watched, ActorIdentity observer)
        => watched is not null && watched != observer && GodotObject.IsInstanceValid(watched.Node) && watched.Node.IsInsideTree() && !ActorDetection.IsDead(watched);

    private bool TryObserveSight(Node3D self, ActorIdentity watched)
    {
        Vector3 eye = self.GlobalPosition + Vector3.Up * PerceptionMath.EyeHeight;
        Vector3 aim = watched.Node.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
        PlayerLightLevel = LightOn(watched, (float)eye.DistanceTo(aim));
        var own = PerceptionOwnColliders(self);
        float strength = SightSensor.Strength(Observer, watched, DetectionOf(self), this, own)
            ?? (PerceptionMath.InSight(eye, -self.GlobalBasis.Z, aim, Profile) && ActorDetection.CanSee(self, eye, aim, watched.Node, own) ? 1f : 0f);
        if (strength <= 0f) return false;
        _tracker.ObserveSight((float)PerceptionMath.SightInterval, watched.RefKey, strength);
        SyncLatchedAlert();
        if (_tracker.Awareness >= _tracker.Tunables.CautionThreshold)
            Remember(watched.Node.GlobalPosition, watched.RefKey, PerceptionSense.Sight);
        if (!Seeing) PerceptionBus.Report(new PerceptionEvent(Observer.RefKey, PerceptionSense.Sight, watched.Node.GlobalPosition, watched.RefKey, null));
        return true;
    }

    internal static float LightOn(ActorIdentity watched, float distanceMeters)
    {
        float playerLight = watched.Kind == ActorKind.Player ? PlayerLightStealthAt(watched, distanceMeters) : 0f;
        return PerceptionMath.LightLevel(ProbeLightLevel(watched), playerLight);
    }

    private static float PlayerLightStealthAt(ActorIdentity watched, float distanceMeters)
    {
        if (watched.Node is not Node3D playerNode || !GodotObject.IsInstanceValid(playerNode)) return 0f;
        if (PlayerLightBus.Settings is not { } settings) return 0f;
        return PlayerLightProfiles.StealthLevel(PlayerLightBus.PipBoy, PlayerLightBus.Headlamp, settings, PlayerLightBus.On, PlayerLightBus.InPowerArmor, distanceMeters);
    }

    private Godot.Collections.Array<Rid> PerceptionOwnColliders(Node3D self)
    {
        long stamp = CurrentColliderVersion(self);
        if (ColliderCachePolicy.CanReuse(_perceptionOwnColliders is not null, _perceptionColliderStamp, stamp))
            return _perceptionOwnColliders!;
        ReleaseOwnColliders();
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
        bool accepted = string.Equals(_tracker.Subject, noise.SourceRefKey, StringComparison.OrdinalIgnoreCase);
        if (noise.SourceRefKey is { } heard) ReportEnemyEvent(heard, noise.Position);
        if (accepted)
        {
            SyncLatchedAlert();
            if (!Seeing) Remember(noise.Position, noise.SourceRefKey, PerceptionSense.Hearing);
        }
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
            var detection = DetectionOf(Observer.Node);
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
        var source = ActorRegistry.Find(noise.SourceRefKey ?? "");
        bool isPlayer = source?.Kind == ActorKind.Player;
        bool exterior = PlayTravelHost.CurrentInteriorCell is null;
        float clearGain = _tracker.HearingGain(new HearingQuery(noise.Loudness, distance, true, isPlayer, noise.ArmorWeight, exterior));
        if (clearGain <= 0f)
        {
            gain = 0f;
            return false;
        }
        float occludedGain = _tracker.HearingGain(new HearingQuery(noise.Loudness, distance, false, isPlayer, noise.ArmorWeight, exterior));
        if (MathF.Abs(clearGain - occludedGain) < 1e-6f)
        {
            gain = clearGain;
            return true;
        }
        var eye = from + Vector3.Up * PerceptionMath.EyeHeight;
        var aim = noise.Position + Vector3.Up * PerceptionMath.TargetHeight;
        bool lineOfSight = HearingLineOfSight(Observer.Node, eye, aim, source?.Node, PerceptionOwnColliders(Observer.Node));
        gain = lineOfSight ? clearGain : occludedGain;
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
