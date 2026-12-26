using System;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class F4seWave3UiTests
{
    [Fact]
    public void PlaceEverywhere_RelaxesBlockedUnsupportedAndTerrainChecksWhenEnabled()
    {
        Assert.Equal(PlacementStatus.Blocked, PlaceEverywherePolicy.ResolvePlacement(PlacementStatus.Blocked, placeEverywhere: false));
        Assert.Equal(PlacementStatus.Valid, PlaceEverywherePolicy.ResolvePlacement(PlacementStatus.Blocked, placeEverywhere: true));
        Assert.Equal(PlacementStatus.Valid, PlaceEverywherePolicy.ResolvePlacement(PlacementStatus.Unsupported, placeEverywhere: true));
        Assert.Equal(PlacementStatus.Valid, PlaceEverywherePolicy.ResolvePlacement(PlacementStatus.NeedsTerrain, placeEverywhere: true));
        Assert.Equal(PlacementStatus.OutsideArea, PlaceEverywherePolicy.ResolvePlacement(PlacementStatus.OutsideArea, placeEverywhere: true, allowOutsideArea: false));
        Assert.Equal(PlacementStatus.Valid, PlaceEverywherePolicy.ResolvePlacement(PlacementStatus.OutsideArea, placeEverywhere: true, allowOutsideArea: true));
        Assert.Equal(PlacementStatus.BudgetFull, PlaceEverywherePolicy.ResolvePlacement(PlacementStatus.BudgetFull, placeEverywhere: true));
        Assert.Equal(10.0, PlaceEverywherePolicy.ClampScale(50.0));
        Assert.Equal(0.1, PlaceEverywherePolicy.ClampScale(0.01));
    }

    [Fact]
    public void TransferSettlements_ExportsAndImportsBlueprintJsonRoundTrip()
    {
        var sourceLedger = new BuiltObjectLedger();
        sourceLedger.Add("SanctuaryExt", "COBJ_Turret", "STAT_Turret", 10.5, 20.25, 3.0, 1.5, 0.1, 0.2, 1.25);
        sourceLedger.Add("SanctuaryExt", "COBJ_Bed", "FURN_Bed", -4.0, 8.0, 1.0, 0.0, 0.0, 0.0, 1.0);
        sourceLedger.Add("RedRocketExt", "COBJ_Fence", "STAT_Fence", 0, 0, 0, 0);

        var blueprint = SettlementBlueprint.Export(sourceLedger, "SanctuaryExt", "My Sanctuary", "Nomad");
        Assert.Equal(2, blueprint.Objects.Count);

        var json = blueprint.ToJson();
        Assert.True(SettlementBlueprint.TryFromJson(json, out var parsed, out var error), error);
        Assert.NotNull(parsed);
        Assert.Equal("My Sanctuary", parsed!.Name);
        Assert.Equal(2, parsed.Objects.Count);

        var targetLedger = new BuiltObjectLedger();
        targetLedger.Add("SanctuaryExt", "COBJ_Old", "STAT_Old", 1, 1, 1, 0);

        var imported = SettlementBlueprint.Import(targetLedger, parsed, clearCellFirst: true);
        Assert.Equal(2, imported);
        var sanctuaryObjects = targetLedger.InCell("SanctuaryExt").ToList();
        Assert.Equal(2, sanctuaryObjects.Count);
        Assert.Contains(sanctuaryObjects, o => o.Recipe == "COBJ_Turret" && Math.Abs(o.Scale - 1.25) < 1e-6);
    }

    [Fact]
    public void WheelMenu_SelectsSectorsFromAngleRotatesAndConfirms()
    {
        var wheel = new WheelMenuModel(8);
        var entries = new FavoriteEntry?[]
        {
            new("10mm Pistol"),
            new("Stimpak", Count: 5),
            new("Laser Rifle"),
            null,
            new("Frag Grenade", Count: 3),
        };
        wheel.Open(entries);
        Assert.True(wheel.IsOpen);

        // 12 o'clock (0, -1) -> sector 0; 3 o'clock (1, 0) -> sector 2; 6 o'clock (0, 1) -> sector 4
        Assert.Equal(0, wheel.SelectFromVector(0, -1));
        Assert.Equal(2, wheel.SelectFromVector(1, 0));
        Assert.Equal(4, wheel.SelectFromVector(0, 1));

        FavoriteEntry? activated = null;
        int activatedSector = -1;
        wheel.Activated += (sector, entry) => { activatedSector = sector; activated = entry; };

        Assert.True(wheel.Confirm());
        Assert.False(wheel.IsOpen);
        Assert.Equal(4, activatedSector);
        Assert.Equal("Frag Grenade", activated?.Name);
    }

    [Fact]
    public void ClassicHolsteredWeapons_ResolvesSlotsAndParsesIni()
    {
        const string ini = """
            [Settings]
            EnableWeaponDisplay = 1
            ShowInPowerArmor = 0
            ShowOnNPCs = 1
            fScale = 1.15
            fOffsetZ = -2.5
            """;

        var cfg = HolsteredWeaponConfig.ParseIni(ini);
        Assert.True(cfg.Enabled);
        Assert.False(cfg.ShowInPowerArmor);
        Assert.Equal(1.15, cfg.Scale);
        Assert.Equal(-2.5, cfg.OffsetZ);

        Assert.Equal(HolsteredWeaponSlot.HipRight, cfg.ResolveSlot("Pistol", isWeaponDrawn: false, inPowerArmor: false));
        Assert.Equal(HolsteredWeaponSlot.BackRifle, cfg.ResolveSlot("Rifle", isWeaponDrawn: false, inPowerArmor: false));
        Assert.Equal(HolsteredWeaponSlot.BackHeavy, cfg.ResolveSlot("Minigun", isWeaponDrawn: false, inPowerArmor: false));
        Assert.Equal(HolsteredWeaponSlot.Hidden, cfg.ResolveSlot("Rifle", isWeaponDrawn: true, inPowerArmor: false));
        Assert.Equal(HolsteredWeaponSlot.Hidden, cfg.ResolveSlot("Rifle", isWeaponDrawn: false, inPowerArmor: true));
    }

    [Fact]
    public void FriendlyFirePolicy_SuppressesStrayHitsUntilThresholdAndNeverSuppressesSneakAttacks()
    {
        var policy = new FriendlyFirePolicy { Enabled = true, MaxAccidentalHits = 3 };

        Assert.True(policy.ShouldSuppressHostility("Settler01", isAlreadyHostile: false, isPlayerSneaking: false));
        Assert.True(policy.ShouldSuppressHostility("Settler01", isAlreadyHostile: false, isPlayerSneaking: false));
        Assert.False(policy.ShouldSuppressHostility("Settler01", isAlreadyHostile: false, isPlayerSneaking: false));
        Assert.Equal(3, policy.HitCountFor("Settler01"));

        // Sneak attacks and already-hostile enemies are never suppressed
        Assert.False(policy.ShouldSuppressHostility("Settler02", isAlreadyHostile: false, isPlayerSneaking: true));
        Assert.False(policy.ShouldSuppressHostility("Raider01", isAlreadyHostile: true, isPlayerSneaking: false));

        policy.ResetActor("Settler01");
        Assert.Equal(0, policy.HitCountFor("Settler01"));
    }

    [Fact]
    public void Catalog_ClassifiesWave3PluginsAsExpected()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? catalogPath = null;
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "data", "mod_compat_catalog.json");
            if (File.Exists(candidate))
            {
                catalogPath = candidate;
                break;
            }
        }
        var catalog = catalogPath is not null && File.Exists(catalogPath)
            ? ModCompatibilityCatalog.LoadFromFile(catalogPath)
            : ModCompatibilityCatalog.BuiltIn();

        string[] emulatedIds = { "place-everywhere", "transfer-settlements", "wheel-menu", "classic-holstered-weapons", "hudframework" };
        foreach (var id in emulatedIds)
        {
            var rule = Assert.Single(catalog.Rules, r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ModCompatibilityAction.EmulateBuiltIn, rule.Action);
        }

        string[] suppressedIds = { "simple-offence-suppression", "achievements-mods-enabler" };
        foreach (var id in suppressedIds)
        {
            var rule = Assert.Single(catalog.Rules, r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ModCompatibilityAction.SuppressRedundant, rule.Action);
        }
    }
}
