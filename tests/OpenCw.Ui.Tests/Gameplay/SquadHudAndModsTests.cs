using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Mods;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class SquadHudAndModsTests
{
    [Fact]
    public void SquadHudModel_ProjectsHealthRadsRolePortraitSpeakingAndWarnings()
    {
        var roster = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
        roster.Recruit(new SquadRecruitRequest("piper", "b", "Piper Wright", SquadOwner.Local, Portrait: SquadPortraitKind.Human));
        roster.Recruit(new SquadRecruitRequest("codsworth", "b", "Codsworth", SquadOwner.Local, Portrait: SquadPortraitKind.Robot));
        roster.Recruit(new SquadRecruitRequest("dogmeat", "b", "Dogmeat", SquadOwner.Local, IsDogmeat: true));

        roster.UpdateTelemetry("piper", new SquadMemberTelemetry(
            Health: 40f, MaxHealth: 100f, RadFraction: 0.25f, InCombat: true, IsStealthed: false,
            IsDowned: false, NeedsRepairKit: false, IsRevivingAlly: false, InVehicle: false,
            ActiveWeaponName: "10mm Pistol", AmmoCount: 5, StimpakCount: 0, RepairKitCount: 0,
            LowAmmoWarning: true, IsSpeaking: true));
        roster.UpdateTelemetry("codsworth", new SquadMemberTelemetry(
            Health: 0f, MaxHealth: 120f, RadFraction: 0f, InCombat: false, IsStealthed: false,
            IsDowned: true, NeedsRepairKit: true, IsRevivingAlly: false, InVehicle: false,
            ActiveWeaponName: "Flamer", AmmoCount: -1, StimpakCount: 0, RepairKitCount: 0,
            LowAmmoWarning: false, IsSpeaking: false));

        var hud = new SquadHudModel();
        var snap = hud.Sync(roster, SquadOwner.Local, activeSharedPerkCount: 2);
        Assert.True(snap.Visible);
        Assert.Equal(2, snap.ActivePerkCount);
        Assert.Equal(3, snap.Cards.Count);

        Assert.Equal("LDR", snap.Cards[0].RoleBadge);
        Assert.Equal(0.4f, snap.Cards[0].HealthFraction, 3);
        Assert.Equal(0.25f, snap.Cards[0].RadFraction, 3);
        Assert.True(snap.Cards[0].IsSpeaking);
        Assert.True(snap.Cards[0].LowAmmoWarning);
        Assert.True(snap.Cards[0].LowMedicalWarning);
        Assert.Equal("COMBAT", snap.Cards[0].StatusLabel);

        Assert.Equal("RB", snap.Cards[1].PortraitGlyph);
        Assert.True(snap.Cards[1].IsDowned);
        Assert.Equal("REPAIR", snap.Cards[1].StatusLabel);

        Assert.Equal("K9", snap.Cards[2].RoleBadge);
        Assert.Equal("K9", snap.Cards[2].PortraitGlyph);

        hud.Tick(0.5);
        Assert.InRange(hud.DownedPulseAlpha, 0.5, 1.0);
        Assert.Equal(HudAnchor.TopRight, SquadHudModel.AnchorFor(SquadHudPosition.TopRight));
    }

    [Fact]
    public void CommandWheel_CyclesWrapsAndBuildsScopedCommand()
    {
        var wheel = new SquadCommandWheelModel();
        wheel.Open();
        Assert.True(wheel.IsOpen);
        wheel.Step(-1);
        Assert.Equal("loot", wheel.Selected.Id);
        wheel.SelectIndex(2);
        var cmd = wheel.BuildCommand(SquadOwner.Local, isHostAuthority: true, targetRefKey: "raider_1");
        Assert.Equal(SquadTacticalOrder.Flank, cmd.Order);
        Assert.Equal(SquadEngagementMode.Aggressive, cmd.Engagement);
        Assert.Equal("raider_1", cmd.TargetRefKey);
        wheel.Close();
        Assert.False(wheel.IsOpen);
    }

    [Fact]
    public void SquadModsProvider_RegistersViaEngineModRegistryAndMutatesRosterConfig()
    {
        var roster = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
        var registry = new EngineModRegistry();
        registry.RegisterProvider(new SquadModsProvider(roster));

        var entry = registry.FindById(SquadModsProvider.EntryId);
        Assert.NotNull(entry);
        Assert.Equal(EngineModCategory.Engine, entry!.Category);

        EngineModSetting Setting(string id) => entry.Settings.First(s => s.Id == id);
        Setting("max_extra_allies").SetValue(EngineModValue.FromNumber(8));
        Setting("unlimited_squad").SetValue(EngineModValue.FromBool(true));
        Setting("dogmeat_free_slot").SetValue(EngineModValue.FromBool(false));
        Setting("auto_revive").SetValue(EngineModValue.FromBool(false));
        Setting("hud_position").SetValue(EngineModValue.FromChoice("top_right"));
        Setting("default_formation").SetValue(EngineModValue.FromChoice("flank_arc"));
        Setting("hud_compact").SetValue(EngineModValue.FromBool(true));

        Assert.Equal(8, roster.Config.MaxExtraAllies);
        Assert.True(roster.Config.UnlimitedSquad);
        Assert.False(roster.Config.DogmeatFreeSlot);
        Assert.False(roster.Config.AutoReviveEnabled);
        Assert.Equal(SquadHudPosition.TopRight, roster.Config.HudPosition);
        Assert.Equal(SquadFormation.FlankArc, roster.Config.DefaultFormation);
        Assert.True(roster.Config.HudCompactMode);

        // Shared provider must auto-register into EngineModRegistry.Shared.
        Assert.NotNull(EngineModRegistry.Shared.FindById(SquadModsProvider.EntryId));
    }

    [Fact]
    public void SquadModsProvider_PersistsSettingsAcrossRestartViaPrefStore()
    {
        var tempFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"garden-squad-prefs-{System.Guid.NewGuid():N}.json");
        try
        {
            var prefs1 = new EngineModsPrefStore(tempFile);
            var roster1 = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
            var registry1 = new EngineModRegistry();
            registry1.RegisterProvider(new SquadModsProvider(roster1, prefs1));
            var entry1 = registry1.FindById(SquadModsProvider.EntryId)!;
            entry1.Settings.First(s => s.Id == "max_extra_allies").SetValue(EngineModValue.FromNumber(9));
            entry1.Settings.First(s => s.Id == "hud_position").SetValue(EngineModValue.FromChoice("bottom_left"));
            entry1.Settings.First(s => s.Id == "auto_loot_scavenge").SetValue(EngineModValue.FromBool(true));

            var prefs2 = new EngineModsPrefStore(tempFile);
            var roster2 = new SquadRoster(new CompanionRoster(), SquadOwner.Local);
            var _ = new SquadModsProvider(roster2, prefs2);
            Assert.Equal(9, roster2.Config.MaxExtraAllies);
            Assert.Equal(SquadHudPosition.BottomLeft, roster2.Config.HudPosition);
            Assert.True(roster2.Config.AutoLootScavenge);
        }
        finally
        {
            if (System.IO.File.Exists(tempFile)) System.IO.File.Delete(tempFile);
        }
    }

    [Fact]
    public void HudState_ExposesSquadAndWheelAndTicksPulse()
    {
        var state = new HudState();
        state.Tick(0.25);
        Assert.NotNull(state.Squad);
        Assert.NotNull(state.SquadWheel);
        Assert.InRange(state.Squad.DownedPulseAlpha, 0.5, 1.0);
    }
}
