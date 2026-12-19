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
        if (ui is null || !GodotObject.IsInstanceValid(ui) || sources is null || !PlayRecordAccess.HasRecords) return false;
        if (!GodotObject.IsInstanceValid(player.Body) || !GodotObject.IsInstanceValid(camera))
        {
            GD.PushWarning("[VATS] not opened: the player body or camera is no longer valid.");
            return false;
        }
        VatsMenuModel model;
        IBodyPartSource bodyParts;
        VatsScene scene;
        Node3D? focusedTarget;
        VatsPlaybackSettings playbackSettings;
        CriticalHitSettings critSettings;
        VatsSneakSettings sneakSettings;
        int? reloadCost;
        try
        {
            bodyParts = PlayRecordAccess.CreateBodyPartSource();
            VatsChanceSettings? settings;
            using (new RecordReadScope())
            {
                settings = VatsChanceSettings.Read(sources.Records, EngineDefaultSettings.Number, missing => GD.PushWarning($"[VATS] hit chance settings unread: {missing}"));
                sneakSettings = VatsSneakSettings.Read(sources.Records);
                reloadCost = VatsMagazine.ReadReloadActionPoints(sources.Records, EngineDefaultSettings.Number);
                var perks = new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty,
                    new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => sources.Records, keywords: () => EngineLiveState.Store.Keywords));
                var basePlayback = VatsPlaybackSettings.ReadWithDefaults(sources.Records, EngineDefaultSettings.Number);
                critSettings = CriticalHitService.Read(sources.Records, EngineDefaultSettings.Number);
                if (critSettings.IsValid)
                    basePlayback = basePlayback.Mastered(basePlayback.CriticalDamageMultiplier, basePlayback.BonusCriticalDamage, critSettings.MaxBanked, critSettings.MeterMax);
                playbackSettings = VatsPlaybackSettings.WithPerks(basePlayback, perks);
            }
            if (critSettings.IsValid)
                player.CritMeter.Reconfigure(playbackSettings.CriticalThreshold, playbackSettings.MaxBankedCrits);
            else
                GD.PushWarning("[VATS] critical settings invalid: keeping existing crit meter");
            if (settings is null) return false;
            scene = new VatsScene(player, camera, initial, sneakSettings, reloadCost);
            var host = new VatsHost(scene, bodyParts, settings, () => player.Weapons().Perks?.VatsChance("Player", 1.0) ?? 1.0);
            model = new VatsMenuModel(host);
            if (VatsTargetPicker.Resolve(model, scene.Target) is not { } target) return false;
            focusedTarget = target;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            GD.PrintErr($"[VATS] not opened: {e.Message}");
            return false;
        }
        var sink = new VatsShotSink(player, bodyParts, playbackSettings, sneakSettings, reloadCost);
        model.CriticalRequested += sink.ArmCritical;
        var timeScale = new VatsTimeScale(() => Engine.TimeScale, value => Engine.TimeScale = value);
        model.SlowTimeRequested += slow => { if (slow) timeScale.Apply(playbackSettings); else timeScale.Restore(); };
        model.Closed += _ => timeScale.Restore();
        var run = new VatsPlaybackRun(model, sink, roll ?? (() => Random.Shared.NextDouble()), playbackSettings.ShotIntervalSeconds);
        var menu = new VatsMenu(model)
        {
            SlowsWorld = VatsTimeScale.Resolve(playbackSettings) > 0.0,
            PlaybackTick = delta => { if (PlayerHealth.Current is { Health: <= 0 }) model.Cancel(); else run.Tick(delta); },
        };
        model.Accepted += _ => { timeScale.Restore(); ui.GetTree().Paused = true; };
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
    private readonly int? _reloadCost;
    private bool _critArmed;
    private bool _warnedUnread;

    public VatsShotSink(VatsPlayer player, IBodyPartSource? bodyParts = null, VatsPlaybackSettings? playbackSettings = null, VatsSneakSettings? sneakSettings = null, int? reloadCost = null)
    {
        _reloadCost = reloadCost;
        ArgumentNullException.ThrowIfNull(player);
        _player = player;
        _bodyParts = bodyParts;
        _playbackSettings = playbackSettings ?? VatsPlaybackSettings.Defaults;
        _sneakSettings = sneakSettings ?? new VatsSneakSettings();
    }

    public bool CriticalArmed => _critArmed && _player.CritMeter.HasCrit;

    public void ArmCritical() => _critArmed = true;

    public bool CanTarget(string targetId) => CombatOf(targetId) is { } combat && !combat.State.IsDead;

    public bool TryConsumeRound()
    {
        var weapons = _player.Weapons();
        if (!weapons.TryConsumeVatsAttack())
        {
            if (_reloadCost is not { } cost || !weapons.TryRefillClip() || !weapons.TryConsumeVatsAttack()) return false;
            _player.SpendActionPoints(cost);
        }
        (_player.Body as PlayerController)?.PresentVatsShot();
        return true;
    }

    public void SpendActionPoints(int cost) => _player.SpendActionPoints(cost);

    public void ApplyDamage(string targetId, string partId)
    {
        var weapons = _player.Weapons();
        if (CombatOf(targetId) is not { } combat || weapons.Weapon is not { } weapon) return;
        var part = PartOf(targetId, partId);
        var puppet = combat.GetParent() as Node3D;
        var impact = puppet is not null && part?.Node is { } bone ? ActorHitPart.BonePosition(puppet, bone) ?? puppet.GlobalPosition : puppet?.GlobalPosition;
        var weaponKey = weapons.WeaponKey;
        var sourced = CriticalFactsOf(weaponKey);
        if (sourced is null)
        {
            WarnUnreadOnce();
            ApplyNormalDamage(combat, weapon, weaponKey, part, targetId);
            if (impact is { } point) WeaponHitEffectsHost.Explode(point);
            return;
        }
        var facts = sourced;
        var critBeforeShot = _player.CritMeter.Capture();
        var critical = _critArmed && _player.CritMeter.TrySpendCrit();
        _critArmed = false;
        var combinedCritDamageMultiplier = facts.Settings.CritDamageMultiplier * _playbackSettings.CriticalDamageMultiplier;
        var damageSettings = facts.Settings with { CritDamageMultiplier = double.IsFinite(combinedCritDamageMultiplier) && combinedCritDamageMultiplier >= 1.0 ? combinedCritDamageMultiplier : facts.Settings.CritDamageMultiplier };
        var ballistic = weapon.BaseDamage + weapon.AmmoDamage;
        var baseDamage = (ballistic + weapon.TypedDamage) * weapons.PerkDamageFactor(weapon, targetId) * WeaponHitEffectsHost.DamageMultiplier(combat);
        var breakdown = VatsDamageCalculator.Compute(baseDamage, part, damageSettings, facts.Weapon, ShotModifiers(weapons, weapon, critical, combat, targetId));
        var damage = (float)breakdown.FinalDamage;
        var landed = false;
        var wasAlive = !combat.State.IsDead;
        var spec = new ActorDamageSpec(weapon.StaggerMagnitude, HitDirectionOf(targetId), StruckPart: part, Limb: LimbHitFor(part)) { Channels = WeaponRecords.ChannelsOf(ballistic, weapon.Typed) };
        for (var i = 0; i < weapons.VatsHits; i++) landed |= combat.Damage(damage, ActorRegistry.Player, weaponKey, spec);
        _player.CritMeter.SettleShot(critBeforeShot, landed, critical,
            PerkCritCharge(weapons, CriticalHitService.ChargeForHit(facts.Settings, facts.Luck, facts.Weapon, breakdown.PartDamage), targetId));
        SeverIfFatal(combat, part, targetId, wasAlive);
        if (impact is { } at) WeaponHitEffectsHost.Explode(at);
    }

    private static double PerkCritCharge(WeaponController weapons, double charge, string targetId) =>
        weapons.Perks?.ApplyOr(VatsPerkEntryPoints.ModCriticalCharge, "Player", charge, targetId) ?? charge;

    private VatsShotModifiers ShotModifiers(WeaponController weapons, WeaponInfo weapon, bool critical, ActorCombat combat, string targetId)
    {
        bool sneaking = _player.Body is PlayerController { PlayerSneaking: true };
        bool undetected = sneaking && TargetUndetected(combat);
        var perkSneak = weapons.Perks?.SneakMultiplier("Player", 1.0, targetId) ?? 1.0;
        return ResolveShotModifiers(critical, _playbackSettings.BonusCriticalDamage, sneaking, undetected, weapon.Kind == WeaponKind.Ranged, _sneakSettings, perkSneak);
    }

    public static VatsShotModifiers ResolveShotModifiers(
        bool critical,
        double bonusCriticalDamage,
        bool playerSneaking,
        bool targetUndetected,
        bool isRanged,
        VatsSneakSettings sneakSettings,
        double perkSneakMultiplier = 1.0)
    {
        var modifiers = new VatsShotModifiers(IsCritical: critical, BonusCriticalDamage: bonusCriticalDamage);
        if (!playerSneaking || !targetUndetected) return modifiers;
        var sneak = sneakSettings.SneakMultiplier(isRanged);
        var perk = double.IsFinite(perkSneakMultiplier) && perkSneakMultiplier > 0.0 ? perkSneakMultiplier : 1.0;
        var combined = sneak * perk;
        return double.IsFinite(combined) && combined > 1.0 ? modifiers with { IsSneakAttack = true, SneakMultiplier = combined } : modifiers;
    }

    private static bool TargetUndetected(ActorCombat target)
    {
        var node = target.GetParent() as Node3D;
        if (node is null || !GodotObject.IsInstanceValid(node)) return false;
        var perception = node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
        if (perception is null || perception.Seeing || perception.IsAlert) return false;
        var player = ActorRegistry.Player;
        if (player is null) return false;
        return perception.LastKnownSubject is null || !string.Equals(perception.LastKnownSubject, player.RefKey, StringComparison.OrdinalIgnoreCase);
    }

    private void WarnUnreadOnce()
    {
        if (_warnedUnread) return;
        _warnedUnread = true;
        GD.PushWarning("[VATS] critical settings unread: applying normal damage without critical bonuses");
    }

    private void ApplyNormalDamage(ActorCombat combat, WeaponInfo weapon, string? weaponKey, VatsBodyPart? part, string targetId)
    {
        var weapons = _player.Weapons();
        var ballistic = weapon.BaseDamage + weapon.AmmoDamage;
        var breakdown = VatsDamageCalculator.Compute((ballistic + weapon.TypedDamage) * weapons.PerkDamageFactor(weapon, targetId) * WeaponHitEffectsHost.DamageMultiplier(combat), part, ShotModifiers(weapons, weapon, critical: false, combat, targetId) with { CriticalMultiplier = 1.0 });
        var damage = (float)breakdown.FinalDamage;
        var wasAlive = !combat.State.IsDead;
        var spec = new ActorDamageSpec(weapon.StaggerMagnitude, HitDirectionOf(targetId), StruckPart: part, Limb: LimbHitFor(part)) { Channels = WeaponRecords.ChannelsOf(ballistic, weapon.Typed) };
        for (var i = 0; i < weapons.VatsHits; i++) combat.Damage(damage, ActorRegistry.Player, weaponKey, spec);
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
                    var settings = CriticalHitService.Read(reader, EngineDefaultSettings.Number);
                    var weapon = CriticalHitService.WeaponOf(reader, weaponKey);
                    var luck = ActorValues.PlayerLuck(records) + (PlayerHealth.Current?.Buff(TrackedActorValue.Luck) ?? 0.0);
                    return (Settings: settings, Weapon: weapon, Luck: Math.Max(0.0, double.IsFinite(luck) ? luck : 0.0));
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
