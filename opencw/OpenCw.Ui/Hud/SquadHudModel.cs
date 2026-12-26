using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Companions;

namespace OpenCommonwealth.Services.Ui.Hud;

/// <summary>
/// Presentation row rendered for a single squadmate on the compact lore-friendly Squad HUD.
/// </summary>
public sealed record SquadHudCard(
    string RefKey,
    string DisplayName,
    SquadRole Role,
    string RoleBadge,
    SquadPortraitKind Portrait,
    string PortraitGlyph,
    SquadMemberStatus Status,
    string StatusLabel,
    float HealthFraction,
    float RadFraction,
    string WeaponLabel,
    bool IsDowned,
    bool NeedsRepairKit,
    bool InCombat,
    bool InVehicle,
    bool LowAmmoWarning,
    bool LowMedicalWarning,
    bool IsSpeaking = false,
    string SpecialtyBadge = "",
    bool IsSandboxing = false);

/// <summary>
/// Immutable HUD snapshot computed each push tick from <see cref="SquadRoster"/>.
/// </summary>
public sealed record SquadHudSnapshot(
    bool Visible,
    bool CompactMode,
    SquadHudPosition Position,
    SquadFormation Formation,
    int ActivePerkCount,
    int ExtraUsed,
    int ExtraCapLabel,
    bool UnlimitedCap,
    IReadOnlyList<SquadHudCard> Cards);

/// <summary>
/// Pure view model backing the live Squad HUD widget and quick tactical command wheel.
/// </summary>
public sealed class SquadHudModel
{
    public const int MaxVisibleCards = 10;

    private static readonly IReadOnlyDictionary<SquadRole, string> RoleBadges =
        new Dictionary<SquadRole, string>
        {
            [SquadRole.Leader] = "LDR",
            [SquadRole.Ally] = "ALLY",
            [SquadRole.Dogmeat] = "K9",
        };

    private static readonly IReadOnlyDictionary<SquadPortraitKind, string> PortraitGlyphs =
        new Dictionary<SquadPortraitKind, string>
        {
            [SquadPortraitKind.Human] = "H",
            [SquadPortraitKind.Dog] = "K9",
            [SquadPortraitKind.Robot] = "RB",
            [SquadPortraitKind.Synth] = "SY",
            [SquadPortraitKind.SuperMutant] = "SM",
            [SquadPortraitKind.Ghoul] = "GH",
            [SquadPortraitKind.PowerArmor] = "PA",
        };

    private static readonly IReadOnlyDictionary<SquadMemberStatus, string> StatusLabels =
        new Dictionary<SquadMemberStatus, string>
        {
            [SquadMemberStatus.Following] = "FOLLOW",
            [SquadMemberStatus.Holding] = "HOLD",
            [SquadMemberStatus.Moving] = "MOVE",
            [SquadMemberStatus.Flanking] = "FLANK",
            [SquadMemberStatus.InCombat] = "COMBAT",
            [SquadMemberStatus.Stealthed] = "STEALTH",
            [SquadMemberStatus.Scavenging] = "LOOT",
            [SquadMemberStatus.Downed] = "DOWNED",
            [SquadMemberStatus.Reviving] = "REVIVE",
            [SquadMemberStatus.InVehicle] = "BOARDED",
            [SquadMemberStatus.NeedsRepair] = "REPAIR",
        };

    private double _pulseClock;

    public SquadHudSnapshot Snapshot { get; private set; } = new(
        Visible: false,
        CompactMode: false,
        Position: SquadHudPosition.MiddleLeft,
        Formation: SquadFormation.Wedge,
        ActivePerkCount: 0,
        ExtraUsed: 0,
        ExtraCapLabel: SquadConfig.DefaultMaxExtraAllies,
        UnlimitedCap: false,
        Cards: Array.Empty<SquadHudCard>());

    public double DownedPulseAlpha => 0.55 + 0.45 * Math.Abs(Math.Sin(_pulseClock * 4.5));

    public void Tick(double dt)
    {
        if (double.IsFinite(dt) && dt > 0.0)
            _pulseClock += dt;
    }

    public SquadHudSnapshot Sync(SquadRoster roster, SquadOwner owner, int activeSharedPerkCount = 0)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var config = roster.Config;
        var members = roster.MembersFor(owner);
        var visible = config.Enabled && config.HudVisible && members.Count > 0;
        if (!visible)
        {
            Snapshot = new SquadHudSnapshot(
                Visible: false,
                CompactMode: config.HudCompactMode,
                Position: config.HudPosition,
                Formation: roster.Formation,
                ActivePerkCount: activeSharedPerkCount,
                ExtraUsed: 0,
                ExtraCapLabel: config.MaxExtraAllies,
                UnlimitedCap: config.UnlimitedSquad,
                Cards: Array.Empty<SquadHudCard>());
            return Snapshot;
        }

        var limit = Math.Min(members.Count, MaxVisibleCards);
        var cards = new List<SquadHudCard>(limit);
        for (var i = 0; i < limit; i++)
        {
            var m = members[i];
            var t = m.Telemetry ?? SquadMemberTelemetry.Empty;
            var status = m.ResolveStatus();
            var isSandboxing = status == SquadMemberStatus.Following && t.SandboxActivity != SquadSandboxActivity.None;
            var statusLabel = isSandboxing
                ? SquadSupportRules.SandboxStatusLabels.GetValueOrDefault(t.SandboxActivity, "IDLE")
                : StatusLabels.GetValueOrDefault(status, "FOLLOW");
            var specialtyBadge = SquadSupportRules.SpecialtyBadges.GetValueOrDefault(m.Specialty, string.Empty);
            var lowMed = t.NeedsRepairKit ? t.RepairKitCount <= 0 : t.StimpakCount <= 0;
            cards.Add(new SquadHudCard(
                RefKey: m.RefKey,
                DisplayName: Truncate(m.DisplayName, 16),
                Role: m.Role,
                RoleBadge: RoleBadges.GetValueOrDefault(m.Role, "ALLY"),
                Portrait: m.Portrait,
                PortraitGlyph: PortraitGlyphs.GetValueOrDefault(m.Portrait, "H"),
                Status: status,
                StatusLabel: statusLabel,
                HealthFraction: t.HealthFraction,
                RadFraction: t.ClampedRadFraction,
                WeaponLabel: Truncate(t.ActiveWeaponName, 14),
                IsDowned: t.IsDowned,
                NeedsRepairKit: t.NeedsRepairKit,
                InCombat: t.InCombat,
                InVehicle: status == SquadMemberStatus.InVehicle,
                LowAmmoWarning: t.LowAmmoWarning,
                LowMedicalWarning: lowMed,
                IsSpeaking: t.IsSpeaking,
                SpecialtyBadge: specialtyBadge,
                IsSandboxing: isSandboxing));
        }

        Snapshot = new SquadHudSnapshot(
            Visible: true,
            CompactMode: config.HudCompactMode,
            Position: config.HudPosition,
            Formation: roster.Formation,
            ActivePerkCount: Math.Max(0, activeSharedPerkCount),
            ExtraUsed: roster.ExtraSlotCount(owner),
            ExtraCapLabel: config.MaxExtraAllies,
            UnlimitedCap: config.UnlimitedSquad,
            Cards: cards);
        return Snapshot;
    }

    public static HudAnchor AnchorFor(SquadHudPosition position) =>
        PositionAnchors.GetValueOrDefault(position, HudAnchor.MiddleLeft);

    private static readonly IReadOnlyDictionary<SquadHudPosition, HudAnchor> PositionAnchors =
        new Dictionary<SquadHudPosition, HudAnchor>
        {
            [SquadHudPosition.MiddleLeft] = HudAnchor.MiddleLeft,
            [SquadHudPosition.TopLeft] = HudAnchor.TopLeft,
            [SquadHudPosition.BottomLeft] = HudAnchor.BottomLeft,
            [SquadHudPosition.TopRight] = HudAnchor.TopRight,
            [SquadHudPosition.MiddleRight] = HudAnchor.MiddleRight,
        };

    private static string Truncate(string? value, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        return trimmed.Length <= maxChars ? trimmed : trimmed[..(maxChars - 1)] + ".";
    }
}

/// <summary>
/// Single wedge entry on the quick tactical command wheel.
/// </summary>
public sealed record SquadWheelItem(
    string Id,
    string Label,
    SquadTacticalOrder Order,
    SquadEngagementMode? Engagement = null,
    SquadFormation? Formation = null);

/// <summary>
/// Pure selection model for the tactical squad order wheel (Follow, Hold, Flank, Focus, Stealth, Aggressive/Passive, Loot).
/// </summary>
public sealed class SquadCommandWheelModel
{
    public static IReadOnlyList<SquadWheelItem> DefaultItems { get; } =
    [
        new("follow", "FOLLOW", SquadTacticalOrder.Follow, SquadEngagementMode.Defensive),
        new("hold", "HOLD", SquadTacticalOrder.Hold),
        new("flank", "FLANK", SquadTacticalOrder.Flank, SquadEngagementMode.Aggressive),
        new("focus", "FOCUS TARGET", SquadTacticalOrder.FocusTarget, SquadEngagementMode.Aggressive),
        new("stealth", "STEALTH", SquadTacticalOrder.Stealth, SquadEngagementMode.Passive),
        new("aggressive", "AGGRESSIVE", SquadTacticalOrder.Follow, SquadEngagementMode.Aggressive),
        new("passive", "PASSIVE", SquadTacticalOrder.Follow, SquadEngagementMode.Passive),
        new("loot", "SCAVENGE", SquadTacticalOrder.Scavenge),
    ];

    public bool IsOpen { get; private set; }
    public int SelectedIndex { get; private set; }

    public SquadWheelItem Selected => DefaultItems[SelectedIndex];

    public void Open()
    {
        IsOpen = true;
        SelectedIndex = 0;
    }

    public void Close() => IsOpen = false;

    public void SelectIndex(int index)
    {
        var count = DefaultItems.Count;
        SelectedIndex = ((index % count) + count) % count;
    }

    public void Step(int delta) => SelectIndex(SelectedIndex + delta);

    public SquadCommandRequest BuildCommand(SquadOwner caller, bool isHostAuthority, string? memberRefKey = null, string? targetRefKey = null)
    {
        var item = Selected;
        return new SquadCommandRequest(
            Caller: caller,
            CallerIsHostAuthority: isHostAuthority,
            Order: item.Order,
            MemberRefKey: memberRefKey,
            TargetRefKey: targetRefKey,
            Engagement: item.Engagement,
            Formation: item.Formation);
    }
}
