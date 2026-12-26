using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;
using DialogueEffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using FormKey = Radicle.Interop.FormKey;
using NameKind = Radicle.Interop.Native.NameKind;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class ActorsSupplyMusicDialogueAndTerminalTests
{
    private sealed class AlwaysRunningAliasHost : IAliasBindingHost
    {
        public bool IsQuestRunning(string questKey) => true;
        public string? DisplayName(string targetKey) => "Nick Valentine";
    }

    private sealed class CountingEffects : IDialogueEffects
    {
        public int Calls { get; private set; }
        public IReadOnlyList<DialogueEffectOutcome> RunEffects(DialogueInfoData info, bool end)
        {
            Calls++;
            return [new DialogueEffectOutcome("stage", EffectStatus.Applied, "ok")];
        }
    }

    private sealed class StubTerminalSource(bool withTextEntry) : ITerminalSource
    {
        public TerminalOpening Open(string terminalId) => new(TerminalOpenStatus.Open, "root");
        public TerminalNode? Node(string terminalId, string nodeId) => withTextEntry
            ? new(nodeId, "Terminal", "Header", "Body",
                [new TerminalEntry("e1", "Read log", TerminalEntryKind.Text, PageText: "alpha beta gamma delta epsilon zeta eta theta iota kappa")])
            : new(nodeId, "Terminal", "Header", "", []);
        public bool IsValid(string terminalId) => true;
        public void EntryRun(string terminalId, string nodeId, string entryId) { }
        public void HackFinished(string terminalId, HackingOutcome outcome) { }
    }

    private static DialogueInfoData MakeInfo(string plugin, uint id)
    {
        var resp = new DialogueResponse(null, new FormKey(plugin, 0x900 + id), 1, 0, 0, 0, 0,
            new DialogueText(NameKind.Inline, "Hi", 0), null, null);
        var info = new DialogueInfo(null, null, null, null, null, null, null, null, null,
            new DialogueText(NameKind.Absent, null, 0), [resp], []);
        return new DialogueInfoData(new FormKey(plugin, id), info, ["Hi"], null, [],
            Result: new InfoResult(StageOnBegin: 10, StageOnEnd: null, HasVmad: false));
    }

    [Fact]
    public void WornOutfitArmorAddsResistanceToAnNpcHit()
    {
        var reader = new FakeRecordReader();
        const string npc = "000100:Test.esm";
        reader.Add(npc, "NPC_", "Raider").Links[NpcLootPlan.DefaultOutfitLink] = ["000101:Test.esm"];
        reader.Add("000101:Test.esm", "OTFT", "RaiderOutfit").Links[NpcLootPlan.OutfitItemsLink] = ["000102:Test.esm"];
        reader.Add("000102:Test.esm", "ARMO", "RaiderChest").Scalars[DamageResistanceRecords.RatingPath] = "40";
        reader.InventoryTemplates[npc] = (Radicle.Interop.Native.NpcTemplateReason.Own, npc, null);
        var records = new RadicleNpcInventoryRecords(reader, 1);

        var worn = records.WornResistance("000200:Test.esm", npc);
        var state = new OpenCommonwealth.ActorState(1, null) { WornReader = () => worn };

        Assert.Equal(40.0, worn!.Ballistic);
        Assert.Equal((ushort)5, state.LootLevel(5));
        Assert.Equal((ushort)5, state.LootLevel(20));
        Assert.Equal(40.0, OpenCommonwealth.ActorResistance.ProfileFor(state, npc, _ => null).Ballistic);
        Assert.Null(records.WornResistance("000200:Test.esm", "000999:Test.esm"));
    }

    [Fact]
    public void AFailedWornReadIsUnknownUntilARetrySucceeds()
    {
        var reads = 0;
        var state = new OpenCommonwealth.ActorState(1, null)
        {
            WornReader = () => ++reads == 1 ? null : new DamageResistanceProfile(40),
        };

        Assert.False(state.WornKnown);
        Assert.True(state.WornKnown);
        Assert.Equal(40.0, state.WornResistance.Ballistic);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void AWornReadThatKeepsFailingIsNotRetriedOnEveryHit()
    {
        var reads = 0;
        var state = new OpenCommonwealth.ActorState(1, null)
        {
            WornReader = () => { reads++; return null; },
        };

        for (var hit = 0; hit < 5; hit++)
        {
            Assert.False(state.WornKnown);
            Assert.Equal(0.0, state.WornResistance.Ballistic);
        }

        Assert.Equal(3, reads);
    }

    [Fact]
    public void ArmorOmodDrAndJetpackTakeoffFlagReadExpectedValues()
    {
        var reader = new FakeRecordReader();
        const string armor = "000010:Test.esm";
        const string omod = "000020:Test.esm";
        const string energyDmgt = "000030:Test.esm";

        reader.Add(armor, "ARMO", "CombatArmor").Scalars[DamageResistanceRecords.RatingPath] = "10";
        reader.Add("000040:Test.esm", "AVIF", DamageResistanceProfile.EnergyValue);
        reader.Add(energyDmgt, "DMGT", "dtEnergy").Scalars["DMGT\\ActorValue"] = "000040:Test.esm";
        reader.Add(omod,"OMOD", "mod_armor_Polymer").OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.Int, FunctionType: 2, Property: DamageResistanceRecords.ArmorRatingProperty, Value1: 15u, Value2: 0u, Step: 0f, Value1Form: null),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, FunctionType: 2, Property: DamageResistanceRecords.ArmorDamageTypeValuesProperty, Value1: 0u, Value2: 20u, Step: 0f, Value1Form: new FormKey("Test.esm", 0x30)),
        ];

        Assert.Equal((ushort)9, DamageResistanceRecords.ArmorDamageTypeValuesProperty);
        var profile = DamageResistanceRecords.OfArmor(reader, armor, [omod]);
        Assert.Equal(25.0, profile.Ballistic);
        Assert.Equal(20.0, profile.Energy);

        const string mulOmod = "000021:Test.esm";
        reader.Add(mulOmod, "OMOD", "mod_armor_Mul").OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.Int, FunctionType: 1, Property: DamageResistanceRecords.ArmorRatingProperty, Value1: 5u, Value2: 0u, Step: 0f, Value1Form: null),
            new OmodPropertyEntry((byte)OmodValueType.Float, FunctionType: 1, Property: DamageResistanceRecords.ArmorRatingProperty, Value1: System.BitConverter.SingleToUInt32Bits(0.5f), Value2: 0u, Step: 0f, Value1Form: null),
        ];
        Assert.Equal(15.0, DamageResistanceRecords.OfArmor(reader, armor, [mulOmod]).Ballistic, 6);

        var boolReader = new FakeRecordReader();
        boolReader.Add("000001:Gmst.esm", "GMST", PowerArmorSettings.JetpackInitialThrustOnlyOnTakeoffSetting).Scalars["GMST\\BooleanValue"] = "true";
        Assert.True(PowerArmorSettings.Read(boolReader).Jetpack.InitialOnlyOnTakeoff);

        reader.Add("000001:Gmst.esm", "GMST", PowerArmorSettings.JetpackInitialThrustOnlyOnTakeoffSetting).Scalars[GmstSettings.IntegerPath] = "1";
        Assert.True(PowerArmorSettings.Read(reader).Jetpack.InitialOnlyOnTakeoff);
    }

    [Fact]
    public void ArmorRatingAndEmptyOmodProduceZeroRadicleReadFailures()
    {
        using var file = PluginFile.Create("ArmorRatingRead.esp");
        file.SetNextFormId(0x801);
        var armor = file.CreateRawRecord("ARMO", 131);
        file.SetSubrecordBytes(armor, "EDID", Encoding.ASCII.GetBytes("TestVaultSuit\0"));
        var fnam = new byte[8];
        BitConverter.TryWriteBytes(fnam, (ushort)15);
        file.SetSubrecordBytes(armor, "FNAM", fnam);

        file.SetNextFormId(0x802);
        var omod = file.CreateRawRecord("OMOD", 131);
        file.SetSubrecordBytes(omod, "EDID", Encoding.ASCII.GetBytes("mod_VaultSuit_NoProps\0"));
        file.SetSubrecordBytes(omod, "DATA", new byte[28]);

        var directory = Directory.CreateTempSubdirectory("garden-armor-rating-");
        try
        {
            var path = Path.Combine(directory.FullName, "ArmorRatingRead.esp");
            file.Write(path);
            using var env = RadicleEnvironment.Load([path]);
            var failures = new List<string>();
            var reader = new RadicleRecordReader(env) { OnFailure = ex => failures.Add(ex.Message) };
            const string armorKey = "000801:ArmorRatingRead.esp";
            const string omodKey = "000802:ArmorRatingRead.esp";

            var profile = DamageResistanceRecords.OfArmor(reader, armorKey, [omodKey]);
            var stats = PlayerInventoryItems.GearStats("ARMO", reader, armorKey, new ItemState([omodKey]));

            Assert.Empty(failures);
            Assert.Equal(0, reader.FailureCount);
            Assert.Equal(15.0, profile.Ballistic);
            Assert.Equal(15.0, Assert.Single(stats!).Value);
            Assert.True(reader.HasFieldPath("ARMO", DamageResistanceRecords.RatingPath));
            Assert.False(reader.HasFieldPath("ARMO", DamageResistanceRecords.BallisticPath));
        }
        finally
        {
            if (directory.Exists) directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void DamageResistanceSkipsPathsRejectedByReaderSchemaContract()
    {
        var inner = new FakeRecordReader();
        const string armorKey = "000805:Test.esm";
        inner.Add(armorKey, "ARMO", "SchemaFilteredArmor").Scalars[DamageResistanceRecords.RatingPath] = "25";
        var queriedPaths = new List<string>();
        var wrapper = new SchemaFilteredReaderWrapper(inner, queriedPaths);

        var profile = DamageResistanceRecords.OfArmor(wrapper, armorKey);

        Assert.Equal(25.0, profile.Ballistic);
        Assert.Equal([DamageResistanceRecords.RatingPath], queriedPaths);
    }

    private sealed class SchemaFilteredReaderWrapper(IRecordReader inner, List<string> queriedPaths) : IRecordReader
    {
        public long FailureCount => inner.FailureCount;
        public bool HasFieldPath(string signature, string path) =>
            signature == "ARMO" && path == DamageResistanceRecords.RatingPath;
        public string? Signature(string id) => inner.Signature(id);
        public string? EditorId(string id) => inner.EditorId(id);
        public string? Name(string id) => inner.Name(id);
        public string? Scalar(string id, string path)
        {
            queriedPaths.Add(path);
            return inner.Scalar(id, path);
        }
        public string? Text(string id, string path) => inner.Text(id, path);
        public string? Description(string id) => inner.Description(id);
        public IReadOnlyList<string>? List(string id, string path) => inner.List(id, path);
        public string? ResolveFormId(string id, uint rawFormId) => inner.ResolveFormId(id, rawFormId);
        public IReadOnlyList<string> FormLinks(string id, string subrecord) => inner.FormLinks(id, subrecord);
        public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => inner.RecipeConditions(id);
        public IReadOnlyList<RecordCondition>? Conditions(string id) => inner.Conditions(id);
        public int? ConditionCount(string id) => inner.ConditionCount(id);
        public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => inner.OmodProperties(id);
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
    }

    [Fact]
    public void SupplyLineGraphWorkshopAreaAliasAffinityAndHolotapesMatchCaseInsensitively()
    {
        var graph = new SupplyLineGraph();
        Assert.True(graph.TryAdd("000250fe:Fallout4.esm", "000250ff:Fallout4.esm", "000100aa:Fallout4.esm", out _, out _));
        Assert.True(graph.IsConnected("000250FE:Fallout4.esm", "000250FF:Fallout4.esm"));
        Assert.False(graph.TryAdd("000250FE:Fallout4.esm", "000250FF:Fallout4.esm", "000100bb:Fallout4.esm", out _, out _));

        var local = new PlayerItems();
        var remote = new PlayerItems();
        var stores = SharedWorkshopPool.OrderedStores(
            "000250FE:Fallout4.esm",
            id => id.EndsWith("fe:Fallout4.esm", System.StringComparison.OrdinalIgnoreCase) ? [local] : [remote],
            graph);
        Assert.Equal(2, stores.Count);
        Assert.True(graph.SettlerGone("000100AA:Fallout4.esm"));
        Assert.False(graph.IsConnected("000250fe:Fallout4.esm", "000250ff:Fallout4.esm"));
        var legacy = new SupplyLineGraph();
        var r1 = SupplyLineGraph.RouteId("000250fe:Fallout4.esm", "000250ff:Fallout4.esm", "p1");
        var r2 = SupplyLineGraph.RouteId("000250FE:Fallout4.esm", "000250FF:Fallout4.esm", "p2");
        var r3 = SupplyLineGraph.RouteId("000250aa:Fallout4.esm", "000250bb:Fallout4.esm", "P1");
        var r4 = SupplyLineGraph.RouteId("000250cc:Fallout4.esm", "000250CC:Fallout4.esm", "p3");
        var legacyJson = $"[{{\"id\":\"{r1}\",\"a\":\"000250fe:Fallout4.esm\",\"b\":\"000250ff:Fallout4.esm\",\"provisioner\":\"p1\"}},{{\"id\":\"{r2}\",\"a\":\"000250FE:Fallout4.esm\",\"b\":\"000250FF:Fallout4.esm\",\"provisioner\":\"p2\"}},{{\"id\":\"{r3}\",\"a\":\"000250aa:Fallout4.esm\",\"b\":\"000250bb:Fallout4.esm\",\"provisioner\":\"P1\"}},{{\"id\":\"{r4}\",\"a\":\"000250cc:Fallout4.esm\",\"b\":\"000250CC:Fallout4.esm\",\"provisioner\":\"p3\"}}]";
        legacy.Apply(new Dictionary<string, byte[]> { [SupplyLineGraph.SectionName] = System.Text.Encoding.UTF8.GetBytes(legacyJson) });
        Assert.Single(legacy.Links);
        Assert.Equal("p1", legacy.Links[0].ProvisionerId);
        var exactSelfId = SupplyLineGraph.RouteId("000250cc:Fallout4.esm", "000250cc:Fallout4.esm", "p4");
        var exactSelfJson = $"[{{\"id\":\"{exactSelfId}\",\"a\":\"000250cc:Fallout4.esm\",\"b\":\"000250cc:Fallout4.esm\",\"provisioner\":\"p4\"}}]";
        Assert.Throws<System.FormatException>(() => legacy.Apply(new Dictionary<string, byte[]> { [SupplyLineGraph.SectionName] = System.Text.Encoding.UTF8.GetBytes(exactSelfJson) }));
        Assert.False(WorkshopArea.InVolume(AreaShape.Sphere, -5.0, 0, 0, 1.0, 0, 0));
        Assert.True(WorkshopArea.InVolume(AreaShape.Sphere, 5.0, 0, 0, 3.0, 4.0, 0));

        var binder = new AliasBinder(
            [new AliasFill("000a00:A.esp", 7, "Nick", "000800:A.esp", TargetIsReference: true)],
            new AlwaysRunningAliasHost());
        Assert.Equal("000a00:A.esp", binder.QuestFor("000800:a.esp"));
        Assert.Equal(true, binder.IsFilledBy("000A00:a.esp", 7, "000800:a.esp", null));
        Assert.Equal(true, binder.IsFilledBy("000A00:a.esp", 7, "000800:a.esp", null, q => string.Equals(q, "000a00:A.esp", System.StringComparison.Ordinal)));

        var reader = new FakeRecordReader();
        var tapeRec = reader.Add("000500:Test.esm", "NOTE", "MyTape", name: "Tape");
        tapeRec.Scalars["NOTE\\Type"] = "0";
        tapeRec.Links["SNAM"] = ["000501:Test.esm"];
        var loaded = new List<string>();
        var source = new HolotapeTerminalSource(new StubTerminalSource(false), reader, () => ["000500:test.esm"], t => loaded.Add(t.Key), playable: _ => true);
        source.Open("000100:Test.esm");
        Assert.Contains(source.Node("000100:test.esm", "root")!.Entries, e => e.Id == HolotapeTerminalSource.DriveNode);
        source.EntryRun("000100:test.esm", HolotapeTerminalSource.DriveNode, "000500:TEST.ESM");
        Assert.Single(loaded);
    }

    [Fact]
    public void MusicDirectorCombatMusicAndDecalPoolEnforceTieBreakNaNGuardsAndCapacity()
    {
        var director = new MusicDirector(0f);
        var trackA = new MusicTrackFacts("t1", "a.xwm", 1, 10f, 1f, []);
        var trackB = new MusicTrackFacts("t2", "b.xwm", 1, 10f, 1f, []);
        var first = new MusicTypeFacts("m1", 1f, 1f, 0f, 0u, [trackA]);
        var second = new MusicTypeFacts("m2", 1f, 1f, 0f, MusicTypeFacts.PlaysOneSelectionFlag, [trackB]);
        director.AddScripted(first);
        director.AddScripted(second);
        Assert.Equal(second, director.ScriptedTop);
        Assert.True(director.IsActive(second));
        Assert.Null(director.RetireCompletedOneShot(first));
        Assert.Equal(second, director.RetireCompletedOneShot(second));
        Assert.Equal(first, director.ScriptedTop);
        Assert.Null(director.RetireCompletedOneShot(first));

        var rules = new CombatMusicRules(2f, 4f, 3f);
        rules.Step(1f, threatened: true);
        rules.Step(float.NaN, threatened: false);
        rules.Step(float.PositiveInfinity, threatened: false);
        Assert.True(float.IsFinite(rules.ExploreGain) && float.IsFinite(rules.CombatGain));
        rules.Step(3f, threatened: false);
        rules.Step(2f, threatened: false);
        Assert.False(rules.Fighting);
        Assert.Equal(CombatMusicRules.SilentDb, CombatMusicRules.VolumeDb(-8f, float.NaN));

        var pool = new DecalPool(new DecalPoolSettings(Capacity: 2, LifetimeSeconds: 0));
        var staticSpec = new DecalSpec("s", "s.dds", null, null, DecalKind.Static, 1f, 1f, 0.2f, 1f, 0f, 0u, null, null);
        var impactSpec = new DecalSpec("i", "i.dds", null, null, DecalKind.Impact, 0.5f, 0.5f, 0.1f, 1f, 0f, 0u, null, null);
        Assert.NotNull(pool.Place(staticSpec, (0, 0, 0), (0, 1, 0), 0f, 0.5f));
        Assert.NotNull(pool.Place(staticSpec, (1, 0, 0), (0, 1, 0), 0f, 0.5f));
        Assert.NotNull(pool.Place(staticSpec, (2, 0, 0), (0, 1, 0), 0f, 0.5f));
        Assert.NotNull(pool.Place(impactSpec, (3, 0, 0), (0, 1, 0), 0f, 0.5f));
        Assert.NotNull(pool.Place(impactSpec, (4, 0, 0), (0, 1, 0), 0f, 0.5f));
        Assert.NotNull(pool.Place(impactSpec, (5, 0, 0), (0, 1, 0), 0f, 0.5f));
        Assert.Equal(5, pool.Count);
        Assert.Equal(3, pool.Live.Count(p => p.Persistent));
    }

    [Fact]
    public void DialogueBarksEffectsSessionAbortAndTerminalRelayoutBehaveCleanly()
    {
        var scheduler = new BarkScheduler(DialogueCameraSettings.Default with { GreetingCooldown = 10f });
        Assert.True(scheduler.TryTake("0001a4d7:Fallout4.esm", BarkKind.Greeting, 0));
        Assert.False(scheduler.TryTake("0001A4D7:fallout4.esm", BarkKind.Greeting, 5));
        scheduler.Cancel("0001A4D7:FALLOUT4.ESM", BarkKind.Greeting);
        Assert.True(scheduler.TryTake("0001a4d7:Fallout4.esm", BarkKind.Greeting, 6));

        var effects = new CountingEffects();
        var tracker = new DialogueEffectTracker(effects);
        Assert.True(tracker.MarkSceneStarted(new FormKey("Fallout4.esm", 0x50)));
        Assert.False(tracker.MarkSceneStarted(new FormKey("fallout4.esm", 0x50)));
        tracker.RunTracked(MakeInfo("Fallout4.esm", 0x10), end: false, trace: null);
        tracker.RunTracked(MakeInfo("fallout4.esm", 0x10), end: false, trace: null);
        Assert.Equal(1, effects.Calls);

        var node = new DialogueNode("n1", "NPC", "Hello", [new DialogueChoice("Hi")], LineDurationMs: 500);
        var s1 = new DialogueSession(node);
        s1.NodeFinished += _ => s1.Abort();
        s1.Tick(1.0);
        Assert.Equal(DialogueOutcome.Aborted, s1.Outcome);
        Assert.Equal(DialogueState.Ended, s1.State);

        var s2 = new DialogueSession(node);
        s2.SkipRequested += () => s2.Abort();
        Assert.True(s2.Skip());
        Assert.Equal(DialogueOutcome.Aborted, s2.Outcome);
        Assert.Equal(DialogueState.Ended, s2.State);

        var menu = new TerminalMenuModel(new StubTerminalSource(true), "term1", "root");
        menu.Handle(MenuInputAction.Accept);
        menu.Handle(MenuInputAction.Accept);
        menu.Tick(2.0);
        Assert.True(menu.IsShowingText);
        menu.Relayout(10, 2);
        Assert.True(menu.IsShowingText);
        Assert.True(menu.PageCount > 1);
        Assert.False(menu.EntriesVisible);
    }
}
