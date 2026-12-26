using System;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using FormKey = global::Radicle.Interop.FormKey;

namespace OpenCommonwealth;

// Requires: Weapons is set once the player's weapon controller exists; worn armor is not read, so a weapon miss stays unknown.
internal sealed class PlayerLiveConditionFacts(IRecordReader reader) : IConditionFacts
{
    public WeaponController? Weapons { get; set; }

    public bool? WornHasKeyword(FormKey keyword) =>
        Weapons?.Weapon?.Links.Keywords.Contains(keyword.ToString(), StringComparer.OrdinalIgnoreCase) is true ? true : null;

    public int? Sex => RadiclePackageSource.LivePlayerSex();

    public bool? IsDead => PlayerHealth.Current is { } vitals ? vitals.Health <= 0 : null;

    public double? HealthFraction => PlayerHealth.Current is { MaxHealth: > 0 } vitals ? vitals.Health / vitals.MaxHealth : null;

    public double? ActorValue(FormKey actorValue) => reader.EditorId(RecordKey.Format(actorValue)) switch
    {
        { } name when string.Equals(name, nameof(TrackedActorValue.Health), StringComparison.OrdinalIgnoreCase) => PlayerHealth.Current?.Health,
        { } name when string.Equals(name, nameof(TrackedActorValue.Rads), StringComparison.OrdinalIgnoreCase) => PlayerHealth.Current?.Rads,
        { } name when string.Equals(name, nameof(TrackedActorValue.DamageResist), StringComparison.OrdinalIgnoreCase) => DamageResist(),
        { } name when PlayerSpecialRows.Ids.Contains(name) => PlayerWeaponRecords.PlayerLiveSpecialValue(name),
        _ => null,
    };

    public bool? IsSneaking => Player?.PlayerSneaking;

    public bool? IsMoving => Player is { } player ? player.Velocity.X * player.Velocity.X + player.Velocity.Z * player.Velocity.Z >= 1e-6f : null;

    public bool? IsAiming => Player?._rig?.IsAiming;

    public bool? IsSprinting => Player?.IsSprinting;

    public bool? IsBlocking => Weapons?.IsBlocking;

    public double? RandomPercent => Random.Shared.Next(0, 101);

    public IQuestState? Quests => EngineLiveState.Store.CurrentQuests;

    private static PlayerController? Player => ActorRegistry.Player?.Node as PlayerController;

    private static double? DamageResist() => PlayerDamageResistanceService.PlayerProfile() is { } worn && PlayerHealth.Current is { } vitals
        ? worn.ApplyDeltas(PlayerHealth.BuffResistances(vitals)).Ballistic
        : null;
}
