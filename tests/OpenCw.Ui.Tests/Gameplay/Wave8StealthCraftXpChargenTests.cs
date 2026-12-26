using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class Wave8StealthCraftXpChargenTests
{
    [Fact]
    public void WeaponNoiseMath_applies_sound_level_and_multiplier()
    {
        Assert.Equal(25f, WeaponNoiseMath.ApplyWeaponModifiers(25f, WeaponNoiseMath.SoundLevelLoud, 1f), 4);
        Assert.Equal(25f * 0.65f, WeaponNoiseMath.ApplyWeaponModifiers(25f, WeaponNoiseMath.SoundLevelNormal, 1f), 4);
        Assert.Equal(25f * 0.35f, WeaponNoiseMath.ApplyWeaponModifiers(25f, WeaponNoiseMath.SoundLevelQuiet, 1f), 4);
        Assert.Equal(25f * 0.15f, WeaponNoiseMath.ApplyWeaponModifiers(25f, WeaponNoiseMath.SoundLevelSilent, 1f), 4);
        Assert.Equal(25f * 1.5f, WeaponNoiseMath.ApplyWeaponModifiers(25f, WeaponNoiseMath.SoundLevelVeryLoud, 1f), 4);
        Assert.Equal(25f * 0.15f * 0.5f, WeaponNoiseMath.ApplyWeaponModifiers(25f, WeaponNoiseMath.SoundLevelSilent, 0.5f), 4);
        Assert.Equal(0f, WeaponNoiseMath.ApplyWeaponModifiers(0f, WeaponNoiseMath.SoundLevelLoud, 1f));
        Assert.Equal(0f, WeaponNoiseMath.ApplyWeaponModifiers(float.NaN, WeaponNoiseMath.SoundLevelLoud, 1f));
    }

    [Fact]
    public void Hearing_attenuation_uses_sneak_max_distance_instead_of_splash_gmsts()
    {
        var tracker = new StealthTracker(StealthTunables.Default);
        float atZero = tracker.HearingGain(new HearingQuery(25f, 0f, true, false));
        float atTenMeters = tracker.HearingGain(new HearingQuery(25f, 10f, true, false));
        float atTenExterior = tracker.HearingGain(new HearingQuery(25f, 10f, true, false, Exterior: true));
        float beyondMax = tracker.HearingGain(new HearingQuery(25f, 100f, true, false));

        // 10m is well inside the default 4096 FO4-unit (~58.5m) detection radius so it must retain strong loudness.
        Assert.True(atTenMeters > atZero * 0.7f, $"Expected >70% at 10m, got {atTenMeters} vs {atZero}");
        Assert.True(atTenExterior > atTenMeters);
        Assert.Equal(0f, beyondMax);
    }

    [Fact]
    public void HolotapeTerminalSource_ejects_preinserted_tape_once()
    {
        var reader = new FakeRecordReader();
        const string tapeId = "000010:Fallout4.esm";
        reader.Add(tapeId, "NOTE", "FieldLog", "Field Log").Scalars["NOTE\\Type"] = "0";
        reader.Records[tapeId].Links["SNAM"] = ["000011:Fallout4.esm"];

        var inner = new StubTerminalSource("root");
        var ejected = new List<(string Terminal, string Tape)>();
        var source = new HolotapeTerminalSource(
            inner,
            reader,
            carried: () => [],
            inserted: _ => [tapeId],
            ejected: (terminalId, tape) => ejected.Add((terminalId, tape.Key)));

        source.Open("term1");
        var root = source.Node("term1", "root")!;
        Assert.Contains(root.Entries, e => e.Id == HolotapeTerminalSource.EjectPrefix + tapeId);

        source.EntryRun("term1", "root", HolotapeTerminalSource.EjectPrefix + tapeId);
        source.EntryRun("term1", "root", HolotapeTerminalSource.EjectPrefix + tapeId);

        Assert.Single(ejected);
        Assert.Equal(("term1", tapeId), ejected[0]);
        var after = source.Node("term1", "root")!;
        Assert.DoesNotContain(after.Entries, e => e.Id == tapeId || e.Id == HolotapeTerminalSource.EjectPrefix + tapeId);
    }

    [Fact]
    public void ItemScrap_and_WorkshopScrap_apply_scrap_scalar_perk_callback()
    {
        const string item = "000100:Fallout4.esm";
        const string list = "000101:Fallout4.esm";
        const string recipe = "000102:Fallout4.esm";
        const string cmpo = "000103:Fallout4.esm";
        const string scalarGlobal = "000104:Fallout4.esm";
        const string scrapMisc = "000105:Fallout4.esm";
        const string benchKw = "000106:Fallout4.esm";

        var reader = new FakeRecordReader();
        reader.Add(item, "WEAP", "TestGun", "Test Gun");
        reader.Add(list, "FLST", "TestGunList", "Test Gun List").Lists["FLST\\Items"] = [item];
        var rec = reader.Add(recipe, "COBJ", "ScrapGun", "Scrap Gun");
        rec.Recipe = new RecipeRecord("", list, [], [new ComponentPart(cmpo, 2)], 1, null, "");
        rec.Lists[RecordRows.RecipeComponentObjectPath] = [cmpo];
        rec.Lists[RecordRows.RecipeComponentCountPath] = ["2"];
        var comp = reader.Add(cmpo, "CMPO", "Screws", "Screws");
        comp.Scalars["CMPO\\ModScrapScalar"] = scalarGlobal;
        comp.Scalars[RecordRows.ComponentScrapItemPath] = scrapMisc;
        reader.Add(scrapMisc, "MISC", "LooseScrews", "Loose Screws");

        // Without perk, base scalar 0.0 yields nothing.
        var noPerk = ItemScrap.Yield(reader, item, [], 1.0, _ => 0.0);
        Assert.NotNull(noPerk);
        Assert.Empty(noPerk!);

        // With Scrapper perk lifting 0.0 scalar -> 1.0, yields 2 screws.
        var withPerk = ItemScrap.Yield(reader, item, [], 1.0, _ => 0.0, (_, baseVal) => baseVal <= 0.0 ? 1.0 : baseVal);
        Assert.NotNull(withPerk);
        Assert.Single(withPerk!);
        Assert.Equal(2, withPerk![0].Needed);

        // WorkshopScrapRules applies countMultiplier and scrapScalar.
        const string stat = "000107:Fallout4.esm";
        reader.Add(stat, "STAT", "TestObj", "Test Obj");
        var wsRecipe = reader.Add("000108:Fallout4.esm", "COBJ", "WsObj", "Ws Obj");
        wsRecipe.Recipe = new RecipeRecord(benchKw, stat, [], [new ComponentPart(cmpo, 2)], 1, null, "");
        wsRecipe.Lists[RecordRows.RecipeComponentObjectPath] = [cmpo];
        wsRecipe.Lists[RecordRows.RecipeComponentCountPath] = ["2"];

        var wsNoPerk = new WorkshopScrapRules(reader, [benchKw], global: _ => 0.0);
        Assert.Empty(wsNoPerk.TargetFor("ref1", stat)!.Yield);

        var wsWithPerk = new WorkshopScrapRules(
            reader,
            [benchKw],
            global: _ => 0.0,
            countMultiplier: () => 1.5,
            scrapScalar: (_, baseVal) => baseVal <= 0.0 ? 1.0 : baseVal);
        var yield = wsWithPerk.TargetFor("ref1", stat)!.Yield;
        Assert.Single(yield);
        Assert.Equal(3, yield[0].Needed);
    }

    [Fact]
    public void Tag_for_search_markers_appear_across_loot_container_barter_and_scrapper_rank2()
    {
        var previousChecker = ComponentSearchTags.ItemTagChecker;
        ComponentSearchTags.Current.Clear();
        try
        {
            const string itemId = "000200:Fallout4.esm";
            ComponentSearchTags.ItemTagChecker = id => string.Equals(id, itemId, StringComparison.OrdinalIgnoreCase);

            var quick = QuickLoot.RowText(new ContainerStack(itemId, "Desk Fan", 1));
            Assert.Contains(ComponentSearchTags.TagGlyph, quick);

            var barter = BarterViewProjection.TextOf(new BarterRow(BarterSide.Vendor, itemId, "Desk Fan", 2, 0, 10, Tagged: true));
            Assert.Contains(ComponentSearchTags.TagGlyph, barter);

            Assert.False(ComponentSearchTags.ShouldHighlightForScrapper(itemId, 1));
            Assert.True(ComponentSearchTags.ShouldHighlightForScrapper(itemId, 2));

            ComponentSearchTags.Current.SetTagged("cmpo:screws", true, "Screws");
            Assert.True(ComponentSearchTags.Current.IsTagged("cmpo:screws"));
            Assert.False(ComponentSearchTags.Current.Toggle("   "));
        }
        finally
        {
            ComponentSearchTags.ItemTagChecker = previousChecker;
            ComponentSearchTags.Current.Clear();
        }
    }

    [Fact]
    public void PlayerStats_covers_all_five_categories_and_persists_counters()
    {
        Assert.Equal(
            [PlayerStats.CategoryGeneral, PlayerStats.CategoryQuest, PlayerStats.CategoryCombat, PlayerStats.CategoryCrafting, PlayerStats.CategoryCrime],
            PlayerStats.Categories);

        var stats = new PlayerStats();
        Assert.True(stats.Add(PlayerStats.LocationsDiscovered, 3));
        Assert.True(stats.Add(PlayerStats.QuestsCompleted, 2));
        Assert.True(stats.Add(PlayerStats.LegendaryEnemiesKilled, 1));
        Assert.True(stats.Add(PlayerStats.ItemsScrapped, 5));
        Assert.True(stats.Add(PlayerStats.PocketsPicked, 4));

        var sections = stats.Sections();
        var loaded = new PlayerStats();
        loaded.Apply(sections);

        Assert.Equal(3, loaded.Count(PlayerStats.LocationsDiscovered));
        Assert.Equal(2, loaded.Count(PlayerStats.QuestsCompleted));
        Assert.Equal(1, loaded.Count(PlayerStats.LegendaryEnemiesKilled));
        Assert.Equal(5, loaded.Count(PlayerStats.ItemsScrapped));
        Assert.Equal(4, loaded.Count(PlayerStats.PocketsPicked));

        var log = PlayerDataLogs.Statistics(loaded)!;
        Assert.Equal(5, log.Categories.Count);
        Assert.Contains(log.Categories, c => c.Name == PlayerStats.CategoryGeneral);
        Assert.Contains(log.Categories, c => c.Name == PlayerStats.CategoryQuest);
        Assert.Contains(log.Categories, c => c.Name == PlayerStats.CategoryCombat);
        Assert.Contains(log.Categories, c => c.Name == PlayerStats.CategoryCrafting);
        Assert.Contains(log.Categories, c => c.Name == PlayerStats.CategoryCrime);
    }

    [Fact]
    public void IdiotSavant_and_LoversEmbrace_scale_xp_and_activate_rank3_buff()
    {
        var state = new IdiotSavantState();
        Assert.Equal(0.11, IdiotSavantState.ProcChanceForIntelligence(1), 6);
        Assert.Equal(0.01, IdiotSavantState.ProcChanceForIntelligence(11), 6);
        Assert.Equal(0.01, IdiotSavantState.ProcChanceForIntelligence(15), 6);

        // Lover's Embrace adds +15%.
        state.ActivateLoversEmbrace(100.0);
        Assert.Equal(115.0, state.ResolveExperience(100.0, 0, 5, 0.5, 110.0, isKill: false, out var noneProc), 4);
        Assert.Null(noneProc);

        // Rank 3 non-kill proc gives 5x XP AND activates 60s 3x kill-XP buff.
        var procXp = state.ResolveExperience(100.0, 3, 1, 0.05, 110.0, isKill: false, out var proc);
        Assert.NotNull(proc);
        Assert.True(proc!.Value.ActivatedKillBuff);
        Assert.Equal(100.0 * 1.15 * 5.0, procXp, 4);
        Assert.True(state.IsKillBuffActive(150.0));
        Assert.False(state.IsKillBuffActive(171.0));

        // Kill during Rank 3 window gets 3x kill XP (plus Lover's Embrace).
        var killXp = state.ResolveExperience(100.0, 3, 1, 0.99, 140.0, isKill: true, out _);
        Assert.Equal(100.0 * 1.15 * 3.0, killXp, 4);
    }

    [Fact]
    public void CompanionAffinity_persists_romanced_flag()
    {
        var store = new CompanionAffinityStore();
        store.SetRomanced("comp1", true);
        Assert.True(store.IsRomanced("comp1"));
        var loaded = new CompanionAffinityStore();
        loaded.Apply(store.Sections());
        Assert.True(loaded.IsRomanced("comp1"));
    }

    [Fact]
    public void SpecialBook_seeds_with_bonus_points_and_hides_name()
    {
        var model = SpecialAllocationFactory.CreateModel();
        var current = new Dictionary<string, double>
        {
            ["Strength"] = 4, ["Perception"] = 4, ["Endurance"] = 4, ["Charisma"] = 4,
            ["Intelligence"] = 4, ["Agility"] = 4, ["Luck"] = 4,
        };
        Assert.True(model.SeedWithBonusPoints(id => current[id], 1));
        Assert.Equal(1, model.Remaining);
        Assert.True(model.Increment("Intelligence"));
        Assert.Equal(0, model.Remaining);
        Assert.Equal(AllocationConfirm.Confirmed, model.TryConfirm());

        var hiddenController = SpecialAllocationFactory.CreateController(SpecialAllocationFactory.CreateModel(), "Nate", hideName: true);
        Assert.Null(hiddenController.NameModel);

        var maxedModel = SpecialAllocationFactory.CreateModel();
        var originalPool = maxedModel.Pool;
        var allMax = new Dictionary<string, double>
        {
            ["Strength"] = 10, ["Perception"] = 10, ["Endurance"] = 10, ["Charisma"] = 10,
            ["Intelligence"] = 10, ["Agility"] = 10, ["Luck"] = 10,
        };
        Assert.False(maxedModel.SeedWithBonusPoints(id => allMax[id], 1));
        Assert.Equal(originalPool, maxedModel.Pool);
    }

    [Fact]
    public void IdiotSavant_persists_buff_remaining_seconds_and_clears_on_missing_section()
    {
        var state = new IdiotSavantState();
        state.ActivateLoversEmbrace(100.0, 120.0);
        state.ActivateRank3KillBuff(100.0, 45.0);

        var sections = state.Sections(110.0);
        Assert.True(sections.ContainsKey(IdiotSavantState.SectionName));

        var loaded = new IdiotSavantState();
        loaded.Apply(sections, 500.0);
        Assert.Equal(110.0, loaded.LoversEmbraceRemainingSeconds(500.0), 4);
        Assert.Equal(35.0, loaded.KillBuffRemainingSeconds(500.0), 4);

        loaded.Apply(new Dictionary<string, byte[]>(), 500.0);
        Assert.False(loaded.HasActiveBuff(500.0));
    }

    [Fact]
    public void ExamineArt_and_WorkbenchController_tag_missing_requirements()
    {
        var need = new BenchNeed("Screws", 1, 3, Tagged: true, ComponentId: "cmpo:screws");
        Assert.Contains(ComponentSearchTags.TagGlyph, OpenCommonwealth.Services.Ui.Swf.ExamineArt.NeedText(need));
        Assert.Contains(ComponentSearchTags.TagGlyph, OpenCommonwealth.Services.Ui.Swf.ExamineArt.ComponentText(need));
        Assert.Contains(OpenCommonwealth.Services.Ui.Swf.ExamineArt.Hints(WorkbenchView.Options, tag: true),
            h => h.Action == MenuInputAction.Compare && h.Label == OpenCommonwealth.Services.Ui.Swf.ExamineArt.TagKey);

        ComponentSearchTags.Current.Clear();
        try
        {
            var recipes = new StubMissingNeedRecipes("cmpo:screws", "Screws");
            var controller = new WorkbenchController(recipes);
            Assert.True(controller.Handle(MenuInputAction.Accept)); // Targets -> Slots
            Assert.True(controller.Handle(MenuInputAction.Accept)); // Slots -> Options
            Assert.True(controller.CanTagMissingSelected);
            Assert.Contains(controller.Hints, h => h.Action == MenuInputAction.Compare);

            Assert.True(controller.Handle(MenuInputAction.Compare));
            Assert.True(ComponentSearchTags.Current.IsTagged("cmpo:screws"));

            Assert.True(controller.Handle(MenuInputAction.Compare));
            Assert.False(ComponentSearchTags.Current.IsTagged("cmpo:screws"));
        }
        finally
        {
            ComponentSearchTags.Current.Clear();
        }
    }

    [Fact]
    public void HolotapeTerminalSource_keeps_tape_when_tryEject_returns_false()
    {
        var reader = new FakeRecordReader();
        const string tapeId = "000020:Fallout4.esm";
        reader.Add(tapeId, "NOTE", "LockedLog", "Locked Log").Scalars["NOTE\\Type"] = "0";
        reader.Records[tapeId].Links["SNAM"] = ["000021:Fallout4.esm"];

        var allow = false;
        var source = new HolotapeTerminalSource(
            new StubTerminalSource("root"),
            reader,
            carried: () => [],
            inserted: _ => [tapeId],
            tryEject: (_, _) => allow);

        source.Open("term2");
        source.EntryRun("term2", "root", HolotapeTerminalSource.EjectPrefix + tapeId);
        Assert.Contains(source.Node("term2", "root")!.Entries, e => e.Id == HolotapeTerminalSource.EjectPrefix + tapeId);

        allow = true;
        source.EntryRun("term2", "root", HolotapeTerminalSource.EjectPrefix + tapeId);
        Assert.DoesNotContain(source.Node("term2", "root")!.Entries, e => e.Id == HolotapeTerminalSource.EjectPrefix + tapeId);
    }

    private sealed class StubMissingNeedRecipes(string compId, string compName) : IWorkbenchRecipes
    {
        public string Title => "Bench";
        public string ApplyVerb => "Build";
        public string Stamp => "1";
        public IReadOnlyList<WorkbenchTarget> Targets => [new("t1", "Pistol")];
        public IReadOnlyList<WorkbenchSlot> SlotsOf(string targetId) => [new("s1", "Receiver")];
        public IReadOnlyList<WorkbenchOption> OptionsOf(string targetId, string slotId) => [new("o1", "Advanced")];
        public IReadOnlyList<WorkshopMaterial> Requirements(string targetId, string slotId, string optionId) =>
            [new(compId, compName, 3)];
        public int AvailableCount(string componentId) => 1;
        public WorkbenchOptionState StateOf(string targetId, string slotId, string optionId) => WorkbenchOptionState.LackingMaterials;
        public ActionResult Craft(string targetId, string slotId, string optionId) => new(false);
    }

    [Fact]
    public void VaultExitRebuildState_keeps_unchanged_fields_and_prunes_invalid_perks()
    {
        var initial = new Dictionary<string, int> { ["Strength"] = 6, ["Intelligence"] = 5 };
        var state = new VaultExitRebuildState("Nate", initial, "PresetA", "Male");
        state.ApplySpecialEdit(new Dictionary<string, int> { ["Strength"] = 3 });
        Assert.Equal("Nate", state.Name);
        Assert.Equal("PresetA", state.AppearancePreset);
        Assert.True(state.SpecialEdited);
        Assert.False(state.NameEdited);

        var owned = new Dictionary<string, int> { ["Armorer"] = 2, ["Hacker"] = 1 };
        var reqs = new[]
        {
            new PerkSpecialRequirement("Armorer", "Strength", 4),
            new PerkSpecialRequirement("Hacker", "Intelligence", 4),
        };
        var removed = new List<string>();
        var validation = state.ValidateAndPrunePerks(owned, reqs, removed.Add);
        Assert.Equal(["Armorer"], validation.InvalidPerkIds);
        Assert.Equal(2, validation.RefundedPerkPoints);
        Assert.Equal(["Armorer"], removed);
    }

    private sealed class StubTerminalSource(string rootNode) : ITerminalSource
    {
        public TerminalOpening Open(string terminalId) => new(TerminalOpenStatus.Open, rootNode);
        public TerminalNode? Node(string terminalId, string nodeId) =>
            nodeId == rootNode ? new TerminalNode(rootNode, "Root", "Body", "", []) : null;
        public bool IsValid(string terminalId) => true;
        public void EntryRun(string terminalId, string nodeId, string entryId) { }
        public void HackFinished(string terminalId, HackingOutcome outcome) { }
    }
}
