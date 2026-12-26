using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Mods;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class SquadSandboxAndBanterTests
{
    [Fact]
    public void SandboxDirector_AssignsDistinctRealSpots_FavorsSpecialties_AndBreaksOnCombat()
    {
        var director = new SquadSandboxDirector();
        var members = new[]
        {
            new SquadMemberEntry("piper", "b", "Piper", SquadRole.Leader, SquadOwner.Local, false, SquadPortraitKind.Human, Specialty: SquadSpecialty.Medic),
            new SquadMemberEntry("sturges", "b", "Sturges", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human, Specialty: SquadSpecialty.PackMule),
            new SquadMemberEntry("dogmeat", "b", "Dogmeat", SquadRole.Dogmeat, SquadOwner.Local, true, SquadPortraitKind.Dog),
        };
        var spots = new[]
        {
            new SandboxCandidateSpot("chair_1", SquadSandboxActivity.Sit, new Vector3(2f, 0f, 1f), IsFree: true),
            new SandboxCandidateSpot("bench_1", SquadSandboxActivity.Workbench, new Vector3(3f, 0f, -1f), IsFree: true),
            new SandboxCandidateSpot("marker_1", SquadSandboxActivity.IdleMarker, new Vector3(4f, 0f, 2f), IsFree: true),
        };

        // Before idle trigger, following members stay in formation.
        var early = director.Update(members, spots, Vector3.Zero, 0f, false, false, false, SquadConfig.Default, 1.0, 1.0, out _, out _);
        Assert.Empty(early);

        // Once idle threshold passes, each squadmate claims a unique spot matching their specialty; Dogmeat sniffs!
        var active = director.Update(members, spots, Vector3.Zero, 0f, false, false, false, SquadConfig.Default, 3.0, 2.0, out _, out var started);
        Assert.Equal(3, active.Count);
        Assert.Equal(3, started.Count);
        Assert.Equal("chair_1", director.AssignmentFor("piper")?.SpotKey);
        Assert.Equal("bench_1", director.AssignmentFor("sturges")?.SpotKey);
        Assert.Equal("marker_1", director.AssignmentFor("dogmeat")?.SpotKey);
        Assert.Equal(3, active.Select(a => a.SpotKey).Distinct().Count());

        // Combat immediately releases every active sandbox assignment.
        var afterCombat = director.Update(members, spots, Vector3.Zero, 0f, false, false, squadInCombat: true, SquadConfig.Default, 4.0, 0.5, out var released, out _);
        Assert.Empty(afterCombat);
        Assert.Equal(3, released.Count);

        // With no furniture/markers nearby, Dogmeat sniffs around camp and humans patrol.
        var roaming = director.Update(members, [], Vector3.Zero, 0f, false, false, false, SquadConfig.Default, 10.0, 3.0, out _, out _);
        Assert.Equal(3, roaming.Count);
        Assert.Equal(SquadSandboxActivity.DogSniff, director.AssignmentFor("dogmeat")!.Activity);
        Assert.Equal(SquadSandboxActivity.Patrol, director.AssignmentFor("piper")!.Activity);
    }

    [Fact]
    public void BanterCoordinator_EnforcesGlobalAndPerEventCooldowns()
    {
        var banter = new SquadBanterCoordinator();
        var piper = new SquadMemberEntry("piper", "b", "Piper", SquadRole.Leader, SquadOwner.Local, false, SquadPortraitKind.Human);

        Assert.NotNull(banter.TryEmit(piper, SquadBanterEvent.CombatStart, 10.0, true));
        Assert.Null(banter.TryEmit(piper, SquadBanterEvent.SandboxSit, 12.0, true)); // Global cooldown.
        Assert.Null(banter.TryEmit(piper, SquadBanterEvent.CombatStart, 20.0, true)); // Event cooldown.
        Assert.NotNull(banter.TryEmit(piper, SquadBanterEvent.SandboxSit, 20.0, true)); // Different event past global cooldown.
        Assert.Null(banter.TryEmit(piper, SquadBanterEvent.CatchUp, 90.0, false)); // Disabled.
    }

    [Fact]
    public void SupportRules_CatchesUpBehindPlayer_AndAutoSharesMedicalFromMedicFirst()
    {
        var config = SquadConfig.Default;
        var lost = new SquadMemberEntry("a1", "b", "Ally", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human);
        var held = lost with { Order = SquadTacticalOrder.Hold };
        Assert.True(SquadSupportRules.ShouldCatchUpTeleport(lost, new Vector3(0f, 0f, 80f), Vector3.Zero, config));
        Assert.False(SquadSupportRules.ShouldCatchUpTeleport(held, new Vector3(0f, 0f, 80f), Vector3.Zero, config));

        var spawnBehind = SquadSupportRules.CatchUpSpawnPosition(Vector3.Zero, 0f, 0);
        Assert.True(spawnBehind.Z > 0f); // Behind forward (0,0,-1).

        // Tactical specialties scale formation spacing directly in SquadTacticalPlanner.
        var spacingMembers = new[]
        {
            new SquadMemberEntry("pt", "b", "Pointman", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human, Specialty: SquadSpecialty.Pointman),
            new SquadMemberEntry("ow", "b", "Overwatch", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human, Specialty: SquadSpecialty.Overwatch),
        };
        var spacingCtx = new SquadTickContext(
            Vector3.Zero, 0f, false, false, false, SquadFormation.Wedge, SquadConfig.Default,
            new Dictionary<string, Vector3> { ["pt"] = new(2f, 0f, 3f), ["ow"] = new(-2f, 0f, 3f) },
            new Dictionary<string, Vector3>(), new Dictionary<string, Vector3>(), []);
        var spacingDirs = SquadTacticalPlanner.PlanTick(spacingMembers, spacingCtx).ToDictionary(d => d.RefKey);
        Assert.True(spacingDirs["ow"].Goal.Length() > spacingDirs["pt"].Goal.Length());

        var members = new[]
        {
            new SquadMemberEntry("regular", "b", "Reg", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Human,
                Telemetry: SquadMemberTelemetry.Empty with { StimpakCount = 4 }),
            new SquadMemberEntry("medic", "b", "Curie", SquadRole.Ally, SquadOwner.Local, false, SquadPortraitKind.Synth,
                Telemetry: SquadMemberTelemetry.Empty with { StimpakCount = 2 }, Specialty: SquadSpecialty.Medic),
            new SquadMemberEntry("empty", "b", "Preston", SquadRole.Leader, SquadOwner.Local, false, SquadPortraitKind.Human,
                Telemetry: SquadMemberTelemetry.Empty with { StimpakCount = 0 }),
        };
        var ops = SquadSupportRules.PlanAutoShareMedical(members, "stimpak", "kit", squadInCombat: false, autoShareEnabled: true);
        Assert.Single(ops);
        Assert.Equal("medic", ops[0].FromRefKey); // Medic shares first!
        Assert.Equal("empty", ops[0].ToRefKey);
    }

    [Fact]
    public void ReviveCoordinator_PrioritizesMedicEvenWhenSlightlyFurther()
    {
        var coord = new SquadReviveCoordinator();
        var candidates = new[]
        {
            new SquadReviveCandidate("down", Vector3.Zero, IsDowned: true, NeedsRepairKit: false, InVehicle: false, IsAlive: true, 0, 0),
            new SquadReviveCandidate("close", new Vector3(6f, 0f, 0f), IsDowned: false, NeedsRepairKit: false, InVehicle: false, IsAlive: true, 1, 0, IsMedic: false),
            new SquadReviveCandidate("medic", new Vector3(8f, 0f, 0f), IsDowned: false, NeedsRepairKit: false, InVehicle: false, IsAlive: true, 1, 0, IsMedic: true),
        };
        var assigned = coord.UpdateAssignments(candidates, playerStimpaks: 0, playerRepairKits: 0, autoReviveEnabled: true, nowSeconds: 1.0);
        Assert.Single(assigned);
        Assert.Equal("medic", assigned[0].RescuerRefKey);
    }

    [Fact]
    public void HudAndSaveAndMods_SurfaceSpecialtyBadges_SandboxPills_AndNewSettings()
    {
        var roster = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
        roster.Recruit(new SquadRecruitRequest("curie", "b", "Curie", SquadOwner.Local, Portrait: SquadPortraitKind.Synth));
        roster.SetSpecialty("curie", SquadSpecialty.Medic);
        roster.UpdateTelemetry("curie", SquadMemberTelemetry.Empty with { SandboxActivity = SquadSandboxActivity.Workbench });

        var hud = new SquadHudModel();
        var snap = hud.Sync(roster, SquadOwner.Local);
        Assert.Equal("MED", snap.Cards[0].SpecialtyBadge);
        Assert.Equal("WORK", snap.Cards[0].StatusLabel);
        Assert.True(snap.Cards[0].IsSandboxing);

        // Save round-trip preserves Specialty.
        var saved = SquadSaveSection.Write(roster);
        var loaded = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
        SquadSaveSection.Apply(saved, loaded);
        Assert.Equal(SquadSpecialty.Medic, loaded.Find("curie")!.Specialty);

        // New settings persist through EngineModsPrefStore.
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"garden-squad-w2-{System.Guid.NewGuid():N}.json");
        try
        {
            var prefs1 = new EngineModsPrefStore(tempFile);
            var r1 = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
            var reg1 = new EngineModRegistry();
            reg1.RegisterProvider(new SquadModsProvider(r1, prefs1));
            var entry = reg1.FindById(SquadModsProvider.EntryId)!;
            entry.Settings.First(s => s.Id == "idle_sandbox").SetValue(EngineModValue.FromBool(false));
            entry.Settings.First(s => s.Id == "sandbox_leash_meters").SetValue(EngineModValue.FromNumber(20));
            entry.Settings.First(s => s.Id == "auto_share_meds").SetValue(EngineModValue.FromBool(false));
            entry.Settings.First(s => s.Id == "squad_banter").SetValue(EngineModValue.FromBool(false));
            entry.Settings.First(s => s.Id == "catchup_teleport").SetValue(EngineModValue.FromBool(false));

            var prefs2 = new EngineModsPrefStore(tempFile);
            var r2 = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
            _ = new SquadModsProvider(r2, prefs2);
            Assert.False(r2.Config.IdleSandboxEnabled);
            Assert.Equal(20f, r2.Config.SandboxLeashMeters);
            Assert.False(r2.Config.AutoShareMedicalEnabled);
            Assert.False(r2.Config.SquadBanterEnabled);
            Assert.False(r2.Config.CatchUpTeleportEnabled);
        }
        finally
        {
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }
}
