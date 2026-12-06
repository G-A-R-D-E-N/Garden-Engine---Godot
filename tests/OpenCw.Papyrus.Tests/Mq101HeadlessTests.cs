namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Simulation.Services;

internal sealed record HeadlessRun(
    int Steps, double SimulatedSeconds, SilentOutcomeLog Silent, QuestStartupResult Startup, ChargenNativeAdapters Chargen,
    EngineServicesContainer Services, PlayerControlLock Controls, IReadOnlyList<string> Moves, IReadOnlyList<string> Log, AdapterReport ChargenBinding)
{
    public int NullCallbacks => Silent.Count(SilentOutcome.NullCallback);
    public int CosmeticNoops => Silent.Count(SilentOutcome.CosmeticNoop);

    public string Describe() =>
        $"simulated {SimulatedSeconds:0.000}s in {Steps} steps; null callbacks {NullCallbacks} [{string.Join(", ", Silent.Names(SilentOutcome.NullCallback))}]; " +
        $"cosmetic no-ops {CosmeticNoops} [{string.Join(", ", Silent.Names(SilentOutcome.CosmeticNoop))}]";
}

internal static class HeadlessMq101Runner
{
    public const double SimulatedSeconds = 2.0;
    public const double StepSeconds = 1.0 / 30.0;
    public const string PlayerRef = "00000014:Fallout4.esm";

    private sealed class Values : IWorldValueOwner
    {
        private readonly Dictionary<string, double> _globals = new(StringComparer.OrdinalIgnoreCase);
        public bool IsDoorLocked(string key) => false;
        public int GetLockLevel(string key) => 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => false;
        public double GetGlobalValue(string key) => _globals.GetValueOrDefault(key);
        public bool SetGlobalValue(string key, double value) { _globals[key] = value; return true; }
    }

    private sealed class Factions : ILiveFactionOwner
    {
        public int? Rank(string actor, string faction) => null;
        public bool WriteRank(string actor, string faction, int rank) => false;
        public bool TryCrimeFaction(string actor, out string? faction) { faction = null; return false; }
        public bool SetCrimeFaction(string actor, string? faction) => false;
        private readonly Dictionary<(string, bool), int> _gold = new();
        public int CrimeGold(string faction, bool violent) => _gold.GetValueOrDefault((faction, violent));
        public bool ModifyCrimeGold(string faction, int delta, bool violent)
        {
            _gold[(faction, violent)] = _gold.GetValueOrDefault((faction, violent)) + delta;
            return true;
        }
    }

    private sealed class SilentAudioSink(SilentOutcomeLog silent, Func<string, string?, AudioPlayHandle> playSound) : IAudioVisualService
    {
        public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => playSound(soundKey, sourceRefKey);
        public bool StopSound(AudioPlayHandle handle) => false;
        public bool SetMusicTypeActive(string musicTypeKey, bool active) => false;
        public bool SetRadioStationActive(string radioRefKey, bool active) => true;
        public bool IsRadioStationActive(string radioRefKey) => false;
        public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0) => true;
        public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds) => true;
        public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => true;
        public bool RemoveImageSpaceModifier(string imodKey) => true;
        public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0) => true;
        public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF)
        {
            silent.Record(SilentOutcome.NullCallback, "Game.FadeOutGame");
            return false;
        }
        public bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded)
        {
            silent.Record(SilentOutcome.NullCallback, "Game.FadeOutGame");
            return false;
        }
    }

    public static HeadlessRun Run(GameSession session)
    {
        var host = (RadicleScriptHost)session.Host;
        var controls = new PlayerControlLock();
        var fastTravel = new FastTravelState(_ => null);
        var moves = new List<string>();
        var log = new List<string>();
        var sounds = 0;
        var context = new ChargenHostContext
        {
            MoveTo = (mover, target, _) => { moves.Add($"{mover} -> {target}"); return true; },
            Log = log.Add,
            EnqueueMenuEvent = (menu, opening) => log.Add($"menu {menu} {(opening ? "open" : "close")}"),
            SetActorValue = (actor, value, amount) => log.Add($"actor value {actor} {value} {amount}"),
            PlayerRefKey = () => PlayerRef,
            CreateLayerId = controls.AllocateLayerId,
            PlaySound = (sound, source) => { log.Add($"sound {sound} at {source}"); return ++sounds; },
            SetEquipped = (actor, item) => log.Add($"equipped {actor} {item}"),
            ResolveAlias = (quest, aliasId) => session.ResolveQuestAlias?.Invoke(quest, aliasId),
        };
        var silent = context.Silent;
        var audioSink = new SilentAudioSink(silent, (sound, source) =>
        {
            log.Add($"sound {sound} at {source}");
            return new AudioPlayHandle(++sounds);
        });
        var services = PapyrusServiceComposition.Compose(_ => null, new Values(), null, new ActorStateService(), new InventoryService(),
            new AudioVisualService(audioSink), new UiMenuService(),
            (_, _) => { silent.Record(SilentOutcome.NullCallback, "Chargen.PlayIdle"); return false; },
            (_, _) => false, new Factions(), controls, fastTravel,
            () => session, () => null, () => null);
        var chargen = new ChargenNativeAdapters(session.Host, session.Gate, context)
        {
            OpenCharGen = done => { done(new CharGenResult("male", "Nate", "preset_default", true)); return true; },
            OpenSpecialMenu = (name, done) => { done(new SpecialAllocationResult(new Dictionary<string, int>(), name, true)); return true; },
            PlayBink = (_, done) => { done(); return true; },
        };
        PapyrusPresentationBridge.Bind(session.Host,
            () => { silent.Record(SilentOutcome.NullCallback, "Game.FadeOutGame"); return null; },
            controls, log.Add, new ImageSpaceModifierBlender(),
            (_, _) => silent.Record(SilentOutcome.NullCallback, "Game.ShakeCamera"),
            () => silent.Record(SilentOutcome.NullCallback, "Game.ForceFirstPerson"));
        var chargenBinding = chargen.Bind(PapyrusPresentationBridge.BoundNatives);
        CoreServiceAdoption.Enable(host, services);

        var startup = session.StartNewGame();
        var steps = (int)Math.Round(SimulatedSeconds / StepSeconds);
        for (var step = 0; step < steps; step++)
        {
            session.RunQueuedFragments();
            host.RunStep(PapyrusHostDefaults.StepBudget);
            chargen.Tick(StepSeconds);
        }
        return new HeadlessRun(steps, steps * StepSeconds, chargen.Silent, startup, chargen, services, controls, moves, log, chargenBinding);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Core;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class Mq101HeadlessRunnerTests : HostFixture
{
    private const string Quest = "01ED86:Fallout4.esm";

    private static readonly (string Key, string Status)[] Rows =
    {
        (ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"), (NativeWait.Key, "ENGINE_POLICY"),
        (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"), (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
        ("vm.session.cell_lifecycle", "ENGINE_POLICY"), ("vmad.reference_compiled_attachments", "ENGINE_POLICY"),
        ("vmad.reference_source", "ENGINE_POLICY"), ("owner.engine_identity", "ENGINE_POLICY"),
    };

    private static readonly QuestStartupMetadata EmptyMetadata = new(Array.Empty<QuestStartupProperty>(), "",
        Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(), Array.Empty<int>(),
        Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>());

    private GameSession Session(string body, out List<string> done)
    {
        var finished = done = new List<string>();
        var gate = TestHosts.Gate(Rows);
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Game", null, "Function SetInCharGen(bool abDisableSaving, bool abDisableWaiting, bool abShowControlsDisabledMessage) native global", "Function PrecacheCharGen() native global", "Function ShakeCamera(Form akSource = None, float afStrength = 0.5, float afDuration = 0.0) native global", "Function ForceFirstPerson() native global", "Function FadeOutGame(bool abFadingOut, bool abBlackFade, float afSecsBeforeFade, float afFadeDuration, bool abStayFaded = false) native global"),
            TestHosts.Stub("Utility", null, "Function Wait(float afSeconds) native global"),
            TestHosts.Stub("InputEnableLayer", null, "InputEnableLayer Function Create() native global", "Function DisablePlayerControls(bool abMovement = true) native"),
            TestHosts.Stub("Actor", null, "bool Function PlayIdle(Form akIdle) native"),
            TestHosts.Stub("Faction", null, "Function ModCrimeGold(Int amount, Bool violent = false) native"),
            TestHosts.Stub("Probe", null, "Faction Function Crime() global native", "Actor Function Companion() global native", "Form Function IdleForm() global native", "Function Done(string asWhat) global native"),
            new ScriptSpec("Mq101Opening", $"Scriptname Mq101Opening\nEvent OnInit()\n{body}\nEndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Crime"), _ => PapyrusValue.FromObject(new EngineObjectReference("000100:Fallout4.esm") { ScriptType = "Faction" }));
        host.RegisterNative(new NativeId("Probe", "Companion"), _ => PapyrusValue.FromObject(new EngineObjectReference("0001D162:Fallout4.esm") { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "IdleForm"), _ => PapyrusValue.FromObject(new EngineObjectReference("0A7D40:Fallout4.esm") { ScriptType = "Form" }));
        host.RegisterNative(new NativeId("Probe", "Done"), arguments => { finished.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        return new GameSession(host, gate, new[] { new QuestStartupInput(Quest, true, new[] { "Mq101Opening" }, 0, 0, Metadata: EmptyMetadata) });
    }

    [Fact]
    public void ABackedOpeningRunsTwoSimulatedSecondsWithNoSilentOutcomes()
    {
        using var session = Session(
            "  Game.SetInCharGen(true, true, true)\n  InputEnableLayer layer = InputEnableLayer.Create()\n  Utility.Wait(0.5)\n  Probe.Done(\"after wait\")", out var done);

        var run = HeadlessMq101Runner.Run(session);

        Assert.True(run.Startup.Applied, string.Join("; ", run.Startup.Reasons));
        Assert.Equal(60, run.Steps);
        Assert.Equal(2.0, run.SimulatedSeconds, 6);
        Assert.Equal(new[] { "after wait" }, done);
        Assert.Equal(0, run.Chargen.PendingWaits);
        Assert.True(run.Chargen.InCharGen);
        Assert.Equal(0, run.NullCallbacks);
        Assert.Equal(0, run.CosmeticNoops);
    }

    [Fact]
    public void ANativeCalledByTheScriptLandsInTheComposedLiveService()
    {
        using var session = Session("  Probe.Crime().ModCrimeGold(7)", out _);

        var run = HeadlessMq101Runner.Run(session);

        Assert.True(run.Startup.Applied, string.Join("; ", run.Startup.Reasons));
        Assert.Equal(7, run.Services.Factions.GetCrimeGold("000100:Fallout4.esm"));
        Assert.IsType<OpenCommonwealth.Services.Interaction.LiveInputLayerService>(run.Services.InputLayers);
        Assert.Equal(0, run.NullCallbacks + run.CosmeticNoops);
    }

    [Fact]
    public void ACosmeticSinkIsCountedAndNamed()
    {
        using var session = Session("  Game.PrecacheCharGen()\n  Probe.Done(\"precached\")", out var done);

        var run = HeadlessMq101Runner.Run(session);

        Assert.Equal(new[] { "precached" }, done);
        Assert.Equal(1, run.CosmeticNoops);
        Assert.Equal(new[] { "Game.PrecacheCharGen" }, run.Silent.Names(SilentOutcome.CosmeticNoop));
        Assert.Equal(0, run.NullCallbacks);
    }

    [Fact]
    public void AnInvokedButUnwiredCallbackIsCountedAndNamed()
    {
        using var session = Session("  if Probe.Companion().PlayIdle(Probe.IdleForm())\n    Probe.Done(\"played\")\n  else\n    Probe.Done(\"not played\")\n  endif", out var done);

        var run = HeadlessMq101Runner.Run(session);

        Assert.Equal(new[] { "not played" }, done);
        Assert.Equal(1, run.NullCallbacks);
        Assert.Equal(new[] { "Chargen.PlayIdle" }, run.Silent.Names(SilentOutcome.NullCallback));
        Assert.Equal(0, run.CosmeticNoops);
    }

    [Fact]
    public void TheCountersOfOneRunAreNotSeenByAnother()
    {
        using var noisy = Session("  Game.PrecacheCharGen()", out _);
        using var quiet = Session("  Game.SetInCharGen(true, true, true)", out _);

        var first = HeadlessMq101Runner.Run(noisy);
        var second = HeadlessMq101Runner.Run(quiet);

        Assert.Equal(1, first.CosmeticNoops);
        Assert.Equal(0, second.CosmeticNoops);
    }

    [Fact]
    public void ANativeTheProductionBridgeOwnsIsBoundByTheBridgeNotCountedAsACosmeticSink()
    {
        using var session = Session("  InputEnableLayer layer = InputEnableLayer.Create()\n  layer.DisablePlayerControls(true)\n  Probe.Done(\"disabled\")", out var done);

        var run = HeadlessMq101Runner.Run(session);

        Assert.True(run.Startup.Applied, string.Join("; ", run.Startup.Reasons));
        Assert.Equal(new[] { "disabled" }, done);
        Assert.DoesNotContain("InputEnableLayer.DisablePlayerControls", run.Silent.Names(SilentOutcome.CosmeticNoop));
        Assert.Equal(0, run.CosmeticNoops);
        Assert.DoesNotContain(run.ChargenBinding.Natives, outcome => outcome.Family.Native == new NativeId("InputEnableLayer", "DisablePlayerControls"));
    }

    [Fact]
    public void AScriptCallingFadeOutGameIsCountedAsAnUnwiredFadeController()
    {
        using var session = Session("  Game.FadeOutGame(true, true, 0.0, 1.0)\n  Probe.Done(\"faded\")", out var done);

        var run = HeadlessMq101Runner.Run(session);

        Assert.True(run.Startup.Applied, string.Join("; ", run.Startup.Reasons));
        Assert.Equal(new[] { "faded" }, done);
        Assert.Equal(new[] { "Game.FadeOutGame" }, run.Silent.Names(SilentOutcome.NullCallback));
    }

    [Fact]
    public void AScriptCallingTheBridgesUnwiredShakeCameraAndForceFirstPersonIsCounted()
    {
        using var session = Session("  Game.ShakeCamera(None, 0.8, 2.0)\n  Game.ForceFirstPerson()\n  Probe.Done(\"shook\")", out var done);

        var run = HeadlessMq101Runner.Run(session);

        Assert.True(run.Startup.Applied, string.Join("; ", run.Startup.Reasons));
        Assert.Equal(new[] { "shook" }, done);
        Assert.Equal(new[] { "Game.ForceFirstPerson", "Game.ShakeCamera" }, run.Silent.Names(SilentOutcome.NullCallback));
        Assert.Equal(0, run.CosmeticNoops);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System.Text;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Tests;
using Xunit;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

[Trait("Category", "RealData")]
public sealed class Mq101HeadlessRealTests
{
    private static readonly string[] ExpectedCosmeticNoops =
    {
        "Game.PrecacheCharGen", "Game.ForceDisableSSRGodraysDirLight", "Game.ShakeController", "Weather.EnableAmbientParticles",
        "Actor.SetHasCharGenSkeleton", "Actor.ChangeAnimArchetype", "Actor.ChangeAnimFaceArchetype", "Actor.ChangeAnimFlavor",
        "Actor.SetLookAt", "Actor.ClearLookAt", "Actor.SnapIntoInteraction", "Actor.SetOutfit",
        "SoundCategory.Push", "SoundCategory.Remove", "SoundCategorySnapshot.Push", "SoundCategorySnapshot.Remove",
    };

    private static readonly string[] ExpectedNullCallbacks =
    {
        "Game.FadeOutGame", "Game.ShakeCamera", "Game.ForceFirstPerson",
        "Chargen.PlayIdle", "Chargen.PlayIdleWithTarget", "Chargen.Is3DLoaded", "Chargen.TranslateTo", "Chargen.StopTranslation",
        "Chargen.BaseObject", "Chargen.FormType",
    };

    [RealDataFact]
    public void Mq101RunsTwoSimulatedSecondsHeadlessAndNamesNoSilentOutcomeOutsideTheExpectedList()
    {
        var data = RegistryCorpusRealTests.DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        var record = environment.FindEditorId("MQ101", "QUST") ?? throw new InvalidOperationException("MQ101 is not in Fallout4.esm");
        var key = environment.Info(record).FormKey.ToString();
        var input = RadicleQuestStartup.Build(environment, new HashSet<string> { key }).SingleOrDefault(row => row.Quest == key)
            ?? throw new InvalidOperationException($"MQ101 ({key}) has no quest startup row");
        input = input with { StartGameEnabled = true };

        using var scripts = OpenedScriptSet.Open(new[] { data }, Fo4Data.Archives(data));
        using var cache = new TempCache();
        ScriptCacheBuilder.Build(scripts, data, cache.Root, new[] { input });
        using var session = GameSessionLoader.Load(cache.Root);
        session.BindQuestNatives(session.QuestStartup.Select(row => row.Quest));
        var globals = new Dictionary<string, double>();
        new FormLookupNativeAdapters(session.Host, session.Gate, form => Mq101ProofRealTests.Resolve(environment, form),
            form => globals.TryGetValue(form, out var set) ? set : Mq101ProofRealTests.Parse(form) is { } global ? Mq101ProofRealTests.GlobalValue(environment, global) : null,
            (form, value) => globals[form] = value).Bind();

        var run = HeadlessMq101Runner.Run(session);

        var output = Environment.GetEnvironmentVariable("MQ101_HEADLESS_OUT");
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, "mq101-headless.txt");
        var ran = session.FragmentRuns.Any(fragment => fragment.Stage == 0 && fragment.Function == "Fragment_Stage_0000_Item_01");
        var progress = $"failed initializations {session.FailedInitializations}; fragments run {session.FragmentsRun}, refused {session.FragmentsRefused}; stage 0 fragment ran {ran}";
        var report = new StringBuilder().AppendLine($"MQ101 headless run, quest {key}").AppendLine(run.Describe()).AppendLine(progress);
        foreach (var failure in session.FragmentFailures) report.AppendLine($"refused: stage {failure.Stage} {failure.Function}: {failure.Reason}");
        foreach (var line in run.Log) report.AppendLine(line);
        File.WriteAllText(output, report.ToString());

        Assert.True(run.Startup.Applied, string.Join("; ", run.Startup.Reasons));
        Assert.Equal(2.0, run.SimulatedSeconds, 6);
        Assert.True(session.Quests.InstancesFor(key).All(instance => instance.Failure is null));
        Assert.True(session.FailedInitializations == 0 && session.FragmentFailures.Count == 0 && ran, progress);
        Assert.Empty(run.Silent.Names(SilentOutcome.NullCallback).Except(ExpectedNullCallbacks));
        Assert.Empty(run.Silent.Names(SilentOutcome.CosmeticNoop).Except(ExpectedCosmeticNoops));
    }
}
}
