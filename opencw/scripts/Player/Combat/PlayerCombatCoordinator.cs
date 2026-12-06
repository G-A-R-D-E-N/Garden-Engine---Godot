using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.MainMenu;

namespace OpenCommonwealth;

internal sealed class PlayerCombatCoordinator
{
    private const float MeleeRangeMeters = 2f;
    private const float VitalsRetrySeconds = 1f;

    private readonly CollisionObject3D _owner;
    private readonly Func<CameraRig> _rig;
    private readonly Func<float> _eyeHeight;
    private readonly Func<PowerArmorSession?> _powerArmor;
    private readonly Func<DroppedItem, bool> _spawnDrop;

    private WeaponController? _weapons;
    private WeaponScopeSource? _scopeSource;
    private readonly PlayerDeathWatch _death = new();
    private float _vitalsWait;
    private bool _lastWeaponDrawn;
    private WeaponState _lastWeaponState;

    public PlayerCombatCoordinator(
        CollisionObject3D owner,
        Func<CameraRig> rig,
        Func<float> eyeHeight,
        Func<PowerArmorSession?> powerArmor,
        Func<DroppedItem, bool> spawnDrop)
    {
        _owner = owner;
        _rig = rig;
        _eyeHeight = eyeHeight;
        _powerArmor = powerArmor;
        _spawnDrop = spawnDrop;
    }

    public PlayerEquipment Equipment { get; } = new();
    public VatsCritMeter CritMeter { get; } = new();
    public bool IsWeaponDrawn => _weapons?.IsDrawn == true;
    public bool IsReloading => _weapons?.State == WeaponState.Reloading;
    public int? WeaponAnimationType => _weapons?.Weapon?.AnimationType;
    public event Action<PlayerWeaponAnimEvent>? WeaponAnimationTriggered;
    public WeaponController Weapons => _weapons ??= BuildWeapons();
    public IScopeSource ScopeSource => _scopeSource ??= new(() => _rig().Mode == CameraMode.IronSights, () => Weapons.IsDrawn ? Weapons.Weapon : null, ZoomOverlayOf);

    public InventoryEquipBinding EquipBinding(UiDataSources sources)
    {
        var vitals = PlayerHealth.EnsureFrom(PlayerRecordValue, PlayerLevelSource.Current);
        return new(PlayerItems.Current, sources.Items, sources.Records, Equipment, Weapons,
            new WeaponInventoryHost(Weapons, PlayerItems.Current, WeaponInfoOf, vitals, new RecordMagicEffects(sources.Records), AlchEffectsOf, _spawnDrop), AlchEffectsOf);
    }

    public void TickWeapons(MovementIntent intent, float dt, bool carrying, bool canAttack)
    {
        PlayerHealth.Current?.Tick(dt);
        var weapons = Weapons;
        weapons.SyncHeld();
        weapons.Update(dt);
        SyncWeaponStateTransitions(weapons);
        if (carrying || !canAttack) return;
        if (intent.WantDraw) ToggleDraw(weapons);
        if (intent.WantReload && weapons.Reload()) NotifyReload(weapons);
        var wants = weapons.Weapon is { Automatic: true } ? intent.FireHeld : intent.WantThrow;
        if (wants && weapons.Fire() == FireResult.Empty && weapons.Weapon?.Kind == WeaponKind.Ranged && weapons.Reload())
            NotifyReload(weapons);
        SyncWeaponStateTransitions(weapons);
    }

    private void NotifyReload(WeaponController weapons)
    {
        _lastWeaponState = weapons.State;
        WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Reload);
    }

    private void SyncWeaponStateTransitions(WeaponController weapons)
    {
        bool drawn = weapons.IsDrawn;
        var state = weapons.State;
        if (drawn != _lastWeaponDrawn)
        {
            _lastWeaponDrawn = drawn;
            WeaponAnimationTriggered?.Invoke(drawn ? PlayerWeaponAnimEvent.Equip : PlayerWeaponAnimEvent.Holster);
        }
        else if (state == WeaponState.Reloading && _lastWeaponState != WeaponState.Reloading)
        {
            WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Reload);
        }
        _lastWeaponState = state;
    }

    public void TickVitals(float dt)
    {
        if (PlayerHealth.Current is null && (_vitalsWait -= dt) <= 0f)
        {
            _vitalsWait = VitalsRetrySeconds;
            if (GameLoader.HasLoadOrder) PlayerHealth.EnsureFrom(PlayerRecordValue, PlayerLevelSource.Current);
        }
        _death.Step(PlayerHealth.Current, ShowDeath);
    }

    private bool ShowDeath()
    {
        if (GameUI.Current is not { } ui || _owner is not Node3D player) return false;
        var directory = PlayCellMain.PauseSaveDirectory(player);
        var newest = TitleLoad.Newest(new DiskSaveSource(directory)) is { Count: > 0 } saves ? saves[0] : null;
        var info = new DeathInfo(HasLastSave: newest is not null, LastSaveLabel: newest?.Name ?? "");
        return ui.ShowDeath(info, choice =>
        {
            var load = PlayCellMain.HasActive ? PlayCellMain.PauseLoadReader(player, directory) : SaveRoute.Current.Loader;
            var error = PerformDeathChoice(choice, newest?.Id, load, () => player.GetTree().Quit());
            if (error is null) _death.Rearm();
            return error;
        }) is not null;
    }

    internal static string? PerformDeathChoice(DeathChoice choice, string? newest, Func<string, bool>? load, Action quit)
    {
        switch (choice)
        {
            case DeathChoice.LoadLast:
                if (newest is null) return "There is no save to load.";
                if (load is null) return "Loading is not possible right now.";
                return load(newest) ? null : TitleLoad.Refusal(newest, "the save could not be read");
            case DeathChoice.Quit:
                quit();
                return null;
            default:
                return "Not available yet.";
        }
    }

    public void TryOpenVats(
        PlayerInteraction? interaction,
        Func<Node3D?, Action<VatsOutcome>, Action<Node3D>?, bool> startVats)
    {
        var rig = _rig();
        VatsCameraFlow.Open<Node3D>(
            (done, focused) => startVats(VatsAimed(interaction), done, focused),
            target =>
            {
                var first = rig.Mode != CameraMode.Vats;
                rig.EnterVats(target);
                if (first) rig.ResetView();
                else rig.PostMove(0f);
            },
            () => LeaveVatsCamera(rig));
    }

    private Node3D? VatsAimed(PlayerInteraction? interaction)
    {
        if (interaction is null) return null;
        var weapon = Weapons.Weapon;
        var ranged = weapon is { Kind: WeaponKind.Ranged };
        var range = VatsActivationRange.ForWeapon(ranged, ranged ? weapon!.MaxRange : 0, interaction.ActivateRange);
        return interaction.PickVatsTarget(range);
    }

    private void LeaveVatsCamera(CameraRig rig)
    {
        if (GodotObject.IsInstanceValid(_owner) && rig.Mode == CameraMode.Vats) rig.ExitTransient();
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
        if (ledger.Weapon != null || _weapons != null) Weapons.Restore(ledger.Weapon, WeaponInfoOf);
        _powerArmor()?.Restore(ledger.PowerArmor);
    }

    public static double? PlayerRecordValue(string actorValue)
    {
        var playerBase = ActorRegistry.Player?.Node is { } pn && GodotObject.IsInstanceValid(pn) ? pn.GetMeta("fo4_base_form_key", "").AsString() : "";
        return PlayRecordAccess.TryParseFormKey(playerBase, out var key)
            && PlayRecordAccess.TryReadRecords(records => ActorValues.PlayerBase(records, key, actorValue), out var value, ex => GD.PushWarning($"PlayerController.PlayerRecordValue record read failed: {ex.Message}"))
            ? value
            : null;
    }

    private static IReadOnlyList<ConsumableEffect>? AlchEffectsOf(string id) =>
        PlayRecordAccess.TryReadRecords(records => new RadicleAlchEffects(records.Environment).Read(id), out var effects, ex => GD.PushWarning($"PlayerController.AlchEffectsOf record read failed: {ex.Message}"))
            ? effects
            : null;

    private static int? ZoomOverlayOf(string key) =>
        PlayRecordAccess.TryReadRecords(records => WeaponRecords.ZoomOverlay(records, key), out var overlay, ex => GD.PushWarning($"PlayerController.ZoomOverlayOf record read failed: {ex.Message}"))
            ? overlay ?? WeaponScopeSource.NoOverlay
            : null;

    private static WeaponInfo? WeaponInfoOf(string key) =>
        PlayRecordAccess.TryParseFormKey(key, out var form)
        && PlayRecordAccess.TryReadRecords(records => WeaponRecords.Of(records, form), out var info, ex => GD.PushWarning($"PlayerController.WeaponInfoOf record read failed: {ex.Message}"))
            ? info
            : null;

    private WeaponController BuildWeapons()
    {
        _ = UiRecordSources.Current();
        var mods = new RadicleObjectMods(key =>
            PlayRecordAccess.TryReadRecords(records => records.Environment.OmodProperties(key), out var props, ex => GD.PushWarning($"PlayerController.BuildWeapons record read failed: {ex.Message}")) ? props : null);
        var weapons = new WeaponController(PlayerItems.Current, mods: mods) { Performs = kind => kind is not (AttackKind.Throw or AttackKind.Mine) };
        weapons.Attacked += OnWeaponAttack;
        return weapons;
    }

    private static void ToggleDraw(WeaponController weapons)
    {
        if (weapons.IsDrawn) { weapons.Sheathe(); return; }
        if (weapons.Weapon is null) EquipFirstCarried(weapons);
        weapons.Draw();
    }

    private static void EquipFirstCarried(WeaponController weapons)
    {
        if (!GameLoader.HasLoadOrder) return;
        foreach (var (key, state, count) in PlayerItems.Current.Entries)
        {
            if (count > 0 && WeaponInfoOf(key) is { } info && weapons.Equip(key, info, item: state)) return;
        }
    }

    private void OnWeaponAttack(WeaponAttack attack)
    {
        WeaponAnimationTriggered?.Invoke(PlayerWeaponAnimEvent.Fire);
        if (attack.Kind == AttackKind.Swing) _powerArmor()?.Drain(PowerArmorDrainKind.MeleeAttack);
        var rig = _rig();
        var cam = rig.Camera.GlobalTransform;
        if (attack.Recoil is { } recoil) rig.Kick(recoil.PitchKickRadians(Random.Shared.NextDouble(), rig.IsAiming));
        var range = attack.Kind == AttackKind.Swing ? SwingRangeMeters(attack.Reach) : attack.MaxRange / WorldScale.Fo4UnitsPerMeter;
        if (attack.Kind is AttackKind.Throw or AttackKind.Mine || range <= 0f) return;
        var from = attack.Kind == AttackKind.Swing ? _owner.GlobalPosition + Vector3.Up * _eyeHeight() : cam.Origin;
        var query = PhysicsRayQueryParameters3D.Create(from, from - cam.Basis.Z * range);
        query.Exclude = new Godot.Collections.Array<Rid> { _owner.GetRid() };
        query.CollisionMask = PhysicsLayers.FlightMask | PhysicsLayers.Bit(PhysicsLayers.CombatActor);
        var hit = _owner.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0 || FindCombat(hit["collider"].As<Node>()) is not { } target) return;
        var landed = false;
        for (var i = 0; i < attack.Pellets; i++) landed |= target.Damage((float)attack.TotalDamage, ActorRegistry.Player, attack.WeaponKey);
        if (!landed) return;
        CritMeter.RecordHit(attack.TotalDamage);
        PlayerController.HitLanded?.Invoke();
    }

    private static float SwingRangeMeters(double reach)
    {
        var distance = PlayRecordAccess.TryReadRecords(WeaponRecords.CombatDistance, out var value, ex => GD.PushWarning($"PlayerController.SwingRangeMeters record read failed: {ex.Message}")) ? value : 0.0;
        return (float)(WeaponReach.Meters(reach, distance, WorldScale.Fo4UnitsPerMeter) ?? MeleeRangeMeters);
    }

    private static ActorCombat? FindCombat(Node? node)
    {
        for (; node != null; node = node.GetParent())
            if (node is Node3D n3 && ActorCombat.Of(n3) is { } combat) return combat;
        return null;
    }
}
