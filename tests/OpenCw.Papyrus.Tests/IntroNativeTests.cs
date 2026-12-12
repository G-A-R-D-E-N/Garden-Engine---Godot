namespace OpenCw.Papyrus.Tests;

using System;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class IntroPlaceholderNativeTests : HostFixture
{
    [Fact]
    public void IntroScriptsRunPastThePlaceholderNativesAndCanRegisterForLooksMenuEventsFromAReference()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "Function RegisterForLooksMenuEvent() native", "Function UnregisterForLooksMenuEvent() native"),
            TestHosts.Stub("ObjectReference", "ScriptObject"),
            TestHosts.Stub("Game", null, "Function PrecacheCharGenClear() native global"),
            TestHosts.Stub("VisualEffect", null,
                "Function Play(ObjectReference akObject, float afTime = -1.0, ObjectReference akFacingObject = None) native"),
            TestHosts.Stub("Probe", null, "VisualEffect Function Effect() global native"),
            new ScriptSpec("IntroElevator", "Scriptname IntroElevator extends ObjectReference\nBool Property Finished Auto\n" +
                "Function Run()\n  Probe.Effect().Play(Self)\n  Game.PrecacheCharGenClear()\n" +
                "  RegisterForLooksMenuEvent()\n  Finished = true\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Effect"),
            _ => PapyrusValue.FromObject(new EngineObjectReference("010001:Fallout4.esm") { ScriptType = "VisualEffect" }));
        var registrations = new EventRegistrations();
        var chargen = new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } });
        chargen.Bind();
        new LooksMenuNativeAdapters(host, gate, registrations, (_, _) => true).Bind();

        var instance = host.Attach("IntroElevator");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Finished", out var finished) && (bool)finished);
        Assert.Equal(new[] { "Game.PrecacheCharGenClear", "VisualEffect.Play" },
            chargen.Silent.Names(SilentOutcome.CosmeticNoop).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Single(registrations.Of(LooksMenuNativeAdapters.LooksMenuEventKind));
    }
}
