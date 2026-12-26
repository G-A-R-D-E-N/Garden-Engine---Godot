using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal sealed class PapyrusTrapHost(PapyrusRuntime runtime) : ITrapNativeHost
{
    public string? ResolveAlias(string questKey, int aliasId) => runtime.Session?.ResolveQuestAlias?.Invoke(questKey, aliasId);

    public void Warn(string message) => PapyrusBinderLog.Warn(message);

    public void TrapHit(string victimKey, TrapHit hit)
    {
        var direction = ToGodot(hit.Velocity).Normalized();
        var push = direction * (float)Math.Max(0, hit.Pushback);
        var stagger = (int)hit.Stagger;
        var source = hit.TrapKey is { Length: > 0 } key ? ActorRegistry.Find(key) : null;
        var damageSource = DamageSource.Other;
        if (runtime.IsPlayerReference(victimKey))
        {
            if (ActorRegistry.Player is not { } identity || identity.Node is not PlayerController player || !GodotObject.IsInstanceValid(player)) return;
            if (hit.Damage > 0)
                PlayerHit.Land(identity, new PlayerStrike(hit.Damage, damageSource, hit.TrapKey, ToGodot(hit.Position) * WorldScale.Fo4ToGodot, player.GlobalPosition));
            if (stagger > 0) player.ApplyExplosionKnockdown(stagger, ActorCombatPuppet.Knockback());
            player.Velocity += push * WorldScale.Fo4ToGodot;
            return;
        }
        if (ActorRegistry.Find(victimKey) is not { } actor || !GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { } combat) return;
        if (hit.Damage > 0) combat.Damage((float)hit.Damage, source, null, stagger, direction);
        else Stagger(combat, stagger);
        if (!combat.State.IsDead && hit.Pushback > 0) combat.Blast((float)hit.Pushback, direction, false);
    }

    public void KnockArea(string sourceKey, double magnitude, double radius)
    {
        if (runtime.References.ReferencePosition(sourceKey) is not { } source) return;
        var centre = ToGodot(source) * WorldScale.Fo4ToGodot;
        int StaggerAt(Node3D node) => TrapNativeAdapters.AreaStagger(node.GlobalPosition.DistanceTo(centre) * WorldScale.Fo4UnitsPerMeter, magnitude, radius);
        if (!runtime.IsPlayerReference(sourceKey) && ActorRegistry.Player?.Node is PlayerController player && GodotObject.IsInstanceValid(player)
            && StaggerAt(player) is var near and > 0)
            player.ApplyExplosionKnockdown(near, ActorCombatPuppet.Knockback());
        foreach (var actor in ActorRegistry.Npcs())
        {
            if (string.Equals(actor.RefKey, sourceKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (GodotObject.IsInstanceValid(actor.Node) && ActorCombat.Of(actor.Node) is { } combat) Stagger(combat, StaggerAt(actor.Node));
        }
    }

    public bool FireWeapon(string weaponKey, string sourceKey, string? ammoKey)
    {
        var actor = runtime.IsPlayerReference(sourceKey) ? ActorRegistry.Player : ActorRegistry.Find(sourceKey);
        var source = actor?.Node ?? ReferenceEnable.Find(sourceKey);
        var loaded = source is not null && GodotObject.IsInstanceValid(source) && source.IsInsideTree();
        if (WeaponRecords.Of(weaponKey) is not { } weapon) return false;
        Vector3 origin;
        Vector3 direction;
        if (loaded)
        {
            origin = actor is null ? source!.GlobalPosition : ActorHitPart.BonePosition(source!, "WEAPON") ?? source!.GlobalPosition + Vector3.Up;
            direction = -source!.GlobalBasis.Z.Normalized();
        }
        else
        {
            if (runtime.References.ReferencePosition(sourceKey) is not { } remote) return false;
            if (!PlayRecordAccess.TryReadRecords(records =>
                {
                    if (!GameLoader.TryParseKey(sourceKey, out var fk) || records.Winner(fk) is not { } record) return (Vector3?)null;
                    if (records.Info(record).Signature is not ("REFR" or "ACHR")) return null;
                    if (records.PlacedReference(record).Rotation is not { } rot) return null;
                    var basis = PlacedRefBasis.EulerBasis(rot.X, rot.Y, rot.Z, 1f).Orthonormalized();
                    return -basis.Z.Normalized();
                }, out var resolvedDir) || resolvedDir is not { } storedDir || storedDir.LengthSquared() < 1e-6f)
                return false;
            origin = ToGodot(remote) * WorldScale.Fo4ToGodot;
            direction = storedDir;
        }
        var ammo = ammoKey ?? weapon.AmmoKey;
        if (!PlayRecordAccess.TryReadRecords(records => ReadShot(records, weaponKey, ammo), out var shot,
                ex => GD.PushWarning($"PapyrusTrapHost.FireWeapon record read of {weaponKey} failed: {ex.Message}"))
            || shot.Projectile is not { } projectile) return false;
        var ballistic = weapon.BaseDamage + shot.AmmoDamage;
        var total = ballistic + weapon.Typed.Sum(entry => entry.Amount);
        var launch = new ProjectileLaunch(weaponKey, actor?.RefKey ?? sourceKey, null, (float)total, origin,
            direction, WeaponRecords.ChannelsOf(ballistic, weapon.Typed));
        if (!runtime.Projectiles.Launch(projectile, launch)) return false;
        if (loaded) CombatSounds.PlayWeapon(source!, weaponKey, CombatSoundRules.FireCues(player: false));
        return true;
    }

    private static (ProjectileInfo? Projectile, double AmmoDamage) ReadShot(RecordSource records, string weaponKey, string? ammoKey)
    {
        var reader = new RadicleRecordReader(records);
        var projectile = reader.Scalar(weaponKey, "WEAP\\OverrideProjectile") is { Length: > 0 } own && reader.Signature(own) == "PROJ" ? own
            : ammoKey is null ? null : reader.Scalar(ammoKey, "AMMO\\Projectile");
        return (projectile is null ? null : ProjectileRecords.Read(reader, projectile),
            ammoKey is null ? 0 : WeaponRecords.AmmoDamage(records, ammoKey));
    }

    private static void Stagger(ActorCombat combat, int magnitude)
    {
        if (magnitude <= 0) return;
        combat.State.UseKnockbackSettings(ActorCombatPuppet.Knockback());
        combat.State.ApplyMagnitude(magnitude);
    }

    private static Vector3 ToGodot((double X, double Y, double Z) fo4) => new((float)fo4.X, (float)fo4.Z, -(float)fo4.Y);
}
