using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.UI;
using System;

namespace OpenCommonwealth.UI.Vats;

public static class VatsLauncher
{
    public static bool Start(VatsPlayer player, Camera3D camera, Node3D? initial, Action<VatsOutcome> finished, Func<double>? roll = null, Action<Node3D>? focused = null)
    {
        var ui = GameUI.Current;
        var sources = UiRecordSources.Current();
        if (ui is null || !GodotObject.IsInstanceValid(ui) || sources is null || !PlayRecordAccess.HasRecords
            || !GodotObject.IsInstanceValid(player.Body) || !GodotObject.IsInstanceValid(camera)) return false;
        VatsMenuModel model;
        IBodyPartSource bodyParts;
        VatsScene scene;
        Node3D? focusedTarget;
        VatsPlaybackSettings playbackSettings;
        VatsSneakSettings sneakSettings;
        try
        {
            bodyParts = PlayRecordAccess.CreateBodyPartSource();
            VatsChanceSettings settings;
            using (new RecordReadScope())
            {
                settings = VatsChanceSettings.Read(sources.Records);
                sneakSettings = VatsSneakSettings.Read(sources.Records);
                var perks = new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty,
                    new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => sources.Records));
                var basePlayback = VatsPlaybackSettings.Read(sources.Records);
                var critSettings = CriticalHitService.Read(sources.Records);
                if (critSettings.IsValid)
                    basePlayback = basePlayback.Mastered(basePlayback.CriticalDamageMultiplier, basePlayback.BonusCriticalDamage, critSettings.MaxBanked, critSettings.MeterMax);
                playbackSettings = VatsPlaybackSettings.WithPerks(basePlayback, perks);
            }
            if (double.IsFinite(playbackSettings.CriticalThreshold) && playbackSettings.CriticalThreshold > 0.0)
                player.CritMeter.Reconfigure(playbackSettings.CriticalThreshold, playbackSettings.MaxBankedCrits);
            else
                GD.PushWarning("[VATS] critical settings invalid: keeping existing crit meter");
            scene = new VatsScene(player, camera, initial, sneakSettings);
            var host = new VatsHost(scene, bodyParts, settings);
            model = new VatsMenuModel(host);
            if (VatsTargetPicker.Resolve(model, scene.Target) is not { } target) return false;
            focusedTarget = target;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            GD.PrintErr($"[VATS] not opened: {e.Message}");
            return false;
        }
        var sink = new VatsShotSink(player, bodyParts, playbackSettings, sneakSettings);
        model.CriticalRequested += sink.ArmCritical;
        var timeScale = new VatsTimeScale(() => Engine.TimeScale, value => Engine.TimeScale = value);
        model.SlowTimeRequested += slow => { if (slow) timeScale.Apply(playbackSettings); else timeScale.Restore(); };
        model.Closed += _ => timeScale.Restore();
        var run = new VatsPlaybackRun(model, sink, roll ?? (() => Random.Shared.NextDouble()), playbackSettings.ShotIntervalSeconds);
        var menu = new VatsMenu(model) { PlaybackTick = run.Tick };
        menu.Finished += finished;
        focused?.Invoke(focusedTarget);
        if (focused is not null)
            VatsTargetPicker.Follow(model, scene.Target, focused);
        if (!ui.OpenMenu(menu))
        {
            timeScale.Restore();
            menu.Finished -= finished;
            model.CriticalRequested -= sink.ArmCritical;
            menu.QueueFree();
            return false;
        }
        VatsHudFeed.Attach(model, ui.Hud.State.Instruments);
        return true;
    }
}

public sealed class VatsShotSink : IVatsShotSink
{
    private readonly VatsPlayer _player;
    private readonly IBodyPartSource? _bodyParts;
    private readonly VatsPlaybackSettings _playbackSettings;
    private readonly VatsSneakSettings _sneakSettings;
    private bool _critArmed;
    private bool _warnedUnread;

    public VatsShotSink(VatsPlayer player, IBodyPartSource? bodyParts = null, VatsPlaybackSettings? playbackSettings = null, VatsSneakSettings? sneakSettings = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        _player = player;
        _bodyParts = bodyParts;
        _playbackSettings = playbackSettings ?? VatsPlaybackSettings.Defaults;
        _sneakSettings = sneakSettings ?? new VatsSneakSettings();
    }

    public bool CriticalArmed => _critArmed && _player.CritMeter.HasCrit;

    public void ArmCritical() => _critArmed = true;

    public bool CanTarget(string targetId) => CombatOf(targetId) is { } combat && !combat.State.IsDead;

    public bool TryConsumeRound() => _player.Weapons().TryConsumeRound();

    public void SpendActionPoints(int cost) => _player.SpendActionPoints(cost);

    public void ApplyDamage(string targetId, string partId)
    {
        var weapons = _player.Weapons();
        if (CombatOf(targetId) is not { } combat || weapons.Weapon is not { } weapon) return;
        var part = PartOf(targetId, partId);
        var weaponKey = weapons.WeaponKey;
        var sourced = CriticalFactsOf(weaponKey);
        if (sourced is null)
        {
            WarnUnreadOnce();
            ApplyNormalDamage(combat, weapon, weaponKey, part, targetId);
            return;
        }
        var facts = sourced;
        var critBeforeShot = _player.CritMeter.Capture();
        var critical = _critArmed && _player.CritMeter.TrySpendCrit();
        _critArmed = false;
        var combinedCritDamageMultiplier = facts.Settings.CritDamageMultiplier * _playbackSettings.CriticalDamageMultiplier;
        var damageSettings = facts.Settings with { CritDamageMultiplier = double.IsFinite(combinedCritDamageMultiplier) && combinedCritDamageMultiplier >= 1.0 ? combinedCritDamageMultiplier : facts.Settings.CritDamageMultiplier };
        var breakdown = VatsDamageCalculator.Compute(weapon.BaseDamage + weapon.AmmoDamage, part, damageSettings, facts.Weapon, ShotModifiers(weapon, critical));
        var damage = (float)breakdown.FinalDamage;
        var landed = false;
        var wasAlive = !combat.State.IsDead;
        var spec = new ActorDamageSpec(weapon.StaggerMagnitude, HitDirectionOf(targetId), StruckPart: part, Limb: LimbHitFor(part));
        for (var i = 0; i < weapon.Pellets; i++) landed |= combat.Damage(damage, ActorRegistry.Player, weaponKey, spec);
        if (landed)
            _player.CritMeter.RecordHitCharge(CriticalHitService.ChargeForHit(facts.Settings, facts.Luck, facts.Weapon, breakdown.PartDamage));
        else if (critical) _player.CritMeter.Restore(critBeforeShot);
        SeverIfFatal(combat, part, targetId, wasAlive);
    }

    private VatsShotModifiers ShotModifiers(WeaponInfo weapon, bool critical)
    {
        var modifiers = new VatsShotModifiers(IsCritical: critical, BonusCriticalDamage: _playbackSettings.BonusCriticalDamage);
        if (_player.Body is not PlayerController { PlayerSneaking: true }) return modifiers;
        var sneak = _sneakSettings.SneakMultiplier(weapon.Kind == WeaponKind.Ranged);
        return double.IsFinite(sneak) && sneak > 1.0 ? modifiers with { IsSneakAttack = true, SneakMultiplier = sneak } : modifiers;
    }

    private void WarnUnreadOnce()
    {
        if (_warnedUnread) return;
        _warnedUnread = true;
        GD.PushWarning("[VATS] critical settings unread: applying normal damage without critical bonuses");
    }

    private void ApplyNormalDamage(ActorCombat combat, WeaponInfo weapon, string? weaponKey, VatsBodyPart? part, string targetId)
    {
        var breakdown = VatsDamageCalculator.Compute(weapon.BaseDamage + weapon.AmmoDamage, part, ShotModifiers(weapon, critical: false) with { CriticalMultiplier = 1.0 });
        var damage = (float)breakdown.FinalDamage;
        var wasAlive = !combat.State.IsDead;
        var spec = new ActorDamageSpec(weapon.StaggerMagnitude, HitDirectionOf(targetId), StruckPart: part, Limb: LimbHitFor(part));
        for (var i = 0; i < weapon.Pellets; i++) combat.Damage(damage, ActorRegistry.Player, weaponKey, spec);
        SeverIfFatal(combat, part, targetId, wasAlive);
    }

    private Vector3? HitDirectionOf(string targetId) =>
        ActorRegistry.Find(targetId) is { } aimed && GodotObject.IsInstanceValid(aimed.Node) && GodotObject.IsInstanceValid(_player.Body)
            ? (aimed.Node.GlobalPosition - _player.Body.GlobalPosition).Normalized()
            : null;

    internal static LimbHit? LimbHitFor(VatsBodyPart? part)
    {
        var limbPart = part is { } targeted ? MapPart(targeted.PartType) : null;
        if (limbPart is not { } hitPart) return null;
        var alreadyMultiplied = VatsDamageCalculator.EffectivePartMultiplier(part!.DamageMult) != 1.0;
        return new LimbHit(hitPart, alreadyMultiplied);
    }

    private static void SeverIfFatal(ActorCombat combat, VatsBodyPart? part, string targetId, bool wasAlive)
    {
        if (!wasAlive || !combat.State.IsDead || part is not { Severable: true, GeometrySegmentIndex: { } segment }) return;
        if (ActorRegistry.Find(targetId) is { } actor && GodotObject.IsInstanceValid(actor.Node))
            NifSkinSegments.Sever(actor.Node, segment);
    }

    private VatsBodyPart? PartOf(string targetId, string partId)
    {
        if (_bodyParts is null || ActorRegistry.Find(targetId) is not { } actor || !GodotObject.IsInstanceValid(actor.Node)) return null;
        try { return VatsBodyParts.PartById(VatsBodyParts.Targetable(_bodyParts, NpcPuppetMeta.BaseKeyOf(actor.Node)), partId); }
        catch (Exception e)
        {
            GD.PrintErr($"[VATS] body part {partId} unread for {targetId}, the shot lands without its part multiplier: {e.Message}");
            return null;
        }
    }

    private sealed record CriticalFacts(CriticalHitSettings Settings, WeaponCriticalFacts Weapon, double Luck);

    private static CriticalFacts? CriticalFactsOf(string? weaponKey)
    {
        if (string.IsNullOrWhiteSpace(weaponKey)) return null;
        if (!PlayRecordAccess.TryReadRecords(
                records =>
                {
                    var reader = new RadicleRecordReader(records);
                    var settings = CriticalHitService.Read(reader);
                    var weapon = CriticalHitService.WeaponOf(reader, weaponKey);
                    return (Settings: settings, Weapon: weapon, Luck: ActorValues.PlayerLuck(records));
                },
                out var facts,
                ex => GD.PushWarning($"[VATS] critical settings unread: {ex.Message}")))
            return null;
        return facts.Settings.IsValid && facts.Weapon.IsValid
            ? new CriticalFacts(facts.Settings, facts.Weapon, facts.Luck)
            : null;
    }

    private static ActorCombat? CombatOf(string targetId) =>
        ActorRegistry.Find(targetId) is { } actor && GodotObject.IsInstanceValid(actor.Node) ? ActorCombat.Of(actor.Node) : null;

    internal static OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart? MapPart(byte rawPartType) =>
        OpenCommonwealth.Services.Papyrus.Actors.RadicleActorBodyPartSource.MapPart((Radicle.Interop.Native.BodyPartType)rawPartType);
}
