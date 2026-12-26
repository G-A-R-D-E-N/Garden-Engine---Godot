using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Natives.Mcm;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests.Mcm;

public sealed class McmPapyrusNativesTests : HostFixture
{
    private static ScriptSpec McmStubSpec => TestHosts.Stub("MCM", null,
        "Int Function GetVersionCode() global native",
        "Bool Function IsInstalled() global native",
        "Bool Function GetModSettingBool(String asModName, String asSettingID) global native",
        "Int Function GetModSettingInt(String asModName, String asSettingID) global native",
        "Float Function GetModSettingFloat(String asModName, String asSettingID) global native",
        "String Function GetModSettingString(String asModName, String asSettingID) global native",
        "Function SetModSettingBool(String asModName, String asSettingID, Bool abValue) global native",
        "Function SetModSettingBoolNoEvent(String asModName, String asSettingID, Bool abValue) global native",
        "Function SetModSettingInt(String asModName, String asSettingID, Int aiValue) global native",
        "Function SetModSettingIntNoEvent(String asModName, String asSettingID, Int aiValue) global native",
        "Function SetModSettingFloat(String asModName, String asSettingID, Float afValue) global native",
        "Function SetModSettingFloatNoEvent(String asModName, String asSettingID, Float afValue) global native",
        "Function SetModSettingString(String asModName, String asSettingID, String asValue) global native",
        "Function SetModSettingStringNoEvent(String asModName, String asSettingID, String asValue) global native",
        "Int Function GetKeybind(String asModName, String asId) global native",
        "Function SetKeybind(String asModName, String asId, Int aiKeyCode) global native",
        "Function RefreshMenu() global native");

    private static readonly ScriptSpec CallerSpec = new("McmCaller",
        "Scriptname McmCaller\n" +
        "Int Property VersionCode Auto\n" +
        "Bool Property Installed Auto\n" +
        "Bool Property BVal Auto\n" +
        "Int Property IVal Auto\n" +
        "Float Property FVal Auto\n" +
        "String Property SVal Auto\n" +
        "Int Property KeyCode Auto\n" +
        "Event OnInit()\n" +
        "  VersionCode = MCM.GetVersionCode()\n" +
        "  Installed = MCM.IsInstalled()\n" +
        "  MCM.SetModSettingBool(\"DemoMod\", \"bFlag:Main\", true)\n" +
        "  MCM.SetModSettingInt(\"DemoMod\", \"iCount:Main\", 123)\n" +
        "  MCM.SetModSettingFloat(\"DemoMod\", \"fRatio:Main\", 3.5)\n" +
        "  MCM.SetModSettingString(\"DemoMod\", \"sTitle:Main\", \"Hello\")\n" +
        "  MCM.SetModSettingIntNoEvent(\"DemoMod\", \"iSilent:Main\", 99)\n" +
        "  BVal = MCM.GetModSettingBool(\"DemoMod\", \"bFlag:Main\")\n" +
        "  IVal = MCM.GetModSettingInt(\"DemoMod\", \"iCount:Main\")\n" +
        "  FVal = MCM.GetModSettingFloat(\"DemoMod\", \"fRatio:Main\")\n" +
        "  SVal = MCM.GetModSettingString(\"DemoMod\", \"sTitle:Main\")\n" +
        "  MCM.SetKeybind(\"DemoMod\", \"Toggle\", 44)\n" +
        "  KeyCode = MCM.GetKeybind(\"DemoMod\", \"Toggle\")\n" +
        "  MCM.RefreshMenu()\n" +
        "EndEvent\n");

    [Fact]
    public void PapyrusScripts_CanCallAllMcmNatives_AndReceiveCustomEvents()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, McmStubSpec, CallerSpec));

        var backend = new InMemoryMcmNativeBackend();
        var customEvents = new CustomEventRegistry();
        var backendEvents = new List<(string Mod, string Id, string Val)>();
        backend.SettingChanged += (m, id, v) => backendEvents.Add((m, id, v));

        var bound = McmPapyrusNatives.Bind(host, backend, customEvents);
        Assert.Equal(17, bound);

        var caller = host.Attach("McmCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));

        Assert.True(host.TryReadScalarProperty(caller, "VersionCode", out var ver));
        Assert.Equal(McmPapyrusNatives.VersionCode, ver);

        Assert.True(host.TryReadScalarProperty(caller, "Installed", out var inst));
        Assert.Equal(true, inst);

        Assert.True(host.TryReadScalarProperty(caller, "BVal", out var bVal));
        Assert.Equal(true, bVal);

        Assert.True(host.TryReadScalarProperty(caller, "IVal", out var iVal));
        Assert.Equal(123, iVal);

        Assert.True(host.TryReadScalarProperty(caller, "FVal", out var fVal));
        Assert.Equal(3.5f, (float)fVal!, precision: 3);

        Assert.True(host.TryReadScalarProperty(caller, "SVal", out var sVal));
        Assert.Equal("Hello", sVal);

        Assert.True(host.TryReadScalarProperty(caller, "KeyCode", out var keyCode));
        Assert.Equal(44, keyCode);

        // RefreshMenu called once
        Assert.Equal(1, backend.RefreshCount);

        // Silent NoEvent write persisted without firing SettingChanged or custom event.
        // Each of the 4 event-raising writes dispatches BOTH scoped (OnMCMSettingChange|<mod>)
        // and unscoped (OnMCMSettingChange) events -> 8 total custom events.
        Assert.Equal(99, backend.GetModSettingInt("DemoMod", "iSilent:Main"));
        Assert.Equal(4, backendEvents.Count);
        Assert.Equal(8, customEvents.Pending);
    }

    [Fact]
    public void GameSession_AutoBindsMcmNatives_WhenMcmScriptIsLoaded()
    {
        var previousBackend = McmPapyrusNatives.CurrentBackend;
        try
        {
            var backend = new InMemoryMcmNativeBackend();
            McmPapyrusNatives.CurrentBackend = backend;

            var gate = TestHosts.Gate();
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, McmStubSpec, CallerSpec));
            using var session = new GameSession(host, gate);

            var caller = host.Attach("McmCaller");
            var init = host.Initialize(caller);
            Assert.True(init.Completed, TestHosts.Describe(host, init));

            Assert.Equal(123, backend.GetModSettingInt("DemoMod", "iCount:Main"));
            Assert.Equal(44, backend.GetKeybind("DemoMod", "Toggle"));
            Assert.Equal(1, backend.RefreshCount);
        }
        finally
        {
            McmPapyrusNatives.CurrentBackend = previousBackend;
        }
    }

    [Fact]
    public void DispatchSettingChangedAndCustomEvent_UseCurrentCustomEventsRegistry()
    {
        var previousEvents = McmPapyrusNatives.CurrentCustomEvents;
        try
        {
            var registry = new CustomEventRegistry();
            McmPapyrusNatives.CurrentCustomEvents = registry;

            Assert.Equal(9, McmPapyrusNatives.VersionCode);
            Assert.True(McmPapyrusNatives.DispatchSettingChanged("LiveMod", "bEnabled:Main"));
            Assert.True(McmPapyrusNatives.DispatchCustomEvent("OnMCMHotkey|LiveMod", new[] { PapyrusValue.FromString("QuickToggle"), PapyrusValue.FromInt(65) }));
            // 2 from DispatchSettingChanged (scoped + unscoped) + 1 from OnMCMHotkey
            Assert.Equal(3, registry.Pending);
        }
        finally
        {
            McmPapyrusNatives.CurrentCustomEvents = previousEvents;
        }
    }

    [Fact]
    public void DispatchMenuOpenCloseAndControlEvents_EmitExpectedCustomEvents()
    {
        var previousEvents = McmPapyrusNatives.CurrentCustomEvents;
        var previousSink = McmPapyrusNatives.DiagnosticSink;
        try
        {
            var registry = new CustomEventRegistry();
            var logs = new List<string>();
            McmPapyrusNatives.CurrentCustomEvents = registry;
            McmPapyrusNatives.DiagnosticSink = new ListDiagnosticSink(logs);

            Assert.True(McmPapyrusNatives.DispatchMenuOpen("DemoMod"));
            Assert.Equal(3, registry.Pending); // OnMCMMenuOpen|DemoMod, OnMCMMenuOpen, OnMCMOpen

            Assert.True(McmPapyrusNatives.DispatchMenuClose("DemoMod"));
            Assert.Equal(6, registry.Pending); // + OnMCMMenuClose|DemoMod, OnMCMMenuClose, OnMCMClose

            Assert.True(McmPapyrusNatives.DispatchControlEvent("DemoMod.esp|001234", "ToggleHud", isDown: true));
            Assert.True(McmPapyrusNatives.DispatchControlEvent("DemoMod.esp|001234", "ToggleHud", isDown: false));
            Assert.Equal(8, registry.Pending); // + OnControlDown, OnControlUp

            Assert.Contains(logs, l => l.Contains("OnMCMMenuOpen|DemoMod"));
            Assert.Contains(logs, l => l.Contains("OnMCMMenuOpen ") || l.Contains("EVENT:OnMCMMenuOpen "));
            Assert.Contains(logs, l => l.Contains("OnMCMOpen"));
            Assert.Contains(logs, l => l.Contains("OnMCMMenuClose|DemoMod"));
            Assert.Contains(logs, l => l.Contains("OnMCMClose"));
            Assert.Contains(logs, l => l.Contains("OnControlDown") && l.Contains("ToggleHud"));
            Assert.Contains(logs, l => l.Contains("OnControlUp") && l.Contains("ToggleHud"));
        }
        finally
        {
            McmPapyrusNatives.CurrentCustomEvents = previousEvents;
            McmPapyrusNatives.DiagnosticSink = previousSink;
        }
    }

    private sealed class ListDiagnosticSink(List<string> lines) : IMcmDiagnosticSink
    {
        public void Log(string message) => lines.Add(message);
    }
}
