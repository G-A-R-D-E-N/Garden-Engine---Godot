using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Mods;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;
using Vector3 = System.Numerics.Vector3;

namespace OpenCommonwealth;

/// <summary>
/// Live Godot runtime coordinator connecting <see cref="SquadRoster"/>, doorway-yield spacing,
/// tactical orders, atomic auto-revive, passive travel affinity, Fallout 76-style shared perks,
/// loadout distribution, speaker state, and the live Squad HUD.
/// </summary>
public static class SquadRuntime
{
    public const string PerkGrantSource = "squad";
    public const string PassiveTravelEventId = "CA_CustomEvent_TravelWithProtagonist";
    public const double PassiveTravelIntervalGameHours = 10.0 / 60.0;
    public const double TickIntervalSeconds = 0.25;
    public const double PassiveTravelDefaultDelta = 5.0;

    private static readonly SquadReviveCoordinator Revives = new();
    private static readonly SquadSandboxDirector Sandbox = new();
    private static readonly SquadBanterCoordinator Banter = new();
    private static readonly HashSet<string> ActiveSharedPerks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, double> LastSpokeUntil = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> ActiveMoveGoals = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Node3D> SandboxFurnitureNodes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ActiveSandboxOccupants = new(StringComparer.OrdinalIgnoreCase);

    private static double _tickAccum;
    private static double _lastTelemetryRefreshSeconds = double.NegativeInfinity;
    private static double _lastTravelTickGameHours = double.NaN;
    private static bool _wasSquadInCombat;
    private static bool _installed;
    private static string? _lastVehicleMountKey;

    public static SquadRoster Roster { get; } = CreateBoundRoster();

    private static SquadRoster CreateBoundRoster()
    {
        var roster = SquadRoster.Current;
        roster.Changed += OnRosterChanged;
        roster.MemberRemoved += OnMemberRemoved;
        return roster;
    }

    public static void EnsureInstalled()
    {
        if (_installed) return;
        _installed = true;
        var prefsPath = ProjectSettings.GlobalizePath("user://squad_settings.json");
        if (!string.IsNullOrWhiteSpace(prefsPath))
            SquadModsProvider.Shared.BindPrefs(new EngineModsPrefStore(prefsPath));
        SyncSharedPerks();
    }

    public static void Clear()
    {
        Revives.Clear();
        Sandbox.Clear();
        Banter.Clear();
        ActiveSharedPerks.Clear();
        LastSpokeUntil.Clear();
        ActiveMoveGoals.Clear();
        SandboxFurnitureNodes.Clear();
        ActiveSandboxOccupants.Clear();
        _tickAccum = 0.0;
        _lastTelemetryRefreshSeconds = double.NegativeInfinity;
        _lastTravelTickGameHours = double.NaN;
        _wasSquadInCombat = false;
        _lastVehicleMountKey = null;
        PlayerPerks.Current.Grant(PerkGrantSource, Array.Empty<string>());
        SquadVehicleBridge.Clear();
        SquadRoster.Current.Clear();
    }

    public static SquadSpecialty CycleSpecialty(string refKey)
    {
        var member = Roster.Find(refKey);
        if (member is null) return SquadSpecialty.Balanced;
        var next = SquadSupportRules.NextSpecialty(member.Specialty);
        Roster.SetSpecialty(refKey, next);
        return next;
    }

    public static void MarkSpeaker(string? refKey, double durationSeconds = 2.5)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        var now = Time.GetTicksMsec() / 1000.0;
        LastSpokeUntil[refKey] = now + Math.Max(0.25, durationSeconds);
    }

    public static SquadRecruitOutcome RecruitNpc(Node3D npc, string refKey, string baseKey, SquadOwner? owner = null, bool promoteToLeader = false)
    {
        EnsureInstalled();
        var records = UiRecordSources.Current()?.Records;
        var isDogmeat = CompanionCommandHost.IsDogmeat(refKey);
        var displayName = ResolveDisplayName(npc, refKey, baseKey, records);
        var portrait = DetectPortrait(npc, refKey, baseKey, isDogmeat, records);
        var sharedPerk = CompanionAffinityStore.Current.GetGrantedPerk(refKey);
        var home = SettlementRoutes.Current.HomeOf(refKey);
        var affinity = CompanionAffinityStore.Current.GetAffinity(refKey);
        var resolvedOwner = owner is { IsValid: true } o ? o : SquadOwner.Local;

        var outcome = Roster.Recruit(new SquadRecruitRequest(
            RefKey: refKey,
            BaseKey: baseKey,
            DisplayName: displayName,
            Owner: resolvedOwner,
            IsDogmeat: isDogmeat,
            Portrait: portrait,
            PromoteToLeader: promoteToLeader,
            SharedPerkId: sharedPerk,
            HomeSettlementId: home,
            InitialAffinity: affinity));

        if (outcome is SquadRecruitOutcome.RecruitedAsLeader or SquadRecruitOutcome.RecruitedAsAlly or SquadRecruitOutcome.RecruitedAsFreeDogmeat)
        {
            CompanionPackDriver.EnsureProfile(refKey, baseKey, records);
            if (outcome == SquadRecruitOutcome.RecruitedAsLeader)
                SyncVanillaLeader(Roster.LeaderOf(resolvedOwner));
            SyncSharedPerks();
        }
        return outcome;
    }

    public static bool PromoteLeader(string refKey, SquadOwner? caller = null, bool isHostAuthority = true)
    {
        var who = caller is { IsValid: true } c ? c : SquadOwner.Local;
        if (!Roster.PromoteLeader(refKey, who, isHostAuthority)) return false;
        SyncVanillaLeader(Roster.LeaderOf(who));
        SyncSharedPerks();
        var member = Roster.Find(refKey);
        SettlerWorkshopPort.Current.PostInfoToast(member is null
            ? "Squad leader updated."
            : $"{member.DisplayName} is now Squad Leader.");
        return true;
    }

    public static bool TryQuickPromoteNearestOrTarget(Node3D? crosshairTarget, SquadOwner? caller = null)
    {
        if (crosshairTarget is null || !GodotObject.IsInstanceValid(crosshairTarget)) return false;
        var refKey = crosshairTarget.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        if (string.IsNullOrEmpty(refKey) || !Roster.IsInSquad(refKey)) return false;
        return PromoteLeader(refKey, caller);
    }

    public static bool DismissMember(string refKey, SquadOwner? caller = null, bool isHostAuthority = true)
    {
        var who = caller is { IsValid: true } c ? c : SquadOwner.Local;
        var removed = Roster.Dismiss(refKey, who, isHostAuthority);
        if (!removed) return false;
        SyncVanillaLeader(Roster.LeaderOf(who));
        SyncSharedPerks();
        return true;
    }

    public static void PushHud(HudState state, IUiPlayer player)
    {
        ArgumentNullException.ThrowIfNull(state);
        EnsureInstalled();
        Roster.SyncFromLegacyLeader(
            ContainerLedger.Current.Companions,
            refKey => ResolveDisplayName(ActorRegistry.Find(refKey)?.Node, refKey, ContainerLedger.Current.Companions.Current?.BaseKey ?? string.Empty, UiRecordSources.Current()?.Records),
            CompanionCommandHost.IsDogmeat);

        var now = Time.GetTicksMsec() / 1000.0;
        if (now - _lastTelemetryRefreshSeconds >= TickIntervalSeconds)
        {
            var elapsed = double.IsFinite(_lastTelemetryRefreshSeconds) ? Math.Max(0.0, now - _lastTelemetryRefreshSeconds) : TickIntervalSeconds;
            _lastTelemetryRefreshSeconds = now;
            RefreshTelemetryAndTick(player.PlayerNode, now, elapsed);
        }

        state.Squad.Sync(Roster, SquadOwner.Local, ActiveSharedPerks.Count);
    }

    public static void Tick(double delta, Node3D? playerNode = null)
    {
        EnsureInstalled();
        _tickAccum += Math.Max(0.0, delta);
        if (_tickAccum < TickIntervalSeconds) return;
        var elapsed = _tickAccum;
        _tickAccum = 0.0;
        var player = playerNode ?? ActorRegistry.Player?.Node;
        if (player is null || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return;
        RefreshTelemetryAndTick(player, Time.GetTicksMsec() / 1000.0, elapsed);
    }

    public static void ExecuteWheelOrder(SquadCommandWheelModel wheel, Node3D? aimTarget = null, SquadOwner? caller = null)
    {
        ArgumentNullException.ThrowIfNull(wheel);
        if (!Roster.Config.TacticalWheelEnabled) return;
        var who = caller is { IsValid: true } c ? c : SquadOwner.Local;
        var targetKey = aimTarget is not null && GodotObject.IsInstanceValid(aimTarget)
            ? aimTarget.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString()
            : null;
        var req = wheel.BuildCommand(who, isHostAuthority: true, memberRefKey: null, targetRefKey: string.IsNullOrEmpty(targetKey) ? null : targetKey);
        if (Roster.ApplyCommand(req))
            SettlerWorkshopPort.Current.PostInfoToast($"Squad order: {wheel.Selected.Label}");
    }

    public static IReadOnlyList<SquadTransferOp> DistributeSquadMedical(SquadOwner? owner = null)
    {
        var who = owner is { IsValid: true } o ? o : SquadOwner.Local;
        var records = UiRecordSources.Current()?.Records;
        if (records is null) return Array.Empty<SquadTransferOp>();
        var stimKey = ReviveAid.ResolveStimpak(records);
        if (string.IsNullOrWhiteSpace(stimKey)) return Array.Empty<SquadTransferOp>();
        var kitKey = ReviveAid.ResolveReviveItem(records, static _ => true);
        if (string.Equals(kitKey, stimKey, StringComparison.OrdinalIgnoreCase)) kitKey = null;

        var snapshots = BuildLoadoutSnapshots(who, stimKey, kitKey);
        var ops = SquadLoadoutService.PlanMedicalDistribution(
            snapshots,
            PlayerItems.Current.CountOf(stimKey),
            kitKey is null ? 0 : PlayerItems.Current.CountOf(kitKey),
            stimKey,
            kitKey);
        ExecuteTransfers(ops);
        return ops;
    }

    public static IReadOnlyList<SquadTransferOp> TopUpSquadAmmo(SquadOwner? owner = null)
    {
        var who = owner is { IsValid: true } o ? o : SquadOwner.Local;
        var records = UiRecordSources.Current()?.Records;
        var stimKey = records is null ? null : ReviveAid.ResolveStimpak(records);
        var kitKey = records is null ? null : ReviveAid.ResolveReviveItem(records, static _ => true);
        var snapshots = BuildLoadoutSnapshots(who, stimKey, kitKey);
        var ammoStock = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < snapshots.Count; i++)
        {
            var ammo = snapshots[i].ActiveAmmoKey;
            if (!string.IsNullOrWhiteSpace(ammo) && !ammoStock.ContainsKey(ammo))
                ammoStock[ammo] = PlayerItems.Current.CountOf(ammo);
        }
        var ops = SquadLoadoutService.PlanAmmoTopUp(snapshots, ammoStock);
        ExecuteTransfers(ops);
        return ops;
    }

    public static void SyncSharedPerks()
    {
        var desired = SquadAffinityAndPerks.ComputeActiveSharedPerks(
            Roster.MembersFor(SquadOwner.Local),
            Roster.Config);
        var diff = SquadAffinityAndPerks.ReconcileSharedPerks(ActiveSharedPerks, desired);
        if (diff.AddedPerks.Count == 0 && diff.RemovedPerks.Count == 0) return;
        ActiveSharedPerks.Clear();
        for (var i = 0; i < desired.Count; i++)
            ActiveSharedPerks.Add(desired[i]);
        PlayerPerks.Current.Grant(PerkGrantSource, desired);
    }

    public static void PropagateAffinityFromPlayerAction(string eventId, double? nowGameHours = null)
    {
        if (string.IsNullOrWhiteSpace(eventId)) return;
        var hours = nowGameHours ?? OpenCommonwealth.Lighting.EnvironmentController.Active?.Clock.TotalHours ?? 0.0;
        var results = SquadAffinityAndPerks.PropagateAffinityEvent(
            Roster,
            CompanionAffinityStore.Current,
            SquadOwner.Local,
            eventId,
            hours,
            grantIdolizedPerk: perkId => PlayerPerks.Current.Add(perkId));

        for (var i = 0; i < results.Count; i++)
        {
            var res = results[i];
            if (res.EventResult.BlockedByCooldown || res.EventResult.Reaction == AffinityReaction.Neutral) continue;
            if (!string.IsNullOrEmpty(res.EventResult.GrantedPerkId))
                UpdateMemberPerk(res.MemberRefKey, res.EventResult.GrantedPerkId);
            var member = Roster.Find(res.MemberRefKey);
            if (res.EventResult.ThresholdCrossed && member is not null)
                GameUI.Current?.Hud?.Toasts.Post($"{member.DisplayName} affinity: {res.EventResult.NewThreshold}.", ToastKind.Success);
        }
    }

    private static void RefreshTelemetryAndTick(Node3D player, double nowSeconds, double dt)
    {
        if (!Roster.Config.Enabled) return;
        var members = Roster.MembersFor(SquadOwner.Local);
        if (members.Count == 0) return;

        var records = UiRecordSources.Current()?.Records;
        var stimKey = records is null ? null : ReviveAid.ResolveStimpak(records);
        var kitKey = records is null ? null : ReviveAid.ResolveReviveItem(records, static _ => true);
        if (string.Equals(kitKey, stimKey, StringComparison.OrdinalIgnoreCase)) kitKey = null;

        var positions = new Dictionary<string, Vector3>(members.Count, StringComparer.OrdinalIgnoreCase);
        var reviveCandidates = new List<SquadReviveCandidate>(members.Count);
        var mountState = ActorMountState.Current;
        var playerMount = mountState.MountOf(ActorRegistry.Player?.RefKey);
        if (!string.Equals(playerMount, _lastVehicleMountKey, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(_lastVehicleMountKey) && string.IsNullOrEmpty(playerMount))
                SquadVehicleBridge.OnPlayerExitedVehicle(_lastVehicleMountKey, SquadOwner.Local, player.GlobalPosition, (float)player.GlobalRotation.Y);
            _lastVehicleMountKey = playerMount;
        }

        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            var actor = ActorRegistry.Find(m.RefKey)?.Node;
            var valid = actor is not null && GodotObject.IsInstanceValid(actor) && actor.IsInsideTree();
            var pos = valid ? ToNumerics(actor!.GlobalPosition) : ToNumerics(player.GlobalPosition);
            positions[m.RefKey] = pos;

            var combat = valid ? ActorCombat.Of(actor!) : null;
            var health = combat?.State.Health ?? 100f;
            var maxHealth = combat?.State.MaxHealth ?? 100f;
            var downed = valid && CompanionPackDriver.IsBleedingOut(actor!);
            var needsKit = valid && CompanionPackDriver.RepairKitName(actor!) is not null;
            var alive = valid && NpcPuppetMeta.IsAlive(actor!);
            var detection = valid ? actor!.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) : null;
            var inCombat = detection?.EstablishedTarget is not null;
            var bag = ContainerLedger.Current.Find(m.RefKey);
            var stims = stimKey is null ? 0 : bag?.CountOf(stimKey) ?? 0;
            var kits = kitKey is null ? 0 : bag?.CountOf(kitKey) ?? 0;
            var weapon = ResolveActiveWeaponLabel(actor, m.RefKey, records, out var ammoCount);
            var inVehicle = !string.IsNullOrEmpty(m.VehicleMountKey) || mountState.IsRidingMount(m.RefKey);
            var speaking = LastSpokeUntil.TryGetValue(m.RefKey, out var until) && nowSeconds < until;
            var reviving = Revives.AssignmentForRescuer(m.RefKey) is not null;
            var sandboxActivity = Sandbox.AssignmentFor(m.RefKey)?.Activity ?? SquadSandboxActivity.None;

            var rads = ReadMemberRadFraction(actor, m.RefKey, records);
            var telemetry = new SquadMemberTelemetry(
                Health: health,
                MaxHealth: maxHealth,
                RadFraction: rads,
                InCombat: inCombat,
                IsStealthed: m.Order == SquadTacticalOrder.Stealth,
                IsDowned: downed,
                NeedsRepairKit: needsKit,
                IsRevivingAlly: reviving,
                InVehicle: inVehicle,
                ActiveWeaponName: weapon,
                AmmoCount: ammoCount,
                StimpakCount: stims,
                RepairKitCount: kits,
                LowAmmoWarning: ammoCount >= 0 && ammoCount < 15,
                IsSpeaking: speaking,
                SandboxActivity: sandboxActivity);
            Roster.UpdateTelemetry(m.RefKey, telemetry);

            reviveCandidates.Add(new SquadReviveCandidate(
                RefKey: m.RefKey,
                Position: pos,
                IsDowned: downed,
                NeedsRepairKit: needsKit,
                InVehicle: inVehicle,
                IsAlive: alive,
                StimpakCount: stims,
                RepairKitCount: kits,
                IsMedic: m.Specialty == SquadSpecialty.Medic));
        }

        var playerStims = stimKey is null ? 0 : PlayerItems.Current.CountOf(stimKey);
        var playerKits = kitKey is null ? 0 : PlayerItems.Current.CountOf(kitKey);
        var newlyAssignedRevives = Revives.UpdateAssignments(reviveCandidates, playerStims, playerKits, Roster.Config.AutoReviveEnabled, nowSeconds);
        if (newlyAssignedRevives.Count > 0 && Roster.Find(newlyAssignedRevives[0].RescuerRefKey) is { } medicSpeaker)
            EmitBanter(medicSpeaker, SquadBanterEvent.AllyDowned, nowSeconds);

        var hostiles = CollectHostilePositions();
        var loot = CollectLootPositions(player);
        var narrowSpace = DetectNarrowSpace(player);
        var playerMoving = player is CharacterBody3D body && body.Velocity.LengthSquared() > 0.25f;
        var playerSneaking = (player as PlayerController)?.PlayerSneaking == true;

        var updatedMembers = Roster.MembersFor(SquadOwner.Local);
        var squadInCombat = updatedMembers.Any(m => m.Telemetry?.InCombat == true);
        if (squadInCombat && !_wasSquadInCombat && updatedMembers.Count > 0)
            EmitBanter(updatedMembers[0], SquadBanterEvent.CombatStart, nowSeconds);
        else if (!squadInCombat && _wasSquadInCombat && updatedMembers.Count > 0)
        {
            EmitBanter(updatedMembers[0], SquadBanterEvent.CombatEnd, nowSeconds);
            RunAutoShareMedical(updatedMembers, stimKey, kitKey, nowSeconds);
        }
        _wasSquadInCombat = squadInCombat;

        ApplyCatchUpTeleports(updatedMembers, positions, player, nowSeconds);
        var activeSandbox = TickIdleSandbox(updatedMembers, player, playerMoving, playerSneaking, squadInCombat, nowSeconds, dt);

        var directives = SquadTacticalPlanner.PlanTick(
            updatedMembers,
            new SquadTickContext(
                PlayerPosition: ToNumerics(player.GlobalPosition),
                PlayerYawRadians: (float)player.GlobalRotation.Y,
                PlayerMoving: playerMoving,
                PlayerSneaking: playerSneaking,
                NarrowSpaceDetected: narrowSpace,
                Formation: Roster.Formation,
                Config: Roster.Config,
                MemberPositions: positions,
                HostilePositions: hostiles,
                LootPositions: loot,
                ReviveAssignments: Revives.ActiveAssignments));

        ApplyDirectives(updatedMembers, directives, stimKey, kitKey, activeSandbox);
        TickPassiveTravelAffinity(dt);
    }

    private static void ApplyDirectives(
        IReadOnlyList<SquadMemberEntry> members,
        IReadOnlyList<SquadMemberDirective> directives,
        string? stimKey,
        string? kitKey,
        IReadOnlyList<SquadSandboxAssignment> activeSandbox)
    {
        var sandboxByMember = new Dictionary<string, SquadSandboxAssignment>(activeSandbox.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < activeSandbox.Count; i++)
            sandboxByMember[activeSandbox[i].MemberRefKey] = activeSandbox[i];

        for (var i = 0; i < directives.Count; i++)
        {
            var dir = directives[i];
            var member = members[i];
            var hasSandbox = sandboxByMember.TryGetValue(member.RefKey, out var sandboxSpot)
                && dir.Action is SquadActionKind.Idle or SquadActionKind.MoveTo or SquadActionKind.HoldPosition
                && !dir.ShouldYieldDoorway;
            if (hasSandbox)
            {
                ExecuteSandboxStep(member, sandboxSpot!);
                continue;
            }
            // Vanilla CompanionFollower drives the Leader when simply following without doorway-yield/revive/sandbox override.
            var skipLeaderPlainFollow = member.Role == SquadRole.Leader
                && dir.Action is SquadActionKind.Idle or SquadActionKind.MoveTo
                && !dir.ShouldYieldDoorway
                && member.Order == SquadTacticalOrder.Follow;
            if (skipLeaderPlainFollow) continue;

            var actor = ActorRegistry.Find(member.RefKey)?.Node;
            if (actor is null || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree()) continue;

            if (dir.Action == SquadActionKind.ReviveAlly && dir.TargetRefKey is { } downedKey)
            {
                ExecuteReviveStep(actor, member.RefKey, downedKey, stimKey, kitKey);
                continue;
            }
            if (dir.Action == SquadActionKind.AttackTarget && dir.TargetRefKey is { } foeKey)
            {
                actor.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.Engage(foeKey);
                continue;
            }
            if (dir.Action == SquadActionKind.ScavengeTarget && dir.TargetRefKey is { } lootKey)
            {
                ExecuteScavengeStep(actor, member.RefKey, lootKey, ToGodot(dir.Goal));
                continue;
            }
            if (dir.Action is SquadActionKind.MoveTo or SquadActionKind.StealthFollow)
            {
                var goal = ToGodot(dir.Goal);
                DispatchMoveIfChanged(actor, member.RefKey, goal, dir.ShouldRun);
            }
        }
    }

    private static void ExecuteReviveStep(Node3D rescuer, string rescuerKey, string downedKey, string? stimKey, string? kitKey)
    {
        var downed = ActorRegistry.Find(downedKey)?.Node;
        if (downed is null || !GodotObject.IsInstanceValid(downed) || !CompanionPackDriver.IsBleedingOut(downed))
        {
            Revives.Complete(downedKey);
            return;
        }
        if (!SquadReviveCoordinator.CanCompleteRevive(ToNumerics(rescuer.GlobalPosition), ToNumerics(downed.GlobalPosition)))
        {
            DispatchMoveIfChanged(rescuer, rescuerKey, downed.GlobalPosition, run: true);
            return;
        }
        var needsKit = CompanionPackDriver.RepairKitName(downed) is not null;
        var itemKey = needsKit ? kitKey : stimKey;
        var rescuerBag = ContainerLedger.Current.Find(rescuerKey);
        var usedRescuerBag = false;
        if (!string.IsNullOrWhiteSpace(itemKey) && (rescuerBag?.CountOf(itemKey) ?? 0) > 0)
        {
            if (TryRestoreDowned(downed))
            {
                rescuerBag!.Remove(itemKey, 1);
                ContainerLedger.Current.ReconcileHeld(rescuerKey, itemKey);
                usedRescuerBag = true;
            }
        }
        else
        {
            usedRescuerBag = CompanionPackDriver.TryUseStimpakRevive(downed);
        }
        if (usedRescuerBag)
        {
            Revives.Complete(downedKey);
            if (Roster.Find(rescuerKey) is { } rescuerEntry)
                EmitBanter(rescuerEntry, SquadBanterEvent.AllyRevived, Time.GetTicksMsec() / 1000.0);
            var rName = Roster.Find(rescuerKey)?.DisplayName ?? "Ally";
            var dName = Roster.Find(downedKey)?.DisplayName ?? "teammate";
            GameUI.Current?.Hud?.Toasts.Post($"{rName} revived {dName}.", ToastKind.Success);
        }
    }

    private static bool TryRestoreDowned(Node3D downed)
    {
        var combat = ActorCombat.Of(downed);
        if (combat is null) return false;
        var plan = ReviveAid.Plan(combat.State.Health, combat.State.MaxHealth, ActorCombatPuppet.DownSettings());
        if (!plan.Revived || !combat.State.RestoreHealth(plan.Health, ActorLife.Alive)) return false;
        combat.State.StaggerClock.Reset();
        ActorCombatPuppet.EndRagdoll(downed);
        ActorCombatPuppet.RestoreAliveAnimations?.Invoke(downed);
        NpcPickBody.RefitToStanding(downed);
        return true;
    }

    private static void ExecuteScavengeStep(Node3D actor, string refKey, string lootKey, Godot.Vector3 goal)
    {
        if (actor.GlobalPosition.DistanceTo(goal) > 2.2f)
        {
            DispatchMoveIfChanged(actor, refKey, goal, run: false);
            return;
        }
        var target = ReferenceEnable.Find(lootKey);
        if (target is null || !GodotObject.IsInstanceValid(target) || ContainerLedger.Current.IsTaken(lootKey)) return;
        var baseKey = target.GetMeta("fo4_base_form_key", "").AsString();
        if (string.IsNullOrEmpty(baseKey)) return;
        var count = target.HasMeta("fo4_count") ? Math.Max(1, target.GetMeta("fo4_count").AsInt32()) : 1;
        var bag = ContainerLedger.Current.Find(refKey) ?? ContainerLedger.Current.Freeze(refKey, Array.Empty<ItemEntry>());
        bag.Add(baseKey, count);
        ContainerLedger.Current.MarkTaken(lootKey);
        TakenReference.SetTaken(target, true);
    }

    private static void DispatchMoveIfChanged(Node3D actor, string refKey, Godot.Vector3 goal, bool run)
    {
        var sig = $"{goal.X:0.0},{goal.Y:0.0},{goal.Z:0.0},{(run ? 1 : 0)}";
        if (ActiveMoveGoals.TryGetValue(refKey, out var prev) && string.Equals(prev, sig, StringComparison.Ordinal))
            return;
        var locomotion = actor.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        var speed = run ? locomotion?.RunSpeed ?? 4.5f : locomotion?.WalkSpeed ?? NavWalker.DefaultSpeed;
        if (NavService.WalkTo(actor, goal, speed, null, PathOwner.Follow) is not null)
            ActiveMoveGoals[refKey] = sig;
    }

    private static void TickPassiveTravelAffinity(double dt)
    {
        if (!Roster.Config.SharedAffinityEnabled) return;
        var hours = OpenCommonwealth.Lighting.EnvironmentController.Active?.Clock.TotalHours ?? double.NaN;
        if (!double.IsFinite(hours)) return;
        if (double.IsNaN(_lastTravelTickGameHours))
        {
            _lastTravelTickGameHours = hours;
            return;
        }
        if (hours - _lastTravelTickGameHours < PassiveTravelIntervalGameHours) return;
        _lastTravelTickGameHours = hours;

        var members = Roster.MembersFor(SquadOwner.Local);
        var scale = Math.Clamp(Roster.Config.AllyAffinityMultiplier, SquadAffinityAndPerks.MinAffinityMultiplier, SquadAffinityAndPerks.MaxAffinityMultiplier);
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (m.Role == SquadRole.Leader) continue; // Vanilla leader handles its own travel affinity.
            var next = CompanionAffinityStore.Clamp(CompanionAffinityStore.Current.GetAffinity(m.RefKey) + PassiveTravelDefaultDelta * scale);
            CompanionAffinityStore.Current.SetAffinity(m.RefKey, next, perkId => PlayerPerks.Current.Add(perkId));
            Roster.SetAffinity(m.RefKey, next);
        }
    }

    private static void SyncVanillaLeader(SquadMemberEntry? leader)
    {
        var legacy = ContainerLedger.Current.Companions;
        if (leader is null)
        {
            if (legacy.Current is { } current)
                legacy.Dismiss(current.RefKey);
            return;
        }
        legacy.Restore(new CompanionEntry(
            leader.RefKey,
            leader.BaseKey,
            leader.LegacyState,
            leader.Distance,
            leader.LegacyStance,
            leader.Affinity,
            leader.WaitSpot));
    }

    private static void UpdateMemberPerk(string refKey, string perkId)
    {
        if (Roster.Find(refKey) is not { } existing) return;
        Roster.UpdateMember(refKey, existing with { SharedPerkId = perkId });
        SyncSharedPerks();
    }

    private static void OnRosterChanged() => SyncSharedPerks();

    private static void OnMemberRemoved(SquadMemberEntry removed)
    {
        ActiveMoveGoals.Remove(removed.RefKey);
        LastSpokeUntil.Remove(removed.RefKey);
        Sandbox.ReleaseMember(removed.RefKey);
        ActiveSandboxOccupants.Remove(removed.RefKey);
        Revives.Complete(removed.RefKey);
        SyncSharedPerks();
    }

    private static IReadOnlyList<SquadSandboxAssignment> TickIdleSandbox(
        IReadOnlyList<SquadMemberEntry> members,
        Node3D player,
        bool playerMoving,
        bool playerSneaking,
        bool squadInCombat,
        double nowSeconds,
        double dt)
    {
        var spots = Roster.Config.IdleSandboxEnabled && !playerMoving && !playerSneaking && !squadInCombat
            ? CollectSandboxSpots(player, Roster.Config.SandboxLeashMeters)
            : Array.Empty<SandboxCandidateSpot>();

        var active = Sandbox.Update(
            members,
            spots,
            ToNumerics(player.GlobalPosition),
            (float)player.GlobalRotation.Y,
            playerMoving,
            playerSneaking,
            squadInCombat,
            Roster.Config,
            nowSeconds,
            dt,
            out var released,
            out var started);

        for (var i = 0; i < released.Count; i++)
            ReleaseSandboxSeat(released[i]);

        for (var i = 0; i < started.Count; i++)
        {
            var entry = started[i];
            if (Roster.Find(entry.MemberRefKey) is { } speaker)
                EmitBanter(speaker, SquadBanterCoordinator.EventForSandbox(entry.Activity), nowSeconds);
        }
        return active;
    }

    private static void ExecuteSandboxStep(SquadMemberEntry member, SquadSandboxAssignment assignment)
    {
        var actor = ActorRegistry.Find(member.RefKey)?.Node;
        if (actor is null || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree()) return;
        var goal = ToGodot(assignment.Position);
        if (actor.GlobalPosition.DistanceTo(goal) > 1.85f)
        {
            DispatchMoveIfChanged(actor, member.RefKey, goal, run: false);
            return;
        }
        if (ActiveSandboxOccupants.Contains(member.RefKey)) return;
        if (assignment.IsFurnitureSpot && SandboxFurnitureNodes.TryGetValue(assignment.SpotKey, out var node) && GodotObject.IsInstanceValid(node))
        {
            if (actor.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is { } runner && runner.SnapInto(node))
            {
                ActiveSandboxOccupants.Add(member.RefKey);
                ActiveMoveGoals.Remove(member.RefKey);
            }
        }
    }

    private static void ReleaseSandboxSeat(SquadSandboxAssignment released)
    {
        ActiveSandboxOccupants.Remove(released.MemberRefKey);
        FurnitureReservationTable.Shared.Release(released.SpotKey, 0, released.MemberRefKey);
        if (ActorRegistry.Find(released.MemberRefKey)?.Node is { } actor && GodotObject.IsInstanceValid(actor))
            actor.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.Reevaluate();
    }

    private static IReadOnlyList<SandboxCandidateSpot> CollectSandboxSpots(Node3D player, float leashMeters)
    {
        SandboxFurnitureNodes.Clear();
        var list = new List<SandboxCandidateSpot>();
        if (player.GetTree() is not { } tree) return list;
        var origin = player.GlobalPosition;
        var leashSq = leashMeters * leashMeters;
        var root = tree.CurrentScene ?? tree.Root;
        ScanSandboxNode(root, origin, leashSq, list, depth: 0);
        return list;
    }

    private static void ScanSandboxNode(Node node, Godot.Vector3 origin, float leashSq, List<SandboxCandidateSpot> list, int depth)
    {
        if (depth > 6 || list.Count >= 48 || !GodotObject.IsInstanceValid(node)) return;
        if (node is Node3D spatial && spatial.Visible && spatial.GlobalPosition.DistanceSquaredTo(origin) <= leashSq)
        {
            if (FurnitureLookup.Of(spatial) is { } info && info.Use != FurnitureUse.None)
            {
                var key = spatial.HasMeta("fo4_form_key")
                    ? spatial.GetMeta("fo4_form_key").AsString()
                    : FurnitureLookup.OccupancyKey(spatial).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var activity = info.Use == FurnitureUse.Workbench
                    ? SquadSandboxActivity.Workbench
                    : info.Use == FurnitureUse.Lean
                        ? SquadSandboxActivity.Lean
                        : info.Use == FurnitureUse.Lay
                            ? SquadSandboxActivity.Rest
                            : SquadSandboxActivity.Sit;
                if (!string.IsNullOrEmpty(key) && FurnitureReservationTable.Shared.IsFree(key, 0))
                {
                    SandboxFurnitureNodes[key] = spatial;
                    list.Add(new SandboxCandidateSpot(key, activity, ToNumerics(spatial.GlobalPosition), IsFree: true));
                }
            }
            else if (spatial.HasMeta("fo4_base_type") && spatial.GetMeta("fo4_base_type").AsString() == CellCompiler.IdleMarkerBaseType)
            {
                var key = spatial.GetMeta("fo4_form_key", "").AsString();
                if (!string.IsNullOrEmpty(key) && FurnitureReservationTable.Shared.IsFree(key, 0))
                {
                    SandboxFurnitureNodes[key] = spatial;
                    list.Add(new SandboxCandidateSpot(key, SquadSandboxActivity.IdleMarker, ToNumerics(spatial.GlobalPosition), IsFree: true));
                }
            }
        }
        var count = node.GetChildCount();
        for (var i = 0; i < count && list.Count < 48; i++)
            ScanSandboxNode(node.GetChild(i), origin, leashSq, list, depth + 1);
    }

    private static void ApplyCatchUpTeleports(
        IReadOnlyList<SquadMemberEntry> members,
        Dictionary<string, Vector3> positions,
        Node3D player,
        double nowSeconds)
    {
        var playerPos = ToNumerics(player.GlobalPosition);
        var playerYaw = (float)player.GlobalRotation.Y;
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (!positions.TryGetValue(m.RefKey, out var pos)) continue;
            if (!SquadSupportRules.ShouldCatchUpTeleport(m, pos, playerPos, Roster.Config)) continue;
            var actor = ActorRegistry.Find(m.RefKey)?.Node;
            if (actor is null || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree()) continue;
            var dest = SquadSupportRules.CatchUpSpawnPosition(playerPos, playerYaw, i);
            actor.GlobalPosition = ToGodot(dest);
            positions[m.RefKey] = dest;
            ActiveMoveGoals.Remove(m.RefKey);
            Sandbox.ReleaseMember(m.RefKey);
            ActiveSandboxOccupants.Remove(m.RefKey);
            EmitBanter(m, SquadBanterEvent.CatchUp, nowSeconds);
        }
    }

    private static void RunAutoShareMedical(
        IReadOnlyList<SquadMemberEntry> members,
        string? stimKey,
        string? kitKey,
        double nowSeconds)
    {
        var ops = SquadSupportRules.PlanAutoShareMedical(members, stimKey, kitKey, squadInCombat: false, Roster.Config.AutoShareMedicalEnabled);
        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            var fromBag = ContainerLedger.Current.Find(op.FromRefKey);
            if (fromBag is null || !fromBag.Remove(op.ItemKey, op.Count)) continue;
            var toBag = ContainerLedger.Current.Find(op.ToRefKey) ?? ContainerLedger.Current.Freeze(op.ToRefKey, Array.Empty<ItemEntry>());
            toBag.Add(op.ItemKey, op.Count);
            ContainerLedger.Current.ReconcileHeld(op.FromRefKey, op.ItemKey);
            ContainerLedger.Current.ReconcileHeld(op.ToRefKey, op.ItemKey);
            if (Roster.Find(op.FromRefKey) is { } donor)
                EmitBanter(donor, SquadBanterEvent.MedShared, nowSeconds);
        }
    }

    private static void EmitBanter(SquadMemberEntry speaker, SquadBanterEvent banterEvent, double nowSeconds)
    {
        if (Banter.TryEmit(speaker, banterEvent, nowSeconds, Roster.Config.SquadBanterEnabled) is not { } line)
            return;
        MarkSpeaker(line.SpeakerRefKey, line.DurationSeconds);
        NpcDialoguePort.Current.PostSubtitle(line.Text, line.SpeakerName, line.DurationSeconds);
    }

    private static Dictionary<string, Vector3> CollectHostilePositions()
    {
        var map = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        var player = ActorRegistry.Player;
        if (player is null) return map;
        foreach (var npc in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(npc.Node) || !npc.Node.IsInsideTree() || ActorDetection.IsDead(npc)) continue;
            if (ActorRelations.Source.Between(player, npc) != ActorRelation.Enemy) continue;
            map[npc.RefKey] = ToNumerics(npc.Node.GlobalPosition);
        }
        return map;
    }

    private static Dictionary<string, Vector3> CollectLootPositions(Node3D player)
    {
        var map = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        if (player.GetTree() is not { } tree) return map;
        foreach (var node in tree.GetNodesInGroup("activators").OfType<Node3D>())
        {
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || !node.Visible) continue;
            var baseType = node.GetMeta("fo4_base_type", "").AsString();
            if (!ItemPickup.ItemBaseTypes.Contains(baseType)) continue;
            var key = node.GetMeta("fo4_form_key", "").AsString();
            if (string.IsNullOrEmpty(key) || ContainerLedger.Current.IsTaken(key)) continue;
            map[key] = ToNumerics(node.GlobalPosition);
        }
        return map;
    }

    private static bool DetectNarrowSpace(Node3D player)
    {
        if (player.GetWorld3D()?.DirectSpaceState is not { } space) return false;
        var origin = player.GlobalPosition + Godot.Vector3.Up * 1.1f;
        var yaw = (float)player.GlobalRotation.Y;
        var right = new Godot.Vector3(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        var leftQuery = PhysicsRayQueryParameters3D.Create(origin, origin - right * 1.4f);
        var rightQuery = PhysicsRayQueryParameters3D.Create(origin, origin + right * 1.4f);
        leftQuery.Exclude = new Godot.Collections.Array<Rid>();
        rightQuery.Exclude = new Godot.Collections.Array<Rid>();
        return space.IntersectRay(leftQuery).Count > 0 && space.IntersectRay(rightQuery).Count > 0;
    }

    private static List<SquadLoadoutSnapshot> BuildLoadoutSnapshots(SquadOwner owner, string? stimKey, string? kitKey)
    {
        var members = Roster.MembersFor(owner);
        var records = UiRecordSources.Current()?.Records;
        var list = new List<SquadLoadoutSnapshot>(members.Count);
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            var bag = ContainerLedger.Current.Find(m.RefKey);
            var actor = ActorRegistry.Find(m.RefKey)?.Node;
            var weaponName = ResolveActiveWeaponLabel(actor, m.RefKey, records, out var ammoCount);
            var activeWeaponKey = actor is not null && GodotObject.IsInstanceValid(actor) && actor.HasMeta("fo4_equipped_weapon")
                ? actor.GetMeta("fo4_equipped_weapon").AsString()
                : string.Empty;
            var activeAmmoKey = !string.IsNullOrEmpty(activeWeaponKey) ? WeaponRecords.Of(activeWeaponKey)?.AmmoKey : null;
            list.Add(new SquadLoadoutSnapshot(
                MemberRefKey: m.RefKey,
                DisplayName: m.DisplayName,
                ActiveWeaponName: weaponName,
                ActiveAmmoKey: activeAmmoKey,
                ActiveAmmoCount: ammoCount,
                StimpakCount: stimKey is null ? 0 : bag?.CountOf(stimKey) ?? 0,
                RepairKitCount: kitKey is null ? 0 : bag?.CountOf(kitKey) ?? 0,
                CarryWeightUsed: 0f,
                CarryWeightMax: 0f,
                NeedsRepairKit: m.Telemetry?.NeedsRepairKit ?? false));
        }
        return list;
    }

    private static void ExecuteTransfers(IReadOnlyList<SquadTransferOp> ops)
    {
        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            if (!string.Equals(op.FromRefKey, SquadLoadoutService.PlayerRefKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (!PlayerItems.Current.Spend(op.ItemKey, op.Count)) continue;
            var bag = ContainerLedger.Current.Find(op.ToRefKey) ?? ContainerLedger.Current.Freeze(op.ToRefKey, Array.Empty<ItemEntry>());
            bag.Add(op.ItemKey, op.Count);
            ContainerLedger.Current.ReconcileHeld(op.ToRefKey, op.ItemKey);
        }
    }

    private static string ResolveDisplayName(Node3D? npc, string refKey, string baseKey, IRecordReader? records)
    {
        if (npc is not null && GodotObject.IsInstanceValid(npc) && npc.HasMeta("fo4_base_name"))
        {
            var meta = npc.GetMeta("fo4_base_name").AsString();
            if (!string.IsNullOrWhiteSpace(meta)) return meta;
        }
        if (records is not null && !string.IsNullOrEmpty(baseKey) && records.Name(baseKey) is { Length: > 0 } name)
            return name;
        return refKey;
    }

    private static SquadPortraitKind DetectPortrait(Node3D npc, string refKey, string baseKey, bool isDogmeat, IRecordReader? records)
    {
        if (isDogmeat) return SquadPortraitKind.Dog;
        if (records is not null && !string.IsNullOrEmpty(baseKey))
        {
            var kwText = string.Join(" ", records.KeywordsOf(baseKey).Select(records.EditorId).OfType<string>());
            if (kwText.Contains("Robot", StringComparison.OrdinalIgnoreCase)) return SquadPortraitKind.Robot;
            if (kwText.Contains("Synth", StringComparison.OrdinalIgnoreCase)) return SquadPortraitKind.Synth;
            if (kwText.Contains("SuperMutant", StringComparison.OrdinalIgnoreCase)) return SquadPortraitKind.SuperMutant;
            if (kwText.Contains("Ghoul", StringComparison.OrdinalIgnoreCase)) return SquadPortraitKind.Ghoul;
        }
        return ContainerLedger.Current.Wearers.Frames.Any(pair => string.Equals(pair.Key, refKey, StringComparison.OrdinalIgnoreCase))
            ? SquadPortraitKind.PowerArmor
            : SquadPortraitKind.Human;
    }

    private static float ReadMemberRadFraction(Node3D? actor, string refKey, IRecordReader? records)
    {
        if (actor is null || !GodotObject.IsInstanceValid(actor)) return 0f;
        if (!PlayRecordAccess.TryReadActiveRecords(r => ActorValues.KeyFor(r, DamageResistanceProfile.RadiationExposureValue), out var radAvKey)
            || string.IsNullOrEmpty(radAvKey))
            return 0f;
        var runtime = PapyrusRuntime.Find(actor);
        double? raw = null;
        if (runtime?.Session?.Services?.ActorState is { } actors && actors.TryGetActorValue(refKey, radAvKey, out var entry))
            raw = entry.CurrentValue;
        else if (runtime is not null)
            raw = runtime.ActorValueOverlay.Get(refKey, radAvKey);
        if (raw is not { } rads || !double.IsFinite(rads) || rads <= 0.0) return 0f;
        return (float)Math.Clamp(rads / 1000.0, 0.0, 1.0);
    }

    private static string ResolveActiveWeaponLabel(Node3D? actor, string refKey, IRecordReader? records, out int ammoCount)
    {
        ammoCount = -1;
        if (actor is null || !GodotObject.IsInstanceValid(actor)) return string.Empty;
        var weaponKey = actor.HasMeta("fo4_equipped_weapon") ? actor.GetMeta("fo4_equipped_weapon").AsString() : string.Empty;
        if (string.IsNullOrEmpty(weaponKey)) return string.Empty;
        var info = WeaponRecords.Of(weaponKey);
        if (info?.AmmoKey is { Length: > 0 } ammoKey && ContainerLedger.Current.Find(refKey) is { } bag)
            ammoCount = bag.CountOf(ammoKey);
        return records?.Name(weaponKey) ?? records?.EditorId(weaponKey) ?? string.Empty;
    }

    private static Vector3 ToNumerics(Godot.Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static Godot.Vector3 ToGodot(Vector3 v) => new(v.X, v.Y, v.Z);
}
