using System;
using System.Collections.Generic;
using System.Numerics;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Role a squadmate occupies within an owner's squad.
/// Only the single <see cref="Leader"/> fills the vanilla quest-safe companion alias.
/// </summary>
public enum SquadRole
{
    Leader = 0,
    Ally = 1,
    Dogmeat = 2,
}

/// <summary>
/// Real-time tactical order assigned to one squadmate or the entire squad.
/// </summary>
public enum SquadTacticalOrder
{
    Follow = 0,
    Hold = 1,
    Move = 2,
    Flank = 3,
    FocusTarget = 4,
    Stealth = 5,
    Scavenge = 6,
}

/// <summary>
/// Engagement aggressiveness for a squadmate or squad.
/// </summary>
public enum SquadEngagementMode
{
    Defensive = 0,
    Aggressive = 1,
    Passive = 2,
}

/// <summary>
/// Spatial formation geometry used while moving or holding around the leader/player.
/// </summary>
public enum SquadFormation
{
    Wedge = 0,
    Column = 1,
    Spread = 2,
    FlankArc = 3,
}

/// <summary>
/// Live presentation status displayed in the Squad HUD and consumed by AI planning.
/// </summary>
public enum SquadMemberStatus
{
    Following = 0,
    Holding = 1,
    Moving = 2,
    Flanking = 3,
    InCombat = 4,
    Stealthed = 5,
    Scavenging = 6,
    Downed = 7,
    Reviving = 8,
    InVehicle = 9,
    NeedsRepair = 10,
}

/// <summary>
/// Archetype portrait glyph rendered on the compact Squad HUD card.
/// </summary>
public enum SquadPortraitKind
{
    Human = 0,
    Dog = 1,
    Robot = 2,
    Synth = 3,
    SuperMutant = 4,
    Ghoul = 5,
    PowerArmor = 6,
}

/// <summary>
/// Tactical specialty assigned to a squadmate shaping sandbox preferences, revive priority, and spacing.
/// </summary>
public enum SquadSpecialty
{
    Balanced = 0,
    Pointman = 1,
    Overwatch = 2,
    Medic = 3,
    Scout = 4,
    PackMule = 5,
}

/// <summary>
/// Active idle sandbox activity currently performed by a squadmate near the player or hold anchor.
/// </summary>
public enum SquadSandboxActivity
{
    None = 0,
    Sit = 1,
    Workbench = 2,
    Lean = 3,
    Rest = 4,
    IdleMarker = 5,
    Patrol = 6,
    DogSniff = 7,
}

/// <summary>
/// Screen anchor presets exposed through <c>EngineModRegistry</c> for the Squad HUD.
/// </summary>
public enum SquadHudPosition
{
    MiddleLeft = 0,
    TopLeft = 1,
    BottomLeft = 2,
    TopRight = 3,
    MiddleRight = 4,
}

/// <summary>
/// Preferred seat role when automatically boarding a vehicle with the player.
/// </summary>
public enum SquadVehicleSeatRole
{
    Driver = 0,
    Gunner = 1,
    CoPilot = 2,
    Passenger = 3,
}

/// <summary>
/// Co-op-safe ownership tuple aligned with multiplayer <c>PlayerId</c>/<c>PeerId</c> values.
/// </summary>
public readonly record struct SquadOwner(uint PlayerId, uint PeerId)
{
    public const uint PrimaryPlayerId = 1u;
    public const uint LocalHostPeerId = 1u;

    public static SquadOwner Local { get; } = new(PrimaryPlayerId, LocalHostPeerId);

    public bool IsValid => PlayerId != 0u && PeerId != 0u;

    public bool Matches(SquadOwner other) => PlayerId == other.PlayerId && PeerId == other.PeerId;
}

/// <summary>
/// Tunable runtime rules for the native Squad &amp; Multi-Companion system.
/// </summary>
public sealed record SquadConfig
{
    public const int DefaultMaxExtraAllies = 5;
    public const int MinMaxExtraAllies = 1;
    public const int MaxConfigurableExtraAllies = 12;

    public bool Enabled { get; init; } = true;
    public bool MultiCompanionEnabled { get; init; } = true;
    public int MaxExtraAllies { get; init; } = DefaultMaxExtraAllies;
    public bool UnlimitedSquad { get; init; }
    public bool DogmeatFreeSlot { get; init; } = true;
    public bool AutoReviveEnabled { get; init; } = true;
    public bool SharedAffinityEnabled { get; init; } = true;
    public double AllyAffinityMultiplier { get; init; } = 1.0;
    public bool PerkSharingEnabled { get; init; } = true;
    public bool ShareAllyPerks { get; init; } = true;
    public bool DoorwayYieldEnabled { get; init; } = true;
    public bool AutoBoardVehicles { get; init; } = true;
    public bool AutoLootScavenge { get; init; }
    public bool TacticalWheelEnabled { get; init; } = true;
    public bool HudVisible { get; init; } = true;
    public bool HudCompactMode { get; init; }
    public bool IdleSandboxEnabled { get; init; } = true;
    public float SandboxLeashMeters { get; init; } = 12f;
    public bool AutoShareMedicalEnabled { get; init; } = true;
    public bool SquadBanterEnabled { get; init; } = true;
    public bool CatchUpTeleportEnabled { get; init; } = true;
    public float CatchUpDistanceMeters { get; init; } = 55f;
    public SquadHudPosition HudPosition { get; init; } = SquadHudPosition.MiddleLeft;
    public SquadFormation DefaultFormation { get; init; } = SquadFormation.Wedge;

    public static SquadConfig Default { get; } = new();

    public bool HasCapacityForExtra(int currentExtraCount) =>
        MultiCompanionEnabled && (UnlimitedSquad || currentExtraCount < Math.Clamp(MaxExtraAllies, MinMaxExtraAllies, MaxConfigurableExtraAllies));
}

/// <summary>
/// Live telemetry snapshot for a single squadmate fed into the Squad HUD and tactical planners.
/// </summary>
public readonly record struct SquadMemberTelemetry(
    float Health,
    float MaxHealth,
    float RadFraction,
    bool InCombat,
    bool IsStealthed,
    bool IsDowned,
    bool NeedsRepairKit,
    bool IsRevivingAlly,
    bool InVehicle,
    string ActiveWeaponName,
    int AmmoCount,
    int StimpakCount,
    int RepairKitCount,
    bool LowAmmoWarning,
    bool IsSpeaking = false,
    SquadSandboxActivity SandboxActivity = SquadSandboxActivity.None)
{
    public float HealthFraction => MaxHealth > 0f && float.IsFinite(Health) && float.IsFinite(MaxHealth)
        ? Math.Clamp(Health / MaxHealth, 0f, 1f)
        : 0f;

    public float ClampedRadFraction => float.IsFinite(RadFraction)
        ? Math.Clamp(RadFraction, 0f, 1f)
        : 0f;

    public static SquadMemberTelemetry Empty { get; } = new(
        Health: 100f,
        MaxHealth: 100f,
        RadFraction: 0f,
        InCombat: false,
        IsStealthed: false,
        IsDowned: false,
        NeedsRepairKit: false,
        IsRevivingAlly: false,
        InVehicle: false,
        ActiveWeaponName: string.Empty,
        AmmoCount: -1,
        StimpakCount: 0,
        RepairKitCount: 0,
        LowAmmoWarning: false);
}

/// <summary>
/// Complete persistent state of one recruited squadmate.
/// </summary>
public sealed record SquadMemberEntry(
    string RefKey,
    string BaseKey,
    string DisplayName,
    SquadRole Role,
    SquadOwner Owner,
    bool IsDogmeat,
    SquadPortraitKind Portrait,
    SquadTacticalOrder Order = SquadTacticalOrder.Follow,
    SquadEngagementMode Engagement = SquadEngagementMode.Defensive,
    CompanionDistance Distance = CompanionDistance.Medium,
    string? TargetRefKey = null,
    Vector3? OrderPoint = null,
    CompanionSpot? WaitSpot = null,
    string? HomeSettlementId = null,
    double? Affinity = null,
    string? SharedPerkId = null,
    string? VehicleMountKey = null,
    int VehicleSeatIndex = -1,
    SquadVehicleSeatRole SeatRole = SquadVehicleSeatRole.Passenger,
    SquadMemberTelemetry? Telemetry = null,
    SquadSpecialty Specialty = SquadSpecialty.Balanced)
{
    public bool ConsumesExtraSlot(bool dogmeatFreeSlot) =>
        Role == SquadRole.Ally && !(IsDogmeat && dogmeatFreeSlot);

    public bool IsQuestSafeLeader => Role == SquadRole.Leader;

    public CompanionState LegacyState => Order == SquadTacticalOrder.Hold ? CompanionState.Wait : CompanionState.Follow;

    public CompanionStance LegacyStance => Engagement == SquadEngagementMode.Aggressive
        ? CompanionStance.Aggressive
        : CompanionStance.Defensive;

    public SquadMemberStatus ResolveStatus()
    {
        var t = Telemetry ?? SquadMemberTelemetry.Empty;
        if (t.IsDowned) return t.NeedsRepairKit ? SquadMemberStatus.NeedsRepair : SquadMemberStatus.Downed;
        if (t.IsRevivingAlly) return SquadMemberStatus.Reviving;
        if (t.InVehicle || !string.IsNullOrEmpty(VehicleMountKey)) return SquadMemberStatus.InVehicle;
        if (t.InCombat) return SquadMemberStatus.InCombat;
        if (Order == SquadTacticalOrder.Scavenge) return SquadMemberStatus.Scavenging;
        if (Order == SquadTacticalOrder.Flank) return SquadMemberStatus.Flanking;
        if (Order == SquadTacticalOrder.Move) return SquadMemberStatus.Moving;
        if (Order == SquadTacticalOrder.Hold) return SquadMemberStatus.Holding;
        if (Order == SquadTacticalOrder.Stealth || t.IsStealthed) return SquadMemberStatus.Stealthed;
        return SquadMemberStatus.Following;
    }
}

/// <summary>
/// Result returned when recruiting a squadmate through <see cref="SquadRoster"/>.
/// </summary>
public enum SquadRecruitOutcome
{
    RecruitedAsLeader = 0,
    RecruitedAsAlly = 1,
    RecruitedAsFreeDogmeat = 2,
    AlreadyInSquad = 3,
    Disallowed = 4,
    CapacityFull = 5,
    Disabled = 6,
    UnauthorizedOwner = 7,
}

/// <summary>
/// Serializable snapshot of a full multi-owner squad roster for save games and MP replication.
/// </summary>
public sealed record SquadSnapshot(
    int Version,
    SquadFormation Formation,
    IReadOnlyList<SquadMemberEntry> Members,
    IReadOnlyList<string> DisallowedRefKeys,
    IReadOnlyList<string> HasBeenCompanionRefKeys);

/// <summary>
/// Metadata supplied when recruiting a new actor into a squad.
/// </summary>
public sealed record SquadRecruitRequest(
    string RefKey,
    string BaseKey,
    string DisplayName,
    SquadOwner Owner,
    bool IsDogmeat = false,
    SquadPortraitKind Portrait = SquadPortraitKind.Human,
    bool PromoteToLeader = false,
    string? SharedPerkId = null,
    string? HomeSettlementId = null,
    double? InitialAffinity = null);

/// <summary>
/// Descriptor for a tactical command targeting one member or an entire owner's squad.
/// </summary>
public sealed record SquadCommandRequest(
    SquadOwner Caller,
    bool CallerIsHostAuthority,
    SquadTacticalOrder Order,
    string? MemberRefKey = null,
    string? TargetRefKey = null,
    Vector3? Destination = null,
    SquadEngagementMode? Engagement = null,
    SquadFormation? Formation = null);
