using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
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
using System.Collections.Generic;
using System.Linq;
using PlayerControlLock = OpenCommonwealth.Services.Interaction.PlayerControlLock;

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
        double? reloadTimeout;
        double? minimumAttack;
        VatsBurstSettings burstSettings;
        VatsPlayerDamage playerDamage;
        bool hasAwareness;
        try
        {
            bodyParts = PlayRecordAccess.CreateBodyPartSource();
            VatsChanceSettings? settings;
            VatsWeaponAccuracySettings accuracySettings;
            using (new RecordReadScope())
            {
                settings = VatsChanceSettings.Read(sources.Records, EngineDefaultSettings.Number, missing => GD.PushWarning($"[VATS] hit chance settings unread: {missing}"));
                accuracySettings = VatsWeaponAccuracySettings.Read(sources.Records, EngineDefaultSettings.Number);
                sneakSettings = VatsSneakSettings.Read(sources.Records);
                reloadCost = VatsMagazine.ReadReloadActionPoints(sources.Records, EngineDefaultSettings.Number);
                reloadTimeout = GmstSettings.FloatOrNull(sources.Records, "fVATSSafetyMaxReloadTime");
                playerDamage = VatsPlayerDamage.Read(sources.Records, EngineDefaultSettings.Number);
                hasAwareness = VatsAwareness.HasPerk(sources.Records, perk => PlayerPerks.Current.RankOf(perk));
                var perks = new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty,
                    new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => sources.Records, keywords: () => EngineLiveState.Store.Keywords));
                var basePlayback = VatsPlaybackSettings.ReadWithDefaults(sources.Records, EngineDefaultSettings.Number);
                critSettings = CriticalHitService.Read(sources.Records, EngineDefaultSettings.Number);
                if (critSettings.IsValid)
                    basePlayback = basePlayback.Mastered(basePlayback.CriticalDamageMultiplier, basePlayback.BonusCriticalDamage, critSettings.MaxBanked, critSettings.MeterMax);
                playbackSettings = VatsPlaybackSettings.WithPerks(basePlayback, perks);
            }
            // Refuse before touching the live meter: a lower bank limit would discard banked criticals.
            if (settings is null) return false;
            if (critSettings.IsValid)
                player.CritMeter.Reconfigure(playbackSettings.CriticalThreshold, playbackSettings.MaxBankedCrits);
            else
                GD.PushWarning("[VATS] critical settings invalid: keeping existing crit meter");
            if (!Fo4IniService.Instance.TryLoadLayered(Fo4IniPaths.DefaultDirectory(), out var ini))
                GD.PushWarning("[VATS] an INI file could not be read: burst and playback settings use the other layers and engine defaults");
            burstSettings = VatsBurstSettings.Read(ini, EngineDefaultSettings.Number);
            minimumAttack = VatsIniSettings.Number(ini, EngineDefaultSettings.Number, "fVATSAttackTimeSecMin");
            scene = new VatsScene(player, camera, initial, sneakSettings, reloadCost) { AccuracySettings = accuracySettings, BurstSettings = burstSettings, HasAwareness = hasAwareness };
            var host = new VatsHost(
                scene,
                bodyParts,
                settings,
                hitChancePerk: (partType, chance) => ApplyRangedHitChancePerks(player.Weapons(), partType, chance),
                meleeMaxDistance: baseDistance => player.Weapons().Perks?.VatsMeleeMaxDistance("Player", baseDistance) ?? baseDistance);
            model = new VatsMenuModel(host);
            if (VatsTargetPicker.Resolve(model, scene.Target) is not { } target) return false;
            focusedTarget = target;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            GD.PrintErr($"[VATS] not opened: {e.Message}");
            return false;
        }
        var sink = new VatsShotSink(player, bodyParts, playbackSettings, sneakSettings, reloadCost) { BurstSettings = burstSettings };
        model.CriticalRequested += sink.ArmCritical;
        var net = NetSessionController.Active;
        var isNetworked = net is { IsNetworked: true };
        var activeVatsMode = net?.ActiveVatsMode ?? VatsMode.SlowMotion;
        var isRealTimeMp = isNetworked && activeVatsMode == VatsMode.RealTime;
        var localPid = net?.LocalPlayerIdOrPrimary ?? PlayerId.Primary;
        if (isNetworked && net is not null)
        {
            net.VatsAuthority.EnterVats(localPid, null);
        }

        var timeScale = new VatsTimeScale(
            () => Engine.TimeScale,
            value =>
            {
                bool allowSlow = OpenCommonwealth.Net.Session.MultiplayerPausePolicy.ShouldAllowGlobalTimeScaleChange(
                    isNetworked,
                    activeVatsMode,
                    consensusSlowMoActive: isNetworked && activeVatsMode == VatsMode.ConsensusSlowMotion && IsConsensusVatsReady(net));
                if (allowSlow || Math.Abs(value - 1.0) < 1e-6)
                {
                    Engine.TimeScale = value;
                }
            });
        model.SlowTimeRequested += slow =>
        {
            if (!slow)
            {
                timeScale.Restore();
                if (model.Phase != VatsPhase.Playback) PlayerHealth.VatsDamageTaken = 1;
                return;
            }
            timeScale.Apply(playbackSettings);
            PlayerHealth.VatsDamageTaken = playerDamage.Menu;
        };
        model.Closed += _ =>
        {
            if (isNetworked && net is not null) net.VatsAuthority.ExitVats(localPid);
            timeScale.Restore();
            PlayerHealth.VatsDamageTaken = 1;
            PlayImageSpaceHost.SyncVatsTargeting(false);
        };
        var queuedRoll = VatsPlaybackPacer.RollAtQueue(model, roll ?? (() => Random.Shared.NextDouble()));
        var run = new VatsPlaybackRun(model, sink, queuedRoll, VatsPlaybackPacer.Interval);
        // In Real-Time multiplayer VATS, skip the cinematic shot camera lock so the player stays mobile.
        var shotCamera = !isRealTimeMp && ReadCameraData(sources.Records, minimumAttack) is { } cameraData
            ? new VatsShotCamera(model, sink, player, camera, bodyParts, sources.Records, queuedRoll, cameraData)
            : null;
        model.Accepted += _ => { if (shotCamera is not null) shotCamera.Queued = model.Snapshot; };
        model.Closed += _ => shotCamera?.Restore();
        var pacer = new VatsPlaybackPacer(model, sink, run.Tick, reloadTimeout, minimumAttack, shotCamera, timeScale);
        string? queuedWeapon = null;
        model.Accepted += _ => queuedWeapon = player.Weapons().WeaponKey;
        var menu = new VatsMenu(model)
        {
            SlowsWorld = !isRealTimeMp && VatsTimeScale.Resolve(playbackSettings) > 0.0,
            PlaybackTick = delta =>
            {
                if (PlayerHealth.Current is { Health: <= 0 } || PlayerControlLock.Current.VatsDisabled)
                {
                    model.Cancel();
                    return;
                }
                if (isRealTimeMp && model.Focus?.Id is { Length: > 0 } lockedId)
                {
                    var lockedNode = scene.Target(lockedId);
                    bool alive = lockedNode is not null && GodotObject.IsInstanceValid(lockedNode);
                    double dist = alive ? player.Body.GlobalPosition.DistanceTo(lockedNode!.GlobalPosition) : double.PositiveInfinity;
                    double maxRange = player.Weapons().Weapon is { MaxRange: > 0 } w ? w.MaxRange : 120.0;
                    if (OpenCommonwealth.Net.Session.MultiplayerVatsAuthority.ShouldAutoUnlockTarget(alive, hasLineOfSight: true, dist, maxRange))
                    {
                        model.Cancel();
                        return;
                    }
                }
                if (model.Phase == VatsPhase.Playback && !string.Equals(player.Weapons().WeaponKey, queuedWeapon, StringComparison.OrdinalIgnoreCase))
                    model.Handle(VatsCommand.Return);
                pacer.Tick(delta);
            },
        };
        model.Accepted += _ => { timeScale.Restore(); PlayerHealth.VatsDamageTaken = playerDamage.Playback; ui.GetTree().Paused = false; PlayImageSpaceHost.SyncVatsTargeting(false); };
        model.AudioCue += cue =>
        {
            if (cue == "enter") PlayImageSpaceHost.SyncVatsTargeting(true);
            else if (cue == "exit") PlayImageSpaceHost.SyncVatsTargeting(false);
            if (!GodotObject.IsInstanceValid(ui)) return;
            if (cue == "enter") MenuSounds.PlayEditorId(ui, "UIVATSEnter");
            else if (cue == "exit") MenuSounds.PlayEditorId(ui, "UIVATSExitSD");
        };
        menu.Finished += finished;
        focused?.Invoke(focusedTarget);
        if (focused is not null)
            VatsTargetPicker.Follow(model, scene.Target, focused);
        if (!ui.OpenMenu(menu))
        {
            timeScale.Restore();
            PlayerHealth.VatsDamageTaken = 1;
            menu.Finished -= finished;
            model.CriticalRequested -= sink.ArmCritical;
            menu.QueueFree();
            return false;
        }
        VatsHudFeed.Attach(model, ui.Hud.State.Instruments);
        return true;
    }

    private static bool IsConsensusVatsReady(NetSessionController? net)
    {
        if (net?.Server is not { } server) return false;
        var sessions = server.GetConnectedSessions();
        if (sessions.Count == 0) return false;
        var cluster = new List<(PlayerId Player, string? CellKey)>(sessions.Count);
        for (int i = 0; i < sessions.Count; i++)
        {
            cluster.Add((sessions[i].Player, sessions[i].InteriorCellKey));
        }
        return net.VatsAuthority.IsConsensusSlowMoActive(cluster, net.ActiveVatsMode);
    }

    private static VatsCameraData? ReadCameraData(IRecordReader records, double? minimumAttack)
    {
        try
        {
            using var scope = new RecordReadScope();
            var data = VatsCameraData.Read(records, minimumAttack);
            if (data is null) GD.PushWarning("[VATS] no shot camera: its game settings are unread");
            return data;
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            GD.PushWarning($"[VATS] no shot camera: {e.Message}");
            return null;
        }
    }

    private static double ApplyRangedHitChancePerks(WeaponController weapons, byte partType, double chance)
    {
        var perks = weapons.Perks;
        if (perks is null) return chance;
        var adjusted = VatsChance.IsHeadPart(partType) ? perks.VatsHeadChance("Player", chance) : chance;
        adjusted = perks.VatsChance("Player", adjusted);
        return perks.VatsConcentratedFireHitChance("Player", adjusted);
    }
}

public sealed class VatsShotSink : IVatsShotSink, IVatsPlaybackActor
{
    private readonly VatsPlayer _player;
    private readonly IBodyPartSource? _bodyParts;
    private readonly VatsPlaybackSettings _playbackSettings;
    private readonly VatsSneakSettings _sneakSettings;
    private readonly int? _reloadCost;
    private bool _critArmed;
    private bool _warnedUnread;
    private readonly List<string> _seenTargets = [];
    private string? _lastShotKey;
    private int _consecutiveSamePart;

    public VatsShotSink(VatsPlayer player, IBodyPartSource? bodyParts = null, VatsPlaybackSettings? playbackSettings = null, VatsSneakSettings? sneakSettings = null, int? reloadCost = null)
    {
        _reloadCost = reloadCost;
        ArgumentNullException.ThrowIfNull(player);
        _player = player;
        _bodyParts = bodyParts;
        _playbackSettings = playbackSettings ?? VatsPlaybackSettings.Defaults;
        _sneakSettings = sneakSettings ?? new VatsSneakSettings();
    }

    public VatsBurstSettings BurstSettings { get; init; } = new();

    public bool CriticalArmed => _critArmed && _player.CritMeter.HasCrit;

    public int RoundsPerAction => _player.Weapons().Weapon is { } weapon ? BurstSettings.Rounds(weapon) : 1;

    public double ActionSeconds
    {
        get
        {
            if (_player.Weapons().Weapon is not { } weapon) return 0;
            var seconds = weapon.Scaled(weapon.Kind == WeaponKind.Melee ? weapon.AttackSeconds : weapon.FireSeconds) * RoundsPerAction;
            return double.IsFinite(seconds) && seconds > 0 ? seconds : 0;
        }
    }

    public void Present(string targetId)
    {
        if (_player.Body is not PlayerController player) return;
        if (ActorRegistry.Find(targetId) is { } actor && GodotObject.IsInstanceValid(actor.Node)) player.FaceToward(actor.Node.GlobalPosition);
    }

    public void ArmCritical() => _critArmed = true;

    public bool CanTarget(string targetId) =>
        CombatOf(targetId) is { } combat && !combat.State.IsDead;

    public bool TryConsumeRound()
    {
        var weapons = _player.Weapons();
        if (!weapons.TryConsumeVatsAttack())
        {
            if (_reloadCost is not { } cost || !weapons.TryRefillClip() || !weapons.TryConsumeVatsAttack()) return false;
            SpendActionPoints(VatsScene.ReloadApCost(weapons, cost));
        }
        return true;
    }

    public void OnShotResolved(string targetId, string partId, bool hit)
    {
        var shotKey = targetId + "|" + partId;
        if (string.Equals(_lastShotKey, shotKey, StringComparison.OrdinalIgnoreCase))
            _consecutiveSamePart++;
        else
        {
            _lastShotKey = shotKey;
            _consecutiveSamePart = 1;
        }
        if (!_seenTargets.Exists(t => string.Equals(t, targetId, StringComparison.OrdinalIgnoreCase)))
            _seenTargets.Add(targetId);
        Vector3? targetPoint = null;
        if (hit && CombatOf(targetId) is { } combat && combat.GetParent() is Node3D puppet && GodotObject.IsInstanceValid(puppet))
        {
            var part = PartOf(targetId, partId);
            targetPoint = (part?.Node is { } bone ? ActorHitPart.BonePosition(puppet, bone) : null)
                ?? puppet.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
        }
        (_player.Body as PlayerController)?.PresentVatsShot(targetPoint);
    }

    private int TargetOrderIndex(string targetId)
    {
        var idx = _seenTargets.FindIndex(t => string.Equals(t, targetId, StringComparison.OrdinalIgnoreCase));
        return idx >= 0 ? idx : _seenTargets.Count;
    }

    public void SpendActionPoints(int cost)
    {
        if (!PlayerHealth.GodMode && cost > 0)
            _player.SpendActionPoints(cost);
    }

    public bool NeedsReload => _reloadCost is not null
        && _player.Weapons() is { Weapon: { Kind: WeaponKind.Ranged, CanReload: true }, Clip: <= 0, Reserve: > 0,
            State: WeaponState.Ready or WeaponState.Attacking or WeaponState.Drawing or WeaponState.Reloading };

    public bool Reloading => _player.Weapons().State == WeaponState.Reloading;

    public bool StartReload()
    {
        var weapons = _player.Weapons();
        if (_reloadCost is not { } cost || !weapons.Reload()) return false;
        SpendActionPoints(VatsScene.ReloadApCost(weapons, cost));
        if (Reloading) (_player.Body as PlayerController)?.PresentVatsShot();
        return true;
    }

    public void AdvanceWeapon(double seconds) => _player.Weapons().Update(seconds);

    public double AttackSeconds => _player.Weapons().Weapon is { } weapon
        ? weapon.Scaled(weapon.Kind == WeaponKind.Melee ? weapon.AttackSeconds : weapon.FireSeconds)
        : 0;

    public void ApplyDamage(string targetId, string partId) => ApplyDamage(targetId, partId, 1);

    public void ApplyDamage(string targetId, string partId, int rounds)
    {
        var weapons = _player.Weapons();
        if (CombatOf(targetId) is not { } combat || weapons.Weapon is not { } weapon) return;
        var part = PartOf(targetId, partId);
        var puppet = combat.GetParent() as Node3D;
        var impact = puppet is not null && part?.Node is { } bone ? ActorHitPart.BonePosition(puppet, bone) ?? puppet.GlobalPosition : puppet?.GlobalPosition;
        var weaponKey = weapons.WeaponKey;
        var sourced = CriticalFactsOf(weaponKey);
        var hits = Math.Max(1, weapons.VatsHits);
        if (sourced is null)
        {
            WarnUnreadOnce();
            ApplyNormalDamage(combat, weapon, weaponKey, part, targetId, rounds);
            if (impact is { } point) ExplodeHits(point, hits * rounds);
            return;
        }
        var facts = sourced;
        var weaponCrit = WeaponCriticalFacts.From(weapon);
        var effectiveFacts = facts with { Weapon = weaponCrit };
        var critBeforeShot = _player.CritMeter.Capture();
        var critical = _critArmed && _player.CritMeter.TrySpendCrit();
        if (!critical && weapons.Perks is { } gfPerks)
        {
            var gunFuThreshold = gfPerks.VatsGunFuCritsThreshold("Player", 0, targetId);
            if (gunFuThreshold > 0 && TargetOrderIndex(targetId) + 1 >= gunFuThreshold)
                critical = true;
        }
        _critArmed = false;
        var (struck, perk) = PerkedAt(weapons, weapon, combat, targetId);
        var ballistic = struck.BaseDamage + struck.AmmoDamage;
        var breakdown = Breakdown(combat, weapons, weapon, struck, perk, part, targetId, critical, effectiveFacts);
        var damage = (float)(breakdown.FinalDamage / hits);
        var wasAlive = !combat.State.IsDead;
        var landed = false;
        var spec = new ActorDamageSpec(weapon.StaggerMagnitude, HitDirectionOf(targetId), StruckPart: part, Limb: LimbHitFor(part))
        {
            Channels = PerHitChannels(ballistic, struck.Typed, hits),
            ProjectileCount = hits,
        };
        for (var i = 0; i < hits * rounds; i++) landed |= combat.Damage(damage, ActorRegistry.Player, weaponKey, spec);
        var killed = wasAlive && combat.State.IsDead;
        if (landed && CriticalHitService.ShouldApplyCriticalEffect(critical, killed, weaponCrit) && ActorRegistry.Player is { } attacker)
            WeaponHitEffectsHost.ApplySpell(attacker.RefKey, weaponCrit.CritEffectKey!, combat, allowDeadTarget: killed);
        if (landed && critical && weapons.Perks is { } critSpellPerks && ActorRegistry.Player is { } critAttacker)
            foreach (var spellForm in critSpellPerks.VatsCriticalHitSpells("Player", targetId))
                WeaponHitEffectsHost.ApplySpell(critAttacker.RefKey, RecordKey.Format(spellForm), combat, allowDeadTarget: killed);
        if (killed && weapons.Perks is { } apPerks && PlayerHealth.Current is { } vitals)
        {
            var restoreChance = apPerks.VatsActionPointRestoreChance("Player", 0.0, targetId);
            if (double.IsFinite(restoreChance) && restoreChance > 0.0 && Random.Shared.NextDouble() < restoreChance)
                vitals.AddActionPoints(vitals.MaxActionPoints);
        }
        var hitCharge = PerkCritCharge(weapons, CriticalHitService.ChargeForHit(effectiveFacts.Settings, effectiveFacts.Luck, weaponCrit, breakdown.PartDamage), targetId);
        _player.CritMeter.SettleShot(critBeforeShot, landed, critical, hitCharge);
        if (landed && ShouldFillCritFromPerk(weapons, targetId))
            _player.CritMeter.RecordHitCharge(_player.CritMeter.Threshold);
        if (impact is { } at) ExplodeHits(at, hits * rounds);
    }

    private VatsDamageBreakdown Breakdown(ActorCombat combat, WeaponController weapons, WeaponInfo weapon, WeaponInfo struck, double perk, VatsBodyPart? part, string targetId, bool critical, CriticalFacts? facts)
    {
        var vatsMult = 1.0;
        if (weapons.Perks is { } vatsPerks)
        {
            vatsMult = vatsPerks.ApplyOr(PerkEntryPointEvaluator.ModVatsTargetDamageMult, "Player", vatsMult, targetId);
            if (_consecutiveSamePart > 1)
                vatsMult = vatsPerks.VatsConcentratedFireDamageMult("Player", vatsMult, targetId);
            vatsMult = vatsPerks.VatsGunFuDamageMult("Player", TargetOrderIndex(targetId), vatsMult, targetId);
        }
        var baseDamage = (struck.BaseDamage + struck.AmmoDamage + struck.TypedDamage) * perk * vatsMult * WeaponHitEffectsHost.DamageMultiplier(combat);
        var modifiers = ShotModifiers(weapons, weapon, critical && facts is not null, combat, targetId);
        if (facts is null) return VatsDamageCalculator.Compute(baseDamage, part, modifiers with { CriticalMultiplier = 1.0 });
        var combined = facts.Settings.CritDamageMultiplier * _playbackSettings.CriticalDamageMultiplier;
        var settings = facts.Settings with { CritDamageMultiplier = double.IsFinite(combined) && combined >= 1.0 ? combined : facts.Settings.CritDamageMultiplier };
        return VatsDamageCalculator.Compute(baseDamage, part, settings, facts.Weapon, modifiers);
    }

    internal bool PredictFatal(string targetId, string partId, bool critical)
    {
        var weapons = _player.Weapons();
        if (CombatOf(targetId) is not { State.Health: { } health } combat || weapons.Weapon is not { } weapon
            || !PairedKillMoveHost.CanDie(combat.State, ActorRegistry.Player)) return false;
        var part = PartOf(targetId, partId);
        var hits = Math.Max(1, weapons.VatsHits);
        var (struck, perk) = PerkedAt(weapons, weapon, combat, targetId);
        var critFacts = CriticalFactsOf(weapons.WeaponKey) is { } sourced ? sourced with { Weapon = WeaponCriticalFacts.From(weapon) } : null;
        var breakdown = Breakdown(combat, weapons, weapon, struck, perk, part, targetId, critical, critFacts);
        var amount = (float)SurvivalDamage.Dealt((float)(breakdown.FinalDamage / hits));
        if (part is not null && LimbHitFor(part)?.AlreadyMultiplied != true)
            amount = ActorCombatPuppet.RagdollService().EffectiveDamage(combat.Identity.NpcKey, part.PartType, amount);
        var profile = ActorResistance.ProfileFor(combat.State, combat.Identity.NpcKey, ActorCombat.ResistanceReader ?? (_ => null));
        if (weapons.ArmorPerk(weapons.WeaponKey, targetId) is { } armorPerk)
            profile = profile with { Ballistic = armorPerk(profile.Ballistic) };
        var channels = PerHitChannels(struck.BaseDamage + struck.AmmoDamage, struck.Typed, hits);
        return DamageResistanceCurve.MitigateChannels(DamageResistanceCurve.Split(amount, channels), profile, ActorResistance.MitigationSettings, hits) * hits >= health;
    }

    private static double PerkCritCharge(WeaponController weapons, double charge, string targetId) =>
        weapons.Perks?.ApplyOr(VatsPerkEntryPoints.ModCriticalCharge, "Player", charge, targetId) ?? charge;

    private static bool ShouldFillCritFromPerk(WeaponController weapons, string targetId)
    {
        var fillChance = weapons.Perks?.ApplyOr(VatsPerkEntryPoints.ModVatsCriticalFillChance, "Player", 0.0, targetId) ?? 0.0;
        return double.IsFinite(fillChance) && fillChance > 0.0 && Random.Shared.NextDouble() < fillChance;
    }

    private VatsShotModifiers ShotModifiers(WeaponController weapons, WeaponInfo weapon, bool critical, ActorCombat combat, string targetId)
    {
        bool sneaking = _player.Body is PlayerController { PlayerSneaking: true };
        bool undetected = sneaking && TargetUndetected(combat);
        var perkSneak = weapons.Perks?.SneakMultiplier("Player", 1.0, targetId) ?? 1.0;
        return ResolveShotModifiers(critical, _playbackSettings.BonusCriticalDamage, sneaking, undetected, weapon.Kind == WeaponKind.Ranged, _sneakSettings, perkSneak,
            weapons.MeleeSettings?.SneakMultiplier(weapon.AnimationType, weapon.Kind == WeaponKind.Ranged));
    }

    public static VatsShotModifiers ResolveShotModifiers(
        bool critical,
        double bonusCriticalDamage,
        bool playerSneaking,
        bool targetUndetected,
        bool isRanged,
        VatsSneakSettings sneakSettings,
        double perkSneakMultiplier = 1.0,
        double? weaponSneakMultiplier = null)
    {
        var modifiers = new VatsShotModifiers(IsCritical: critical, BonusCriticalDamage: bonusCriticalDamage);
        if (!playerSneaking || !targetUndetected) return modifiers;
        var sneak = weaponSneakMultiplier ?? sneakSettings.SneakMultiplier(isRanged);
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

    private void ApplyNormalDamage(ActorCombat combat, WeaponInfo weapon, string? weaponKey, VatsBodyPart? part, string targetId, int rounds)
    {
        var weapons = _player.Weapons();
        var hits = Math.Max(1, weapons.VatsHits);
        var (struck, perk) = PerkedAt(weapons, weapon, combat, targetId);
        var ballistic = struck.BaseDamage + struck.AmmoDamage;
        var breakdown = Breakdown(combat, weapons, weapon, struck, perk, part, targetId, critical: false, facts: null);
        var damage = (float)(breakdown.FinalDamage / hits);
        var spec = new ActorDamageSpec(weapon.StaggerMagnitude, HitDirectionOf(targetId), StruckPart: part, Limb: LimbHitFor(part))
        {
            Channels = PerHitChannels(ballistic, struck.Typed, hits),
            ProjectileCount = hits,
        };
        for (var i = 0; i < hits * rounds; i++) combat.Damage(damage, ActorRegistry.Player, weaponKey, spec);
    }

    private (WeaponInfo Info, double Factor) PerkedAt(WeaponController weapons, WeaponInfo weapon, ActorCombat combat, string targetId) =>
        weapons.PerkedAt(weapon, combat.GetParent() is Node3D target && GodotObject.IsInstanceValid(_player.Body)
            ? _player.Body.GlobalPosition.DistanceTo(target.GlobalPosition) * WorldScale.Fo4UnitsPerMeter
            : null, targetId);

    private static IReadOnlyList<TypedDamageChannel> PerHitChannels(double ballistic, IReadOnlyList<WeaponTypedDamage> typed, int hits) =>
        hits <= 1
            ? WeaponRecords.ChannelsOf(ballistic, typed)
            : WeaponRecords.ChannelsOf(ballistic / hits, typed.Select(entry => entry with { Amount = entry.Amount / hits }).ToArray());

    private static void ExplodeHits(Vector3 at, int hits)
    {
        for (var i = 0; i < hits; i++) WeaponHitEffectsHost.Explode(at);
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

    internal VatsBodyPart? PartOf(string targetId, string partId)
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
                    var luck = CriticalHitService.EffectiveLuck(ActorValues.PlayerLuck(records), PlayerHealth.Current?.Buff(TrackedActorValue.Luck) ?? 0.0);
                    return (Settings: settings, Weapon: weapon, Luck: luck);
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
