namespace OpenCw.Papyrus.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;
using ControlLock = OpenCommonwealth.Services.Interaction.PlayerControlLock;
using ControlMask = OpenCommonwealth.Services.Interaction.PlayerControlMask;

public sealed class UiAudioAdoptionPortTests : HostFixture
{
    private const string QuestKey = "000123:Test.esm";
    private const string Spouse = "000124:Test.esm";
    private const string Target = "000125:Test.esm";
    private const string Idle = "000126:Test.esm";
    private const string Marker = "000127:Test.esm";
    private const string Category = "000128:Test.esm";
    private const string Snapshot = "000129:Test.esm";
    private const string BaseForm = "00012A:Test.esm";

    private static readonly string[] Sinks =
    {
        "Game.ForceDisableSSRGodraysDirLight", "Game.PrecacheCharGen", "Game.ShakeController", "SoundCategory.Push", "SoundCategory.Remove",
        "SoundCategorySnapshot.Push", "SoundCategorySnapshot.Remove", "Weather.EnableAmbientParticles",
    };

    private static readonly string[] SinkCalls =
    {
        "log Game.PrecacheCharGen: presentation only, nothing is drawn",
        "log Game.ForceDisableSSRGodraysDirLight: presentation only, nothing is drawn",
        "log Game.ShakeController: presentation only, nothing is drawn",
        "log Weather.EnableAmbientParticles: presentation only, nothing is drawn",
        "log SoundCategory.Push: presentation only, nothing is drawn",
        "log SoundCategory.Remove: presentation only, nothing is drawn",
        "log SoundCategorySnapshot.Push: presentation only, nothing is drawn",
        "log SoundCategorySnapshot.Remove: presentation only, nothing is drawn",
    };

    private static readonly string[] IdleCalls = { $"idle {Spouse} {Idle} {Target}" };

    private static readonly string[] MoveCalls =
    {
        $"move {Target} {Marker} 1 2 3",
        $"log ObjectReference.MoveTo {Target} -> {Marker}: move skipped because mover or target is unavailable",
    };

    private static readonly string[] TranslateCalls =
    {
        $"translate {Target} 1 2 3 4 5 6 7 0",
        $"log ObjectReference.TranslateTo {Target}: translation skipped because reference or driver is unavailable",
    };

    private static readonly string[] StopCalls = { $"stop {Target}" };

    private static readonly string[] MissingArgumentCalls =
    {
        $"log Actor.PlayIdleWithTarget on {Spouse}: no idle was given",
        $"log Actor.PlayIdleWithTarget on {Spouse}: no target was given",
    };

    private sealed class Side
    {
        public Side(bool aliasesFilled)
        {
            Context = new ChargenHostContext
            {
                MoveTo = (mover, target, offsets) =>
                {
                    Calls.Add($"move {mover} {target} {offsets[0]} {offsets[1]} {offsets[2]}");
                    return false;
                },
                Log = message => Calls.Add("log " + message),
                PlayIdleWithTarget = (actor, idle, target) =>
                {
                    Calls.Add($"idle {actor} {idle} {target}");
                    return true;
                },
                TranslateTo = (reference, x, y, z, rx, ry, rz, speed, rotation) =>
                {
                    Calls.Add($"translate {reference} {x} {y} {z} {rx} {ry} {rz} {speed} {rotation}");
                    return false;
                },
                StopTranslation = reference => Calls.Add("stop " + reference),
                BaseObject = reference =>
                {
                    Calls.Add("base " + reference);
                    return reference == Marker ? BaseForm : null;
                },
                FormType = form =>
                {
                    Calls.Add("type " + form);
                    return form == BaseForm ? "Static" : null;
                },
                ResolveAlias = (quest, alias) => aliasesFilled && quest == QuestKey ? alias switch { 1 => Spouse, 2 => Target, _ => null } : null,
            };
        }

        public List<string> Calls { get; } = new();
        public ChargenHostContext Context { get; }
        public string[] Silenced => Context.Silent.Names(SilentOutcome.CosmeticNoop).OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    private sealed record Run(RadicleScriptHost Host, ScriptInstance Instance, Side Legacy, Side Service, int Adopted, VmResult Result)
    {
        public Side Active => Adopted > 0 ? Service : Legacy;
        public Side Unused => Adopted > 0 ? Legacy : Service;
        public List<string> Seen { get; init; } = new();
    }

    private static PapyrusValue Object(string key, string script) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = script });

    private static PapyrusValue Alias(int alias, string script) =>
        PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(QuestKey, alias)) { ScriptType = script });

    private Run Execute(string function, bool adopt, bool aliasesFilled = true, bool adoptBeforeLegacy = false, IAudioVisualService? av = null)
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Game", null, "Function PrecacheCharGen() native global", "Function ForceDisableSSRGodraysDirLight(Bool abDisable) native global",
                "Function ShakeController(Float afLeft, Float afRight, Float afDuration) native global"),
            TestHosts.Stub("Weather", null, "Function EnableAmbientParticles(Bool abEnable) native global"),
            TestHosts.Stub("SoundCategory", null, "Function Push() native", "Function Remove() native"),
            TestHosts.Stub("SoundCategorySnapshot", null, "Function Push() native", "Function Remove() native"),
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", null,
                "Form Function GetBaseObject() native",
                "Function MoveTo(ObjectReference akTarget, Float afXOffset = 0.0, Float afYOffset = 0.0, Float afZOffset = 0.0, Bool abMatchRotation = true) native",
                "Function TranslateTo(Float x, Float y, Float z, Float rx, Float ry, Float rz, Float speed, Float rotationSpeed = 0.0) native",
                "Function StopTranslation() native"),
            TestHosts.Stub("Actor", "ObjectReference", "Bool Function PlayIdleWithTarget(ObjectReference idle, ObjectReference target) native"),
            TestHosts.Stub("Probe", null, "Actor Function Spouse() global native", "ObjectReference Function Target() global native",
                "ObjectReference Function Idle() global native", "ObjectReference Function Marker() global native",
                "SoundCategory Function Category() global native", "SoundCategorySnapshot Function Snapshot() global native",
                "ObjectReference Function BaseForm() global native", "ObjectReference Function Placed() global native",
                "Function Seen(Form akForm) global native"),
            new ScriptSpec("UiAudioUser", "Scriptname UiAudioUser\nBool Property Played Auto\nBool Property PlayedWithoutIdle Auto\nBool Property PlayedWithoutTarget Auto\n" +
                "Function RunSinks()\n  Game.PrecacheCharGen()\n  Game.ForceDisableSSRGodraysDirLight(true)\n  Game.ShakeController(0.5, 0.5, 1.0)\n" +
                "  Weather.EnableAmbientParticles(false)\n  Probe.Category().Push()\n  Probe.Category().Remove()\n" +
                "  Probe.Snapshot().Push()\n  Probe.Snapshot().Remove()\nEndFunction\n" +
                "Function RunIdle()\n  Played = Probe.Spouse().PlayIdleWithTarget(Probe.Idle(), Probe.Target())\nEndFunction\n" +
                "Function RunMove()\n  Probe.Target().MoveTo(Probe.Marker(), 1.0, 2.0, 3.0, false)\nEndFunction\n" +
                "Function RunTranslate()\n  Probe.Target().TranslateTo(1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0)\nEndFunction\n" +
                "Function RunStop()\n  Probe.Target().StopTranslation()\nEndFunction\n" +
                "Function RunMoveToNone()\n  Probe.Target().MoveTo(None)\nEndFunction\n" +
                "Function RunStopOnForm()\n  Probe.BaseForm().StopTranslation()\nEndFunction\n" +
                "Function SeeBases()\n  Probe.Seen(Probe.Marker().GetBaseObject())\n  Probe.Seen(Probe.Placed().GetBaseObject())\n" +
                "  Probe.Seen(Probe.Idle().GetBaseObject())\nEndFunction\n" +
                "Function SeeBaseOfAlias()\n  Probe.Seen(Probe.Target().GetBaseObject())\nEndFunction\n" +
                "Function RunMissingArguments()\n  PlayedWithoutIdle = Probe.Spouse().PlayIdleWithTarget(None, Probe.Target())\n" +
                "  PlayedWithoutTarget = Probe.Spouse().PlayIdleWithTarget(Probe.Idle(), None)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Spouse"), _ => Alias(1, "Actor"));
        host.RegisterNative(new NativeId("Probe", "Target"), _ => Alias(2, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Idle"), _ => Object(Idle, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Marker"), _ => Object(Marker, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Category"), _ => Object(Category, "SoundCategory"));
        host.RegisterNative(new NativeId("Probe", "Snapshot"), _ => Object(Snapshot, "SoundCategorySnapshot"));
        host.RegisterNative(new NativeId("Probe", "BaseForm"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(BaseForm)) { ScriptType = "ObjectReference" }));

        var legacy = new Side(aliasesFilled);
        var service = new Side(aliasesFilled);
        var seen = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Placed"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(BaseForm, Category)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Reference is EngineObjectReference form ? $"{form.Identity}|{form.Owner?.Key}|{form.ScriptType}" : "none");
            return PapyrusValue.None;
        });
        var quests = new QuestSceneService();
        if (aliasesFilled)
        {
            Assert.True(quests.ForceAliasToReference(QuestKey, "1", Spouse));
            Assert.True(quests.ForceAliasToReference(QuestKey, "2", Target));
        }
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), quests,
            av ?? new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => service.Context),
        };

        var adopted = adoptBeforeLegacy ? UiAudioServiceAdoption.Enable(host, services) : 0;
        new ChargenNativeAdapters(host, gate, legacy.Context).Bind();
        if (adopt) adopted = UiAudioServiceAdoption.Enable(host, services);

        var instance = host.Attach("UiAudioUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        return new Run(host, instance, legacy, service, adopted, host.RunEvent(instance, function)) { Seen = seen };
    }

    private static bool Read(Run run, string property)
    {
        Assert.True(run.Host.TryReadScalarProperty(run.Instance, property, out var value));
        return (bool)value;
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 17)]
    public void ThePresentationSinksLogAndRecordTheSameOnBothPaths(bool adopt, int adopted)
    {
        var run = Execute("RunSinks", adopt);

        Assert.True(run.Result.Completed, TestHosts.Describe(run.Host, run.Result));
        Assert.Equal(adopted, run.Adopted);
        Assert.Equal(SinkCalls, run.Active.Calls);
        Assert.Equal(Sinks, run.Active.Silenced);
        Assert.Empty(run.Unused.Calls);
        Assert.Empty(run.Unused.Silenced);
    }

    [Fact]
    public void PipBoyMaskAchievementAndStatCallsLetTheScriptRunOn()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("Game", null, "Function EnablePipboyHDRMask(Bool abEnable = true) native global",
                "Function ShowPipboyPlugin() native global",
                "Function ShowPipboyBootSequence(String asAnimationName) native global",
                "Function AddAchievement(Int aiAchievementID) native global",
                "Function IncrementStat(String asStatName, Int aiModAmount = 1) native global",
                "Int Function QueryStat(String asStat) native global"),
            new ScriptSpec("StatUser", "Scriptname StatUser\nBool Property Done Auto\nInt Property Read Auto\n" +
                "Function Run()\n  Game.EnablePipboyHDRMask(false)\n  Game.ShowPipboyPlugin()\n  Game.ShowPipboyBootSequence(\"PipboyBoot\")\n  Game.AddAchievement(1)\n  Game.IncrementStat(\"Stat\")\n  Read = Game.QueryStat(\"Stat\")\n  Done = true\nEndFunction\n")));
        var side = new Side(true);
        var stats = new List<(string, long)>();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => side.Context)
            {
                StatSink = (name, amount) => { stats.Add((name, amount)); return true; },
                StatSource = name => stats.Where(stat => stat.Item1 == name).Sum(stat => stat.Item2),
            },
        };
        string[] natives = { "Game.AddAchievement", "Game.EnablePipboyHDRMask", "Game.ShowPipboyBootSequence", "Game.ShowPipboyPlugin", "Game.IncrementStat", "Game.QueryStat" };
        foreach (var name in natives)
        {
            var native = new NativeId("Game", name["Game.".Length..]);
            Assert.Contains(native, UiAudioServiceNativeAdapters.Adopted);
            Assert.True(host.TryRegisterGeneratedNative(native, services, NativeTargetKind.Static));
        }

        var instance = host.Attach("StatUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Done", out var done));
        Assert.True((bool)done);
        Assert.Equal(natives[..4], side.Silenced);
        Assert.Equal(("Stat", 1L), Assert.Single(stats));
        Assert.True(host.TryReadScalarProperty(instance, "Read", out var read));
        Assert.Equal(1, Convert.ToInt32(read));
    }

    private sealed class SnapshotSink : IAudioVisualService
    {
        public List<string> Snapshots { get; } = new();
        public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => AudioPlayHandle.Invalid;
        public bool StopSound(AudioPlayHandle handle) => false;
        public bool SetMusicTypeActive(string musicTypeKey, bool active) => true;
        public bool SetRadioStationActive(string radioRefKey, bool active) => true;
        public bool IsRadioStationActive(string radioRefKey) => false;
        public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0) => true;
        public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => true;
        public bool RemoveImageSpaceModifier(string imodKey) => true;
        public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0) => true;
        public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF) => true;

        public bool SetSoundSnapshotActive(string snapshotKey, bool active)
        {
            Snapshots.Add($"{snapshotKey} {(active ? "push" : "remove")}");
            return true;
        }
    }

    [Fact]
    public void SnapshotPushAndRemoveReachTheAudioServiceInsteadOfTheCosmeticSink()
    {
        var sink = new SnapshotSink();
        var run = Execute("RunSinks", adopt: true, av: new AudioVisualService(sink));

        Assert.True(run.Result.Completed, TestHosts.Describe(run.Host, run.Result));
        Assert.Equal(new[] { $"{Snapshot} push", $"{Snapshot} remove" }, sink.Snapshots);
        Assert.Equal(SinkCalls.Where(call => !call.Contains("SoundCategorySnapshot")), run.Active.Calls);
        Assert.Equal(Sinks.Where(name => !name.StartsWith("SoundCategorySnapshot", StringComparison.Ordinal)), run.Active.Silenced);
    }

    private Run Completed(string function, bool adopt, string[] calls)
    {
        var run = Execute(function, adopt);

        Assert.True(run.Result.Completed, TestHosts.Describe(run.Host, run.Result));
        Assert.Equal(calls, run.Active.Calls);
        Assert.Empty(run.Unused.Calls);
        return run;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayIdleWithTargetHandsTheResolvedActorIdleAndTargetToTheHostOnBothPaths(bool adopt) =>
        Assert.True(Read(Completed("RunIdle", adopt, IdleCalls), "Played"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MoveToHandsTheResolvedMoverTargetAndOffsetsToTheHostOnBothPaths(bool adopt) => Completed("RunMove", adopt, MoveCalls);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TranslateToHandsTheResolvedReferenceAndNumbersToTheHostOnBothPaths(bool adopt) => Completed("RunTranslate", adopt, TranslateCalls);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StopTranslationHandsTheResolvedReferenceToTheHostOnBothPaths(bool adopt) => Completed("RunStop", adopt, StopCalls);

    [Theory]
    [InlineData("RunMoveToNone", "the receiver is not an object reference", false)]
    [InlineData("RunMoveToNone", "the receiver is not an object reference", true)]
    [InlineData("RunStopOnForm", "the receiver owner kind Form is unsupported", false)]
    [InlineData("RunStopOnForm", "the receiver owner kind Form is unsupported", true)]
    public void ANoneTargetAndAFormReceiverAreRefusedWithTheSameReasonOnBothPaths(string function, string reason, bool adopt)
    {
        var run = Execute(function, adopt);

        Assert.False(run.Result.Completed);
        Assert.Contains(reason, run.Host.LastNativeFailure);
        Assert.Empty(run.Legacy.Calls);
        Assert.Empty(run.Service.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayIdleWithTargetAnswersFalseAndLogsWhenTheIdleOrTargetIsNoneOnBothPaths(bool adopt)
    {
        var run = Execute("RunMissingArguments", adopt);

        Assert.True(run.Result.Completed, TestHosts.Describe(run.Host, run.Result));
        Assert.False(Read(run, "PlayedWithoutIdle"));
        Assert.False(Read(run, "PlayedWithoutTarget"));
        Assert.Equal(MissingArgumentCalls, run.Active.Calls);
        Assert.Empty(run.Unused.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnfilledAliasReceiverFailsTheCallWithTheSameReasonOnBothPaths(bool adopt)
    {
        var run = Execute("RunIdle", adopt, aliasesFilled: false);

        Assert.False(run.Result.Completed);
        Assert.Contains($"the receiver quest alias {QuestKey}#1 is currently unfilled", run.Host.LastNativeFailure);
        Assert.Empty(run.Legacy.Calls);
        Assert.Empty(run.Service.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetBaseObjectAnswersATypedFormFromTheOwnerOrTheHostOnBothPaths(bool adopt)
    {
        var run = Completed("SeeBases", adopt, [$"base {Marker}", $"type {BaseForm}", $"type {BaseForm}", $"base {Idle}"]);

        Assert.Equal([$"{BaseForm}||Static", $"{BaseForm}||Static", "none"], run.Seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetBaseObjectOnAnAliasReceiverIsRefusedOnBothPaths(bool adopt)
    {
        var run = Execute("SeeBaseOfAlias", adopt);

        Assert.False(run.Result.Completed);
        Assert.Contains("the receiver owner kind QuestAlias has no reference key", run.Host.LastNativeFailure);
        Assert.Empty(run.Legacy.Calls);
        Assert.Empty(run.Service.Calls);
        Assert.Empty(run.Seen);
    }

    [Fact]
    public void EnablingBeforeTheLegacyBinderAdoptsNothing()
    {
        var run = Execute("RunMove", adopt: false, adoptBeforeLegacy: true);

        Assert.True(run.Result.Completed, TestHosts.Describe(run.Host, run.Result));
        Assert.Equal(0, run.Adopted);
        Assert.Equal(MoveCalls, run.Legacy.Calls);
        Assert.Empty(run.Service.Calls);
    }

    private const string LayerKey = "InputEnableLayer:1";

    private static readonly string[] LayerFlagNames =
    {
        "Movement", "Fighting", "CamSwitch", "Looking", "Sneaking", "Menu", "Activate", "Journal", "JournalTabs", "VATS", "Favorites", "Running",
        "Sprinting", "ZKey",
    };

    private static readonly string[] LayerEnableNames = LayerFlagNames.Where(name => name is not ("Movement" or "CamSwitch")).ToArray();

    private static readonly string[] LayerDisableNames = LayerFlagNames.Where(name => name != "JournalTabs").ToArray();

    private static readonly string LayerQueries = string.Concat(LayerFlagNames.Select(name => $"  Probe.Saw(Probe.Layer().Is{name}Enabled())\n"));

    private static readonly bool[] MovementAndCamSwitchOnly =
    {
        true, false, true, false, false, false, false, false, false, false, false, false, false, false,
    };

    private sealed record InputRun(RadicleScriptHost Host, ControlLock Legacy, ControlLock Service, int Adopted, VmResult Result, List<bool> Saw,
        List<(double Strength, double Duration)> LegacyShakes, List<(double Strength, double Duration)> ServiceShakes, int[] ForceFirstPersonCounts)
    {
        public ControlLock Active => Adopted > 0 ? Service : Legacy;
        public ControlLock Unused => Adopted > 0 ? Legacy : Service;
        public List<(double Strength, double Duration)> ActiveShakes => Adopted > 0 ? ServiceShakes : LegacyShakes;
        public List<(double Strength, double Duration)> UnusedShakes => Adopted > 0 ? LegacyShakes : ServiceShakes;
        public int ActiveForceFirstPerson => ForceFirstPersonCounts[Adopted > 0 ? 1 : 0];
        public int UnusedForceFirstPerson => ForceFirstPersonCounts[Adopted > 0 ? 0 : 1];

        public ControlMask LayerMask(ControlLock controls, string layer = LayerKey) =>
            controls.TryGetLayer(layer, out var mask, out _) ? mask : ControlMask.None;
    }

    private InputRun ExecuteInput(string function, bool adopt, bool geometryShown = true)
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("Form"),
            TestHosts.Stub("Game", null, "Function DisablePlayerControls(Bool abMovement = true, Bool abFighting = true) native global",
                "Function EnablePlayerControls(Bool abMovement = true, Int aiFighting = 1) native global",
                "Function ShowFirstPersonGeometry(Bool abShow = true) native global", "Bool Function IsMovementControlsEnabled() native global",
                "Bool Function IsLookingControlsEnabled() native global", "Bool Function IsFightingControlsEnabled() native global",
                "Function ShakeCamera(Form akSource = None, Float afStrength = 0.5, Float afDuration = 0.0) native global",
                "Function ForceFirstPerson() native global"),
            TestHosts.Stub("InputEnableLayer", null, LayerEnableNames.Select(name => $"Function Enable{name}(Bool abEnable = true) native")
                .Concat(LayerDisableNames.Select(name => $"Function Disable{name}() native"))
                .Concat(LayerFlagNames.Select(name => $"Bool Function Is{name}Enabled() native"))
                .Append("Function DisablePlayerControls(Bool abMovement = true, Bool abFighting = true) native")
                .Append("Function EnablePlayerControls(Bool abMovement = true, Int aiFighting = 1) native").ToArray()),
            TestHosts.Stub("Probe", null, "InputEnableLayer Function Layer() global native", "Function Saw(Bool abValue) global native",
                "Form Function UnfilledAlias() global native"),
            new ScriptSpec("InputUser", "Scriptname InputUser\n" +
                "Function DisableEach()\n" + string.Concat(LayerDisableNames.Select(name => $"  Probe.Layer().Disable{name}()\n")) + LayerQueries + "EndFunction\n" +
                "Function EnableEachOff()\n" + string.Concat(LayerEnableNames.Select(name => $"  Probe.Layer().Enable{name}(false)\n")) + LayerQueries +
                "EndFunction\n" +
                "Function EnableEachByDefault()\n  Probe.Layer().DisablePlayerControls()\n  Probe.Layer().DisableSprinting()\n  Probe.Layer().DisableZKey()\n" +
                string.Concat(LayerEnableNames.Select(name => $"  Probe.Layer().Enable{name}()\n")) + LayerQueries + "EndFunction\n" +
                "Function LayerMasks()\n  Probe.Layer().DisablePlayerControls()\n  Probe.Layer().EnablePlayerControls(false, 0)\nEndFunction\n" +
                "Function LayerShortMask()\n  Probe.Layer().DisablePlayerControls(true, false)\nEndFunction\n" +
                "Function GameMasks()\n  Game.DisablePlayerControls(true, false)\n  Probe.Saw(Game.IsMovementControlsEnabled())\n" +
                "  Probe.Saw(Game.IsLookingControlsEnabled())\n  Probe.Saw(Game.IsFightingControlsEnabled())\n  Game.EnablePlayerControls(false, 0)\n" +
                "  Probe.Saw(Game.IsMovementControlsEnabled())\n  Probe.Saw(Game.IsLookingControlsEnabled())\n  Probe.Saw(Game.IsFightingControlsEnabled())\n" +
                "EndFunction\n" +
                "Function HideGeometry()\n  Game.ShowFirstPersonGeometry(false)\nEndFunction\n" +
                "Function ShowGeometry()\n  Game.ShowFirstPersonGeometry()\nEndFunction\n" +
                "Function ShakeAndForce()\n  Game.ShakeCamera(Probe.UnfilledAlias(), 0.75, 1.5)\n  Game.ShakeCamera()\n  Game.ForceFirstPerson()\nEndFunction\n")));
        var saw = new List<bool>();
        host.RegisterNative(new NativeId("Probe", "Layer"), _ => Object(LayerKey, "InputEnableLayer"));
        host.RegisterNative(new NativeId("Probe", "UnfilledAlias"), _ => Alias(9, "Form"));
        host.RegisterNative(new NativeId("Probe", "Saw"), arguments =>
        {
            saw.Add(arguments[0].Flag);
            return PapyrusValue.None;
        });

        var legacyShakes = new List<(double Strength, double Duration)>();
        var serviceShakes = new List<(double Strength, double Duration)>();
        var forceCounts = new int[2];
        var legacy = new ControlLock { ShowFirstPersonGeometry = geometryShown };
        var service = new ControlLock
        {
            ShowFirstPersonGeometry = geometryShown,
            CameraShakeHandler = (strength, duration) => serviceShakes.Add((strength, duration)),
            ForceFirstPersonHandler = () => forceCounts[1]++,
        };
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(),
            new OpenCommonwealth.Services.Interaction.LiveInputLayerService(service, new OpenCommonwealth.Services.Papyrus.World.FastTravelState(_ => null)),
            new InventoryService(), new QuestSceneService(), new AudioVisualService(), new UiMenuService());

        OpenCommonwealth.PapyrusPresentationBridge.Bind(host, () => null, legacy, _ => { }, null,
            (strength, duration) => legacyShakes.Add((strength, duration)), () => forceCounts[0]++);
        var adopted = adopt ? UiAudioServiceAdoption.Enable(host, services) : 0;

        var instance = host.Attach("InputUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var run = new InputRun(host, legacy, service, adopted, host.RunEvent(instance, function), saw, legacyShakes, serviceShakes, forceCounts);
        Assert.True(run.Result.Completed, TestHosts.Describe(run.Host, run.Result));
        Assert.Equal(adopt ? 59 : 0, run.Adopted);
        return run;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryLayerDisableNativeSetsItsOwnControlOnBothPaths(bool adopt)
    {
        var run = ExecuteInput("DisableEach", adopt);

        Assert.Equal(ControlMask.AllControls, run.LayerMask(run.Active));
        Assert.Equal(0, run.Unused.LayerCount);
        Assert.Equal(new bool[LayerFlagNames.Length], run.Saw);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryLayerEnableNativeGivenFalseDisablesItsOwnControlOnBothPaths(bool adopt)
    {
        var run = ExecuteInput("EnableEachOff", adopt);

        Assert.Equal(ControlMask.AllControls & ~(ControlMask.Movement | ControlMask.CamSwitch), run.LayerMask(run.Active));
        Assert.Equal(0, run.Unused.LayerCount);
        Assert.Equal(MovementAndCamSwitchOnly, run.Saw);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryLayerEnableNativeDefaultsToEnablingItsOwnControlOnBothPaths(bool adopt)
    {
        var run = ExecuteInput("EnableEachByDefault", adopt);

        Assert.Equal(ControlMask.Movement | ControlMask.CamSwitch, run.LayerMask(run.Active));
        Assert.Equal(1, run.Active.LayerCount);
        Assert.Equal(0, run.Unused.LayerCount);
        Assert.Equal(MovementAndCamSwitchOnly.Select(enabled => !enabled), run.Saw);
    }

    [Theory]
    [InlineData("LayerMasks", ControlMask.Movement, false)]
    [InlineData("LayerMasks", ControlMask.Movement, true)]
    [InlineData("LayerShortMask", ControlMask.All & ~ControlMask.Fighting, false)]
    [InlineData("LayerShortMask", ControlMask.All & ~ControlMask.Fighting, true)]
    public void TheLayerMaskNativesTreatMissingAndNonBoolArgumentsAsTrueOnBothPaths(string function, ControlMask expected, bool adopt)
    {
        var run = ExecuteInput(function, adopt);

        Assert.Equal(expected, run.LayerMask(run.Active));
        Assert.Equal(0, run.Unused.LayerCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheGameMaskAndQueryNativesUseTheGameLayerOnBothPaths(bool adopt)
    {
        var run = ExecuteInput("GameMasks", adopt);

        Assert.Equal(ControlMask.Movement, run.LayerMask(run.Active, ControlLock.GameLayerId));
        Assert.Equal(1, run.Active.LayerCount);
        Assert.Equal(0, run.Unused.LayerCount);
        Assert.Equal(new[] { false, false, true, false, true, true }, run.Saw);
    }

    [Theory]
    [InlineData("HideGeometry", true, false, false)]
    [InlineData("HideGeometry", true, false, true)]
    [InlineData("ShowGeometry", false, true, false)]
    [InlineData("ShowGeometry", false, true, true)]
    public void ShowFirstPersonGeometryWritesTheGivenOrDefaultFlagOnBothPaths(string function, bool before, bool after, bool adopt)
    {
        var run = ExecuteInput(function, adopt, before);

        Assert.Equal(after, run.Active.ShowFirstPersonGeometry);
        Assert.Equal(before, run.Unused.ShowFirstPersonGeometry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShakeCameraAndForceFirstPersonReachTheCameraHooksOnBothPaths(bool adopt)
    {
        var run = ExecuteInput("ShakeAndForce", adopt);

        Assert.Equal(new (double Strength, double Duration)[] { (0.75, 1.5), (0.5, 0.0) }, run.ActiveShakes);
        Assert.Empty(run.UnusedShakes);
        Assert.Equal(1, run.ActiveForceFirstPerson);
        Assert.Equal(0, run.UnusedForceFirstPerson);
    }

    [Fact]
    public void TheInputAdaptersRefuseAReceiverThatIsNotALayerHandle()
    {
        var input = new OpenCommonwealth.Services.Interaction.LiveInputLayerService(new ControlLock(),
            new OpenCommonwealth.Services.Papyrus.World.FastTravelState(_ => null));

        Assert.ThrowsAny<Exception>(() => UiAudioServiceNativeAdapters.DisableFighting(input, new EngineRefHandle(Marker)));
        Assert.ThrowsAny<Exception>(() => UiAudioServiceNativeAdapters.IsFightingEnabled(input, new EngineRefHandle("InputEnableLayer:0")));
    }
}
