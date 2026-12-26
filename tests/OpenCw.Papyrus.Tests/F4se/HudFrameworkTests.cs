using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.F4se;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests.F4se;

public sealed class HudFrameworkTests : HostFixture
{
    private static ScriptSpec HudFrameworkStub => TestHosts.Stub("HUDFramework", null,
        "Bool Function RegisterWidget(String widgetPath, Float x = 0.0, Float y = 0.0, Bool loadNow = false) global native",
        "Bool Function LoadWidget(String widgetPath) global native",
        "Bool Function UnloadWidget(String widgetPath) global native",
        "Bool Function IsWidgetRegistered(String widgetPath) global native",
        "Bool Function IsWidgetLoaded(String widgetPath) global native",
        "Bool Function SendMessageString(String widgetPath, String msg) global native",
        "Bool Function SetWidgetPosition(String widgetPath, Float x, Float y) global native",
        "Bool Function SetWidgetOpacity(String widgetPath, Float opacity) global native",
        "Bool Function SetWidgetScale(String widgetPath, Float sx, Float sy) global native");

    [Fact]
    public void HudFramework_RegistersLoadsMessagesTransformsAndUnloadsModSwfWidgets()
    {
        F4seHudFrameworkBridge.Reset();
        var loadedEvents = new List<string>();
        var messages = new List<(string Widget, string Msg)>();
        var unloaded = new List<string>();

        void OnLoad(HudFrameworkWidgetState s) => loadedEvents.Add(s.WidgetPath);
        void OnMsg(string w, string m) => messages.Add((w, m));
        void OnUnload(string w) => unloaded.Add(w);

        F4seHudFrameworkBridge.WidgetLoaded += OnLoad;
        F4seHudFrameworkBridge.WidgetMessageSent += OnMsg;
        F4seHudFrameworkBridge.WidgetUnloaded += OnUnload;

        try
        {
            var callerSpec = new ScriptSpec("Ss2HudCaller",
                "Scriptname Ss2HudCaller\n" +
                "Bool Property RegOk Auto\n" +
                "Bool Property LoadedBefore Auto\n" +
                "Bool Property LoadedAfter Auto\n" +
                "Bool Property MsgOk Auto\n" +
                "Bool Property UnloadedAfter Auto\n" +
                "Event OnInit()\n" +
                "  RegOk = HUDFramework.RegisterWidget(\"SS2_HUD.swf\", 12.0, 24.0, false)\n" +
                "  LoadedBefore = HUDFramework.IsWidgetLoaded(\"SS2_HUD.swf\")\n" +
                "  HUDFramework.LoadWidget(\"SS2_HUD.swf\")\n" +
                "  LoadedAfter = HUDFramework.IsWidgetLoaded(\"SS2_HUD.swf\")\n" +
                "  HUDFramework.SetWidgetPosition(\"SS2_HUD.swf\", 100.0, 200.0)\n" +
                "  HUDFramework.SetWidgetOpacity(\"SS2_HUD.swf\", 0.75)\n" +
                "  MsgOk = HUDFramework.SendMessageString(\"SS2_HUD.swf\", \"update_resources\")\n" +
                "  HUDFramework.UnloadWidget(\"SS2_HUD.swf\")\n" +
                "  UnloadedAfter = !HUDFramework.IsWidgetLoaded(\"SS2_HUD.swf\")\n" +
                "EndEvent\n");

            var gate = TestHosts.Gate();
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, HudFrameworkStub, callerSpec));
            var bound = F4seCoreNativeAdapters.Enable(host, onlyIfScriptLoaded: true);
            Assert.True(bound >= 9);

            var caller = host.Attach("Ss2HudCaller");
            var init = host.Initialize(caller);
            Assert.True(init.Completed, TestHosts.Describe(host, init));

            Assert.True(ReadBool(host, caller, "RegOk"));
            Assert.False(ReadBool(host, caller, "LoadedBefore"));
            Assert.True(ReadBool(host, caller, "LoadedAfter"));
            Assert.True(ReadBool(host, caller, "MsgOk"));
            Assert.True(ReadBool(host, caller, "UnloadedAfter"));

            Assert.Contains("SS2_HUD.swf", loadedEvents);
            Assert.Contains(("SS2_HUD.swf", "update_resources"), messages);
            Assert.Contains("SS2_HUD.swf", unloaded);
        }
        finally
        {
            F4seHudFrameworkBridge.WidgetLoaded -= OnLoad;
            F4seHudFrameworkBridge.WidgetMessageSent -= OnMsg;
            F4seHudFrameworkBridge.WidgetUnloaded -= OnUnload;
            F4seHudFrameworkBridge.Reset();
        }
    }

    private static bool ReadBool(RadicleScriptHost host, ScriptInstance instance, string name)
    {
        Assert.True(host.TryReadScalarProperty(instance, name, out var val));
        return (bool)val;
    }
}
