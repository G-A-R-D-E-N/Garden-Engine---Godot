using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.Records;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal static class WeaponHitEffectsHost
{
    private static readonly EffectApplier Applier = new();
    private static WeaponController? _weapons;

    public static void Bind(WeaponController weapons)
    {
        _weapons = weapons;
        ActorCombat.Hit -= OnHit;
        ActorCombat.Hit += OnHit;
    }

    public static void Tick(double seconds) => Applier.Tick(seconds);

    public static void Clear() => Applier.Clear();

    public static WeaponAttack Scaled(WeaponAttack attack, ActorCombat target) => attack.Multiplied(DamageMultiplier(target));

    public static double DamageMultiplier(ActorCombat target)
    {
        if (_weapons?.Weapon is not { Links.Enchantments.Count: > 0 } weapon) return 1;
        var puppet = target.GetParent() as Node3D;
        var victim = new HitSubject(
            target.State.Health is { } health && target.State.MaxHealth is { } max && max > 0 ? health / max : null,
            () => puppet is null ? null : FurnitureClipSource.ActorKeywords(puppet));
        var wielder = new HitSubject(PlayerHealth.Current is { MaxHealth: > 0 } vitals ? vitals.Health / vitals.MaxHealth : null, () => null);
        var multiplier = 1.0;
        Read("damage perks", records => multiplier = WeaponHitEffects.DamageMultiplier(new RadicleRecordReader(records), weapon, wielder, victim));
        return double.IsFinite(multiplier) && multiplier >= 0 ? multiplier : 1;
    }

    public static void Explode(Vector3 at)
    {
        if (_weapons is not { Weapon: { ProjectileKey: { } projectile } held, Unmodded: { } unmodded } || projectile == unmodded.ProjectileKey
            || PlayerCombatActions.Projectiles is not { } host || ActorRegistry.Player is not { } player) return;
        string? explosion = null;
        Read("impact explosion", records => explosion = WeaponHitEffects.ImpactExplosion(new RadicleRecordReader(records), projectile));
        if (explosion is null) return;
        for (var i = 0; i < held.Pellets; i++) host.Explode(explosion, player.RefKey, at);
    }

    private static void OnHit(ActorCombat combat, ActorIdentity? source, string? weapon, ActorBodyPart? part, float? mitigated, bool alreadyMultiplied)
    {
        if (source?.Kind != ActorKind.Player || weapon is null || weapon != _weapons?.WeaponKey
            || _weapons.Weapon is not { Links.Enchantments.Count: > 0 } held) return;
        var target = new ActorStateTarget(combat.State, amount => combat.State.Damage(amount, source.RefKey, null, true), () => GodotObject.IsInstanceValid(combat));
        var profile = ActorResistance.ProfileFor(combat.State, combat.Identity.NpcKey, ActorCombat.ResistanceReader ?? (_ => null));
        Read("on-hit effect", records => WeaponHitEffects.ApplyOnHit(Applier, target, new RadicleRecordReader(records), held.Links.Enchantments,
            (type, amount) => DamageResistanceCurve.Mitigate(amount, type, profile, ActorResistance.MitigationSettings)));
    }

    private static void Read(string what, Action<RecordSource> read) =>
        PlayRecordAccess.TryReadRecords(read, ex => GD.PushWarning($"[Legendary] {what} unread: {ex.Message}"));
}
