using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Records;
using WeaponAnimTimings = OpenCommonwealth.Services.Combat.WeaponAnimTimings;

namespace OpenCommonwealth;

public partial class NpcCombatDriver : Node
{
    public const string NodeName = "NpcCombatDriver";
    public const string EnabledSetting = "garden/npc/combat_enabled";
    private const float ImpactHeight = 1f;
    private const float FireLoopGraceSeconds = 0.25f;

    [Signal] public delegate void PhaseChangedEventHandler(string phase, string targetRefKey);

    public static event Action<ActorIdentity, string?, int>? CombatStateChanged;

    public NpcCombatBrain Brain { get; private set; } = null!;
    public ActorIdentity Actor { get; private set; } = null!;
    public NavProfile? Profile { get; private set; }
    public string? WeaponKeyForKillMove => _weaponKind == WeaponKind.Melee ? _weaponKey : null;
    public float AttackDamageForKillMove => Brain.Tunables.AttackDamage;

    private readonly NpcCombatMotion _motion = new();
    private readonly CombatFireLoop _fireLoop = new();
    private Node3D _puppet = null!;
    private ActorCombat _combat = null!;
    private ActorDetection _detection = null!;
    private ActorPerception _perception = null!;
    private float _clock;
    private WeaponKind _weaponKind = WeaponKind.Other;
    private string? _weaponKey;
    private UpperBodyLayerProfile _upperBodyProfile = UpperBodyLayerProfile.Unread;
    private bool? _automatic;
    private float _lastHit = float.NegativeInfinity;
    private int _burstShots;
    private PairedKillMoveHost? _killMove;

    static NpcCombatDriver() => NpcPuppetMeta.CombatControlsOverride ??= Controls;

    public static bool Controls(Node? puppet) =>
        puppet != null && GodotObject.IsInstanceValid(puppet) && puppet.GetNodeOrNull<NpcCombatDriver>(NodeName) is { } driver && driver.Brain.Engaged;

    public static NpcCombatDriver? Attach(Node3D puppet, ActorIdentity actor, NavProfile? profile = null)
    {
        if (!ProjectSettings.GetSetting(EnabledSetting, true).AsBool()) return null;
        if (puppet.GetNodeOrNull<NpcCombatDriver>(NodeName) is { } existing) return existing;
        if (ActorCombat.Of(puppet) is not { } combat || puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is not { } detection
            || puppet.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName) is not { } perception) return null;
        var (tunables, weaponKind, weaponKey, upperBodyProfile) = ReadCombatSetup(actor);
        var driver = new NpcCombatDriver { Name = NodeName, Actor = actor, Profile = profile, Brain = new NpcCombatBrain(tunables), _weaponKind = weaponKind, _weaponKey = weaponKey, _upperBodyProfile = upperBodyProfile, _combat = combat, _detection = detection, _perception = perception };
        driver._motion.SetWeaponTimings(ReadWeaponTimings(weaponKey));
        puppet.AddChild(driver);
        return driver;
    }

    internal static CombatTunables ReadTunables(ActorIdentity actor) => ReadCombatSetup(actor).Tunables;

    internal static (CombatTunables Tunables, WeaponKind WeaponKind, string? WeaponKey, UpperBodyLayerProfile UpperBodyProfile) ReadCombatSetup(ActorIdentity actor) =>
        NpcCombatRuntimePort.Current.ReadCombatSetup(actor.RefKey, actor.NpcKey, PlayerLevelSource.Current);

    internal static WeaponAnimTimings? ReadWeaponTimings(string? weaponKey) =>
        NpcCombatRuntimePort.Current.ReadWeaponTimings(weaponKey);

    public override void _EnterTree()
    {
        _puppet = GetParent<Node3D>();
        Brain.PhaseChanged += OnPhaseChanged;
        Brain.CombatStateChanged += OnCombatStateChanged;
        ActorCombat.Hit += OnActorHit;
        _killMove ??= new PairedKillMoveHost();
    }

    public override void _ExitTree()
    {
        Brain.PhaseChanged -= OnPhaseChanged;
        Brain.CombatStateChanged -= OnCombatStateChanged;
        ActorCombat.Hit -= OnActorHit;
        _killMove?.Interrupt("attacker exiting tree");
        _killMove?.Dispose();
        _killMove = null;
        _fireLoop.Stop();
        EngineLiveState.Store.PutCombatState(Actor.RefKey, 0);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _clock += dt;
        if (ProcessPaused()) return;
        var target = ResolveLiveTarget();
        ResumeParked(target);
        EngageForced(target);
        var state = _combat.State;
        var sense = SenseOf(target, state);
        if (target is not null) ActorIkModifier.SetLookAt(_puppet, target.Node);
        _killMove?.Tick(dt);
        if (_killMove is { Active: true })
        {
            _motion.Halt(_puppet);
            UpdateFireLoop(CombatPhase.Idle);
            return;
        }
        var resolved = ResolveStrike(target, sense.Distance, state);
        var step = Brain.Step(dt, sense, resolved.Victim, _motion.IsReloading ? null : resolved.Strike, _motion.IsReloading ? null : resolved.Launch);
        ApplyStep(dt, step, state, target, resolved.Launching);
    }

    private readonly record struct ResolvedStrike(IEffectTarget? Victim, Func<float, bool>? Strike, Func<float, bool>? Launch, bool Launching);

    private bool ProcessPaused()
    {
        if (ActorCombat.IsPairedLocked(_puppet))
        {
            _fireLoop.Stop();
            _motion.Halt(_puppet);
            return true;
        }
        if (!ActorDetection.IsActive(_combat, _puppet) || !NpcCrowdBudget.IsActive(_puppet))
        {
            Suspend();
            return true;
        }
        var aggro = _detection.AggroTarget ?? _detection.ForcedTarget ?? _detection.ParkedTarget;
        if ((Brain.Phase != CombatPhase.Idle || aggro is not null) && SceneBound())
        {
            Suspend();
            return true;
        }
        return false;
    }

    private ActorIdentity? ResolveLiveTarget()
    {
        var aggro = _detection.AggroTarget ?? _detection.ForcedTarget ?? _detection.ParkedTarget;
        var target = aggro is not null ? ActorRegistry.Find(aggro) : null;
        if (target is not null && (!GodotObject.IsInstanceValid(target.Node) || !target.Node.IsInsideTree() || IsDown(target))) target = null;
        return target;
    }

    private void ResumeParked(ActorIdentity? target)
    {
        if (_detection.Unpark() is { } parked && parked == target?.RefKey) Brain.Resume(parked);
    }

    private void EngageForced(ActorIdentity? target)
    {
        bool forced = target is not null && _detection.TakeForcedStart();
        if (!forced || target is null) return;
        _perception.Notice(target.Node.GlobalPosition, target.RefKey);
        Brain.Engage(target.RefKey);
    }

    private CombatSense SenseOf(ActorIdentity? target, ActorState state)
    {
        bool hostile = target is not null && (target.RefKey == _detection.ForcedTarget || (_detection.Relations ?? ActorRelations.Source).Between(Actor, target) == ActorRelation.Enemy);
        float? fraction = state.Health is { } health && state.MaxHealth is { } max && max > 0f ? health / max : null;
        float distance = target is null ? float.PositiveInfinity : (float)_puppet.GlobalPosition.DistanceTo(target.Node.GlobalPosition);
        return new CombatSense(target?.RefKey, hostile, _perception.Seeing, _perception.IsAlert, distance, fraction, _motion.CanFlee(_clock), Incapacitated: !state.CanAct);
    }

    private bool LaunchesProjectiles => _weaponKind is WeaponKind.Thrown or WeaponKind.Mine;

    private bool TryPlanThrownLaunch(ActorIdentity? target, float distance)
    {
        if (!LaunchesProjectiles || target is null || distance > Brain.Tunables.AttackRange) return false;
        if (_weaponKey is not { } wkey || PlayerCombatActions.Projectiles is not { } host) return false;
        return ProjectileHost.CanLaunchFromWeapon(wkey, host);
    }

    private void PlayThrownRelease() =>
        CombatSounds.PlayWeapon(_puppet, _weaponKey, CombatSoundRules.FireCues(player: false));

    private ResolvedStrike ResolveStrike(ActorIdentity? target, float distance, ActorState state)
    {
        bool launching = TryPlanThrownLaunch(target, distance);
        if (!state.CanAttack) return new ResolvedStrike(null, null, null, false);
        if (LaunchesProjectiles) return launching ? BuildLaunchStrike(target) : new ResolvedStrike(null, null, null, false);
        var victim = DirectVictim(target, distance);
        if (victim is null) return new ResolvedStrike(null, null, null, false);
        return new ResolvedStrike(victim, DirectStrike(target, victim), null, false);
    }

    private ResolvedStrike BuildLaunchStrike(ActorIdentity? target)
    {
        if (target is null) return new ResolvedStrike(null, null, null, false);
        return new ResolvedStrike(null, null, _ => LaunchThrown(target), true);
    }

    private Func<float, bool>? DirectStrike(ActorIdentity? target, IEffectTarget? victim)
    {
        if (target is null || victim is null) return null;
        if (ActorCombat.Of(target.Node) is { } victimCombat)
        {
            return amount =>
            {
                bool melee = _weaponKind == WeaponKind.Melee;
                if (melee && TryStartKillMove(target)) return true;
                if (melee && ActorCombat.TryBeginPairedOnDamage(victimCombat, Actor, _weaponKey, melee, amount)) return true;
                return Strike(victimCombat, target, amount, (target.Node.GlobalPosition - _puppet.GlobalPosition).Normalized());
            };
        }
        if (target.Kind != ActorKind.Player) return null;
        return amount =>
        {
            if (_weaponKind == WeaponKind.Melee
                && ActorCombat.TryBeginPairedOnDamage(target, Actor, _weaponKey, true, amount, false) is not null
                && ActorCombat.IsPairedLocked(target.Node)) return true;
            return VictimOf(target)?.Change(TrackedActorValue.Health, -amount) == true;
        };
    }

    private IEffectTarget? DirectVictim(ActorIdentity? target, float distance)
    {
        if (distance > Brain.Tunables.AttackRange || target is null) return null;
        return VictimOf(target);
    }

    private bool LaunchThrown(ActorIdentity target)
    {
        if (_weaponKey is not { } wkey || PlayerCombatActions.Projectiles is not { } host) return false;
        var from = _puppet.GlobalPosition + Vector3.Up * ImpactHeight;
        var to = target.Node.GlobalPosition + Vector3.Up * ImpactHeight;
        var dir = to - from;
        if (dir.LengthSquared() <= 0f) return false;
        var launch = new ProjectileLaunch(wkey, Actor.RefKey, target.RefKey, 0f, from, dir.Normalized());
        if (!ProjectileHost.TryLaunchFromWeapon(launch, host)) return false;
        PlayThrownRelease();
        return true;
    }

    private void ApplyStep(float dt, CombatStep step, ActorState state, ActorIdentity? target, bool launching)
    {
        _motion.TickReload(_puppet, state.CanAttack ? dt : 0f);
        _motion.UpdateAction(_puppet, state.CanAttack && step.Hit && !_motion.IsReloading, _weaponKind, _upperBodyProfile);
        RecordHit(step.Hit);
        if (state.CanAttack && step.Hit && target is not null && !launching) PlayAttackSounds(target);
        UpdateFireLoop(state.CanAttack ? step.Phase : CombatPhase.Idle);
        if (!state.CanMove) _motion.Halt(_puppet);
        else _motion.Move(new NpcCombatMoveRequest(_puppet, step.Phase, target, _perception.Seeing, _perception.LastKnownPosition, Profile, _clock));
    }

    private void RecordHit(bool hit)
    {
        if (!hit) return;
        _lastHit = _clock;
        _burstShots++;
    }

    private bool TryStartKillMove(ActorIdentity target)
    {
        if (_killMove is null || _weaponKind != WeaponKind.Melee) return false;
        if (_killMove.Active) return true;
        return _killMove.TryStartForStrike(Actor, target, _puppet, Brain.Tunables.AttackDamage, _weaponKey);
    }

    private void Suspend()
    {
        if (Brain.Phase != CombatPhase.Idle) ActorIkModifier.SetLookAt(_puppet, null);
        _killMove?.Interrupt("combat driver suspended");
        _killMove?.Tick(0);
        var canFight = ActorDetection.IsActive(_combat, _puppet);
        if (Brain.Phase != CombatPhase.Idle)
        {
            var forced = _detection.ForcedTarget;
            var target = Brain.Engaged ? Brain.Target : null;
            Brain.Reset(announce: false);
            if (canFight) _detection.Park(target, forced);
        }
        if (!canFight)
        {
            _detection.Park(null, _detection.ForcedTarget);
            Brain.Announce();
        }
        _fireLoop.Stop();
    }

    private void UpdateFireLoop(CombatPhase phase)
    {
        bool firing = phase == CombatPhase.Attack && _clock - _lastHit <= Brain.Tunables.AttackCooldown + FireLoopGraceSeconds;
        if (!firing) _burstShots = 0;
        bool automatic = firing && IsAutomatic();
        _fireLoop.Update(_puppet, CombatSoundRules.LoopWeapon(_weaponKey, automatic, firing, _burstShots));
    }

    private bool IsAutomatic() =>
        _weaponKind == WeaponKind.Ranged && _weaponKey is { } key && (_automatic ??= WeaponRecords.Of(key)?.Automatic == true);

    private static int StaggerMagnitudeOf(string? weaponKey) =>
        weaponKey is { } key ? WeaponRecords.Of(key)?.StaggerMagnitude ?? 0 : 0;

    private bool Strike(ActorCombat victimCombat, ActorIdentity target, float amount, Vector3 hitDirection) =>
        victimCombat.Damage(amount, Actor, _weaponKey, new ActorDamageSpec
        {
            StaggerMagnitude = StaggerMagnitudeOf(_weaponKey),
            HitDirection = hitDirection,
            Exploded = IsExplosiveWeapon(),
            ExplosionForce = (float)ExplosionForceOf(),
            HitPartType = HitPartTypeOf(target),
        });

    private byte? HitPartTypeOf(ActorIdentity target)
    {
        if (ActorCombat.Of(target.Node) is not { } combat) return null;
        var service = ActorHealth.RagdollService();
        var parts = service.PartsFor(combat.Identity.NpcKey);
        if (parts is null || parts.Count == 0) return null;
        var hitPartType = ClosestPartType(target.Node, parts);
        return hitPartType is { } type ? RagdollRules.HitPart(parts, type)?.PartType : null;
    }

    private byte? ClosestPartType(Node3D targetNode, IReadOnlyList<BodyPartData> parts)
    {
        if (!GodotObject.IsInstanceValid(targetNode) || !targetNode.IsInsideTree() || !GodotObject.IsInstanceValid(_puppet)) return null;
        Skeleton3D? skeleton = null;
        foreach (var child in targetNode.FindChildren("*", nameof(Skeleton3D), true, false))
        {
            if (child is Skeleton3D candidate && GodotObject.IsInstanceValid(candidate)) { skeleton = candidate; break; }
        }
        if (skeleton is null) return null;
        var from = _puppet.GlobalPosition + Vector3.Up * ImpactHeight;
        var to = targetNode.GlobalPosition + Vector3.Up * ImpactHeight;
        byte? bestType = null;
        double best = double.MaxValue;
        int boneCount = skeleton.GetBoneCount();
        for (int b = 0; b < boneCount; b++)
        {
            var part = RagdollRules.PartForNode(parts, skeleton.GetBoneName(b));
            if (part is null) continue;
            var world = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(b).Origin;
            double t = SegmentParameter(from, to, world);
            double d = world.DistanceSquaredTo(from + (to - from) * (float)t);
            if (d < best) { best = d; bestType = part.PartType; }
        }
        return bestType;
    }

    private static double SegmentParameter(Vector3 from, Vector3 to, Vector3 point)
    {
        var segment = to - from;
        double lengthSquared = segment.LengthSquared();
        if (lengthSquared < 1e-8) return 0;
        double t = (point - from).Dot(segment) / lengthSquared;
        return Math.Clamp(t, 0, 1);
    }

    private bool IsExplosiveWeapon() => _weaponKind == WeaponKind.Thrown || _weaponKind == WeaponKind.Mine;

    private double ExplosionForceOf() => _weaponKey is { } key && HazardRecordAccess.TryReadExplosion(key) is { } info ? info.Force : 0;

    private void PlayAttackSounds(ActorIdentity target)
    {
        if (!_fireLoop.Playing)
        {
            CombatSounds.PlayWeapon(_puppet, _weaponKey, CombatSoundRules.FireCues(player: false));
            EmitWeaponNoise(_puppet.GlobalPosition, _weaponKey, Actor.RefKey);
        }
        var impactAt = target.Node.GlobalPosition + Vector3.Up * ImpactHeight;
        CombatSounds.PlayImpact(target.Node, impactAt, _weaponKey, Actor.NpcKey, target.NpcKey);
        DynamicDecalHost.Ensure(_puppet).PlaceImpact(_weaponKey, Actor.NpcKey, target.NpcKey, null, impactAt, (_puppet.GlobalPosition - impactAt).Normalized());
    }

    private static bool IsDown(ActorIdentity target) =>
        target.Kind == ActorKind.Player ? (PlayerHealth.Current is { } vitals && vitals.Health <= 0) : ActorDetection.IsDead(target);

    private static void EmitWeaponNoise(Vector3 at, string? weaponKey, string? sourceRefKey)
    {
        float loudness = PerceptionSettings.Current.CombatLoudness;
        if (weaponKey is not null && PlayRecordAccess.TryReadActiveRecords(
                records => WeaponRecords.AttackSoundLoudness(records, weaponKey, loudness), out var scaled) && scaled is { } scaledLoudness)
            loudness = scaledLoudness;
        PerceptionBus.EmitNoise(new NoiseEvent(at, loudness, NoiseKind.Combat, sourceRefKey, weaponKey));
    }

    private void PlayDrawSound(CombatPhase previous, CombatPhase next)
    {
        if (_combat.State.IsDead) return;
        bool wasEngaged = NpcCombatBrain.IsEngaged(previous);
        if (!wasEngaged && NpcCombatBrain.IsEngaged(next))
            CombatSounds.PlayWeapon(_puppet, _weaponKey, CombatSoundRules.EquipCues(swapped: false));
        else if (wasEngaged && next == CombatPhase.Idle)
            CombatSounds.PlayWeapon(_puppet, _weaponKey, CombatSoundRules.HolsterCues);
    }

    private bool SceneBound() => NpcCombatRuntimePort.Current.IsSceneBound(this, Actor.RefKey);

    private IEffectTarget? VictimOf(ActorIdentity? target)
    {
        if (target is null) return null;
        if (target.Kind == ActorKind.Player) return PlayerHealth.Target;
        return ActorCombat.Of(target.Node) is { } combat ? ActorCombatTarget.Of(combat) : null;
    }

    private void OnActorHit(ActorCombat combat, ActorIdentity? source, string? weapon)
    {
        if (combat != _combat || _combat.State.IsDead || !GodotObject.IsInstanceValid(_puppet)) return;
        NpcCombatMotion.PlayHit(_puppet);
    }

    private void OnCombatStateChanged(string? target, int state) => CombatStateChanged?.Invoke(Actor, target, state);

    private void OnPhaseChanged(CombatPhase previous, CombatPhase next)
    {
        if (!NpcCombatBrain.IsEngaged(previous) && NpcCombatBrain.IsEngaged(next))
            NpcDialogue.TryBark(_puppet, BarkKind.Combat, NpcDialogue.BarkClockSeconds);
        EngineLiveState.Store.PutCombatState(Actor.RefKey, NpcCombatBrain.ConditionState(next));
        EmitSignal(SignalName.PhaseChanged, next.ToString(), Brain.Target ?? "");
        _motion.OnPhaseChanged(_puppet, previous, next, _upperBodyProfile);
        PlayDrawSound(previous, next);
        if (next == CombatPhase.Idle && NpcCombatBrain.IsEngaged(previous))
        {
            ActorIkModifier.SetLookAt(_puppet, null);
            _detection.ClearAggro();
        }
    }
}
