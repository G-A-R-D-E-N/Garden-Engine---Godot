using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using WeaponAnimTimings = OpenCommonwealth.Services.Combat.WeaponAnimTimings;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal sealed class PlayerCombatHost
{
    public required CollisionObject3D Owner { get; init; }
    public required Func<CameraRig> Rig { get; init; }
    public required Func<float> EyeHeight { get; init; }
    public required Func<PowerArmorSession?> PowerArmor { get; init; }
    public Action? OnHitLanded { get; init; }
    public PlayerCombatHostState State { get; init; } = new();
}

internal sealed class PlayerCombatHostState
{
    public Func<bool>? PlayerSneaking { get; init; }
    public Func<bool>? PlayerSprinting { get; init; }
    public Func<double>? ActionPoints { get; init; }
    public Action<double>? SpendActionPoints { get; init; }
}

internal sealed class PlayerCombatCoordinator
{
    private const float VitalsRetrySeconds = 1f;

    private readonly CollisionObject3D _owner;
    private readonly Func<CameraRig> _rig;
    private readonly Func<float> _eyeHeight;
    private readonly Func<PowerArmorSession?> _powerArmor;
    private readonly Action? _onHitLanded;

    private WeaponController? _weapons;
    private WeaponScopeSource? _scopeSource;
    private readonly WeaponTimingCache _timingCache = new(
        PlayerWeaponRecords.TimingsOf,
        PlayerWeaponRecords.HasRecordSession,
        PlayerWeaponClipEvents.HasReloadClip);
    private WeaponAnimTimings? _syncedTimings;
    private readonly Func<bool> _playerSneaking;
    private readonly Func<bool> _playerSprinting;
    private readonly Func<double> _actionPoints;
    private readonly Action<double> _spendActionPoints;
    private readonly PlayerDeathWatch _death = new();
    private readonly DryFireLatch _dryFire = new();
    private readonly CombatFireLoop _fireLoop = new();
    private readonly PairedKillMoveHost _killMove = new();
    private readonly MeleeHitWindow _meleeHitWindow = new(PlayerIdentity.PlayerRefKey);
    private float _vitalsWait;
    private int _burstShots;
    private bool _throwCharging;
    private ThrowHold? _throwHold;
    private bool _weaponsTicked;
    private bool _lastWeaponDrawn;
    private string? _lastWeaponKey;
    private WeaponState _lastWeaponState;
    private bool _attackHeld;
    private bool _wasSprinting;
    private bool _suppressTriggerUntilRelease;
    private bool _bashSilencesFire;
    private bool _survivalScalesRead;
    private OpenCommonwealth.Core.GameDifficultyLevel? _survivalScalesLevel;
    private int _survivalScalesSession;
    private float _survivalScalesRetry;
    private const float SurvivalScalesRetrySeconds = 2f;
    private float _boltCycleRemaining;
    private MeshInstance3D? _trajectoryMesh;
    private ImmediateMesh? _trajectoryImmediate;
    public Func<bool>? TrajectoryPerkGate { get; set; }

    public PlayerCombatCoordinator(PlayerCombatHost host)
    {
        _owner = host.Owner;
        _rig = host.Rig;
        _eyeHeight = host.EyeHeight;
        _powerArmor = host.PowerArmor;
        _onHitLanded = host.OnHitLanded;
        _playerSneaking = host.State.PlayerSneaking ?? (() => false);
        _playerSprinting = host.State.PlayerSprinting ?? (() => false);
        _actionPoints = host.State.ActionPoints ?? (() => double.PositiveInfinity);
        _spendActionPoints = host.State.SpendActionPoints ?? (_ => { });
        Equipment.Changed += () => PlayerGearSync.Current?.Pull();
        if (GodotObject.IsInstanceValid(_owner))
            _owner.TreeExiting += OnOwnerTreeExiting;
    }

    private void OnOwnerTreeExiting()
    {
        if (GodotObject.IsInstanceValid(_owner))
            _owner.TreeExiting -= OnOwnerTreeExiting;
        if (_weapons is not null)
        {
            _weapons.ParryTriggered -= OnParryTriggered;
            _weapons.BoltCycleRequested -= OnBoltCycleRequested;
        }
        ClearTrajectoryArcMesh();
        ExitDeathPresentation();
        _meleeHitWindow.Dispose();
    }

    public PlayerEquipment Equipment { get; } = new();
    public VatsCritMeter CritMeter { get; } = new();
    private int _critMeterSession = -1;

    public void EnsureCritMeterConfigured()
    {
        var session = PlayRecordAccess.RecordSessionId;
        if (_critMeterSession == session) return;
        _critMeterSession = session;
        PlayRecordAccess.TryReadRecords(
            records =>
            {
                var settings = CriticalHitService.Read(new RadicleRecordReader(records), EngineDefaultSettings.Number);
                if (!settings.IsValid)
                {
                    GD.PushWarning("[Combat] critical meter settings invalid: keeping current crit meter");
                    return;
                }
                CritMeter.ConfigureBase(settings.MeterMax, settings.MaxBanked);
            },
            ex => GD.PushWarning($"[Combat] critical meter settings unread: {ex.Message}"));
    }
    public bool IsWeaponDrawn => _weapons?.IsDrawn == true;
    public bool IsReloading => _weapons?.State == WeaponState.Reloading;
    public int? WeaponAnimationType => _weapons?.Weapon?.AnimationType;
    public string? WeaponKey => _weapons?.WeaponKey;
    public IReadOnlyList<string>? WeaponMods => _weapons?.Item.Mods;
    public UpperBodyLayerProfile UpperBodyProfile => _weapons?.Weapon is { } info
        ? UpperBodyLayerProfile.From(info)
        : PlayerWeaponRecords.UpperBodyProfileOf(WeaponKey);
    public event Action<PlayerWeaponAnimEvent>? WeaponAnimationTriggered;
    public WeaponAnimTimings? CurrentTimings =>
        _weapons?.Weapon is { } weapon && _weapons.WeaponKey is { } key
            ? _timingCache.GetOrResolve(weapon, key, PlayRecordAccess.RecordSessionId)
            : null;
    public WeaponController Weapons => _weapons ??= BuildWeapons();

    private ThrowHold SecondaryThrow => _throwHold ??= new(ThrowHold.UserDelay());

    private WeaponController BuildWeapons()
    {
        var weapons = PlayerWeaponRecords.BuildWeapons(OnWeaponAttack);
        weapons.AnimPhase += OnWeaponAnimPhase;
        weapons.ParryTriggered += OnParryTriggered;
        weapons.BoltCycleRequested += OnBoltCycleRequested;
        weapons.IsSneaking = _playerSneaking();
        weapons.ActionPointsProvider = () => _actionPoints();
        weapons.ActionPointsSpender = cost => _spendActionPoints(cost);
        weapons.AttackerUndetectedProvider = () => _playerSneaking() && PlayerTargetsUndetected();
        PlayerHealth.IncomingBlockSource = weapons.ResolveIncomingBlock;
        WeaponHitEffectsHost.Bind(weapons);
        EnsureSurvivalScales(0);
        return weapons;
    }

    private void EnsureSurvivalScales(float dt)
    {
        var level = OpenCommonwealth.Core.GameDifficulty.Level;
        var session = PlayRecordAccess.RecordSessionId;
        if (level != _survivalScalesLevel || session != _survivalScalesSession)
        {
            _survivalScalesLevel = level;
            _survivalScalesSession = session;
            _survivalScalesRead = false;
            _survivalScalesRetry = 0;
            SurvivalDamage.Scales = new(1, 1);
        }
        if (_survivalScalesRead) return;
        _survivalScalesRetry -= dt;
        if (_survivalScalesRetry > 0) return;
        _survivalScalesRetry = SurvivalScalesRetrySeconds;
        var decoded = true;
        var read = PlayRecordAccess.TryReadRecords(
            records => SurvivalDamageRecords.Read(new RadicleRecordReader(records)
            {
                OnFailure = ex =>
                {
                    decoded = false;
                    GD.PushWarning($"[Combat] survival damage record decode failed: {ex.Message}");
                },
            }, level, EngineDefaultSettings.Number), out var scales,
            ex => GD.PushWarning($"[Combat] survival damage multipliers unread: {ex.Message}"));
        if (!read || !decoded) return;
        SurvivalDamage.Scales = scales;
        _survivalScalesRead = true;
    }

    private void SyncWeaponReloadEvents(WeaponController weapons)
    {
        if (CurrentTimings is not { } timings) return;
        var events = timings.ReloadEvents();
        if (ReferenceEquals(timings, _syncedTimings) && weapons.HasSyncedReloadEvents(events, timings.ReloadSeconds)) return;
        if (weapons.SetReloadEvents(events, timings.ReloadSeconds)) _syncedTimings = timings;
    }

    private void OnWeaponAnimPhase(WeaponAnimEvent animEvent)
    {
        if (animEvent.Phase == WeaponAnimPhase.ReloadComplete)
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.ReloadComplete);
        else if (animEvent.Phase == WeaponAnimPhase.ReloadCancel)
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.ReloadCancel);
        else if (animEvent.Phase == WeaponAnimPhase.MagIn)
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.MagIn);
        else if (animEvent.Phase == WeaponAnimPhase.Bolt)
        {
            _boltCycleRemaining = 0f;
            _weapons?.AcknowledgeBoltCycle();
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Bolt);
        }
    }

    private void OnBoltCycleRequested()
    {
        if (_weapons is not { } weapons) return;
        WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Bolt);
        double cycleSeconds = weapons.Weapon is { } w && w.EffectiveFireSeconds > 0
            ? Math.Max(0.15, w.Scaled(w.EffectiveFireSeconds))
            : 0.5;
        _boltCycleRemaining = (float)cycleSeconds;
    }

    private void OnParryTriggered()
    {
        if (!GodotObject.IsInstanceValid(_owner)) return;
        CombatSounds.PlayWeapon(_owner, _weapons?.WeaponKey, CombatSoundRules.EquipCues(swapped: false));
        var playerPos = _owner.GlobalPosition;
        float parryReach = _weapons?.Weapon?.Reach is > 0 ? Math.Max(2.5f, (float)_weapons.Weapon.Reach * 1.5f) : 3.0f;
        float reachSq = parryReach * parryReach;
        var npcs = ActorRegistry.Npcs();
        for (int i = 0; i < npcs.Length; i++)
        {
            var npc = npcs[i];
            if (!GodotObject.IsInstanceValid(npc.Node) || !npc.Node.IsInsideTree()) continue;
            if (playerPos.DistanceSquaredTo(npc.Node.GlobalPosition) > reachSq) continue;
            var driver = npc.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName);
            if (driver is null || driver.Brain.Phase != CombatPhase.Attack) continue;
            var combat = ActorCombat.Of(npc.Node);
            if (combat is null || combat.State.IsDead) continue;
            combat.State.UseKnockbackSettings(ActorCombatPuppet.Knockback());
            combat.State.ApplyMagnitude(2);
            NpcCombatMotion.PlayHit(npc.Node);
        }
    }

    private static bool PlayerTargetsUndetected()
    {
        if (ActorRegistry.Player is null) return false;
        var any = false;
        foreach (var npc in ActorRegistry.Npcs())
        {
            var node = npc.Node;
            if (node is null || !GodotObject.IsInstanceValid(node)) continue;
            any = true;
            var perception = node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
            if (perception is null)
            {
                GD.PushWarning($"[Combat] sneak check denied: ActorPerception missing on {node.Name}");
                return false;
            }
            if (perception.Seeing || perception.IsAlert) return false;
            if (perception.HasMemory && string.Equals(perception.LastKnownSubject, ActorRegistry.Player.RefKey, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return any;
    }

    public IScopeSource ScopeSource => _scopeSource ??= new(() => _rig() is { } rig && GodotObject.IsInstanceValid(rig) && rig.Mode == CameraMode.IronSights, () => Weapons.IsDrawn ? Weapons.Weapon : null, PlayerWeaponRecords.ZoomOverlayOf);

    public InventoryEquipBinding EquipBinding(UiDataSources sources, PipBoyHolotapeService? holotapes = null) =>
        PlayerWeaponRecords.CreateEquipBinding(sources, Equipment, Weapons, (CharacterBody3D)_owner, () => _rig().Camera, holotapes);

    public void TickWeapons(MovementIntent intent, float dt, bool carrying, bool canAttack)
    {
        if (!GodotObject.IsInstanceValid(_owner))
        {
            _meleeHitWindow.Bind(null);
            _meleeHitWindow.Clear();
            StopFireLoop();
            ResetMeleeInput();
            return;
        }
        _meleeHitWindow.Bind((ScriptRuntimeAccess.Of(_owner) as PapyrusRuntime)?.SharedAttackTiming);
        _killMove.Tick(dt);
        PlayerThrowables.SetKillMovePaused(_killMove.Active);
        if (_killMove.Active)
        {
            _meleeHitWindow.Clear();
            _weapons?.Sheathe();
            _throwHold?.Reset();
            StopFireLoop();
            _weaponsTicked = true;
            return;
        }
        _weaponsTicked = true;
        EnsureCritMeterConfigured();
        PlayerHealth.Current?.Tick(dt);
        var weapons = Weapons;
        EnsureSurvivalScales(dt);
        weapons.BindIncomingBlock();
        weapons.IsSneaking = _playerSneaking();
        weapons.SyncHeld();
        _timingCache.PollLateReloadClip(dt, weapons.Weapon);
        SyncWeaponReloadEvents(weapons);
        var sprinting = CanFight(carrying, canAttack) && _playerSprinting();
        var sprintStarted = sprinting && !_wasSprinting;
        _wasSprinting = sprinting;
        weapons.IsSprinting = sprinting;
        if (sprintStarted && weapons.CancelReload())
            _burstShots = 0;
        weapons.Update(dt);
        if (weapons.NeedsBoltCycle && _boltCycleRemaining > 0f)
        {
            _boltCycleRemaining -= dt;
            if (_boltCycleRemaining <= 0f)
            {
                _boltCycleRemaining = 0f;
                weapons.AcknowledgeBoltCycle();
            }
        }
        SyncWeaponStateTransitions(weapons);
        if (!CanFight(carrying, canAttack))
        {
            InterruptAttacks();
            PlayerThrowables.AdvanceThrowables(dt);
            return;
        }
        _meleeHitWindow.Tick(dt);
        if (_killMove.Active) return;
        TickFiring(intent, weapons, dt, sprinting);
        SyncWeaponStateTransitions(weapons);
    }

    private void TickFiring(MovementIntent intent, WeaponController weapons, float dt, bool sprinting)
    {
        if (!intent.FireHeld) _suppressTriggerUntilRelease = false;
        if (intent.WantDraw) ToggleDraw(weapons);
        if (weapons.TryDrawOnAction(intent.WantThrow, intent.WantReload))
        {
            if (intent.WantThrow && intent.FireHeld) _suppressTriggerUntilRelease = true;
            return;
        }
        if (intent.WantReload && weapons.Reload()) { _burstShots = 0; NotifyReload(weapons); }
        var effective = _suppressTriggerUntilRelease ? intent with { WantThrow = false, FireHeld = false } : intent;
        HandleMeleeInput(weapons, effective, dt);
        var longHold = SecondaryThrow.HoldExceeded;
        var slot = intent.ThrowableHeld || intent.ThrowableReleased ? HeldThrowable() : null;
        if (SecondaryThrow.Tick(intent.ThrowableHeld, intent.ThrowableReleased, dt, slot, canArm: slot is not null))
        {
            if (slot is not null) ThrowEquipped();
        }
        else if (intent.WantBash && !longHold && weapons.Bash() == FireResult.NoActionPoints)
            CombatSounds.PlayWeaponWithOverrides(_owner, weapons.WeaponKey, CombatSoundRules.DryFireCues, weapons.Weapon?.Links.Keywords, weapons.Weapon?.Links.AttackFailSound);
        if (IsThrowable(weapons)) TickThrowable(weapons, effective, dt);
        else TickFirearm(weapons, effective, dt, sprinting);
    }

    private EquippedWeapon? HeldThrowable()
    {
        if (Equipment.Throwable is { } slot && PlayerItems.Current.CountOf(slot.Id, slot.State) == 0) Equipment.Reconcile(PlayerItems.Current);
        return Equipment.Throwable;
    }

    private static bool CanFight(bool carrying, bool canAttack) => !carrying && canAttack;

    internal void InterruptAttacks()
    {
        _meleeHitWindow.Clear();
        StopFireLoop();
        ResetMeleeInput();
        _weapons?.SetBlocking(false);
        _throwCharging = false;
    }

    private void ResetMeleeInput()
    {
        _attackHeld = false;
        _suppressTriggerUntilRelease = false;
        _weapons?.ReleasePowerAttackCharge();
        _throwHold?.Reset();
    }

    private static bool IsMeleeDrawn(WeaponController weapons) =>
        weapons.Weapon?.Kind == WeaponKind.Melee && weapons.IsDrawn;

    private static bool IsThrowable(WeaponController weapons) =>
        weapons.Weapon is { Kind: WeaponKind.Thrown or WeaponKind.Mine };

    private void HandleMeleeInput(WeaponController weapons, MovementIntent intent, float dt)
    {
        var meleeDrawn = IsMeleeDrawn(weapons);
        weapons.SetBlocking(meleeDrawn && intent.WantIronSights);
        if (!meleeDrawn)
        {
            _attackHeld = false;
            weapons.ReleasePowerAttackCharge();
            return;
        }
        var direction = ResolvePowerAttackDirection(intent, _playerSprinting());
        weapons.TickMeleeTrigger(intent.FireHeld, dt, ref _attackHeld, direction);
    }

    internal static PowerAttackDirection ResolvePowerAttackDirection(MovementIntent intent, bool sprinting)
    {
        if (sprinting) return PowerAttackDirection.Sprint;
        if (intent.Move.Y > 0.2f) return PowerAttackDirection.Forward;
        if (intent.Move.Y < -0.2f) return PowerAttackDirection.Backward;
        if (intent.Move.X < -0.2f) return PowerAttackDirection.Left;
        if (intent.Move.X > 0.2f) return PowerAttackDirection.Right;
        return PowerAttackDirection.Standing;
    }

    private float _throwChargeSeconds;
    public IReadOnlyList<Vector3> LastTrajectoryPreview { get; private set; } = [];

    private void TickThrowable(WeaponController weapons, MovementIntent intent, float dt)
    {
        if (intent.WantThrow && weapons.State == WeaponState.Ready)
        {
            _throwCharging = true;
            _throwChargeSeconds = 0f;
        }
        if (_throwCharging)
        {
            _throwChargeSeconds += dt;
            if (HasGrenadeTrajectoryPerk() && weapons.Weapon is { } held && weapons.WeaponKey is { } key && PlanThrow(held, key) is { } previewPlan)
            {
                float g = previewPlan.Info.Gravity > 0f ? previewPlan.Info.Gravity * 9.8f : 9.8f;
                LastTrajectoryPreview = PlayerThrowables.SampleTrajectoryArc(previewPlan.Origin, previewPlan.Velocity, g);
                RenderTrajectoryArcMesh(LastTrajectoryPreview);
            }
            else
            {
                LastTrajectoryPreview = [];
                HideTrajectoryArcMesh();
            }
        }
        if (_throwCharging && intent.FireReleased)
        {
            float heldSeconds = _throwChargeSeconds;
            _throwCharging = false;
            _throwChargeSeconds = 0f;
            LastTrajectoryPreview = [];
            HideTrajectoryArcMesh();
            FireThrowable(weapons, heldSeconds);
        }
        UpdateFireLoop(weapons, false);
        PlayerThrowables.AdvanceThrowables(dt);
    }

    private bool HasGrenadeTrajectoryPerk()
    {
        if (TrajectoryPerkGate is { } gate) return gate();
        var reader = OpenCommonwealth.UI.UiRecordSources.Current()?.Records;
        if (reader is null) return false;
        var perk = reader.FindEditorId("DemolitionExpert02", "PERK");
        if (!string.IsNullOrEmpty(perk) && OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.RankOf(perk) > 0)
            return true;
        var basePerk = reader.FindEditorId("DemolitionExpert", "PERK");
        return !string.IsNullOrEmpty(basePerk) && OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.RankOf(basePerk) >= 2;
    }

    private void RenderTrajectoryArcMesh(IReadOnlyList<Vector3> points)
    {
        if (!GodotObject.IsInstanceValid(_owner) || !_owner.IsInsideTree() || points.Count < 2)
        {
            HideTrajectoryArcMesh();
            return;
        }
        if (_trajectoryMesh is null || !GodotObject.IsInstanceValid(_trajectoryMesh))
        {
            _trajectoryImmediate = new ImmediateMesh();
            var material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(0.25f, 1.0f, 0.35f, 0.85f),
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                NoDepthTest = false,
            };
            _trajectoryMesh = new MeshInstance3D
            {
                Name = "GrenadeTrajectoryArc",
                TopLevel = true,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Mesh = _trajectoryImmediate,
                MaterialOverride = material,
            };
            _owner.GetTree().Root.AddChild(_trajectoryMesh);
        }
        _trajectoryImmediate!.ClearSurfaces();
        _trajectoryImmediate.SurfaceBegin(Mesh.PrimitiveType.LineStrip);
        for (int i = 0; i < points.Count; i++)
            _trajectoryImmediate.SurfaceAddVertex(points[i]);
        _trajectoryImmediate.SurfaceEnd();
        _trajectoryMesh.Visible = true;
    }

    private void HideTrajectoryArcMesh()
    {
        if (_trajectoryMesh is not null && GodotObject.IsInstanceValid(_trajectoryMesh))
            _trajectoryMesh.Visible = false;
    }

    private void ClearTrajectoryArcMesh()
    {
        if (_trajectoryMesh is not null && GodotObject.IsInstanceValid(_trajectoryMesh))
            _trajectoryMesh.QueueFree();
        _trajectoryMesh = null;
        _trajectoryImmediate = null;
    }

    private void TickFirearm(WeaponController weapons, MovementIntent intent, float dt, bool sprinting)
    {
        _throwCharging = false;
        _throwChargeSeconds = 0f;
        LastTrajectoryPreview = [];
        HideTrajectoryArcMesh();
        PlayerThrowables.AdvanceThrowables(dt);
        if (IsMeleeDrawn(weapons) || sprinting)
        {
            weapons.ResetAttackCharge();
            weapons.TickSpinUp(false, dt);
            UpdateFireLoop(weapons, false);
            return;
        }
        var w = weapons.Weapon;
        if (w is { Automatic: true } && w.AttackDelaySeconds > 0)
            weapons.TickSpinUp(!SecondaryThrow.Armed && (intent.FireHeld || intent.WantIronSights), dt);
        if (w is { ChargingAttack: true } or { HoldInputToPower: true })
        {
            if (intent.WantThrow && !SecondaryThrow.Armed) weapons.BeginAttackCharge();
            if (weapons.IsChargingAttack && intent.FireHeld) weapons.TickAttackCharge(dt);
            if (weapons.IsChargingAttack && intent.FireReleased)
            {
                var released = weapons.ReleaseAttackCharge();
                if (released == FireResult.Empty && weapons.Reload()) { _burstShots = 0; NotifyReload(weapons); }
            }
            UpdateFireLoop(weapons, intent.FireHeld && !SecondaryThrow.Armed);
            return;
        }
        weapons.TickBurst(dt);
        var wants = !SecondaryThrow.Armed && (w is { Automatic: true } ? intent.FireHeld : intent.WantThrow);
        var result = wants ? weapons.Fire() : FireResult.NotReady;
        if (result == FireResult.Fired && w is { BoltAction: true } && GodotObject.IsInstanceValid(_rig()))
            _rig().SetIronSights(false);
        var empty = wants && result == FireResult.Empty && w?.Kind == WeaponKind.Ranged;
        if (empty && weapons.Reload()) { _burstShots = 0; NotifyReload(weapons); empty = false; }
        if (_dryFire.Click(wants || intent.FireHeld, empty))
            CombatSounds.PlayWeaponWithOverrides(_owner, weapons.WeaponKey, CombatSoundRules.DryFireCues, weapons.Weapon?.Links.Keywords, weapons.Weapon?.Links.AttackFailSound);
        UpdateFireLoop(weapons, intent.FireHeld && !SecondaryThrow.Armed);
    }

    private void UpdateFireLoop(WeaponController weapons, bool triggerHeld)
    {
        if (weapons.State != WeaponState.Attacking) _bashSilencesFire = false;
        bool automatic = weapons.Weapon is { Automatic: true, Kind: WeaponKind.Ranged };
        bool alive = PlayerHealth.Current is not { } vitals || vitals.Health > 0;
        bool firing = triggerHeld && !_bashSilencesFire && alive && weapons.State is (WeaponState.Ready or WeaponState.Attacking) && weapons.Clip > 0;
        if (!automatic || !firing) _burstShots = 0;
        _fireLoop.Update(_owner, CombatSoundRules.LoopWeapon(weapons.WeaponKey, automatic, firing, _burstShots), weapons.Weapon?.Links.Keywords);
    }

    internal void CancelThrow()
    {
        _throwCharging = false;
        _throwHold?.Reset();
    }

    internal void StopFireLoop()
    {
        _burstShots = 0;
        _bashSilencesFire = false;
        _fireLoop.Stop();
    }

    private void NotifyReload(WeaponController weapons)
    {
        _lastWeaponState = weapons.State;
        if (GodotObject.IsInstanceValid(_owner)) CombatSounds.PlayReload(_owner, weapons.WeaponKey);
        if (weapons.State == WeaponState.Reloading)
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Reload);
    }

    private void SyncWeaponStateTransitions(WeaponController weapons)
    {
        bool drawn = weapons.IsDrawn;
        var state = weapons.State;
        var key = weapons.WeaponKey;
        if (drawn != _lastWeaponDrawn)
        {
            _lastWeaponDrawn = drawn;
            WeaponAnimationTriggered?.Invoke(drawn ? PlayerWeaponAnimEvent.Equip : PlayerWeaponAnimEvent.Holster);
            if (GodotObject.IsInstanceValid(_owner))
                CombatSounds.PlayWeapon(_owner, key ?? _lastWeaponKey, drawn ? CombatSoundRules.EquipCues(swapped: false) : CombatSoundRules.HolsterCues);
        }
        else if (drawn && !string.Equals(key, _lastWeaponKey, StringComparison.OrdinalIgnoreCase))
        {
            if (GodotObject.IsInstanceValid(_owner))
                CombatSounds.PlayWeapon(_owner, key, CombatSoundRules.EquipCues(swapped: true));
        }
        else if (state == WeaponState.Reloading && _lastWeaponState != WeaponState.Reloading)
        {
            if (GodotObject.IsInstanceValid(_owner)) CombatSounds.PlayReload(_owner, key);
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Reload);
        }
        _lastWeaponState = state;
        _lastWeaponKey = key;
    }

    private Func<bool>? _showDeathFlowDelegate;
    private double? _deathTimeScaleSaved;
    private bool _deathCameraActive;

    private void EnterDeathPresentation()
    {
        if (!_deathCameraActive && _rig() is { } rig && GodotObject.IsInstanceValid(rig) && _owner is Node3D body && GodotObject.IsInstanceValid(body))
        {
            rig.EnterDeath(body);
            _deathCameraActive = true;
        }
        if (_deathTimeScaleSaved is null && NetSessionController.Active is not { IsNetworked: true })
        {
            _deathTimeScaleSaved = Engine.TimeScale > 0.0 && double.IsFinite(Engine.TimeScale) ? Engine.TimeScale : 1.0;
            Engine.TimeScale = CameraPoseRules.DeathSlowMoScale;
        }
    }

    private void ExitDeathPresentation()
    {
        if (_deathTimeScaleSaved is { } saved)
        {
            Engine.TimeScale = saved;
            _deathTimeScaleSaved = null;
        }
        if (_deathCameraActive)
        {
            _deathCameraActive = false;
            if (_rig() is { } rig && GodotObject.IsInstanceValid(rig) && rig.Mode == CameraMode.Death)
                rig.ExitTransient();
        }
    }

    private bool ShowDeathFlow()
    {
        if (!GodotObject.IsInstanceValid(_owner)) return false;
        EnterDeathPresentation();
        bool shown = PlayerCombatUiFlows.ShowDeathFlow(_owner, () =>
        {
            ExitDeathPresentation();
            _death.Rearm();
        });
        if (!shown) ExitDeathPresentation();
        return shown;
    }

    public void TickVitals(float dt)
    {
        if (!_weaponsTicked) StopFireLoop();
        _weaponsTicked = false;
        if ((_vitalsWait -= dt) <= 0f)
        {
            _vitalsWait = VitalsRetrySeconds;
            if (GameLoader.HasLoadOrder) PlayerWeaponRecords.EnsurePlayerHealth();
        }
        _weapons?.BindIncomingBlock();
        WeaponHitEffectsHost.Tick(dt);
        if ((_deathCameraActive || _deathTimeScaleSaved is not null) && PlayerHealth.Current is { Health: > 0 })
            ExitDeathPresentation();
        if (NetSessionController.Active is { IsNetworked: true } net)
        {
            if (PlayerHealth.Current is { Health: <= 0.0 })
            {
                net.NotifyLocalPlayerDowned();
            }
            return;
        }
        _death.Step(PlayerHealth.Current, _showDeathFlowDelegate ??= ShowDeathFlow);
    }

    public void OpenVats(
        float activateRange,
        Func<float, Node3D?>? pickVatsTarget,
        Func<float> actionPoints,
        Func<float> maxActionPoints,
        Action<float> spendActionPoints)
    {
        if (!GodotObject.IsInstanceValid(_owner) || _rig() is not { } rig || !GodotObject.IsInstanceValid(rig))
        {
            GD.PushWarning("[Combat] OpenVats skipped: owner or camera rig is no longer valid.");
            return;
        }
        PlayerCombatUiFlows.OpenVats(_owner, rig, activateRange, pickVatsTarget, () => Weapons, CritMeter, actionPoints, maxActionPoints, spendActionPoints);
    }

    public void CaptureInteractionState()
    {
        var ledger = ContainerLedger.Current;
        ledger.Weapon = _weapons?.Capture();
        ledger.PowerArmor = _powerArmor()?.Capture();
        ledger.Armor = Equipment.Armor.ToArray();
        // Invariant: with no secondary throw the loaded selection is never equipped, so it must survive the next save.
        if (SecondaryThrow.DelaySeconds is not null)
            ledger.Throwable = Equipment.Throwable is { } thrown ? new ItemEntry(thrown.Id, thrown.State, 1) : null;
    }

    public void RestoreInteractionState()
    {
        var ledger = ContainerLedger.Current;
        Equipment.Restore(ledger.Armor, PlayerItems.Current);
        if (SecondaryThrow.DelaySeconds is not null && ledger.Throwable is { } thrown && PlayerItems.Current.CountOf(thrown.Id, thrown.State) > 0)
            Equipment.SetThrowable(thrown.Id, thrown.State);
        else
            Equipment.ClearThrowable();
        if (!GameLoader.HasLoadOrder) return;
        if (ledger.Weapon != null || _weapons != null)
        {
            Weapons.Restore(ledger.Weapon, PlayerWeaponRecords.WeaponInfoOf);
            if (Weapons.WeaponKey is { } key) Equipment.SetWeapon(key, Weapons.Item);
            else Equipment.ClearWeapon();
        }
        _powerArmor()?.Restore(ledger.PowerArmor);
    }

    internal static event Action? PlayerHolstered;

    private static void ToggleDraw(WeaponController weapons)
    {
        if (weapons.IsDrawn) { weapons.Sheathe(); PlayerHolstered?.Invoke(); return; }
        if (weapons.Weapon is null) PlayerWeaponRecords.EquipFirstCarried(weapons);
        weapons.Draw();
    }

    private static readonly SessionKeyedCache<float?> AttackSoundVolumeCache = new();

    private void EmitWeaponNoise(string? weaponKey, WeaponInfo? weapon = null)
    {
        var at = _owner is Node3D node ? node.GlobalPosition : Vector3.Zero;
        float loudness = PerceptionSettings.Current.CombatLoudness;
        if (weaponKey is { Length: > 0 } && float.IsFinite(loudness) && loudness > 0f
            && AttackSoundVolumeCache.TryGetOrLoad(
                PlayRecordAccess.RecordSessionId,
                weaponKey,
                () => PlayRecordAccess.TryReadActiveRecords(
                    records => WeaponRecords.AttackSoundVolume(records, weaponKey), out var vol)
                    ? (true, vol)
                    : default,
                out var cachedVolume)
            && cachedVolume is { } volume)
            loudness = volume * loudness;
        var activeWeapon = weapon ?? _weapons?.Weapon;
        if (activeWeapon is not null)
            loudness = WeaponNoiseMath.ApplyWeaponModifiers(loudness, activeWeapon.Links.SoundLevel, activeWeapon.Links.SoundLevelMult);
        PerceptionBus.EmitNoise(new NoiseEvent(at, loudness, NoiseKind.Combat, ActorRegistry.Player?.RefKey, weaponKey));
    }

    private void FireThrowable(WeaponController weapons, float heldSeconds = 0f)
    {
        if (!weapons.CanFireThrowable() || weapons.Weapon is not { } weapon || weapons.WeaponKey is not { } key) return;
        if (PlanThrow(weapon, key) is not { } plan) return;
        if (heldSeconds > 0f && plan.Info.HasTimer && plan.Info.ExplosionTimer > 0f)
        {
            float cooked = PlayerThrowables.CookedFuseSeconds(plan.Info.ExplosionTimer, heldSeconds);
            plan = plan with { Info = plan.Info with { Impact = plan.Info.Impact with { ExplosionTimer = cooked } } };
        }
        var item = weapons.Item;
        if (weapons.Fire() != FireResult.Fired) return;
        var consumed = weapons.LastConsumedThrowableItem ?? item;
        if (PlayerThrowables.SpawnThrowable(plan with { Item = consumed })) return;
        weapons.CancelFiredThrowable();
        weapons.RefundThrowable(consumed);
    }

    private void ThrowEquipped()
    {
        if (Equipment.Throwable is not { } slot
            || PlayerWeaponRecords.WeaponInfoOf(slot.Id) is not { Kind: WeaponKind.Thrown or WeaponKind.Mine } record) return;
        var weapon = Weapons.ModdedInfo(record, slot.State);
        if (PlanThrow(weapon, slot.Id) is not { } plan
            || !PlayerItems.Current.Remove(slot.Id, slot.State, 1)) return;
        if (PlayerThrowables.SpawnThrowable(plan with { Item = slot.State }))
            SecondaryThrow.Cool(weapon.Scaled(weapon.AttackSeconds));
        else
            PlayerItems.Current.Add(slot.Id, slot.State, 1);
        Equipment.Reconcile(PlayerItems.Current);
    }

    private PlayerThrowables.ThrowableSpawn? PlanThrow(WeaponInfo weapon, string weaponKey)
    {
        var rig = _rig();
        if (ReadProjectile(weapon, weaponKey) is not { } projectile
            || !GodotObject.IsInstanceValid(rig) || !GodotObject.IsInstanceValid(rig.Camera)) return null;
        var camera = rig.Camera.GlobalTransform;
        var aim = -camera.Basis.Z;
        var origin = camera.Origin;
        var isMine = weapon.Kind == WeaponKind.Mine;
        var minePoint = isMine ? PlayerThrowables.MinePlacementPoint(_owner, origin, aim, projectile, MineReach()) : null;
        if (isMine && minePoint is null) return null;
        var target = minePoint ?? PlayerThrowables.CrosshairPoint(_owner, origin, aim, projectile);
        if (!TryVelocity(isMine, origin, target, projectile, weaponKey, out var velocity)
            || !PlayerThrowables.CanSpawn(_owner, projectile, origin, aim, isMine)
            || !PlayerThrowables.CanSpawnAt(_owner, projectile, origin, velocity, isMine, target)) return null;
        return new PlayerThrowables.ThrowableSpawn(_owner, origin, velocity, projectile, weaponKey, isMine, target);
    }

    private static ProjectileInfo? ReadProjectile(WeaponInfo weapon, string? weaponKey)
    {
        var projectileKey = weapon.ProjectileKey;
        var projectile = string.IsNullOrEmpty(projectileKey) ? null : PlayerWeaponRecords.ProjectileInfoOf(projectileKey);
        if (projectile is null) GD.PushWarning($"PlayerCombatCoordinator: no readable PROJ for {weaponKey}");
        return projectile;
    }

    private float MineReach()
    {
        var interaction = _owner.GetNodeOrNull<PlayerInteraction>("Interaction");
        return interaction?.ActivateRange > 0 ? interaction.ActivateRange : 2.5f;
    }

    private static bool TryVelocity(bool isMine, Vector3 origin, Vector3 target, ProjectileInfo projectile, string? weaponKey, out Vector3 velocity)
    {
        velocity = Vector3.Zero;
        if (isMine) return true;
        var solved = ThrowVelocity.Solve(new System.Numerics.Vector3((float)origin.X, (float)origin.Y, (float)origin.Z), new System.Numerics.Vector3((float)target.X, (float)target.Y, (float)target.Z), projectile);
        if (solved is null)
        {
            GD.PushWarning($"PlayerCombatCoordinator: no throw solution for {weaponKey}");
            return false;
        }
        velocity = new Vector3(solved.Velocity.X, solved.Velocity.Y, solved.Velocity.Z);
        return true;
    }

    internal void PresentVatsShot(Vector3? targetPosition = null)
    {
        if (!GodotObject.IsInstanceValid(_owner)) return;
        if (Weapons.State == WeaponState.Reloading)
        {
            NotifyReload(Weapons);
            return;
        }
        var weaponKey = Weapons.WeaponKey;
        var links = Weapons.Weapon?.Links;
        CombatSounds.PlayWeaponWithOverrides(_owner, weaponKey, CombatSoundRules.FireCues(player: true), links?.Keywords, links?.AttackSound2D ?? links?.AttackSound, whilePaused: true);
        EmitWeaponNoise(weaponKey, Weapons.Weapon);
        WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Fire);
        if (weaponKey is not null && Weapons.Weapon is { Kind: WeaponKind.Ranged } weapon && _rig() is { } rig && GodotObject.IsInstanceValid(rig))
            ShotEffects.PlayVats(rig, weaponKey, weapon.ProjectileKey, targetPosition, (float)(weapon.MaxRange / WorldScale.Fo4UnitsPerMeter));
    }

    private void OnWeaponAttack(WeaponAttack attack)
    {
        WeaponAnimationTriggered?.Invoke(attack.Kind switch
        {
            AttackKind.Throw => PlayerWeaponAnimEvent.Throw,
            AttackKind.Mine => PlayerWeaponAnimEvent.PlaceMine,
            AttackKind.Bash => PlayerWeaponAnimEvent.Bash,
            _ => attack.PowerAttack ? PlayerWeaponAnimEvent.PowerAttack : PlayerWeaponAnimEvent.Fire,
        });
        if (attack.Kind is AttackKind.Throw or AttackKind.Mine) return;
        var bash = attack.Kind == AttackKind.Bash;
        _bashSilencesFire = bash;
        if (bash)
        {
            _burstShots = 0;
            _fireLoop.Stop();
        }
        else
        {
            _burstShots++;
        }
        if (!GodotObject.IsInstanceValid(_owner))
        {
            GD.PushWarning("[Combat] OnWeaponAttack skipped: owner is no longer valid.");
            return;
        }
        if (bash)
        {
            CombatSounds.PlayWeaponWithOverrides(_owner, attack.WeaponKey, CombatSoundRules.EquipCues(swapped: false), Weapons.Weapon?.Links.Keywords);
            EmitWeaponNoise(attack.WeaponKey, _weapons?.Weapon);
        }
        else if (!_fireLoop.Playing)
        {
            var links = Weapons.Weapon?.Links;
            CombatSounds.PlayWeaponWithOverrides(_owner, attack.WeaponKey, CombatSoundRules.FireCues(player: true), links?.Keywords, links?.AttackSound2D ?? links?.AttackSound);
            EmitWeaponNoise(attack.WeaponKey, _weapons?.Weapon);
        }
        if (_killMove.Active) return;
        if (attack.Kind is AttackKind.Swing or AttackKind.Bash)
        {
            _powerArmor()?.Drain(PowerArmorDrainKind.MeleeAttack);
            _meleeHitWindow.Bind((ScriptRuntimeAccess.Of(_owner) as PapyrusRuntime)?.SharedAttackTiming);
            _meleeHitWindow.Queue(() =>
            {
                if (!GodotObject.IsInstanceValid(_owner) || _killMove.Active) return;
                if (_rig() is not { } meleeRig || !GodotObject.IsInstanceValid(meleeRig)) return;
                PlayerCombatActions.ResolveHit(new PlayerHitContext { Owner = _owner, Rig = meleeRig, EyeHeight = _eyeHeight(), Attack = attack, ProjectileKey = _weapons?.Weapon?.ProjectileKey, OnHitLanded = _onHitLanded, MeleeSettings = _weapons?.MeleeSettings, Weapons = _weapons, PlayerSneaking = _playerSneaking(), KillMove = _killMove });
            });
            return;
        }
        if (_rig() is not { } rig || !GodotObject.IsInstanceValid(rig)) return;
        if (NetSessionController.Active is { IsClient: true, Client.State: OpenCommonwealth.Net.Session.NetClientState.Connected } net)
        {
            var camera = rig.Camera.GlobalTransform;
            var weaponKey = attack.WeaponKey ?? _weapons?.WeaponKey ?? string.Empty;
            if (net.SendWeaponFire(weaponKey, camera.Origin, -camera.Basis.Z))
                return;
        }
        PlayerCombatActions.ResolveHit(new PlayerHitContext { Owner = _owner, Rig = rig, EyeHeight = _eyeHeight(), Attack = attack, ProjectileKey = _weapons?.Weapon?.ProjectileKey, OnHitLanded = _onHitLanded, MeleeSettings = _weapons?.MeleeSettings, Weapons = _weapons, PlayerSneaking = _playerSneaking(), KillMove = _killMove });
    }
}
