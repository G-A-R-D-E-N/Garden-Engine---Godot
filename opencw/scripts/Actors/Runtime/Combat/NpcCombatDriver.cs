using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Session;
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
    public static event Action<ActorIdentity, string?, int>? CombatTargetChanged;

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
    private string? _defaultWeaponKey;
    private UpperBodyLayerProfile _upperBodyProfile = UpperBodyLayerProfile.Unread;
    private bool? _automatic;
    private bool _falloffWarned;
    private float _lastHit = float.NegativeInfinity;
    private int _burstShots;
    private PairedKillMoveHost? _killMove;
    private Node3D? _lastLookTarget;
    private readonly NpcCombatAid _aid = new();
    private readonly NpcNerve _nerve = new();
    private readonly CombatSuppression _suppression = new();
    private float _grenadeCooldown;
    private float _blockUntil;
    private float _counterWindowUntil;
    private float _lastExplosiveWarnAt = float.NegativeInfinity;
    private bool _friendlyBlockedLane;
    private float _laneStrafeX;
    private float _laneStrafeZ;
    private bool _incomingExplosive;
    private LimbCrippleEffects _crippleEffects;
    private bool _selfDestructActive;
    private float _selfDestructTimer;
    private const float RobotSelfDestructCountdownSeconds = 6.0f;
    private const float RobotSelfDestructBlastRadiusMeters = 8.0f;
    private const float RobotSelfDestructDamage = 250f;
    private MeleeCombatSettings _meleeSettings = MeleeCombatSettings.Default;
    private string? _secondaryGrenadeKey;
    private bool _secondaryGrenadeChecked;
    private bool _parking;

    internal bool IsCrouching => _motion.Crouching;
    internal static ExplosiveDangerRegistry ExplosiveDangers { get; } = new();
    private const float NpcBlockDurationSeconds = 0.85f;
    private const float NpcCounterWindowSeconds = 1.25f;
    private const float DefaultGrenadeDangerLifetimeSeconds = 5f;
    private const float DefaultMineDangerLifetimeSeconds = 60f;
    private const float ExplosiveWarnCooldownSeconds = 4f;
    private static readonly List<(Vector3 Position, ProjectileInfo Info)> ActiveMineScratch = new(8);
    private const float WeaponSkeletonRetrySeconds = 2f;
    private readonly ActorWeaponAttachment _weaponAttachment = new();
    private Skeleton3D? _weaponSkeleton;
    private float _weaponSkeletonRetryAt;

    static NpcCombatDriver() => NpcPuppetMeta.CombatControlsOverride ??= Controls;

    private static readonly Dictionary<ulong, NpcCombatDriver> DriversByPuppetId = [];
    private ulong _puppetId;

    public static bool Controls(Node? puppet) =>
        DriversByPuppetId.Count > 0 && puppet != null && GodotObject.IsInstanceValid(puppet)
        && DriversByPuppetId.TryGetValue(puppet.GetInstanceId(), out var driver) && driver.Brain.Engaged;

    internal static bool TryResolveNpcMeleeBlock(Node3D? puppet, float incomingDamage, out float mitigatedDamage)
    {
        mitigatedDamage = incomingDamage;
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return false;
        if (!DriversByPuppetId.TryGetValue(puppet.GetInstanceId(), out var driver)) return false;
        if (driver._clock > driver._blockUntil || incomingDamage <= 0f || !float.IsFinite(incomingDamage)) return false;
        var resolved = MeleeCombat.ResolveBlock(
            new MeleeBlockInput(incomingDamage, true, DamageSource.Melee, driver.Brain.Tunables.AttackDamage),
            driver._meleeSettings);
        mitigatedDamage = (float)Math.Max(0d, resolved.Damage);
        driver._counterWindowUntil = driver._clock + NpcCounterWindowSeconds;
        CombatVoice.Say(puppet, "BLOC", driver.Brain.Target);
        return true;
    }

    public static NpcCombatDriver? Attach(Node3D puppet, ActorIdentity actor, NavProfile? profile = null)
    {
        if (!ProjectSettings.GetSetting(EnabledSetting, true).AsBool()) return null;
        if (puppet.GetNodeOrNull<NpcCombatDriver>(NodeName) is { } existing) return existing;
        if (ActorCombat.Of(puppet) is not { } combat || puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is not { } detection
            || puppet.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName) is not { } perception) return null;
        var (tunables, weaponKind, weaponKey, upperBodyProfile) = ReadCombatSetup(actor);
        var defaultWeaponKey = NpcCombatRuntimePort.Current.ReadDefaultWeaponKey(actor.RefKey, actor.NpcKey, PlayerLevelSource.Current);
        var driver = new NpcCombatDriver { Name = NodeName, Actor = actor, Profile = profile, Brain = new NpcCombatBrain(tunables), _weaponKind = weaponKind, _weaponKey = weaponKey, _defaultWeaponKey = defaultWeaponKey, _upperBodyProfile = upperBodyProfile, _combat = combat, _detection = detection, _perception = perception };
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
        _puppetId = _puppet.GetInstanceId();
        DriversByPuppetId[_puppetId] = this;
        _motion.CoverSettings = ReadCoverSettings();
        _meleeSettings = ReadMeleeSettings();
        Brain.PhaseChanged += OnPhaseChanged;
        Brain.TargetLost += _perception.EndFight;
        Brain.CombatStateChanged += OnCombatStateChanged;
        _detection.Cleared += OnAggroCleared;
        Brain.TargetChanged += OnTargetChanged;
        ActorCombat.Hit += OnActorHit;
        _killMove ??= new PairedKillMoveHost();
        SetProcess(false);
        NpcTickDispatcher.Register(this);
    }

    public override void _Ready() => SetProcess(false);

    private static NavCoverSettings ReadCoverSettings() =>
        PlayRecordAccess.TryReadRecords(
            records => NavCoverSettings.From(new RadicleRecordReader(records)),
            out var settings,
            ex => GD.PushWarning($"NpcCombatDriver cover settings read failed: {ex.Message}"))
            ? settings
            : NavCoverSettings.Default;

    private static MeleeCombatSettings ReadMeleeSettings() =>
        PlayRecordAccess.TryReadRecords(
            WeaponRecords.MeleeSettings,
            out var settings,
            ex => GD.PushWarning($"NpcCombatDriver melee settings read failed: {ex.Message}"))
            ? settings
            : MeleeCombatSettings.Default;

    private static float SharedClockSeconds() => Time.GetTicksMsec() * 0.001f;

    public override void _ExitTree()
    {
        if (_puppetId != 0 && DriversByPuppetId.TryGetValue(_puppetId, out var registered) && ReferenceEquals(registered, this))
            DriversByPuppetId.Remove(_puppetId);
        _puppetId = 0;
        NpcTickDispatcher.Unregister(this);
        _motion.ReleaseAll();
        Brain.PhaseChanged -= OnPhaseChanged;
        Brain.TargetLost -= _perception.EndFight;
        Brain.CombatStateChanged -= OnCombatStateChanged;
        _detection.Cleared -= OnAggroCleared;
        Brain.TargetChanged -= OnTargetChanged;
        ActorCombat.Hit -= OnActorHit;
        _killMove?.Dispose();
        _killMove = null;
        _weaponAttachment.Dispose();
        _weaponSkeleton = null;
        _lastLookTarget = null;
        _fireLoop.Stop();
        EngineLiveState.Store.PutCombatState(Actor.RefKey, 0);
    }

    private const float IdleTickIntervalSeconds = 0.05f;
    private float _idleAccum;
    private bool _idleStaggered;

    internal void TickProcess(double delta)
    {
        if (NetSessionController.Active is { IsClient: true }) return;
        float dt = (float)delta;
        _clock += dt;
        SyncWeaponModel();
        if (ShouldThrottleIdle(dt, out float stepDt)) return;
        _suppression.Tick(stepDt);
        _grenadeCooldown = Math.Max(0f, _grenadeCooldown - stepDt);
        if (ProcessPaused()) return;
        _crippleEffects = NpcInjuries.EffectsOf(_puppet);
        var target = ResumeParked(ResolveTarget());
        target = EngageForced(target);
        if (target is null && Brain.Phase == CombatPhase.Idle) _nerve.End();
        if (TickRobotSelfDestruct(stepDt, target)) return;
        _incomingExplosive = CheckExplosiveDanger();
        var state = _combat.State;
        _aid.Tick(Actor, state, Brain.Engaged, _clock);
        var sense = BuildSense(target, state);
        if (target is not null && !ReferenceEquals(_lastLookTarget, target.Node))
        {
            if (ActorIkModifier.SetLookAt(_puppet, target.Node))
                _lastLookTarget = target.Node;
        }
        else if (target is null)
        {
            _lastLookTarget = null;
        }
        _killMove?.Tick(stepDt);
        if (_killMove is { Active: true })
        {
            _motion.Halt(_puppet);
            UpdateFireLoop(CombatPhase.Idle);
            return;
        }
        var resolved = ResolveStrike(target, sense, state);
        EvaluateDefensiveMeleeBlock(target, state, sense.Distance);
        var reloading = _motion.IsReloading;
        bool blocking = _clock <= _blockUntil;
        bool holdFire = reloading || blocking || _friendlyBlockedLane || _incomingExplosive || _motion.CorneredCowering || _motion.LastTactic.HoldFire;
        var step = Brain.Step(stepDt, sense, holdFire ? null : resolved.Victim, holdFire ? null : resolved.Strike, holdFire ? null : resolved.Launch);
        ApplyStep(stepDt, step, state, target, resolved.Launching);
    }

    private bool ShouldThrottleIdle(float dt, out float stepDt)
    {
        bool idle = Brain.Phase == CombatPhase.Idle && _killMove is not { Active: true } && !_motion.IsReloading
            && _detection.AggroTarget is null && _detection.ForcedTarget is null && _detection.ParkedTarget is null;
        if (!idle)
        {
            stepDt = dt + _idleAccum;
            _idleAccum = 0f;
            return false;
        }
        if (!_idleStaggered)
        {
            _idleStaggered = true;
            _idleAccum = IdleTickIntervalSeconds * (NpcPuppetMeta.SeedFor(Actor.RefKey) % 1000) / 1000f;
        }
        float interval = NpcCrowdBudget.TierOfId(_puppetId, _puppet) == CrowdTier.Hidden ? 0.4f : IdleTickIntervalSeconds;
        _idleAccum += dt;
        if (_idleAccum < interval)
        {
            stepDt = 0f;
            return true;
        }
        stepDt = _idleAccum;
        _idleAccum = 0f;
        return false;
    }

    private readonly record struct ResolvedStrike(IEffectTarget? Victim, Func<float, bool>? Strike, Func<float, bool>? Launch, bool Launching);

    private bool ProcessPaused()
    {
        if (OpenCommonwealth.UI.DevConsole.GameConsoleWorld.CombatAiDisabled || OpenCommonwealth.UI.DevConsole.GameConsoleWorld.AiDisabled)
        {
            _fireLoop.Stop();
            _motion.Halt(_puppet);
            return true;
        }
        if (ActorCombat.IsPairedLocked(_puppet) || _combat.State.Paralyzed)
        {
            _fireLoop.Stop();
            _motion.Halt(_puppet);
            return true;
        }
        if (!ActorDetection.IsActive(_combat, _puppet) || !NpcCrowdBudget.IsActive(_puppet, _combat))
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

    private ActorIdentity? ResolveTarget()
    {
        var aggro = _detection.AggroTarget ?? _detection.ForcedTarget ?? _detection.ParkedTarget;
        var target = aggro is not null ? ActorRegistry.Find(aggro) : null;
        if (target is not null && (!GodotObject.IsInstanceValid(target.Node) || !target.Node.IsInsideTree() || IsDown(target))) target = null;
        return target;
    }

    private ActorIdentity? ResumeParked(ActorIdentity? target)
    {
        if (_detection.Unpark() is not { } parked) return target;
        if (parked != target?.RefKey)
        {
            if (target is null && (_detection.AssistFrom is not null || _detection.ScanForced)) _detection.ClearAggro();
            _nerve.End();
            return target;
        }
        if (!AutomaticOrderHolds(parked))
        {
            _detection.ClearAggro();
            return null;
        }
        Brain.Resume(parked);
        return target;
    }

    private ActorIdentity? EngageForced(ActorIdentity? target)
    {
        bool forced = target is not null && _detection.TakeForcedStart();
        if (!forced || target is null) return target;
        if (!AutomaticOrderHolds(target.RefKey) || (_detection.TakeRadiusStart() && _puppet.GetNodeOrNull<NpcAggroRadius>(NpcAggroRadius.NodeName)?.StillAttacks(_puppet, target) != true))
        {
            _detection.ClearAggro();
            return null;
        }
        _perception.Notice(target.Node.GlobalPosition, target.RefKey);
        Brain.Engage(target.RefKey);
        return target;
    }

    private bool AutomaticOrderHolds(string targetKey) =>
        (_detection.AssistFrom is not { } attackerKey || TeammateAssist.StillAssists(attackerKey, _detection.Combat))
        && (!_detection.ScanForced || TeammateAssist.StillScans(_detection, targetKey));

    private CombatSense BuildSense(ActorIdentity? target, ActorState state)
    {
        bool hostile = target is not null && (target.RefKey == _detection.ForcedTarget || (_detection.Relations ?? ActorRelations.Source).Between(Actor, target) == ActorRelation.Enemy);
        float? fraction = state.Health is { } health && state.MaxHealth is { } max && max > 0f ? health / max : null;
        float distance = target is null ? float.PositiveInfinity : (float)_puppet.GlobalPosition.DistanceTo(target.Node.GlobalPosition);
        bool coverAvailable = Brain.NeedsCoverSense(hostile, _perception.Seeing) && _motion.CoverAvailable(_puppet);
        var memory = _perception.FightState(target?.RefKey, Brain.Phase == CombatPhase.Flee);
        return new CombatSense(target?.RefKey, hostile, _perception.Seeing, _perception.IsAlert, distance, fraction, _motion.CanFlee(_clock), coverAvailable, Incapacitated: !state.CanAct, Memory: memory, Flee: hostile ? _nerve.Flees(Actor, target, _clock) : null);
    }

    private bool LaunchesProjectiles => _weaponKind is WeaponKind.Thrown or WeaponKind.Mine;

    private bool TryPlanThrownLaunch(ActorIdentity? target, float distance)
    {
        if (!LaunchesProjectiles || target is null || distance > Brain.Tunables.AttackRange) return false;
        if (_weaponKey is not { } wkey || PlayerCombatActions.Projectiles is not { } host) return false;
        return ProjectileHost.CanLaunchFromWeapon(wkey, host);
    }

    private void PlayThrownRelease()
    {
        var links = Brain.Tunables.Attack.DamageWeapon?.Links;
        CombatSounds.PlayWeaponWithOverrides(_puppet, _weaponKey, CombatSoundRules.FireCues(player: false), links?.Keywords, links?.AttackSound);
    }

    private ResolvedStrike ResolveStrike(ActorIdentity? target, CombatSense sense, ActorState state)
    {
        _friendlyBlockedLane = false;
        _laneStrafeX = 0f;
        _laneStrafeZ = 0f;
        bool launching = TryPlanThrownLaunch(target, sense.Distance);
        if (!state.CanAttack) return new ResolvedStrike(null, null, null, false);
        if (LaunchesProjectiles) return launching ? BuildLaunchStrike(target) : new ResolvedStrike(null, null, null, false);
        if (target is not null && !LaunchesProjectiles && TryPlanSecondaryGrenade(target, sense.Distance, out var grenadeKey))
            return new ResolvedStrike(null, null, _ => LaunchSecondaryGrenade(target, grenadeKey), true);
        if (_weaponKind == WeaponKind.Ranged && target is not null && sense.Distance <= Brain.Tunables.AttackRange && sense.Visible)
        {
            var muzzle = _puppet.GlobalPosition + Vector3.Up * ImpactHeight;
            var aim = target.Node.GlobalPosition + Vector3.Up * ImpactHeight;
            if (CheckFriendlyFireLane(muzzle, aim, target.RefKey, out float sx, out float sz))
            {
                _friendlyBlockedLane = true;
                _laneStrafeX = sx;
                _laneStrafeZ = sz;
                return new ResolvedStrike(null, null, null, false);
            }
            if (!ActorDetection.CanSee(_puppet, muzzle, aim, target.Node))
                return new ResolvedStrike(null, null, null, false);
            if (PlayerCombatActions.Projectiles is { } host && _weaponKey is { } wkey && ProjectileHost.CanLaunchFromWeapon(wkey, host))
                return new ResolvedStrike(null, null, damage => FireRangedProjectile(target, damage, host), true);
        }
        var victim = DirectVictim(target, sense.Distance);
        if (victim is null) return new ResolvedStrike(null, null, null, false);
        return new ResolvedStrike(victim, DirectStrike(target, victim), null, false);
    }

    private bool CheckFriendlyFireLane(Vector3 muzzle, Vector3 aim, string targetRefKey, out float strafeX, out float strafeZ)
    {
        strafeX = 0f;
        strafeZ = 0f;
        var relations = _detection.Relations ?? ActorRelations.Source;
        var npcs = ActorRegistry.Npcs();
        for (int i = 0; i < npcs.Length; i++)
        {
            var ally = npcs[i];
            if (ally.RefKey == Actor.RefKey || ally.RefKey == targetRefKey) continue;
            if (!GodotObject.IsInstanceValid(ally.Node) || !ally.Node.IsInsideTree() || IsDown(ally)) continue;
            if (relations.Between(Actor, ally) is not (ActorRelation.Ally or ActorRelation.Friend)) continue;
            var pos = ally.Node.GlobalPosition + Vector3.Up * ImpactHeight;
            var check = CombatLineOfFire.CheckAllyInLane(
                (float)muzzle.X, (float)muzzle.Y, (float)muzzle.Z,
                (float)aim.X, (float)aim.Y, (float)aim.Z,
                (float)pos.X, (float)pos.Y, (float)pos.Z);
            if (!check.Blocked) continue;
            strafeX = check.StrafeSignX;
            strafeZ = check.StrafeSignZ;
            return true;
        }
        var player = ActorRegistry.Player;
        if (player is not null && player.RefKey != Actor.RefKey && player.RefKey != targetRefKey
            && GodotObject.IsInstanceValid(player.Node) && player.Node.IsInsideTree() && !IsDown(player)
            && IsAlliedOrTeammate(player, relations))
        {
            var pos = player.Node.GlobalPosition + Vector3.Up * ImpactHeight;
            var check = CombatLineOfFire.CheckAllyInLane(
                (float)muzzle.X, (float)muzzle.Y, (float)muzzle.Z,
                (float)aim.X, (float)aim.Y, (float)aim.Z,
                (float)pos.X, (float)pos.Y, (float)pos.Z);
            if (check.Blocked)
            {
                strafeX = check.StrafeSignX;
                strafeZ = check.StrafeSignZ;
                return true;
            }
        }
        return false;
    }

    private bool IsAlliedOrTeammate(ActorIdentity other, IRelationSource relations) =>
        relations.Between(Actor, other) is ActorRelation.Ally or ActorRelation.Friend
        || (other.Kind == ActorKind.Player && IsTeammate(_puppet, Actor.RefKey));

    private bool FireRangedProjectile(ActorIdentity target, float rawAmount, ProjectileHost host)
    {
        if (_weaponKey is not { } wkey) return false;
        var from = _puppet.GlobalPosition + Vector3.Up * ImpactHeight;
        var to = target.Node.GlobalPosition + Vector3.Up * ImpactHeight;
        var delta = to - from;
        float dist = (float)delta.Length();
        if (dist < 1e-4f) return false;
        var dir = delta / dist;
        var (resolvedKey, weaponInfo) = CompanionCommandHost.ResolveCompanionShotWeapon(Actor.RefKey, wkey, WeaponRecords.Of(wkey), _defaultWeaponKey);
        wkey = resolvedKey;
        float? minCone = weaponInfo?.AimConeMinDegrees is { } cmin && float.IsFinite(cmin) && cmin >= 0f ? cmin : null;
        float? maxCone = weaponInfo?.AimConeMaxDegrees is { } cmax && float.IsFinite(cmax) && cmax >= 0f ? cmax : null;
        float baseSpread = minCone is { } lo && maxCone is { } hi && hi >= lo
            ? (lo + hi) * 0.5f
            : minCone ?? maxCone ?? CombatLineOfFire.DefaultBaseSpreadDegrees;
        bool targetCrouching = target.Node is PlayerController { PlayerSneaking: true }
            || (DriversByPuppetId.TryGetValue(target.Node.GetInstanceId(), out var targetDriver) && targetDriver.IsCrouching);
        float spreadRad = CombatLineOfFire.SpreadRadians(new RangedSpreadInput(
            BaseSpreadDegrees: baseSpread,
            StyleAccuracyMult: 1f,
            TargetSpeedMetersPerSec: 0f,
            TargetCrouching: targetCrouching,
            ShooterArmCrippled: _crippleEffects.AnyArmCrippled,
            ShooterHeadCrippled: _crippleEffects.HeadCrippled,
            DistanceMeters: dist,
            Suppressed: _suppression.IsSuppressed,
            BlindFiring: _motion.LastTactic.BlindFire,
            MinSpreadDegrees: minCone,
            MaxSpreadDegrees: maxCone));
        var (sx, sy, sz) = CombatLineOfFire.ApplySpread(
            (float)dir.X, (float)dir.Y, (float)dir.Z,
            spreadRad,
            Random.Shared.NextDouble(),
            Random.Shared.NextDouble());
        var spreadDir = new Vector3(sx, sy, sz);
        var amount = AtRange(rawAmount, target);
        var launch = new ProjectileLaunch(wkey, Actor.RefKey, null, amount, from, spreadDir, StrikeChannels(), StaggerMagnitudeOf(wkey));
        if (!ProjectileHost.TryLaunchFromWeapon(launch, host)) return false;
        PlayFireSounds();
        return true;
    }

    private bool TickRobotSelfDestruct(float stepDt, ActorIdentity? target)
    {
        if (_combat.State.IsDead)
        {
            _selfDestructActive = false;
            return false;
        }
        if (!_selfDestructActive)
        {
            if (!_crippleEffects.RobotSelfDestruct) return false;
            _selfDestructActive = true;
            _selfDestructTimer = RobotSelfDestructCountdownSeconds;
            CombatVoice.Say(_puppet, "ALRT", target?.RefKey);
            GD.Print($"[Combat] {Actor.RefKey} initiated robot self-destruct ({_selfDestructTimer:0.0}s)");
        }
        _selfDestructTimer -= stepDt;
        var pos = _puppet.GlobalPosition;
        float now = SharedClockSeconds();
        ExplosiveDangers.Register(new ExplosiveDangerZone(
            $"{Actor.RefKey}:selfdestruct",
            (float)pos.X, (float)pos.Y, (float)pos.Z,
            RobotSelfDestructBlastRadiusMeters,
            IsMine: false,
            Actor.RefKey,
            now + Math.Max(0.5f, _selfDestructTimer)));
        if (_selfDestructTimer <= 0f)
        {
            DetonateRobotSelfDestruct();
            return true;
        }
        if (target is not null && GodotObject.IsInstanceValid(target.Node) && _combat.State.CanMove)
        {
            _motion.Move(_puppet, new NpcCombatMotion.MoveContext(
                CombatPhase.Pursue, true,
                new NpcCombatMotion.MoveThreat(target, _perception.Seeing, target.Node.GlobalPosition),
                Profile, _clock, SeekCover: false, CanMove: true,
                Ranged: false, AttackRange: 1.5f, Suppressed: false,
                FriendlyBlockingLane: false, LaneStrafeX: 0f, LaneStrafeZ: 0f,
                IncomingExplosive: false, LegCrippled: _crippleEffects.AnyLegCrippled,
                ActorSeed: (int)(NpcPuppetMeta.SeedFor(Actor.RefKey) & 0x7FFF)));
        }
        _fireLoop.Stop();
        return true;
    }

    private void DetonateRobotSelfDestruct()
    {
        _selfDestructActive = false;
        var origin = _puppet.GlobalPosition;
        float radius = RobotSelfDestructBlastRadiusMeters;
        float radiusSq = radius * radius;
        GD.Print($"[Combat] {Actor.RefKey} robot self-destruct detonated");
        if (PlayerCombatActions.Projectiles is { } host && PlayRecordAccess.TryReadActiveRecords(
                records => new RadicleRecordReader(records).FindEditorId("ExplosionFragGrenade", "EXPL"),
                out var explKey) && !string.IsNullOrEmpty(explKey))
        {
            host.Explode(explKey, Actor.RefKey, origin, _weaponKey);
        }
        else
        {
            var npcs = ActorRegistry.Npcs();
            for (int i = 0; i < npcs.Length; i++)
            {
                var other = npcs[i];
                if (other.RefKey == Actor.RefKey || !GodotObject.IsInstanceValid(other.Node) || IsDown(other)) continue;
                float distSq = (float)origin.DistanceSquaredTo(other.Node.GlobalPosition);
                if (distSq > radiusSq) continue;
                float falloff = 1f - MathF.Sqrt((float)distSq) / radius;
                ActorCombat.Of(other.Node)?.Damage(RobotSelfDestructDamage * falloff, Actor, _weaponKey, new ActorDamageSpec { Exploded = true });
            }
            if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node))
            {
                float distSq = (float)origin.DistanceSquaredTo(player.Node.GlobalPosition);
                if (distSq <= radiusSq)
                {
                    float falloff = 1f - MathF.Sqrt((float)distSq) / radius;
                    PlayerHit.Land(player, new PlayerStrike(RobotSelfDestructDamage * falloff, DamageSource.Explosion, _weaponKey, origin, player.Node.GlobalPosition), null, Actor.RefKey);
                }
            }
        }
        _combat.State.Damage(Math.Max(1000f, _combat.State.Health ?? 1000f), Actor.RefKey, null, fromPlayer: false);
    }

    private bool CheckExplosiveDanger()
    {
        float now = SharedClockSeconds();
        ExplosiveDangers.Prune(now);
        var pos = _puppet.GlobalPosition;
        if (ExplosiveDangers.TryFindThreat((float)pos.X, (float)pos.Y, (float)pos.Z, now, out var zone))
        {
            if (_clock - _lastExplosiveWarnAt >= ExplosiveWarnCooldownSeconds)
            {
                _lastExplosiveWarnAt = _clock;
                CombatVoice.Say(_puppet, SpeechSubtypes.Grenade, Brain.Target);
            }
            _motion.TryMoveFromDanger(_puppet, new Vector3(zone.X, zone.Y, zone.Z), zone.BlastRadiusMeters, Profile, _clock);
            return true;
        }
        ActiveMineScratch.Clear();
        PlayerPlacedMines.CollectActiveMines(ActiveMineScratch);
        for (int i = 0; i < ActiveMineScratch.Count; i++)
        {
            var (minePos, mineInfo) = ActiveMineScratch[i];
            float mineRadius = ResolveExplosionOuterRadius(mineInfo.ExplosionKey);
            if (!CombatExplosivesAi.IsPointInBlastRadius((float)pos.X, (float)pos.Y, (float)pos.Z, (float)minePos.X, (float)minePos.Y, (float)minePos.Z, mineRadius))
                continue;
            if (_clock - _lastExplosiveWarnAt >= ExplosiveWarnCooldownSeconds)
            {
                _lastExplosiveWarnAt = _clock;
                CombatVoice.Say(_puppet, "AVTH", Brain.Target);
            }
            _motion.TryMoveFromDanger(_puppet, minePos, mineRadius, Profile, _clock);
            return true;
        }
        return false;
    }

    private bool TryPlanSecondaryGrenade(ActorIdentity target, float distance, out string grenadeKey)
    {
        grenadeKey = "";
        if (!_secondaryGrenadeChecked)
        {
            if (TryFindSecondaryGrenadeKey(out var foundKey))
            {
                _secondaryGrenadeChecked = true;
                _secondaryGrenadeKey = foundKey;
            }
        }
        if (_secondaryGrenadeKey is not { } key || PlayerCombatActions.Projectiles is not { } host) return false;
        if (!ProjectileHost.CanLaunchFromWeapon(key, host)) return false;
        var (blastRadius, _) = ResolveExplosiveDangerSpec(key, isMine: false);
        bool allyNearTarget = HasAllyNear(target.Node.GlobalPosition, blastRadius + 1.5f);
        bool targetInCover = DriversByPuppetId.TryGetValue(target.Node.GetInstanceId(), out var targetDriver) && targetDriver._motion.InCover;
        if (!CombatExplosivesAi.ShouldThrowGrenade(new GrenadeThrowInput(
                HasGrenadeAmmo: CompanionCommandHost.HasGrenadeAmmo(Actor.RefKey, key),
                CooldownLeftSeconds: _grenadeCooldown,
                DistanceMeters: distance,
                TargetInCover: targetInCover,
                NearbyHostilesCount: 1,
                ThrowProbability: 0.25f,
                BlastRadiusMeters: blastRadius,
                FriendlyInBlastRadius: allyNearTarget,
                Roll: Random.Shared.NextDouble())))
            return false;
        grenadeKey = key;
        return true;
    }

    private bool TryFindSecondaryGrenadeKey(out string? grenadeKey)
    {
        grenadeKey = null;
        // Only inspect NPC inventory once per engagement setup when holding a primary weapon.
        var ledger = OpenCommonwealth.Services.Ui.Trade.ContainerLedger.Current;
        var held = ledger.Find(Actor.RefKey);
        if (held is null)
        {
            if (PlayRecordAccess.TryReadRecords(
                    records => new RadicleNpcInventoryRecords(records, PlayerLevelSource.Current, dead: false, LeveledSpawnHost.Current, LeveledSpawnHost.Hours).Read(Actor.RefKey, Actor.NpcKey),
                    out var setup,
                    ex => GD.PushWarning($"NpcCombatDriver grenade inventory read failed: {ex.Message}"))
                && setup is { Complete: true } inventory)
            {
                held = ledger.Freeze(Actor.RefKey, inventory.Stacks);
            }
        }
        if (held is null) return false;
        foreach (var stack in held.Stacks)
        {
            if (stack.Count > 0 && WeaponRecords.Of(stack.Id) is { Kind: WeaponKind.Thrown })
            {
                grenadeKey = stack.Id;
                break;
            }
        }
        return true;
    }

    private bool HasAllyNear(Vector3 center, float radiusMeters)
    {
        float rSq = radiusMeters * radiusMeters;
        var relations = _detection.Relations ?? ActorRelations.Source;
        if (Actor.Node.GlobalPosition.DistanceSquaredTo(center) <= rSq) return true;
        var npcs = ActorRegistry.Npcs();
        for (int i = 0; i < npcs.Length; i++)
        {
            var other = npcs[i];
            if (other.RefKey == Actor.RefKey || !GodotObject.IsInstanceValid(other.Node) || !other.Node.IsInsideTree() || IsDown(other)) continue;
            if (relations.Between(Actor, other) is not (ActorRelation.Ally or ActorRelation.Friend)) continue;
            if (other.Node.GlobalPosition.DistanceSquaredTo(center) <= rSq) return true;
        }
        var player = ActorRegistry.Player;
        if (player is not null && player.RefKey != Actor.RefKey
            && GodotObject.IsInstanceValid(player.Node) && player.Node.IsInsideTree() && !IsDown(player)
            && IsAlliedOrTeammate(player, relations)
            && player.Node.GlobalPosition.DistanceSquaredTo(center) <= rSq)
            return true;
        return false;
    }

    private bool LaunchSecondaryGrenade(ActorIdentity target, string grenadeKey)
    {
        if (PlayerCombatActions.Projectiles is not { } host) return false;
        var from = _puppet.GlobalPosition + Vector3.Up * ImpactHeight;
        var to = target.Node.GlobalPosition + Vector3.Up * ImpactHeight;
        var dir = to - from;
        if (dir.LengthSquared() <= 0f) return false;
        var launch = new ProjectileLaunch(grenadeKey, Actor.RefKey, target.RefKey, 0f, from, dir.Normalized(), WeaponRecords.ChannelsOf(grenadeKey));
        if (!ProjectileHost.TryLaunchFromWeapon(launch, host)) return false;
        var ledger = OpenCommonwealth.Services.Ui.Trade.ContainerLedger.Current;
        if (ledger.Find(Actor.RefKey) is { } held && held.CountOf(grenadeKey) > 0)
        {
            held.Remove(grenadeKey, 1);
            ledger.ReconcileHeld(Actor.RefKey, grenadeKey);
            if (held.CountOf(grenadeKey) == 0)
            {
                _secondaryGrenadeKey = null;
                _secondaryGrenadeChecked = false;
            }
        }
        _grenadeCooldown = CombatExplosivesAi.DefaultThrowCooldownSeconds;
        var (blastRadius, lifetime) = ResolveExplosiveDangerSpec(grenadeKey, isMine: false);
        float now = SharedClockSeconds();
        ExplosiveDangers.Register(new ExplosiveDangerZone(
            $"{Actor.RefKey}:{now:F2}",
            (float)to.X, (float)to.Y, (float)to.Z,
            blastRadius,
            IsMine: false,
            Actor.RefKey,
            now + lifetime));
        CombatVoice.Say(_puppet, SpeechSubtypes.Grenade, target.RefKey);
        CombatSounds.PlayWeapon(_puppet, grenadeKey, CombatSoundRules.FireCues(player: false));
        return true;
    }

    private ResolvedStrike BuildLaunchStrike(ActorIdentity? target)
    {
        if (target is null) return new ResolvedStrike(null, null, null, false);
        return new ResolvedStrike(null, null, _ => LaunchThrown(target), true);
    }

    private Func<float, bool>? DirectStrike(ActorIdentity? target, IEffectTarget? victim)
    {
        if (target is null || victim is null) return null;
        if (target.Kind != ActorKind.Player && ActorCombat.Of(target.Node) is { } victimCombat)
            return amount => StrikeNpc(victimCombat, target, AtRange(amount, target) * (float)_combat.State.LegendaryDamageMultiplier);
        if (target.Kind != ActorKind.Player) return null;
        return rawAmount =>
        {
            var amount = AtRange(rawAmount, target) * (float)_combat.State.LegendaryDamageMultiplier;
            if (!IsLocalPlayerTarget(target))
            {
                if (!float.IsFinite(amount) || amount <= 0f) return false;
                var remoteSource = _weaponKind == WeaponKind.Melee ? DamageSource.Melee : DamageSource.Ranged;
                if (victim is PlayerVitalsTarget remoteTarget)
                {
                    return remoteTarget.Change(TrackedActorValue.Health, -amount, remoteSource);
                }
                return victim.Change(TrackedActorValue.Health, -amount, null);
            }
            if (_weaponKind == WeaponKind.Melee
                && ActorCombat.TryBeginPairedOnDamage(target, Actor, _weaponKey, true, amount, false, channels: StrikeChannels()) is not null
                && ActorCombat.IsPairedLocked(target.Node)) return true;
            var source = _weaponKind == WeaponKind.Melee ? DamageSource.Melee : DamageSource.Ranged;
            return PlayerHit.Land(target, new PlayerStrike(amount, source, _weaponKey,
                _puppet.GlobalPosition + Vector3.Up * ImpactHeight, target.Node.GlobalPosition + Vector3.Up * ImpactHeight), StrikeChannels(), Actor.RefKey);
        };
    }

    private float AtRange(float amount, ActorIdentity target)
    {
        if (Brain.Tunables.Attack.Falloff is not { } falloff
            || !GodotObject.IsInstanceValid(target.Node) || !GodotObject.IsInstanceValid(_puppet)) return amount;
        var distance = _puppet.GlobalPosition.DistanceTo(target.Node.GlobalPosition) * WorldScale.Fo4UnitsPerMeter;
        if (falloff.Multiplier(distance) is { } multiplier) return (float)(amount * multiplier);
        if (!_falloffWarned)
        {
            _falloffWarned = true;
            GD.PushWarning($"NpcCombatDriver: {_weaponKey} has no minimum range or out-of-range damage multiplier; ranged falloff is not applied.");
        }
        return amount;
    }

    private bool StrikeNpc(ActorCombat victimCombat, ActorIdentity target, float amount)
    {
        if (!float.IsFinite(amount) || amount <= 0f) return false;
        if (!GodotObject.IsInstanceValid(target.Node) || !GodotObject.IsInstanceValid(_puppet)) return false;
        var melee = _weaponKind == WeaponKind.Melee;
        var spec = StrikeSpec(target);
        if (melee)
        {
            var tactic = NpcMeleeTactics.Choose(new NpcMeleeTacticInput(
                TargetBlocking: DriversByPuppetId.TryGetValue(target.Node.GetInstanceId(), out var targetDriver) && targetDriver._clock <= targetDriver._blockUntil,
                TargetStaggered: victimCombat.State.StaggerClock.State == StaggerState.Staggered,
                TargetAttacking: IsActorAttacking(target),
                SelfStaggered: _combat.State.StaggerClock.State == StaggerState.Staggered,
                CounterWindowActive: _clock <= _counterWindowUntil,
                CanBash: RaceAttacks.HasBash(Brain.Tunables.Attack.Swings),
                CanBlock: true,
                CanPowerAttack: true,
                Roll: Random.Shared.NextDouble()));
            if (tactic == NpcMeleeDecision.Block)
            {
                _blockUntil = _clock + NpcBlockDurationSeconds;
                CombatVoice.Say(_puppet, "BLOC", target.RefKey);
                return false;
            }
            if (tactic == NpcMeleeDecision.Bash)
            {
                float bashMult = RaceAttacks.SelectAttack(Brain.Tunables.Attack.Swings, Random.Shared.NextDouble(), allowBash: true, out _);
                spec = spec with { Bash = true, StaggerMagnitude = Math.Max(spec.StaggerMagnitude, 2) };
                amount *= Math.Max(0.4f, Math.Min(bashMult, 1.5f));
                CombatVoice.Say(_puppet, "BASH", target.RefKey);
            }
            else if (tactic is NpcMeleeDecision.PowerAttack or NpcMeleeDecision.StaggerPunish)
            {
                spec = spec with { StaggerMagnitude = Math.Max(spec.StaggerMagnitude, 2) };
                amount *= (float)MeleeCombat.PowerAttackDamage(1.0, _meleeSettings);
                CombatVoice.Say(_puppet, "POAT", target.RefKey);
            }
            if (TryStartKillMove(target, amount, spec)) return true;
            if (ActorCombat.TryBeginPairedOnDamage(victimCombat, Actor, _weaponKey, melee, amount, channels: spec.Channels)) return true;
        }
        if (melee && CompanionCommandHost.IsDogmeat(Actor.RefKey))
            CompanionCommandHost.TryPinTarget(_puppet, Actor.RefKey, target.Node);
        return victimCombat.Damage(amount, Actor, _weaponKey, spec);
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
        var launch = new ProjectileLaunch(wkey, Actor.RefKey, target.RefKey, 0f, from, dir.Normalized(), WeaponRecords.ChannelsOf(wkey));
        if (!ProjectileHost.TryLaunchFromWeapon(launch, host)) return false;
        bool isMine = _weaponKind == WeaponKind.Mine;
        var (blastRadius, lifetime) = ResolveExplosiveDangerSpec(wkey, isMine);
        float now = SharedClockSeconds();
        ExplosiveDangers.Register(new ExplosiveDangerZone(
            $"{Actor.RefKey}:{now:F2}",
            (float)to.X, (float)to.Y, (float)to.Z,
            blastRadius,
            IsMine: isMine,
            Actor.RefKey,
            now + lifetime));
        PlayThrownRelease();
        return true;
    }

    private void EvaluateDefensiveMeleeBlock(ActorIdentity? target, ActorState state, float distance)
    {
        if (_weaponKind != WeaponKind.Melee || target is null || distance > Brain.Tunables.AttackRange) return;
        if (state.IsDead || state.Unconscious || _clock <= _blockUntil) return;
        bool selfStaggered = state.StaggerClock.State == StaggerState.Staggered;
        bool targetAttacking = IsActorAttacking(target);
        if (!selfStaggered && !targetAttacking) return;
        bool targetBlocking = DriversByPuppetId.TryGetValue(target.Node.GetInstanceId(), out var targetDriver) && targetDriver._clock <= targetDriver._blockUntil;
        bool targetStaggered = ActorCombat.Of(target.Node)?.State.StaggerClock.State == StaggerState.Staggered;
        var decision = NpcMeleeTactics.Choose(new NpcMeleeTacticInput(
            TargetBlocking: targetBlocking,
            TargetStaggered: targetStaggered,
            TargetAttacking: targetAttacking,
            SelfStaggered: selfStaggered,
            CounterWindowActive: _clock <= _counterWindowUntil,
            CanBash: RaceAttacks.HasBash(Brain.Tunables.Attack.Swings),
            CanBlock: true,
            CanPowerAttack: true,
            Roll: Random.Shared.NextDouble()));
        if (decision != NpcMeleeDecision.Block) return;
        _blockUntil = _clock + NpcBlockDurationSeconds;
        CombatVoice.Say(_puppet, "BLOC", target.RefKey);
    }

    private static bool IsActorAttacking(ActorIdentity target)
    {
        if (!GodotObject.IsInstanceValid(target.Node)) return false;
        if (target.Node is PlayerController pc)
            return pc.Weapons.State == WeaponState.Attacking;
        if (DriversByPuppetId.TryGetValue(target.Node.GetInstanceId(), out var targetDriver) && targetDriver.Brain.Phase == CombatPhase.Attack)
            return true;
        return ScriptRuntimeAccess.Of(target.Node) is PapyrusRuntime pr && pr.SharedAttackTiming.IsWindowOpen(target.RefKey) == true;
    }

    private static (float BlastRadiusMeters, float LifetimeSeconds) ResolveExplosiveDangerSpec(string weaponKey, bool isMine)
    {
        float radius = CombatExplosivesAi.DefaultBlastRadiusMeters;
        float lifetime = isMine ? DefaultMineDangerLifetimeSeconds : DefaultGrenadeDangerLifetimeSeconds;
        if (WeaponRecords.Of(weaponKey)?.ProjectileKey is { } projKey
            && WeaponRecords.ProjectileOf(projKey) is { } proj)
        {
            if (proj.ExplosionTimer > 0f && float.IsFinite(proj.ExplosionTimer))
                lifetime = proj.ExplosionTimer;
            radius = ResolveExplosionOuterRadius(proj.ExplosionKey);
        }
        return (radius, lifetime);
    }

    private static float ResolveExplosionOuterRadius(string? explosionKey)
    {
        if (!string.IsNullOrWhiteSpace(explosionKey)
            && HazardRecordAccess.TryReadExplosion(explosionKey) is { } info
            && float.IsFinite(info.Radii.OuterRadius) && info.Radii.OuterRadius > 0f)
        {
            return info.Radii.OuterRadius * WorldScale.Fo4ToGodot;
        }
        return CombatExplosivesAi.DefaultBlastRadiusMeters;
    }

    private void ApplyStep(float dt, CombatStep step, ActorState state, ActorIdentity? target, bool launching)
    {
        _motion.TickReload(_puppet, state.CanAttack ? dt : 0f);
        _motion.UpdateAction(_puppet, state.CanAttack && step.Hit && !_motion.IsReloading, _weaponKind, _upperBodyProfile);
        RecordHit(step.Hit);
        if (state.CanAttack && step.Hit && target is not null && !launching) PlayAttackSounds(target);
        if (state.CanAttack && step.Hit && target is not null) CombatVoice.Attacked(_puppet, _weaponKind, target.RefKey);
        UpdateFireLoop(state.CanAttack && !_motion.IsReloading ? step.Phase : CombatPhase.Idle);
        if (!state.CanMove) _motion.Halt(_puppet);
        else _motion.Move(_puppet, new NpcCombatMotion.MoveContext(
            step.Phase, Brain.Engaged,
            new NpcCombatMotion.MoveThreat(target, _perception.Seeing, _perception.LastKnownPosition),
            Profile, _clock, step.SeekCover, CanMove: true,
            Ranged: _weaponKind == WeaponKind.Ranged,
            AttackRange: Brain.Tunables.AttackRange,
            Suppressed: _suppression.IsSuppressed,
            FriendlyBlockingLane: _friendlyBlockedLane,
            LaneStrafeX: _laneStrafeX,
            LaneStrafeZ: _laneStrafeZ,
            IncomingExplosive: _incomingExplosive,
            LegCrippled: _crippleEffects.AnyLegCrippled,
            ActorSeed: (int)(NpcPuppetMeta.SeedFor(Actor.RefKey) & 0x7FFF)));
    }

    private void RecordHit(bool hit)
    {
        if (!hit) return;
        _lastHit = _clock;
        _burstShots++;
    }

    private bool TryStartKillMove(ActorIdentity target, float amount, ActorDamageSpec spec)
    {
        if (_killMove is null || _weaponKind != WeaponKind.Melee) return false;
        if (_killMove.Active) return true;
        return _killMove.TryStartForStrike(Actor, target, _puppet, amount, _weaponKey, spec);
    }

    private void Suspend()
    {
        if (Brain.Phase != CombatPhase.Idle) ActorIkModifier.SetLookAt(_puppet, null);
        _lastLookTarget = null;
        _killMove?.Interrupt("combat driver suspended");
        _killMove?.Tick(0);
        var canFight = ActorDetection.IsActive(_combat, _puppet);
        if (Brain.Phase != CombatPhase.Idle)
        {
            var forced = _detection.ForcedTarget;
            var target = Brain.Engaged ? Brain.Target : null;
            var basis = _detection.OrderBasis;
            _parking = canFight;
            Brain.Reset(announce: false);
            _parking = false;
            if (canFight) _detection.Park(target, forced, basis);
        }
        if (!canFight)
        {
            _detection.Park(null, _detection.ForcedTarget);
            Brain.Announce();
        }
        _motion.ReleaseAll();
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
        _weaponKind == WeaponKind.Ranged && _weaponKey is { } key && (_automatic ??= WeaponRecords.Of(key)?.Automatic) == true;

    private static int StaggerMagnitudeOf(string? weaponKey) =>
        weaponKey is { } key ? WeaponRecords.Of(key)?.StaggerMagnitude ?? 0 : 0;

    private ActorDamageSpec StrikeSpec(ActorIdentity target)
    {
        var valid = GodotObject.IsInstanceValid(_puppet) && GodotObject.IsInstanceValid(target.Node);
        return new()
        {
            Channels = StrikeChannels(),
            StaggerMagnitude = StaggerMagnitudeOf(_weaponKey),
            HitDirection = valid ? (target.Node.GlobalPosition - _puppet.GlobalPosition).Normalized() : Vector3.Zero,
            Exploded = IsExplosiveWeapon(),
            ExplosionForce = (float)ExplosionForceOf(),
            HitPartType = valid
                ? ActorHitPart.Of(target, _puppet.GlobalPosition + Vector3.Up * ImpactHeight, target.Node.GlobalPosition + Vector3.Up * ImpactHeight)
                : null,
        };
    }

    private IReadOnlyList<TypedDamageChannel>? StrikeChannels() =>
        Brain.Tunables.Attack.DamageWeapon is { } weapon ? WeaponRecords.ChannelsOf(weapon) : WeaponRecords.ChannelsOf(_weaponKey);

    private bool IsExplosiveWeapon() => _weaponKind == WeaponKind.Thrown || _weaponKind == WeaponKind.Mine;

    private double ExplosionForceOf() => _weaponKey is { } key && HazardRecordAccess.TryReadExplosion(key) is { } info ? info.Force : 0;

    private void PlayFireSounds()
    {
        if (_fireLoop.Playing) return;
        var links = Brain.Tunables.Attack.DamageWeapon?.Links;
        CombatSounds.PlayWeaponWithOverrides(_puppet, _weaponKey, CombatSoundRules.FireCues(player: false), links?.Keywords, links?.AttackSound);
        EmitWeaponNoise(_puppet.GlobalPosition, _weaponKey, Actor.RefKey);
    }

    private void PlayAttackSounds(ActorIdentity target)
    {
        PlayFireSounds();
        var impactAt = target.Node.GlobalPosition + Vector3.Up * ImpactHeight;
        var impactOverride = Brain.Tunables.Attack.DamageWeapon?.Links.ImpactDataSet;
        CombatSounds.PlayImpact(target.Node, impactAt, _weaponKey, Actor.NpcKey, target.NpcKey, impactDataSetOverrideKey: impactOverride);
        DynamicDecalHost.Ensure(_puppet).PlaceImpact(_weaponKey, Actor.NpcKey, target.NpcKey, null, impactAt, (_puppet.GlobalPosition - impactAt).Normalized());
    }

    private static bool IsLocalPlayerTarget(ActorIdentity target)
    {
        if (target.Kind != ActorKind.Player) return false;
        var local = ActorRegistry.LocalPlayer ?? ActorRegistry.Player;
        if (local is null) return true;
        return ReferenceEquals(local.Node, target.Node) ||
               string.Equals(local.RefKey, target.RefKey, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryResolvePlayerVitals(ActorIdentity target, out PlayerVitals? vitals, out PlayerLimbs? limbs)
    {
        if (IsLocalPlayerTarget(target) && PlayerHealth.Current is { } localVitals)
        {
            vitals = localVitals;
            limbs = PlayerLimbs.Current;
            return true;
        }
        if (SessionWorldContext.Active.TryGetPlayerByRefKey(target.RefKey, out var profile))
        {
            vitals = profile.Vitals;
            limbs = profile.Limbs;
            return true;
        }
        vitals = PlayerHealth.Current;
        limbs = PlayerLimbs.Current;
        return vitals is not null;
    }

    private static bool IsDown(ActorIdentity target)
    {
        if (target.Kind != ActorKind.Player) return ActorDetection.IsDead(target);
        return TryResolvePlayerVitals(target, out var vitals, out _) && vitals is not null && vitals.Health <= 0;
    }

    private static void EmitWeaponNoise(Vector3 at, string? weaponKey, string? sourceRefKey, WeaponInfo? weapon = null)
    {
        float loudness = PerceptionSettings.Current.CombatLoudness;
        if (weaponKey is not null && PlayRecordAccess.TryReadActiveRecords(
                records => WeaponRecords.AttackSoundLoudness(records, weaponKey, loudness), out var scaled) && scaled is { } scaledLoudness)
            loudness = scaledLoudness;
        var links = weapon?.Links ?? (weaponKey is not null ? WeaponRecords.Of(weaponKey)?.Links : null);
        if (links is not null)
            loudness = WeaponNoiseMath.ApplyWeaponModifiers(loudness, links.SoundLevel, links.SoundLevelMult);
        PerceptionBus.EmitNoise(new NoiseEvent(at, loudness, NoiseKind.Combat, sourceRefKey, weaponKey));
    }

    private void SyncWeaponModel()
    {
        if (_weaponSkeleton is null || !IsInstanceValid(_weaponSkeleton))
        {
            if (_clock < _weaponSkeletonRetryAt) return;
            _weaponSkeleton = ActorRagdoll.FindSkeletonFor(_puppet);
            if (_weaponSkeleton is null)
            {
                _weaponSkeletonRetryAt = _clock + WeaponSkeletonRetrySeconds;
                return;
            }
        }
        bool dead = _combat.State.IsDead;
        _weaponAttachment.Sync(_weaponSkeleton, dead ? null : _weaponKey, !dead && Brain.Engaged);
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
        if (target.Kind == ActorKind.Player)
        {
            if (IsLocalPlayerTarget(target))
                return PlayerHealth.Target;
            if (TryResolvePlayerVitals(target, out var vitals, out var limbs) && vitals is not null)
                return new PlayerVitalsTarget(
                    vitals,
                    PlayerHealth.ResistanceProfileSource,
                    PlayerHealth.MitigationSettingsSource,
                    () => PlayerHealth.BuffResistances(vitals),
                    limbs,
                    PlayerHealth.DamageResistance);
            return PlayerHealth.Target;
        }
        return ActorCombat.Of(target.Node) is { } combat ? ActorCombatTarget.Of(combat) : null;
    }

    private void OnActorHit(ActorCombat combat, ActorIdentity? source, string? weapon, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart? part, float? mitigated, bool partDamageAlreadyMultiplied)
    {
        if (combat != _combat || _combat.State.IsDead || !GodotObject.IsInstanceValid(_puppet)) return;
        if (source is not null && GodotObject.IsInstanceValid(source.Node) && source.Node.IsInsideTree())
            _perception.ReportEnemyEvent(source.RefKey, source.Node.GlobalPosition);
        if (Brain.Engaged || (_detection.AggroTarget ?? _detection.ForcedTarget ?? _detection.ParkedTarget) is not null) _nerve.Hit();
        _suppression.AddHit();
        Brain.SeekCover();
        NpcCombatMotion.PlayHit(_puppet);
    }

    /* Constraint: parking a live fight keeps what the nerve knows; every other cancel ends it. */
    private void OnAggroCleared()
    {
        if (!_parking) _nerve.End();
    }

    private void OnCombatStateChanged(string? target, int state)
    {
        if (state == 0) _nerve.End();
        if (state == 0 && IsTeammate(_puppet, Actor.RefKey))
            _combat.State.Heal(_combat.State.MaxHealth ?? 0f);
        CombatStateChanged?.Invoke(Actor, target, state);
    }

    private void OnTargetChanged(string? target, int state) => CombatTargetChanged?.Invoke(Actor, target, state);

    internal static bool IsTeammate(Node3D puppet, string refKey) =>
        Services.Ui.Trade.ContainerLedger.Current.Companions.IsTeammate(refKey, ScriptRuntimeAccess.Of(puppet)?.Teammates.IsTeammate(refKey) == true);

    private void OnPhaseChanged(CombatPhase previous, CombatPhase next)
    {
        if (!NpcCombatBrain.IsEngaged(previous) && NpcCombatBrain.IsEngaged(next))
        {
            NpcGroupAlert.Raise(Actor, Brain.Target);
        }
        if (next == CombatPhase.Flee) CombatVoice.Say(_puppet, SpeechSubtypes.Flee, Brain.Target);
        EngineLiveState.Store.PutCombatState(Actor.RefKey, NpcCombatBrain.ConditionState(next));
        EmitSignal(SignalName.PhaseChanged, next.ToString(), Brain.Target ?? "");
        _motion.OnPhaseChanged(_puppet, previous, next, _upperBodyProfile);
        PlayDrawSound(previous, next);
        if (next == CombatPhase.Idle && NpcCombatBrain.IsEngaged(previous))
        {
            ActorIkModifier.SetLookAt(_puppet, null);
            _lastLookTarget = null;
            _detection.ClearAggro();
            _perception.EndFight();
        }
    }
}
