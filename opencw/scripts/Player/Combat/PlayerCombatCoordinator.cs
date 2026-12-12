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
    private readonly PlayerDeathWatch _death = new();
    private readonly DryFireLatch _dryFire = new();
    private readonly CombatFireLoop _fireLoop = new();
    private readonly PairedKillMoveHost _killMove = new();
    private float _vitalsWait;
    private int _burstShots;
    private bool _weaponsTicked;
    private bool _lastWeaponDrawn;
    private string? _lastWeaponKey;
    private WeaponState _lastWeaponState;

    public PlayerCombatCoordinator(
        CollisionObject3D owner,
        Func<CameraRig> rig,
        Func<float> eyeHeight,
        Func<PowerArmorSession?> powerArmor,
        Action? onHitLanded = null)
    {
        _owner = owner;
        _rig = rig;
        _eyeHeight = eyeHeight;
        _powerArmor = powerArmor;
        _onHitLanded = onHitLanded;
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
                var settings = CriticalHitService.Read(new RadicleRecordReader(records));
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
    public WeaponController Weapons => _weapons ??= CreateWeapons();

    private WeaponController CreateWeapons()
    {
        var weapons = PlayerWeaponRecords.BuildWeapons(OnWeaponAttack);
        weapons.AnimPhase += OnWeaponAnimPhase;
        return weapons;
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
    public IScopeSource ScopeSource => _scopeSource ??= new(() => _rig() is { } rig && GodotObject.IsInstanceValid(rig) && rig.Mode == CameraMode.IronSights, () => Weapons.IsDrawn ? Weapons.Weapon : null, PlayerWeaponRecords.ZoomOverlayOf);

    public InventoryEquipBinding EquipBinding(UiDataSources sources, PipBoyHolotapeService? holotapes = null) =>
        PlayerWeaponRecords.CreateEquipBinding(sources, Equipment, Weapons, (CharacterBody3D)_owner, () => _rig().Camera, holotapes);

    public void TickWeapons(MovementIntent intent, float dt, bool carrying, bool canAttack)
    {
        if (!GodotObject.IsInstanceValid(_owner))
        {
            StopFireLoop();
            return;
        }
        _killMove.Tick(dt);
        if (_killMove.Active)
        {
            _weapons?.Sheathe();
            StopFireLoop();
            _weaponsTicked = true;
            return;
        }
        _weaponsTicked = true;
        EnsureCritMeterConfigured();
        PlayerHealth.Current?.Tick(dt);
        var weapons = Weapons;
        weapons.SyncHeld();
        _timingCache.PollLateReloadClip(dt, weapons.Weapon);
        SyncWeaponReloadEvents(weapons);
        weapons.Update(dt);
        SyncWeaponStateTransitions(weapons);
        if (carrying || !canAttack)
        {
            StopFireLoop();
            return;
        }
        TickFiring(intent, weapons);
        SyncWeaponStateTransitions(weapons);
    }

    private void TickFiring(MovementIntent intent, WeaponController weapons)
    {
        if (intent.WantDraw) ToggleDraw(weapons);
        if (intent.WantReload && weapons.Reload()) NotifyReload(weapons);
        var wants = weapons.Weapon is { Automatic: true } ? intent.FireHeld : intent.WantThrow;
        var empty = wants && weapons.Fire() == FireResult.Empty && weapons.Weapon?.Kind == WeaponKind.Ranged;
        if (empty && weapons.Reload()) { NotifyReload(weapons); empty = false; }
        if (_dryFire.Click(wants || intent.FireHeld, empty))
            CombatSounds.PlayWeapon(_owner, weapons.WeaponKey, CombatSoundRules.DryFireCues);
        UpdateFireLoop(weapons, intent.FireHeld);
    }

    private void UpdateFireLoop(WeaponController weapons, bool triggerHeld)
    {
        bool automatic = weapons.Weapon is { Automatic: true, Kind: WeaponKind.Ranged };
        if (!automatic || !triggerHeld) _burstShots = 0;
        bool alive = PlayerHealth.Current is not { } vitals || vitals.Health > 0;
        bool firing = triggerHeld && alive && weapons.State is (WeaponState.Ready or WeaponState.Attacking) && weapons.Clip > 0;
        _fireLoop.Update(_owner, CombatSoundRules.LoopWeapon(weapons.WeaponKey, automatic, firing, _burstShots));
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
    }

    public void RestoreInteractionState()
    {
        var ledger = ContainerLedger.Current;
        Equipment.Restore(ledger.Armor, PlayerItems.Current);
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

    private void OnWeaponAttack(WeaponAttack attack)
    {
        WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Fire);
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
        if (_rig() is { } rig && GodotObject.IsInstanceValid(rig))
            PlayerCombatActions.ResolveHit(_owner, rig, _eyeHeight(), attack, CritMeter, _onHitLanded, _killMove);
    }
}
