using OpenCommonwealth.Services.Ui.TextTags;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

[Collection("PlayerProgression")]
public sealed class DialogueTerminalsProgressionAndVatsTests : IDisposable
{
    public DialogueTerminalsProgressionAndVatsTests()
    {
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Curve = XpCurve.Default;
        PlayerPerks.Current.Clear();
    }

    public void Dispose()
    {
        PlayerExperience.Current.Clear();
        PlayerExperience.Current.Curve = XpCurve.Default;
        PlayerPerks.Current.Clear();
    }

    private sealed class StubTerminalSource(IHackingSession hack) : ITerminalSource
    {
        public List<HackingOutcome> Outcomes { get; } = [];
        public TerminalOpening Open(string terminalId) => new(TerminalOpenStatus.Locked, Hack: hack);
        public TerminalNode? Node(string terminalId, string nodeId) => null;
        public bool IsValid(string terminalId) => true;
        public void EntryRun(string terminalId, string nodeId, string entryId) { }
        public void HackFinished(string terminalId, HackingOutcome outcome) => Outcomes.Add(outcome);
    }

    private sealed class MemoryStore : IFileStore
    {
        private readonly Dictionary<string, string> _files = new();
        public bool Exists(string name) => _files.ContainsKey(name);
        public string? ReadAllText(string name) => _files.GetValueOrDefault(name);
        public bool WriteAllText(string name, string contents) { _files[name] = contents; return true; }
    }

    private sealed class StubProgressionSource : IBrowseProgressionSource
    {
        private readonly RadiclePerkCatalog _catalog;
        public StubProgressionSource()
        {
            var reader = new FakeRecordReader();
            var rank1 = reader.Add("000A01:Test.esm", "PERK", "TestPerk01", "Test Perk");
            rank1.Scalars["PERK\\Description"] = "Rank 1";
            rank1.Scalars["PERK\\NextPerk"] = "000A02:Test.esm";
            reader.Add("000A02:Test.esm", "PERK", "TestPerk02", "Test Perk").Scalars["PERK\\Description"] = "Rank 2";
            _catalog = new RadiclePerkCatalog(reader);
        }
        public IReadOnlyList<SpecialEntry> Special() => PlayerSpecialRows.Ids.Select(id => new SpecialEntry(id, id, 5)).ToArray();
        public IReadOnlyList<OwnedPerk> Perks() => Array.Empty<OwnedPerk>();
        public RadiclePerkCatalog? PerkCatalog() => _catalog;
    }

    private sealed class ToggleShooterScene : IVatsScene
    {
        public bool HasShooter { get; set; } = true;
        public string? InitialTargetId => "enemy1";
        public VatsShooter? Shooter() => HasShooter ? new VatsShooter(5f, 0, 80, 100, 0.5, false, VatsChance.FirstRangedWeaponType, 50f, 5f, 0.9f) : null;
        public IReadOnlyList<VatsCandidate> Candidates() => [new VatsCandidate("enemy1", "Raider", 5, 1.0, true, "000010:Test.esm", 10f, Array.Empty<VatsResistance>())];
        public VatsPartState? PartState(VatsCandidate candidate, VatsBodyPart part) => new(1f, 20, 1.0, false, new VatsPoint(500, 400));
        public bool StillValid() => HasShooter;
    }

    private sealed class CountingBodyParts : IBodyPartSource
    {
        public int Calls { get; private set; }
        public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey) { Calls++; return [new VatsBodyPartData("Head", "HEAD", "Head", 1, 2.0f, 0, 100, 50)]; }
    }

    [Fact]
    public void DialogueBandSettingsRevertTerminalFlowAndTypingBufferWorkCleanly()
    {
        Assert.Equal(SpeechBand.Yellow, new DialogueChoice("Persuade", Challenge: DialogueChallenge.VeryEasy).Band);
        Assert.Equal(SpeechBand.Purple, new DialogueChoice("Persuade", Challenge: DialogueChallenge.VeryHard).Band);

        var settings = new SettingsModel(DefaultSettingDefs.All, new MemoryStore(), revertSeconds: 2.0);
        var risky = DefaultSettingDefs.All.First(d => d.Risky && d.Kind == SettingKind.Choice && d.Choices.Count > 1);
        var original = settings.Value(risky.Id);
        settings.Set(risky.Id, SettingValue.Choice(risky.Choices.First(c => c.Id != original.Text).Id));
        settings.Apply();
        var panel = new SettingsPanelModel(settings, pause: false);
        Assert.False(panel.Tick(1.0));
        Assert.True(panel.Tick(1.5));
        Assert.Equal(original, settings.Value(risky.Id));

        settings.Set(risky.Id, SettingValue.Choice(risky.Choices.First(c => c.Id != original.Text).Id));
        settings.Apply();
        var keys = new KeyBindingModel(DefaultBindableActions.All, new MemoryStore());
        var controls = new SettingsPanelModel(settings, pause: false, keys);
        while (controls.Category != SettingsPanelRows.ControlsCategory) Assert.True(controls.Down());
        Assert.True(controls.Accept());
        while (controls.Down()) { }
        var row = controls.Row;
        Assert.True(controls.Tick(2.5));
        Assert.Equal(row, controls.Row);

        var source = new StubTerminalSource(new HackingBoard(["PASS", "WORD", "TEST", "HACK"], 4, 4, 3));
        var flow = TerminalFlowModel.TryOpen(source, "000010:Test.esm", out _)!;
        flow.Close();
        Assert.Empty(source.Outcomes);
        var flow2 = TerminalFlowModel.TryOpen(source, "000011:Test.esm", out _)!;
        flow2.Tick(0.05);
        flow2.Tick(1e12);
        Assert.Equal(TerminalFlowPhase.Hacking, flow2.Phase);

        Assert.Equal(2, TerminalTypingBuffer.Paginate("Line one\nLine two", 40, 0).Count);
        var buf = new TerminalTypingBuffer(60);
        buf.BeginBusy();
        Assert.Equal((false, false), buf.AdvanceBusy(double.NaN, "Working...", 0.5, 5.0));
        Assert.Equal((true, true), buf.AdvanceBusy(1e12, "Working...", 0.5, 5.0));
    }

    [Fact]
    public void BrowseProgressionVatsHostAndWorkshopScrapRulesBehaveCleanly()
    {
        PlayerExperience.Current.Add(XpCurve.Default.TotalFor(2));
        using var progression = new BrowseProgression(new StubProgressionSource());
        var observed = new List<(int Rank, int Points)>();
        progression.Changed += () => observed.Add((progression.Snapshot.Chart.Entries.First(e => e.Id == "000A01:Test.esm").CurrentRank, progression.Snapshot.Chart.PerkPoints));
        Assert.Equal(ChooseResult.Ok, progression.TryChoose("000A01:Test.esm", 1));
        Assert.Equal((1, 0), Assert.Single(observed));

        var scene = new ToggleShooterScene();
        var parts = new CountingBodyParts();
        var host = new VatsHost(scene, parts, VatsTestSettings.Exe);
        Assert.Single(host.Snapshot().Targets);
        scene.HasShooter = false;
        Assert.Empty(host.Snapshot().Targets);
        Assert.Null(host.InitialTargetId);

        var reader = new FakeRecordReader();
        reader.Add("000010:Test.esm", "CMPO", "c_Steel", "Steel");
        reader.Add("000020:Test.esm", "MISC", "TinCan", "Tin Can").Parts(("000010:Test.esm", 2));
        reader.Failing.Add("000020:Test.esm");
        var rules = new WorkshopScrapRules(reader, Array.Empty<string>());
        Assert.Null(rules.PartsOf("000020:Test.esm"));
        reader.Failing.Remove("000020:Test.esm");
        Assert.Equal(2, Assert.Single(rules.PartsOf("000020:Test.esm")!).Needed);
    }

    [Fact]
    public void TerminalTextTakesTheNameBehindAScriptTokenAndKeepsUnsetTokens()
    {
        var resolver = new TokenTextResolver(token => token == "DoorName" ? "Vault Door" : null,
            null, new QuestTextResolver(_ => null, global => global == "Pumps" ? 2.0 : null));

        Assert.Equal(
            "Vault Door: 2 <Token.Name=Unset> <Token.Sex=DoorName>",
            TagExpander.Expand("<Token.Name=DoorName>: <Global=Pumps> <Token.Name=Unset> <Token.Sex=DoorName>", resolver));
    }

    [Fact]
    public void ObjectiveTextTakesAliasNamesAndGlobalCountsAndKeepsUnknownTags()
    {
        var resolver = new QuestTextResolver(
            name => name == "Settlement" ? "Sanctuary Hills" : null,
            global => global == "Found" ? 3.0 : null);

        Assert.Equal(
            "Help Sanctuary Hills (3/<Global=Wanted>) <Alias=Farmer>",
            TagExpander.Expand("Help <alias=Settlement> (<Global=Found>/<Global=Wanted>) <Alias=Farmer>", resolver));
    }
}
