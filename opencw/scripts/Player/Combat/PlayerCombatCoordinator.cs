using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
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
    private readonly Func<double> _actionPoints;
    private readonly Action<double> _spendActionPoints;
    private readonly PlayerDeathWatch _death = new();
    private readonly DryFireLatch _dryFire = new();
    private readonly CombatFireLoop _fireLoop = new();
    private readonly PairedKillMoveHost _killMove = new();
    private float _vitalsWait;
    private int _burstShots;
    private bool _throwCharging;
    private ThrowHold? _throwHold;
    private bool _weaponsTicked;
    private bool _lastWeaponDrawn;
    private string? _lastWeaponKey;
    private WeaponState _lastWeaponState;
    private bool _attackHeld;
    private bool _survivalScalesRead;
    private OpenCommonwealth.Core.GameDifficultyLevel? _survivalScalesLevel;
    private int _survivalScalesSession;
    private float _survivalScalesRetry;
    private const float SurvivalScalesRetrySeconds = 2f;

    public PlayerCombatCoordinator(PlayerCombatHost host)
    {
        _owner = host.Owner;
        _rig = host.Rig;
        _eyeHeight = host.EyeHeight;
        _powerArmor = host.PowerArmor;
        _onHitLanded = host.OnHitLanded;
        _playerSneaking = host.State.PlayerSneaking ?? (() => false);
        _actionPoints = host.State.ActionPoints ?? (() => double.PositiveInfinity);
        _spendActionPoints = host.State.SpendActionPoints ?? (_ => { });
        Equipment.Changed += () => PlayerGearSync.Current?.Pull();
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
        else if (animEvent.Phase == WeaponAnimPhase.MagIn)
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.MagIn);
        else if (animEvent.Phase == WeaponAnimPhase.Bolt)
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Bolt);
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
            StopFireLoop();
            ResetMeleeInput();
            return;
        }
        _killMove.Tick(dt);
        if (_killMove.Active)
        {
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
        weapons.Update(dt);
        SyncWeaponStateTransitions(weapons);
        if (!CanFight(carrying, canAttack))
        {
            InterruptAttacks();
            PlayerThrowables.AdvanceThrowables(dt);
            return;
        }
        TickFiring(intent, weapons, dt);
        SyncWeaponStateTransitions(weapons);
    }

    private void TickFiring(MovementIntent intent, WeaponController weapons, float dt)
    {
        if (intent.WantDraw) ToggleDraw(weapons);
        if (intent.WantReload && weapons.Reload()) NotifyReload(weapons);
        HandleMeleeInput(weapons, intent, dt);
        var slot = intent.ThrowableHeld || intent.ThrowableReleased ? HeldThrowable() : null;
        if (SecondaryThrow.Tick(intent.ThrowableHeld && slot is not null, intent.ThrowableReleased, dt, slot)) ThrowEquipped();
        if (IsThrowable(weapons)) TickThrowable(weapons, intent, dt);
        else TickFirearm(weapons, intent, dt);
    }

    private EquippedWeapon? HeldThrowable()
    {
        if (Equipment.Throwable is { } slot && PlayerItems.Current.CountOf(slot.Id, slot.State) == 0) Equipment.Reconcile(PlayerItems.Current);
        return Equipment.Throwable;
    }

    private static bool CanFight(bool carrying, bool canAttack) => !carrying && canAttack;

    internal void InterruptAttacks()
    {
        StopFireLoop();
        ResetMeleeInput();
        _weapons?.SetBlocking(false);
        _throwCharging = false;
    }

    private void ResetMeleeInput()
    {
        _attackHeld = false;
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
        weapons.TickMeleeTrigger(intent.FireHeld, dt, ref _attackHeld);
    }

    private void TickThrowable(WeaponController weapons, MovementIntent intent, float dt)
    {
        if (intent.WantThrow && weapons.State == WeaponState.Ready) _throwCharging = true;
        if (_throwCharging && intent.FireReleased)
        {
            _throwCharging = false;
            FireThrowable(weapons);
        }
        UpdateFireLoop(weapons, false);
        PlayerThrowables.AdvanceThrowables(dt);
    }

    private void TickFirearm(WeaponController weapons, MovementIntent intent, float dt)
    {
        _throwCharging = false;
        PlayerThrowables.AdvanceThrowables(dt);
        if (IsMeleeDrawn(weapons)) { UpdateFireLoop(weapons, false); return; }
        var wants = !SecondaryThrow.Armed && (weapons.Weapon is { Automatic: true } ? intent.FireHeld : intent.WantThrow);
        var empty = wants && weapons.Fire() == FireResult.Empty && weapons.Weapon?.Kind == WeaponKind.Ranged;
        if (empty && weapons.Reload()) { NotifyReload(weapons); empty = false; }
        if (_dryFire.Click(wants || intent.FireHeld, empty))
            CombatSounds.PlayWeapon(_owner, weapons.WeaponKey, CombatSoundRules.DryFireCues);
        UpdateFireLoop(weapons, intent.FireHeld && !SecondaryThrow.Armed);
    }

    private void UpdateFireLoop(WeaponController weapons, bool triggerHeld)
    {
        bool automatic = weapons.Weapon is { Automatic: true, Kind: WeaponKind.Ranged };
        if (!automatic || !triggerHeld) _burstShots = 0;
        bool alive = PlayerHealth.Current is not { } vitals || vitals.Health > 0;
        bool firing = triggerHeld && alive && weapons.State is (WeaponState.Ready or WeaponState.Attacking) && weapons.Clip > 0;
        _fireLoop.Update(_owner, CombatSoundRules.LoopWeapon(weapons.WeaponKey, automatic, firing, _burstShots));
    }

    internal void CancelThrow()
    {
        _throwCharging = false;
        _throwHold?.Reset();
    }

    internal void StopFireLoop()
    {
        _burstShots = 0;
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
        _death.Step(PlayerHealth.Current, () => GodotObject.IsInstanceValid(_owner) && PlayerCombatUiFlows.ShowDeathFlow(_owner, _death.Rearm));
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

    private static void ToggleDraw(WeaponController weapons)
    {
        if (weapons.IsDrawn) { weapons.Sheathe(); return; }
        if (weapons.Weapon is null) PlayerWeaponRecords.EquipFirstCarried(weapons);
        weapons.Draw();
    }

    private void EmitWeaponNoise(string? weaponKey)
    {
        var at = _owner is Node3D node ? node.GlobalPosition : Vector3.Zero;
        float loudness = PerceptionSettings.Current.CombatLoudness;
        if (weaponKey is not null && PlayRecordAccess.TryReadActiveRecords(
                records => WeaponRecords.AttackSoundLoudness(records, weaponKey, loudness), out var scaled) && scaled is { } scaledLoudness)
            loudness = scaledLoudness;
        PerceptionBus.EmitNoise(new NoiseEvent(at, loudness, NoiseKind.Combat, ActorRegistry.Player?.RefKey, weaponKey));
    }

    private void FireThrowable(WeaponController weapons)
    {
        if (!weapons.CanFireThrowable() || weapons.Weapon is not { } weapon || weapons.WeaponKey is not { } key) return;
        if (PlanThrow(weapon, key) is not { } plan) return;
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

    internal void PresentVatsShot()
    {
        if (!GodotObject.IsInstanceValid(_owner)) return;
        var weaponKey = Weapons.WeaponKey;
        CombatSounds.PlayWeapon(_owner, weaponKey, CombatSoundRules.FireCues(player: true), whilePaused: true);
        EmitWeaponNoise(weaponKey);
    }

    private void OnWeaponAttack(WeaponAttack attack)
    {
        WeaponAnimationTriggered?.Invoke(attack.Kind switch
        {
            AttackKind.Throw => PlayerWeaponAnimEvent.Throw,
            AttackKind.Mine => PlayerWeaponAnimEvent.PlaceMine,
            _ => attack.PowerAttack ? PlayerWeaponAnimEvent.PowerAttack : PlayerWeaponAnimEvent.Fire,
        });
        if (attack.Kind is AttackKind.Throw or AttackKind.Mine) return;
        _burstShots++;
        if (!GodotObject.IsInstanceValid(_owner))
        {
            GD.PushWarning("[Combat] OnWeaponAttack skipped: owner is no longer valid.");
            return;
        }
        if (!_fireLoop.Playing)
        {
            CombatSounds.PlayWeapon(_owner, attack.WeaponKey, CombatSoundRules.FireCues(player: true));
            EmitWeaponNoise(attack.WeaponKey);
        }
        if (_killMove.Active) return;
        if (attack.Kind == AttackKind.Swing) _powerArmor()?.Drain(PowerArmorDrainKind.MeleeAttack);
        if (_rig() is not { } rig || !GodotObject.IsInstanceValid(rig)) return;
        PlayerCombatActions.ResolveHit(new PlayerHitContext { Owner = _owner, Rig = rig, EyeHeight = _eyeHeight(), Attack = attack, CritMeter = CritMeter, OnHitLanded = _onHitLanded, MeleeSettings = _weapons?.MeleeSettings, PlayerSneaking = _playerSneaking(), KillMove = _killMove });
    }
}
