using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class DroppedControlLayerTests : HostFixture
{
    private const string Caller =
        "Scriptname Caller\n" +
        "InputEnableLayer Property Held Auto\n" +
        "InputEnableLayer Spare\n" +
        "Function Lock()\n" +
        "  Held = InputEnableLayer.Create()\n" +
        "  Held.DisablePlayerControls()\n" +
        "EndFunction\n" +
        "Function Unlock()\n" +
        "  Held = None\n" +
        "EndFunction\n" +
        "Function Share()\n" +
        "  Spare = Held\n" +
        "EndFunction\n" +
        "Function DropSpare()\n" +
        "  Spare = None\n" +
        "EndFunction\n" +
        "Function LockWithoutKeeping()\n" +
        "  InputEnableLayer mine = InputEnableLayer.Create()\n" +
        "  mine.DisablePlayerControls()\n" +
        "EndFunction\n";

    private readonly PlayerControlLock _controls = new();
    private RadicleScriptHost _host = null!;
    private ScriptInstance _script = null!;
    private DroppedControlLayers _layers = null!;

    private void Start()
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"), (NativeWait.Key, "ENGINE_POLICY"));
        _host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("InputEnableLayer", null,
                "InputEnableLayer Function Create() native global",
                "Function DisablePlayerControls(bool abMovement = true) native"),
            new ScriptSpec("Caller", Caller)));
        PapyrusPresentationBridge.Bind(_host, () => null, _controls, _ => { });
        new ChargenNativeAdapters(_host, gate, (_, _, _) => false, _ => { }, createLayerId: _controls.AllocateLayerId)
            .Bind(new HashSet<NativeId> { new("InputEnableLayer", "Create") });
        _script = _host.Attach("Caller");
        Assert.True(_host.Initialize(_script).Completed);
        _layers = new DroppedControlLayers();
    }

    private void Sweep()
    {
        foreach (var layer in _layers.Find(_host, _controls.Capture().Select(entry => entry.Id)))
            _controls.Delete(layer);
    }

    private void Call(string function)
    {
        Assert.True(_host.RunEvent(_script, function).Completed);
        Sweep();
    }

    [Fact]
    public void SettingTheOnlyVariableToNoneGivesControlsBack()
    {
        Start();
        Call("Lock");
        Assert.True(_controls.MovementDisabled);

        Call("Unlock");
        Assert.False(_controls.MovementDisabled);
    }

    [Fact]
    public void ReplacingALayerReleasesOnlyTheOldOne()
    {
        Start();
        Call("Lock");
        Call("Lock");
        Assert.Equal(1, _controls.RefCount(PlayerControlMask.Movement));
    }

    [Fact]
    public void ALayerStaysWhileAnyVariableStillHoldsIt()
    {
        Start();
        Call("Lock");
        Call("Share");
        Call("Unlock");
        Assert.True(_controls.MovementDisabled);

        Call("DropSpare");
        Assert.False(_controls.MovementDisabled);
    }

    [Fact]
    public void ALayerNoVariableEverHeldIsLeftAlone()
    {
        Start();
        Call("LockWithoutKeeping");
        Sweep();
        Assert.True(_controls.MovementDisabled);
    }

    [Fact]
    public void ALoadForgetsWhatWasHeldBeforeIt()
    {
        Start();
        var empty = _host.CaptureState();
        Call("Lock");
        _host.RestoreState(empty.Blob, empty.Engine);
        Sweep();
        Assert.True(_controls.MovementDisabled);
    }
}
