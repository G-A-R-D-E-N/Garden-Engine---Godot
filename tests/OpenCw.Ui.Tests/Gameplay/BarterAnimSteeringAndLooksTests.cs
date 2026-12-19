using System;
using System.Collections.Generic;
using System.Text;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Simulation.Services;
using Radicle.Interop;
using Xunit;
using WeaponAnimTimings = OpenCommonwealth.Services.Ui.Records.WeaponAnimTimings;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class BarterAnimSteeringAndLooksTests
{
    private sealed class SingleSlotTable : ILipMorphTable
    {
        public int SlotCount => 1;
        public IReadOnlyList<LipMorphWeight> MorphsFor(int slot) => [new("JawOpen", 0f), new("LipFunnel", 1f)];
    }

    private sealed class ClosingContainerRules : IContainerRules
    {
        public int Transfers { get; private set; }
        public Action? OnTransfer { get; set; }
        public ContainerMode Mode => ContainerMode.Loot;
        public string Title => "Crate";
        public string PlayerListHeader => "Pack";
        public double CarryLimit => 50;
        public int Revision => Transfers;
        public IReadOnlyList<ContainerStack> ContainerStacks { get; } = [new("a", "Alpha", 1, 1.0, 5), new("b", "Beta", 1, 1.0, 5)];
        public IReadOnlyList<ContainerStack> PlayerStacks { get; } = [new("bad", "Glitched", 1, double.NaN, 1), new("good", "Valid", 2, 3.0, 1)];
        public string Refusal(ContainerSide from, string itemId, int count) { if (Transfers > 0) OnTransfer?.Invoke(); return string.Empty; }
        public int Chance(ContainerSide from, string itemId) => 100;
        public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count) { Transfers++; return new(TransferStatus.Done); }
    }

    private sealed class StubConsoleHost : IConsoleHost
    {
        public List<string> Executed { get; } = new();
        public ConsoleResult Execute(string line, ConsoleTarget? target) { Executed.Add(line); return ConsoleResult.Info("done"); }
        public IReadOnlyList<string> Complete(string prefix) => ["help", "hello"];
        public ConsoleTarget? Pick(double x, double y) => null;
    }

    private sealed class StubVideoFactory : IBinkVideoDecoderFactory
    {
        public int OpenCalls { get; private set; }
        public int DisposeCalls { get; private set; }
        public bool FailSecondGetInfo { get; set; }
        public bool IsRuntimeAvailable(string? libraryPath = null) => true;
        public IBinkVideoSession OpenFile(string path, string? libraryPath = null, int audioTrackIndex = 0) => new StubSession(this, ++OpenCalls == 2 && FailSecondGetInfo);
        private sealed class StubSession : IBinkVideoSession
        {
            private readonly StubVideoFactory _owner;
            private readonly bool _failGetInfo;
            private bool _decoded;

            public StubSession(StubVideoFactory owner, bool failGetInfo)
            {
                _owner = owner;
                _failGetInfo = failGetInfo;
            }

            public BinkVideoInfo GetInfo() => _failGetInfo ? throw new InvalidOperationException("corrupt") : new(2, 2, 1, 0, 30, 1, false, 0, -1, 48000, 2, 16, 64);
            public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten)
            {
                pcmBytesWritten = 0;
                if (_decoded) return false;
                _decoded = true;
                rgbaBuffer.Fill(1);
                return true;
            }
            public void SeekFrame(uint frameIndex) => throw new InvalidOperationException("no seek");
            public void Dispose() => _owner.DisposeCalls++;
        }
    }

    [Fact]
    public void ActorPresentation_bumps_revision_and_LipMorphMixer_guards_infinity()
    {
        var pres = new ActorPresentationService();
        int revBefore = pres.RevisionFor("000014:Fallout4.esm");
        Assert.True(pres.AttachHeadPart("000014:Fallout4.esm", "000100:Fallout4.esm"));
        int revAfter = pres.RevisionFor("000014:Fallout4.esm");
        Assert.True(revAfter > revBefore);
        Assert.True(pres.AttachHeadPart("000014:Fallout4.esm", "000100:fallout4.esm"));
        Assert.Equal(revAfter, pres.RevisionFor("000014:Fallout4.esm"));

        var mixer = new LipMorphMixer(new HashSet<string> { "JawOpen", "LipFunnel" }, new SingleSlotTable());
        float[] slots = [float.PositiveInfinity];
        float[] weights = new float[mixer.Morphs.Count];
        mixer.Mix(slots, drivingSlots: 1, weights);
        Assert.All(weights, w => Assert.True(float.IsFinite(w) && w == 0f));
        Assert.False(mixer.MixWith(slots, drivingSlots: 1, weights, new FaceEmotionBlend(default, 0f, default, 0f)));
    }

    [Fact]
    public void CombatSteering_UpperBodyTiming_Carry_and_WalkInDoors_guard_edge_cases()
    {
        Assert.True(CombatSteeringCandidates.ShouldReplanFlee(true, true, 0f, 0f, -1e10f, 0f, -1e10f, 0f, 1f));
        var calc = new UpperBodyLayerDurationCalculator();
        var profile = new UpperBodyLayerProfile(new WeaponAnimIdentity(1, null), new WeaponAnimTimings(0.4, double.PositiveInfinity, 0.5, 2.0), new WeaponAnimPresence(true, true, true));
        Assert.Equal(0.2, calc.DurationFor("Fire", 1.0, profile), 6);
        Assert.Equal(1.0, calc.DurationFor("reload", 1.0, profile), 6);
        Assert.Equal(double.MaxValue, calc.Scaled(double.MaxValue, 1e-300));
        Assert.Equal(0f, PlayerCarryRules.RotationDelta(CarryRotateAxis.Yaw, float.NaN, 0f, 1f, 0f, -1f, CarrySettings.Default).Y);

        var doors = new WalkInDoors();
        var list = new (ulong Id, System.Numerics.Vector3 At)[] { (1ul, System.Numerics.Vector3.Zero) };
        Assert.Null(doors.Step(new System.Numerics.Vector3(220f, 0f, 0f), list));
        Assert.Equal(1ul, doors.Step(System.Numerics.Vector3.Zero, list));
        Assert.Null(doors.Step(new System.Numerics.Vector3(float.NaN, 0f, 0f), list));
        Assert.Null(doors.Step(System.Numerics.Vector3.Zero, list));
    }

    [Fact]
    public void Barter_preserves_ack_across_ignored_key_and_Container_stops_TakeAll_when_finished()
    {
        var barterRules = new BarterControllerTests.FakeRules();
        var barter = new BarterController(barterRules);
        barter.Handle(MenuInputAction.Accept);
        barter.Handle(MenuInputAction.Accept);
        barter.Handle(MenuInputAction.Favourite);
        barterRules.Player[0] = new BarterStack("pipe", "Pipe", 1);
        barterRules.Revision++;
        barter.Tick(0.1);
        barter.Handle(MenuInputAction.Down);
        barter.Handle(MenuInputAction.Accept);
        Assert.Empty(barterRules.Commits);
        Assert.False(barter.IsConfirming);
        Assert.Equal(BarterController.ChangedText, barter.Message);

        var containerRules = new ClosingContainerRules();
        var container = new ContainerController(containerRules);
        Assert.Equal(6.0, container.PlayerWeight, precision: 6);
        int tookAll = 0;
        container.TookAll += () => tookAll++;
        containerRules.OnTransfer = () => container.Handle(MenuInputAction.Back);
        container.Handle(MenuInputAction.Favourite);
        Assert.Equal(1, containerRules.Transfers);
        Assert.Equal(0, tookAll);
        Assert.True(container.IsFinished);
    }

    [Fact]
    public void ListMenuModel_and_ConsoleModel_guard_pin_scroll_completion_and_batch_casing()
    {
        var items = new List<string> { "Alpha", "Beta" };
        var noStats = new ListMenuModel<string>(items, s => s, s => s);
        Assert.False(noStats.TogglePin());
        Assert.False(noStats.HasPin);

        var withStats = new ListMenuModel<string>(items, s => s, s => s, stats: [new CompareStat<string>("Len", s => s.Length, true)]);
        Assert.True(withStats.TogglePin());
        items.Remove("Alpha");
        withStats.Refresh();
        Assert.False(withStats.HasPin);

        var host = new StubConsoleHost();
        var console = new ConsoleModel(host) { ReadBatch = path => path == "SCRIPT.TXT" ? ["cmd1"] : null };
        console.Open();
        console.SetViewLines(2);
        for (int i = 0; i < 10; i++) console.RunNow($"line{i}");
        console.Scroll(1);
        console.Scroll(int.MaxValue);
        Assert.True(console.ScrollOffset > 0);
        console.EditText("he", 2);
        Assert.True(console.Complete());
        Assert.Equal("help", console.Input.Value);
        console.Close();
        console.Open();
        console.EditText("help", 4);
        Assert.True(console.Complete());
        Assert.Equal("help", console.Input.Value);
        console.RunNow("bat SCRIPT.TXT");
        Assert.Contains("cmd1", host.Executed);
    }

    [Fact]
    public void VideoDrivers_BodySave_and_LooksExtrasEditor_guard_reopen_json_and_nan_hold()
    {
        var factory = new StubVideoFactory();
        using var intro = new IntroPlaybackDriver();
        intro.Skip();
        Assert.False(intro.TryStart(factory, "intro.bk2"));
        using var stoppedLoop = new LoopingBinkPlaybackDriver();
        stoppedLoop.Stop();
        Assert.False(stoppedLoop.TryStart(factory, "menu.bk2"));
        Assert.Equal(0, factory.OpenCalls);

        factory.FailSecondGetInfo = true;
        using var loop = new LoopingBinkPlaybackDriver();
        Assert.True(loop.TryStart(factory, "menu.bk2"));
        Assert.True(loop.Step(0.1).FrameDecoded);
        Assert.True(loop.Step(0.1).Stopped);
        Assert.Equal(2, factory.DisposeCalls);

        var rawFemale = new Dictionary<string, byte[]>
        {
            [PlayerBodySave.AppearanceSectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"sex\":\"female\",\"playerName\":\"Nora\",\"presetId\":\"f1\",\"facialHairCleared\":true}"),
        };
        Assert.False(PlayerBodySave.ReadAppearance(rawFemale)!.FacialHairCleared);

        var state = CharGenAppearanceState.Default(PlayerBodyLooks.Female, "Nora", "f1") with
        {
            Extras = [new CharGenExtraLayer("scar1", CharGenExtraCategory.Blemishes, "", float.NaN)],
        };
        Assert.Empty(PlayerBodySave.ReadAppearance(PlayerBodySave.AppearanceSections(state))!.Extras);

        var catalog = CharGenCatalog.Empty with
        {
            TintColors = [new CharGenColorSwatch("000001:Fallout4.esm", "A", 1f, 0f, 0f), new CharGenColorSwatch("0000AA:Fallout4.esm", "B", 0f, 1f, 0f)],
        };
        var editor = new LooksExtrasEditor(new CharacterCreatorController(catalog, CharGenAppearanceState.Default("male", "Nate", "m1") with
        {
            Extras = [new CharGenExtraLayer("extra1", CharGenExtraCategory.Makeup, "0000aa:fallout4.esm", 0.5f)],
        }));
        editor.SetCategory(CharGenExtraCategory.Makeup);
        editor.EnterExtras();
        var rows = new[] { new LooksFeatureRow("Lipstick", "extra1") };
        editor.SelectExtra(rows, 0);
        Assert.Equal(1, editor.Snapshot.ColorIndex);
        editor.SetBumper(double.NaN, justPressed: true);
        editor.Bumper(rows, left: true);
        Assert.Equal(0, editor.Snapshot.ColorIndex);
        editor.SetBumper(double.NaN, justPressed: false);
        editor.Bumper(rows, left: false);
        Assert.Equal(0, editor.Snapshot.ColorIndex);
    }
}
