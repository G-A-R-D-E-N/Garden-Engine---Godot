using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class Mq101E2eFixesTests : IDisposable
{
    private readonly List<object> _owned = new();

    private T Track<T>(T value) where T : notnull
    {
        _owned.Add(value);
        return value;
    }

    public void Dispose()
    {
        for (int i = _owned.Count - 1; i >= 0; i--)
            if (_owned[i] is IDisposable disposable) disposable.Dispose();
    }

    [Fact]
    public void InputEnableLayerPropertyClearedToNoneReleasesLayerIdImmediately()
    {
        var gate = TestHosts.Gate((StartupNativeAdapters.SystemKey, "APPROXIMATED"));
        var holder = new ScriptSpec("LayerHolder",
            "Scriptname LayerHolder\n" +
            "InputEnableLayer Property EnableLayer Auto\n");
        var writer = new ScriptSpec("LayerWriter",
            "Scriptname LayerWriter\n" +
            "LayerHolder Property Holder Auto\n" +
            "Function AssignLayer(InputEnableLayer layer)\n" +
            "  Holder.EnableLayer = layer\n" +
            "EndFunction\n" +
            "Function ClearLayer()\n" +
            "  Holder.EnableLayer = None\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("InputEnableLayer"),
            holder,
            writer));

        var released = new List<string>();
        host.InputLayerReleased += released.Add;

        var holderInst = host.Attach("LayerHolder", owner: OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm("000100:Test.esm"));
        var writerInst = host.Attach("LayerWriter", new Dictionary<string, PapyrusValue>
        {
            ["Holder"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Test.esm") { ScriptType = "LayerHolder" }),
        });
        Assert.True(host.Initialize(holderInst).Completed, holderInst.Failure);
        Assert.True(host.Initialize(writerInst).Completed, writerInst.Failure);

        var layer1 = PapyrusValue.FromObject(new EngineObjectReference("InputEnableLayer:42") { ScriptType = "InputEnableLayer" });
        var layer2 = PapyrusValue.FromObject(new EngineObjectReference("InputEnableLayer:43") { ScriptType = "InputEnableLayer" });

        Assert.True(host.RunEvent(writerInst, "AssignLayer", layer1).Completed);
        Assert.Empty(released);

        // Reassigning the same layer must not release it.
        Assert.True(host.RunEvent(writerInst, "AssignLayer", layer1).Completed);
        Assert.Empty(released);

        // Replacing with a new layer releases the old one.
        Assert.True(host.RunEvent(writerInst, "AssignLayer", layer2).Completed);
        Assert.Equal(["InputEnableLayer:42"], released);

        // Assigning None releases the current layer.
        Assert.True(host.RunEvent(writerInst, "ClearLayer").Completed);
        Assert.Equal(["InputEnableLayer:42", "InputEnableLayer:43"], released);
    }

    [Fact]
    public void ShowSpecialMenuWaitsLatentlyUntilClosedThenResumesScript()
    {
        var gate = TestHosts.Gate(
            (ChargenNativeAdapters.SystemKey, "APPROXIMATED"),
            (NativeWait.Key, "APPROXIMATED"));
        var user = new ScriptSpec("SpecialWaiter",
            "Scriptname SpecialWaiter\n" +
            "Bool Property AfterMenu Auto\n" +
            "Function RunMenu()\n" +
            "  Game.ShowSPECIALMenu()\n" +
            "  AfterMenu = True\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Game", null, "Function ShowSPECIALMenu() native global"),
            user));

        Action<SpecialAllocationResult>? complete = null;
        var chargen = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { })
        {
            OpenSpecialMenu = (_, done) => { complete = done; return true; },
        };
        chargen.Bind();

        var instance = host.Attach("SpecialWaiter");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        var run = host.RunEvent(instance, "RunMenu");
        Assert.Equal(VmStopReason.Waiting, run.Reason);
        Assert.True(chargen.IsSpecialMenuOpen);
        Assert.NotNull(complete);
        Assert.True(host.TryReadScalarProperty(instance, "AfterMenu", out var before));
        Assert.Equal(false, before);

        complete!(new SpecialAllocationResult(new Dictionary<string, int>(), "Nora", true));
        Assert.False(chargen.IsSpecialMenuOpen);
        Assert.Equal(1, chargen.Tick(0.016));
        host.RunStep(1000);

        Assert.True(host.TryReadScalarProperty(instance, "AfterMenu", out var after));
        Assert.Equal(true, after);
    }

    [Fact]
    public void InputEnableLayerStaysHeldWhileAnotherHolderReferencesSameLayer()
    {
        var gate = TestHosts.Gate((StartupNativeAdapters.SystemKey, "APPROXIMATED"));
        var holder = new ScriptSpec("SharedLayerHolder",
            "Scriptname SharedLayerHolder\n" +
            "InputEnableLayer Property EnableLayer Auto\n");
        var writer = new ScriptSpec("SharedLayerWriter",
            "Scriptname SharedLayerWriter\n" +
            "Function AssignTo(SharedLayerHolder target, InputEnableLayer layer)\n" +
            "  target.EnableLayer = layer\n" +
            "EndFunction\n" +
            "Function ClearOn(SharedLayerHolder target)\n" +
            "  target.EnableLayer = None\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("InputEnableLayer"),
            holder,
            writer));

        var released = new List<string>();
        host.InputLayerReleased += released.Add;

        var holderA = host.Attach("SharedLayerHolder", owner: OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm("000101:Test.esm"));
        var holderB = host.Attach("SharedLayerHolder", owner: OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm("000102:Test.esm"));
        var writerInst = host.Attach("SharedLayerWriter");
        Assert.True(host.Initialize(holderA).Completed, holderA.Failure);
        Assert.True(host.Initialize(holderB).Completed, holderB.Failure);
        Assert.True(host.Initialize(writerInst).Completed, writerInst.Failure);

        var refA = PapyrusValue.FromObject(new EngineObjectReference("000101:Test.esm") { ScriptType = "SharedLayerHolder" });
        var refB = PapyrusValue.FromObject(new EngineObjectReference("000102:Test.esm") { ScriptType = "SharedLayerHolder" });
        var shared = PapyrusValue.FromObject(new EngineObjectReference("InputEnableLayer:77") { ScriptType = "InputEnableLayer" });

        Assert.True(host.RunEvent(writerInst, "AssignTo", refA, shared).Completed);
        Assert.True(host.RunEvent(writerInst, "AssignTo", refB, shared).Completed);
        Assert.Empty(released);

        Assert.True(host.RunEvent(writerInst, "ClearOn", refA).Completed);
        Assert.Empty(released);

        Assert.True(host.RunEvent(writerInst, "ClearOn", refB).Completed);
        Assert.Equal(["InputEnableLayer:77"], released);
    }

    [Fact]
    public void CompletedSpecialMenuWaitStaysValidWhenAnotherSpecialMenuOpensBeforeTick()
    {
        var gate = TestHosts.Gate(
            (ChargenNativeAdapters.SystemKey, "APPROXIMATED"),
            (NativeWait.Key, "APPROXIMATED"));
        var user = new ScriptSpec("SpecialReopenWaiter",
            "Scriptname SpecialReopenWaiter\n" +
            "Bool Property AfterMenu Auto\n" +
            "Function RunMenu()\n" +
            "  Game.ShowSPECIALMenu()\n" +
            "  AfterMenu = True\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(
            HostKind.Radicle,
            gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Game", null, "Function ShowSPECIALMenu() native global"),
            user));

        var callbacks = new List<Action<SpecialAllocationResult>>();
        var chargen = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { })
        {
            OpenSpecialMenu = (_, done) => { callbacks.Add(done); return true; },
        };
        chargen.Bind();

        var first = host.Attach("SpecialReopenWaiter");
        var second = host.Attach("SpecialReopenWaiter");
        Assert.True(host.Initialize(first).Completed, first.Failure);
        Assert.True(host.Initialize(second).Completed, second.Failure);

        Assert.Equal(VmStopReason.Waiting, host.RunEvent(first, "RunMenu").Reason);
        Assert.Single(callbacks);

        callbacks[0](new SpecialAllocationResult(new Dictionary<string, int>(), "Nora", true));
        Assert.False(chargen.IsSpecialMenuOpen);

        // Open a second SPECIAL menu before Tick() drains the first completed wait.
        Assert.Equal(VmStopReason.Waiting, host.RunEvent(second, "RunMenu").Reason);
        Assert.Equal(2, callbacks.Count);

        Assert.Equal(1, chargen.Tick(0.016));
        host.RunStep(1000);
        Assert.True(host.TryReadScalarProperty(first, "AfterMenu", out var firstAfter));
        Assert.Equal(true, firstAfter);
        Assert.True(host.TryReadScalarProperty(second, "AfterMenu", out var secondAfter));
        Assert.Equal(false, secondAfter);
    }

    [Fact]
    public void LiveActorValueServiceSetPlayerAiDrivenUpdatesControlCallback()
    {
        var state = new ActorStateService();
        bool? lastDriven = null;
        var live = new OpenCommonwealth.Services.Papyrus.LiveServices.LiveActorValueService(
            state,
            new OpenCommonwealth.Services.Papyrus.Natives.ActorValueOverlay(),
            new OpenCommonwealth.Services.Papyrus.Natives.ActiveMagicEffects(),
            null!,
            new OpenCommonwealth.Services.Papyrus.LiveServices.LiveActorHosts(
                Runtime: new OpenCommonwealth.Services.Papyrus.LiveServices.LiveActorRuntime(
                    new OpenCommonwealth.Services.Papyrus.Natives.ActorRuntimeOverlay(),
                    SetPlayerAiDriven: driven => lastDriven = driven)));

        Assert.True(live.SetPlayerAiDriven(true));
        Assert.True(state.IsPlayerAiDriven);
        Assert.Equal(true, lastDriven);

        Assert.True(live.SetPlayerAiDriven(false));
        Assert.False(state.IsPlayerAiDriven);
        Assert.Equal(false, lastDriven);
    }

    [Fact]
    public void OneShotFurnitureSequenceAutoExitsWithoutPoseClip()
    {
        var withExit = new FurnitureSequence();
        withExit.Begin(new FurnitureClips("enter", null, "exit", null));
        Assert.Equal(FurnitureState.Entering, withExit.State);

        withExit.Finished();
        Assert.Equal(FurnitureState.Exiting, withExit.State);
        Assert.Equal("exit", withExit.Current);

        withExit.Finished();
        Assert.Equal(FurnitureState.None, withExit.State);

        var enterOnly = new FurnitureSequence();
        enterOnly.Begin(new FurnitureClips("enter", null, null, null));
        enterOnly.Finished();
        Assert.Equal(FurnitureState.None, enterOnly.State);

        var looping = new FurnitureSequence();
        looping.Begin(new FurnitureClips("enter", "pose", "exit", null));
        looping.Finished();
        Assert.Equal(FurnitureState.Posed, looping.State);
        Assert.Equal("pose", looping.Current);
    }

    [Fact]
    public void ForceThirdPersonAndPipboyBootNativesRouteToLiveServices()
    {
        var input = new InputLayerService();
        var ui = new RecordingUiMenuService();
        var state = new RecordingStateService();

        Assert.Contains(new NativeId("Game", "ForceThirdPerson"), UiAudioServiceNativeAdapters.Adopted);
        UiAudioServiceNativeAdapters.ForceThirdPerson(input);
        Assert.Equal(1, input.ForceThirdPersonCount);

        UiAudioServiceNativeAdapters.ShowPipboyPlugin(ui, state);
        UiAudioServiceNativeAdapters.ShowPipboyBootSequence(ui, state);
        Assert.Equal(1, ui.PluginCalls);
        Assert.Equal(1, ui.BootCalls);
        Assert.Empty(state.Noops);
    }

    private sealed class RecordingUiMenuService : IUiMenuService
    {
        public int PluginCalls { get; private set; }
        public int BootCalls { get; private set; }
        public bool IsInMenuMode() => false;
        public bool IsMenuOpen(string menuName) => false;
        public bool OpenMenu(string menuName) => false;
        public bool CloseMenu(string menuName) => false;
        public MenuModalMode GetActiveModalMode() => MenuModalMode.None;
        public void ShowNotification(string text) { }
        public void ShowMessageBox(string text) { }
        public void ShowInteractiveMessage(string text, Action<int> onAnswered, System.Threading.CancellationToken cancellationToken = default) { }
        public void ShowTerminalText(string text) { }
        public bool ShowPipboyPlugin() { PluginCalls++; return true; }
        public bool ShowPipboyBootSequence() { BootCalls++; return true; }
        public EngineValue GetMenuValue(string menuName, string memberPath) => EngineValue.None;
        public void SetMenuValue(string menuName, string memberPath, EngineValue value) { }
        public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments) => EngineValue.None;
    }

    private sealed class RecordingStateService : IScriptHostStateService
    {
        public List<string> Noops { get; } = new();
        public void ChargenRecordCosmeticNoop(string name) => Noops.Add(name);
        public void ChargenLog(string message) { }
    }
}
