using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class BarterCraftProgressionParityTests
{
    private const string CompanionA = "0001CA7D:Fallout4.esm";
    private const string IdolizedPerk = "0001D249:Fallout4.esm";

    [Fact]
    public void CompanionAffinity_tracks_thresholds_cooldowns_perks_and_save_roundtrip()
    {
        var store = new CompanionAffinityStore();
        store.RegisterProfile(CompanionA, new CompanionAffinityProfile(
            new Dictionary<string, AffinityReaction>(StringComparer.OrdinalIgnoreCase)
            {
                ["Lockpick"] = AffinityReaction.Like,
                ["Generous"] = AffinityReaction.Love,
                ["Theft"] = AffinityReaction.Dislike,
                ["Murder"] = AffinityReaction.Hate,
            },
            IdolizedPerkId: IdolizedPerk));

        var crossed = new List<(AffinityThreshold From, AffinityThreshold To)>();
        store.ThresholdCrossed += (_, from, to) => crossed.Add((from, to));

        var r1 = store.SendAffinityEvent(CompanionA, "Lockpick", nowGameHours: 10.0);
        Assert.False(r1.BlockedByCooldown);
        Assert.Equal(AffinityReaction.Like, r1.Reaction);
        Assert.Equal(15.0, r1.NewAffinity, 6);
        Assert.Equal(AffinityThreshold.Neutral, r1.NewThreshold);

        var r2 = store.SendAffinityEvent(CompanionA, "Lockpick", nowGameHours: 11.0);
        Assert.True(r2.BlockedByCooldown);
        Assert.Equal(15.0, store.GetAffinity(CompanionA), 6);

        var r3 = store.SendAffinityEvent(CompanionA, "Lockpick", nowGameHours: 12.5);
        Assert.False(r3.BlockedByCooldown);
        Assert.Equal(30.0, r3.NewAffinity, 6);

        var rHate = store.SendAffinityEvent(CompanionA, "Murder", nowGameHours: 12.5);
        Assert.Equal(-5.0, rHate.NewAffinity, 6);

        Assert.Equal(AffinityThreshold.Hated, CompanionAffinityStore.ThresholdOf(-1000));
        Assert.Equal(AffinityThreshold.Disliked, CompanionAffinityStore.ThresholdOf(-500));
        Assert.Equal(AffinityThreshold.Neutral, CompanionAffinityStore.ThresholdOf(0));
        Assert.Equal(AffinityThreshold.Liked, CompanionAffinityStore.ThresholdOf(500));
        Assert.Equal(AffinityThreshold.Admired, CompanionAffinityStore.ThresholdOf(750));
        Assert.Equal(AffinityThreshold.Idolized, CompanionAffinityStore.ThresholdOf(1000));

        var granted = new List<string>();
        store.SetAffinity(CompanionA, 980.0, granted.Add);
        Assert.Equal(AffinityThreshold.Admired, store.GetThreshold(CompanionA));
        Assert.Empty(granted);

        var rIdol = store.SendAffinityEvent(CompanionA, "Generous", nowGameHours: 20.0, grantPerk: granted.Add);
        Assert.Equal(1000.0, rIdol.NewAffinity, 6);
        Assert.Equal(AffinityThreshold.Idolized, rIdol.NewThreshold);
        Assert.True(rIdol.ThresholdCrossed);
        Assert.Equal(IdolizedPerk, rIdol.GrantedPerkId);
        Assert.Equal([IdolizedPerk], granted);
        Assert.Contains((AffinityThreshold.Admired, AffinityThreshold.Idolized), crossed);

        var sections = store.Sections();
        Assert.True(sections.ContainsKey(CompanionAffinityStore.SectionName));
        var restored = new CompanionAffinityStore();
        restored.Apply(sections);
        Assert.Equal(1000.0, restored.GetAffinity(CompanionA), 6);
        Assert.Equal(AffinityThreshold.Idolized, restored.GetThreshold(CompanionA));
        Assert.Equal(IdolizedPerk, restored.GetGrantedPerk(CompanionA));
        Assert.True(restored.HasReached(CompanionA, AffinityThreshold.Idolized));
    }

    [Fact]
    public void SleepWait_grants_well_rested_only_on_owned_clean_bed_sleep()
    {
        var now = new GameClock(1, 600);

        var ownedBed = SleepWaitService.Apply(new SleepWaitContext
        {
            Mode = WaitMode.Sleep,
            Hours = 8,
            BedIsSleepFurniture = true,
            BedOwned = true,
            BedType = SleepBedType.Bed,
        }, now);
        Assert.False(ownedBed.Blocked);
        Assert.True(ownedBed.RestoresCondition);
        Assert.True(ownedBed.GrantsWellRested);

        var sleepingBag = SleepWaitService.Apply(new SleepWaitContext
        {
            Mode = WaitMode.Sleep,
            Hours = 3,
            BedIsSleepFurniture = true,
            BedOwned = true,
            BedType = SleepBedType.SleepingBag,
        }, now);
        Assert.False(sleepingBag.Blocked);
        Assert.True(sleepingBag.RestoresCondition);
        Assert.False(sleepingBag.GrantsWellRested);

        var unownedBed = SleepWaitService.Apply(new SleepWaitContext
        {
            Mode = WaitMode.Sleep,
            Hours = 8,
            BedIsSleepFurniture = true,
            BedOwned = false,
            BedType = SleepBedType.Bed,
        }, now);
        Assert.False(unownedBed.GrantsWellRested);

        var wait = SleepWaitService.Apply(new SleepWaitContext
        {
            Mode = WaitMode.Wait,
            Hours = 4,
        }, now);
        Assert.False(wait.RestoresCondition);
        Assert.False(wait.GrantsWellRested);
    }

    [Fact]
    public void LevelUp_max_health_scales_with_endurance()
    {
        var curve = new PlayerVitalsCurve();
        var level1End5 = curve.MaxHealthFor(endurance: 5, level: 1);
        var level2End5 = curve.MaxHealthFor(endurance: 5, level: 2);
        var level2End10 = curve.MaxHealthFor(endurance: 10, level: 2);

        Assert.Equal(105.0, level1End5, 6);
        Assert.Equal(110.0, level2End5, 6);
        Assert.Equal(137.5, level2End10, 6);
    }

    [Fact]
    public void Workbench_target_keywords_require_all_targets_and_craft_consumes_owned_loose_mod()
    {
        const string benchKw = "000100:Test.esm";
        const string attachPt = "000101:Test.esm";
        const string kwA = "000102:Test.esm";
        const string kwB = "000103:Test.esm";
        const string weaponId = "000200:Test.esm";
        const string modId = "000300:Test.esm";
        const string looseId = "000301:Test.esm";
        const string cobjId = "000400:Test.esm";
        const string steelId = "000500:Test.esm";

        var reader = new FakeRecordReader();
        reader.Add(benchKw, "KYWD", "WorkbenchWeapons");
        reader.Add(attachPt, "KYWD", "ap_gun_Receiver");
        reader.Add(kwA, "KYWD", "ma_PipeGun");
        reader.Add(kwB, "KYWD", "dn_HasReceiver");
        reader.Add(steelId, "MISC", "c_Steel", name: "Steel");
        reader.Add(looseId, "MISC", "miscmod_mod_PipeGun_Receiver", name: "Hardened Receiver");

        var weapon = reader.Add(weaponId, "WEAP", "PipeGun", name: "Pipe Pistol");
        weapon.Lists["WEAP\\AttachParentSlots"] = [attachPt];
        weapon.Lists["WEAP\\Keywords"] = [kwA];

        var mod = reader.Add(modId, "OMOD", "mod_PipeGun_Receiver_Hardened", name: "Hardened Receiver");
        mod.Scalars["OMOD\\FormType"] = "1346454871";
        mod.Scalars["OMOD\\AttachPoint"] = attachPt;
        mod.Scalars["OMOD\\LooseMod"] = looseId;
        mod.Lists["OMOD\\TargetOMODKeywords"] = [kwA, kwB];

        reader.AddRecipe(cobjId, modId, benchKw, [], (steelId, 4));

        var items = new PlayerItems();
        items.Add(weaponId, 1);

        var benchMissingKw = new RecordBenchRecipes(reader, items, [benchKw], "Weapons",
            new RecordBenchOptions { BenchType = BenchKinds.Weapons });
        var target = Assert.Single(benchMissingKw.Targets);
        Assert.Empty(benchMissingKw.SlotsOf(target.Id));

        weapon.Lists["WEAP\\Keywords"] = [kwA, kwB];
        items.Add(looseId, 1);
        var benchWithBothKw = new RecordBenchRecipes(reader, items, [benchKw], "Weapons",
            new RecordBenchOptions { BenchType = BenchKinds.Weapons });
        var target2 = Assert.Single(benchWithBothKw.Targets);
        var slots = benchWithBothKw.SlotsOf(target2.Id);
        var slot = Assert.Single(slots, s => s.Id != RecordBenchRecipes.AttachSlot);

        Assert.Equal(WorkbenchOptionState.Available, benchWithBothKw.StateOf(target2.Id, slot.Id, cobjId));
        Assert.Empty(benchWithBothKw.Requirements(target2.Id, slot.Id, cobjId));

        var xpAwarded = 0;
        benchWithBothKw.Rewarded += xp => xpAwarded += xp;
        var craft = benchWithBothKw.Craft(target2.Id, slot.Id, cobjId);
        Assert.True(craft.Ok);
        Assert.Equal(0, items.CountOf(looseId));
        Assert.Equal(0, xpAwarded);
        Assert.Contains(modId, Assert.Single(items.Entries, e => e.Id == weaponId).State.Mods);
    }

    [Fact]
    public void CompanionAffinity_defers_perk_grant_until_callback_is_supplied_and_retries_at_same_affinity()
    {
        var store = new CompanionAffinityStore();
        store.RegisterProfile(CompanionA, new CompanionAffinityProfile(new Dictionary<string, AffinityReaction>(StringComparer.OrdinalIgnoreCase), IdolizedPerkId: IdolizedPerk));
        Assert.True(store.SetAffinity(CompanionA, 1000.0));
        Assert.Null(store.GetGrantedPerk(CompanionA));
        var granted = new List<string>();
        Assert.True(store.SetAffinity(CompanionA, 1000.0, granted.Add));
        Assert.Equal([IdolizedPerk], granted);
        Assert.Equal(IdolizedPerk, store.GetGrantedPerk(CompanionA));
        Assert.False(store.SetAffinity(CompanionA, 1000.0, granted.Add));
        Assert.Equal([IdolizedPerk], granted);
        var store2 = new CompanionAffinityStore();
        store2.RegisterProfile(CompanionA, new CompanionAffinityProfile(new Dictionary<string, AffinityReaction>(StringComparer.OrdinalIgnoreCase), IdolizedPerkId: IdolizedPerk));
        Assert.True(store2.SetAffinity(CompanionA, 1000.0));
        Assert.True(store2.SetAffinity(CompanionA, 800.0));
        var granted2 = new List<string>();
        Assert.True(store2.SetAffinity(CompanionA, 1000.0, granted2.Add));
        Assert.Equal([IdolizedPerk], granted2);
    }

    [Theory]
    [InlineData("""{"0001CA7D:Fallout4.esm":{"affinity":500,"reached":{},"cooldowns":{}}}""")]
    [InlineData("""{"0001CA7D:Fallout4.esm":{"affinity":500,"reached":[],"cooldowns":[]}}""")]
    [InlineData("""{"0001CA7D:Fallout4.esm":{"affinity":500,"reached":null,"cooldowns":{}}}""")]
    [InlineData("""{"0001CA7D:Fallout4.esm":{"affinity":500,"reached":[],"cooldowns":null}}""")]
    public void CompanionAffinity_apply_rejects_malformed_history_and_cooldown_fields(string json) =>
        Assert.Throws<FormatException>(() => new CompanionAffinityStore().Apply(
            new Dictionary<string, byte[]> { [CompanionAffinityStore.SectionName] = System.Text.Encoding.UTF8.GetBytes(json) }));

    [Fact]
    public void CompanionAffinity_apply_allows_absent_optional_fields()
    {
        var store = new CompanionAffinityStore();
        store.Apply(new Dictionary<string, byte[]> { [CompanionAffinityStore.SectionName] = System.Text.Encoding.UTF8.GetBytes("""{"0001CA7D:Fallout4.esm":{"affinity":500}}""") });
        Assert.Equal(500.0, store.GetAffinity(CompanionA), 6);
    }

    private const string BenchKw = "000100:Test.esm", AttachPt = "000101:Test.esm", WeaponId = "000200:Test.esm";
    private const string ModId = "000300:Test.esm", LooseId = "000301:Test.esm", CobjId = "000400:Test.esm", SteelId = "000500:Test.esm";

    private static (FakeRecordReader Reader, FakeRecord Weapon, FakeRecord Mod) BenchWorld()
    {
        var reader = new FakeRecordReader();
        reader.Add(BenchKw, "KYWD", "WorkbenchWeapons");
        reader.Add(AttachPt, "KYWD", "ap_gun_Receiver");
        reader.Add(SteelId, "MISC", "c_Steel", name: "Steel");
        reader.Add(LooseId, "MISC", "miscmod_receiver", name: "Hardened Receiver");
        var weapon = reader.Add(WeaponId, "WEAP", "PipeGun", name: "Pipe Pistol");
        weapon.Lists["WEAP\\AttachParentSlots"] = [AttachPt];
        var mod = reader.Add(ModId, "OMOD", "mod_receiver", name: "Hardened Receiver");
        mod.Scalars["OMOD\\FormType"] = "1346454871";
        mod.Scalars["OMOD\\AttachPoint"] = AttachPt;
        mod.Scalars["OMOD\\LooseMod"] = LooseId;
        return (reader, weapon, mod);
    }

    [Fact]
    public void Workbench_rejects_failed_loose_mod_lookup_before_spending_materials()
    {
        var (baseReader, _, _) = BenchWorld();
        baseReader.AddRecipe(CobjId, ModId, BenchKw, [], (SteelId, 4));
        var reader = new FailingScalarReader(baseReader, RecordBenchRecipes.LooseModPath);
        var items = new PlayerItems();
        items.Add(WeaponId, 1); items.Add(SteelId, 5); items.Add(LooseId, 1);
        var bench = new RecordBenchRecipes(reader, items, [BenchKw], "Weapons", new RecordBenchOptions { BenchType = BenchKinds.Weapons });
        var target = Assert.Single(bench.Targets);
        reader.Fail = true;
        var xpAwarded = 0; bench.Rewarded += xp => xpAwarded += xp;
        var result = bench.Craft(target.Id, AttachPt, CobjId);
        Assert.False(result.Ok);
        Assert.Equal(RecordBenchRecipes.UnreadableText, result.Reason);
        Assert.Equal(5, items.CountOf(SteelId));
        Assert.Equal(1, items.CountOf(LooseId));
        Assert.Equal(0, xpAwarded);
    }

    [Fact]
    public void Workbench_rejects_owned_loose_mod_and_attach_when_returned_loose_mod_overflows()
    {
        const string gripMod = "000310:Test.esm", gripLoose = "000311:Test.esm";
        var (reader, _, _) = BenchWorld();
        reader.Add(gripLoose, "MISC", "miscmod_grip", name: "Grip");
        var grip = reader.Add(gripMod, "OMOD", "mod_grip", name: "Grip");
        grip.Scalars["OMOD\\FormType"] = "1346454871"; grip.Scalars["OMOD\\AttachPoint"] = AttachPt; grip.Scalars["OMOD\\LooseMod"] = gripLoose;
        reader.AddRecipe(CobjId, gripMod, BenchKw, [], (SteelId, 2));
        var items = new PlayerItems();
        items.Add(WeaponId, new ItemState([ModId]), 1); items.Add(LooseId, int.MaxValue); items.Add(gripLoose, 1);
        var bench = new RecordBenchRecipes(reader, items, [BenchKw], "Weapons", new RecordBenchOptions { BenchType = BenchKinds.Weapons });
        var target = Assert.Single(bench.Targets);
        foreach (var (slot, option) in new[] { (AttachPt, CobjId), (RecordBenchRecipes.AttachSlot, RecordBenchRecipes.AttachPrefix + gripLoose) })
        {
            var result = bench.Craft(target.Id, slot, option);
            Assert.False(result.Ok);
            Assert.Equal(RecordBenchRecipes.NoRoomText, result.Reason);
            Assert.Equal(1, items.CountOf(gripLoose));
            Assert.Equal(int.MaxValue, items.CountOf(LooseId));
            Assert.Contains(ModId, Assert.Single(items.Entries, e => e.Id == WeaponId).State.Mods);
        }
    }

    [Fact]
    public void Workbench_loose_mods_with_attach_points_require_all_target_keywords()
    {
        const string kwA = "000102:Test.esm", kwB = "000103:Test.esm";
        var (reader, weapon, mod) = BenchWorld();
        reader.Add(kwA, "KYWD", "ma_PipeGun"); reader.Add(kwB, "KYWD", "dn_HasReceiver");
        weapon.Lists["WEAP\\Keywords"] = [kwA]; mod.Lists["OMOD\\TargetOMODKeywords"] = [kwA, kwB];
        var items = new PlayerItems(); items.Add(WeaponId, 1); items.Add(LooseId, 1);
        Assert.Empty(new RecordBenchRecipes(reader, items, [BenchKw], "Weapons", new RecordBenchOptions { BenchType = BenchKinds.Weapons }).Targets);
        weapon.Lists["WEAP\\Keywords"] = [kwA, kwB];
        var benchBoth = new RecordBenchRecipes(reader, items, [BenchKw], "Weapons", new RecordBenchOptions { BenchType = BenchKinds.Weapons });
        Assert.Equal(WorkbenchOptionState.Available, benchBoth.StateOf(Assert.Single(benchBoth.Targets).Id, RecordBenchRecipes.AttachSlot, RecordBenchRecipes.AttachPrefix + LooseId));
    }

    [Fact]
    public void Workbench_refreshes_revoked_stash_before_selecting_loose_mod_payment()
    {
        var (reader, _, _) = BenchWorld(); reader.AddRecipe(CobjId, ModId, BenchKw, [], (SteelId, 4));
        var player = new PlayerItems(); player.Add(WeaponId, 1); player.Add(SteelId, 5);
        var stash = new PlayerItems(); stash.Add(LooseId, 1); PlayerItems[] shared = [stash];
        var bench = new RecordBenchRecipes(reader, player, [BenchKw], "Weapons", new RecordBenchOptions { BenchType = BenchKinds.Weapons, Stash = new RevocableStash(shared, () => shared) });
        var target = Assert.Single(bench.Targets); Assert.Empty(bench.Requirements(target.Id, AttachPt, CobjId));
        shared = []; Assert.NotEmpty(bench.Requirements(target.Id, AttachPt, CobjId));
        Assert.True(bench.Craft(target.Id, AttachPt, CobjId).Ok);
        Assert.Equal(1, player.CountOf(SteelId)); Assert.Equal(1, stash.CountOf(LooseId));
        Assert.Contains(ModId, Assert.Single(player.Entries, e => e.Id == WeaponId).State.Mods);
    }

    [Fact]
    public void Workbench_rejects_keyword_read_failure_before_consuming_loose_mod()
    {
        const string kwA = "000102:Test.esm", installedMod = "000320:Test.esm";
        var (baseReader, weapon, mod) = BenchWorld(); baseReader.Add(kwA, "KYWD", "ma_PipeGun");
        baseReader.Add(installedMod, "OMOD", "mod_installed", name: "Installed").Scalars["OMOD\\FormType"] = "1346454871";
        mod.Scalars.Remove("OMOD\\AttachPoint"); mod.Lists["OMOD\\TargetOMODKeywords"] = [kwA]; weapon.Lists["WEAP\\Keywords"] = [];
        var reader = new FailingScalarReader(baseReader, RecordBenchRecipes.LooseModPath) { FailOmodProperties = true };
        var items = new PlayerItems(); items.Add(WeaponId, new ItemState([installedMod]), 1); items.Add(LooseId, 1);
        var bench = new RecordBenchRecipes(reader, items, [BenchKw], "Weapons", new RecordBenchOptions { BenchType = BenchKinds.Weapons });
        var target = Assert.Single(bench.Targets); reader.Fail = true;
        var result = bench.Craft(target.Id, RecordBenchRecipes.AttachSlot, RecordBenchRecipes.AttachPrefix + LooseId);
        Assert.False(result.Ok); Assert.Equal(RecordBenchRecipes.UnreadableText, result.Reason);
        Assert.Equal(1, items.CountOf(LooseId)); Assert.DoesNotContain(ModId, Assert.Single(items.Entries, e => e.Id == WeaponId).State.Mods);
    }

    private sealed class FailingScalarReader(IRecordReader inner, string failPath) : IRecordReader
    {
        private long _failures;
        public bool Fail { get; set; }
        public bool FailOmodProperties { get; set; }
        public long FailureCount => inner.FailureCount + _failures;
        public string? Signature(string id) => inner.Signature(id);
        public string? EditorId(string id) => inner.EditorId(id);
        public string? Name(string id) => inner.Name(id);
        public string? Scalar(string id, string path) { if (Fail && !FailOmodProperties && string.Equals(path, failPath, StringComparison.OrdinalIgnoreCase)) { _failures++; return null; } return inner.Scalar(id, path); }
        public string? Text(string id, string path) => inner.Text(id, path);
        public string? Description(string id) => inner.Description(id);
        public IReadOnlyList<string>? List(string id, string path) => inner.List(id, path);
        public string? ResolveFormId(string id, uint rawFormId) => inner.ResolveFormId(id, rawFormId);
        public IReadOnlyList<string> FormLinks(string id, string subrecord) => inner.FormLinks(id, subrecord);
        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => inner.RecipeConditions(id);
        public IReadOnlyList<RecordCondition>? Conditions(string id) => inner.Conditions(id);
        public int? ConditionCount(string id) => inner.ConditionCount(id);
        public LockData? Lock(string id) => inner.Lock(id);
        public IReadOnlyList<string> Winners(string signature) => inner.Winners(signature);
        public string? FindEditorId(string editorId, string? signature = null) => inner.FindEditorId(editorId, signature);
        public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => inner.AliasDisplays(questId);
        public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => inner.WorldspaceMapMarkers(worldspaceId);
        public int? BenchTypeOf(string id) => inner.BenchTypeOf(id);
        public bool IsPowerArmorFrame(string id) => inner.IsPowerArmorFrame(id);
        public IReadOnlyList<string> KeywordsOf(string id) => inner.KeywordsOf(id);
        public RadioReceiverFacts? RadioReceiver(string transmitterId) => inner.RadioReceiver(transmitterId);
        public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => inner.RadioBroadcasts(questId);
        public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) { if (Fail && FailOmodProperties) { _failures++; return null; } return inner.OmodProperties(id); }
    }
}
