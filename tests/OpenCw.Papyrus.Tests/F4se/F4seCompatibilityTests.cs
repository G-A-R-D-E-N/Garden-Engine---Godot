using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.F4se;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests.F4se;

public sealed class F4seCompatibilityTests : HostFixture
{
    private static ScriptSpec F4seStubSpec => TestHosts.Stub("F4SE", null,
        "Int Function GetVersion() global native",
        "Int Function GetVersionMinor() global native",
        "Int Function GetVersionBeta() global native",
        "Int Function GetVersionRelease() global native",
        "Int Function GetPluginVersion(String name) global native");

    private static ScriptSpec InputStubSpec => TestHosts.Stub("Input", null,
        "Bool Function IsKeyPressed(Int dxScanCode) global native",
        "Function TapKey(Int dxScanCode) global native",
        "Function HoldKey(Int dxScanCode) global native",
        "Function ReleaseKey(Int dxScanCode) global native",
        "Int Function GetMappedKey(String control, Int deviceType = 0) global native",
        "String Function GetMappedControl(Int keyCode) global native");

    private static ScriptSpec UiStubSpec => TestHosts.Stub("UI", null,
        "Bool Function IsMenuOpen(String menuName) global native",
        "Bool Function OpenMenu(String menuName) global native",
        "Bool Function CloseMenu(String menuName) global native",
        "Bool Function IsMenuRegistered(String menuName) global native",
        "Var Function Get(String menuName, String path) global native",
        "Function Set(String menuName, String path, Var value) global native",
        "Var Function Invoke(String menuName, String path, Var[] args) global native");

    private static readonly ScriptSpec F4seCallerSpec = new("F4seCaller",
        "Scriptname F4seCaller\n" +
        "Int Property Major Auto\n" +
        "Int Property Minor Auto\n" +
        "Int Property Beta Auto\n" +
        "Int Property Release Auto\n" +
        "Int Property EmulatedVer Auto\n" +
        "Int Property AddictolVer Auto\n" +
        "Int Property BuffoutVer Auto\n" +
        "Int Property McmVer Auto\n" +
        "Int Property F4eeVer Auto\n" +
        "Int Property UnknownVer Auto\n" +
        "Event OnInit()\n" +
        "  Major = F4SE.GetVersion()\n" +
        "  Minor = F4SE.GetVersionMinor()\n" +
        "  Beta = F4SE.GetVersionBeta()\n" +
        "  Release = F4SE.GetVersionRelease()\n" +
        "  EmulatedVer = F4SE.GetPluginVersion(\"MyEmulatedPlugin\")\n" +
        "  AddictolVer = F4SE.GetPluginVersion(\"Addictol\")\n" +
        "  BuffoutVer = F4SE.GetPluginVersion(\"Buffout4\")\n" +
        "  McmVer = F4SE.GetPluginVersion(\"mcm\")\n" +
        "  F4eeVer = F4SE.GetPluginVersion(\"f4ee\")\n" +
        "  UnknownVer = F4SE.GetPluginVersion(\"DoesNotExist\")\n" +
        "EndEvent\n");

    private static readonly ScriptSpec InputCallerSpec = new("InputCaller",
        "Scriptname InputCaller\n" +
        "Bool Property BeforeHold Auto\n" +
        "Bool Property DuringHold Auto\n" +
        "Bool Property AfterRelease Auto\n" +
        "Bool Property AfterTap Auto\n" +
        "Int Property ActivateKey Auto\n" +
        "Int Property UnknownKey Auto\n" +
        "String Property JumpControl Auto\n" +
        "Event OnInit()\n" +
        "  BeforeHold = Input.IsKeyPressed(32)\n" +
        "  Input.HoldKey(32)\n" +
        "  DuringHold = Input.IsKeyPressed(32)\n" +
        "  Input.ReleaseKey(32)\n" +
        "  AfterRelease = Input.IsKeyPressed(32)\n" +
        "  Input.TapKey(57)\n" +
        "  AfterTap = Input.IsKeyPressed(57)\n" +
        "  ActivateKey = Input.GetMappedKey(\"Activate\", 0)\n" +
        "  UnknownKey = Input.GetMappedKey(\"NotAControl\", 0)\n" +
        "  JumpControl = Input.GetMappedControl(57)\n" +
        "EndEvent\n");

    private static readonly ScriptSpec UiCallerSpec = new("UiCaller",
        "Scriptname UiCaller\n" +
        "Bool Property PipboyOpen Auto\n" +
        "Bool Property PauseOpen Auto\n" +
        "Bool Property OpenedPause Auto\n" +
        "Bool Property PauseOpenAfterOpen Auto\n" +
        "Bool Property ClosedPause Auto\n" +
        "Bool Property PauseOpenAfterClose Auto\n" +
        "Bool Property PipboyReg Auto\n" +
        "Bool Property FakeReg Auto\n" +
        "String Property ReadVal Auto\n" +
        "String Property InvokeVal Auto\n" +
        "Event OnInit()\n" +
        "  PipboyOpen = UI.IsMenuOpen(\"PipboyMenu\")\n" +
        "  PauseOpen = UI.IsMenuOpen(\"PauseMenu\")\n" +
        "  OpenedPause = UI.OpenMenu(\"PauseMenu\")\n" +
        "  PauseOpenAfterOpen = UI.IsMenuOpen(\"PauseMenu\")\n" +
        "  ClosedPause = UI.CloseMenu(\"PauseMenu\")\n" +
        "  PauseOpenAfterClose = UI.IsMenuOpen(\"PauseMenu\")\n" +
        "  PipboyReg = UI.IsMenuRegistered(\"PipboyMenu\")\n" +
        "  FakeReg = UI.IsMenuRegistered(\"NotARealMenu\")\n" +
        "  UI.Set(\"PipboyMenu\", \"root1.mode\", \"inv\")\n" +
        "  ReadVal = UI.Get(\"PipboyMenu\", \"root1.mode\") as String\n" +
        "  InvokeVal = UI.Invoke(\"PipboyMenu\", \"root1.ping\", None) as String\n" +
        "EndEvent\n");

    [Fact]
    public void F4seVersion_DefaultsToNextGen_AndReportsSuppressedPluginsAsMinusOne()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, F4seStubSpec, F4seCallerSpec));
        var compat = new F4seCompatibilityHost();
        var plugin = new FakeEmulatedPlugin("MyEmulatedPlugin", 42);
        compat.RegisterPlugin(plugin);

        var bound = F4seCoreNativeAdapters.Enable(host, compatHost: compat, onlyIfScriptLoaded: true);
        Assert.Equal(5, bound);

        var caller = host.Attach("F4seCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));

        Assert.Equal(0, ReadInt(host, caller, "Major"));
        Assert.Equal(7, ReadInt(host, caller, "Minor"));
        Assert.Equal(2, ReadInt(host, caller, "Beta"));
        Assert.Equal(72, ReadInt(host, caller, "Release"));
        Assert.Equal(42, ReadInt(host, caller, "EmulatedVer"));
        Assert.Equal(-1, ReadInt(host, caller, "AddictolVer"));
        Assert.Equal(-1, ReadInt(host, caller, "BuffoutVer"));
        Assert.Equal(-1, ReadInt(host, caller, "McmVer"));
        Assert.Equal(-1, ReadInt(host, caller, "F4eeVer"));
        Assert.Equal(-1, ReadInt(host, caller, "UnknownVer"));
    }

    [Fact]
    public void F4seVersion_SupportsOldGenPreset()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, F4seStubSpec, F4seCallerSpec));
        var compat = new F4seCompatibilityHost(F4seVersionInfo.OldGen);

        F4seCoreNativeAdapters.Enable(host, compatHost: compat, onlyIfScriptLoaded: true);

        var caller = host.Attach("F4seCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));

        Assert.Equal(0, ReadInt(host, caller, "Major"));
        Assert.Equal(6, ReadInt(host, caller, "Minor"));
        Assert.Equal(23, ReadInt(host, caller, "Beta"));
        Assert.Equal(69, ReadInt(host, caller, "Release"));
    }

    [Fact]
    public void InputNatives_TrackKeyHoldReleaseAndTap()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, InputStubSpec, InputCallerSpec));
        var tracker = new F4seKeyStateTracker();

        var bound = F4seCoreNativeAdapters.Enable(host, keyTracker: tracker, onlyIfScriptLoaded: true);
        Assert.Equal(6, bound);

        var caller = host.Attach("InputCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));

        Assert.False(ReadBool(host, caller, "BeforeHold"));
        Assert.True(ReadBool(host, caller, "DuringHold"));
        Assert.False(ReadBool(host, caller, "AfterRelease"));
        Assert.False(ReadBool(host, caller, "AfterTap"));
        Assert.Equal(18, ReadInt(host, caller, "ActivateKey"));
        Assert.Equal(-1, ReadInt(host, caller, "UnknownKey"));
        Assert.Equal("Jump", ReadString(host, caller, "JumpControl"));
        Assert.Equal(57, tracker.LastTappedKey);
        Assert.Equal(1, tracker.TapCount);
    }

    [Fact]
    public void UiNatives_BridgeToEngineServicesMenuService()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, UiStubSpec, UiCallerSpec));
        var ui = new FakeUiMenuService();
        ui.OpenMenus.Add("PipboyMenu");
        var services = new FakeEngineServices(ui);

        var bound = F4seCoreNativeAdapters.Enable(host, services: services, onlyIfScriptLoaded: true);
        Assert.Equal(7, bound);

        var caller = host.Attach("UiCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));

        Assert.True(ReadBool(host, caller, "PipboyOpen"));
        Assert.False(ReadBool(host, caller, "PauseOpen"));
        Assert.True(ReadBool(host, caller, "OpenedPause"));
        Assert.True(ReadBool(host, caller, "PauseOpenAfterOpen"));
        Assert.True(ReadBool(host, caller, "ClosedPause"));
        Assert.False(ReadBool(host, caller, "PauseOpenAfterClose"));
        Assert.True(ReadBool(host, caller, "PipboyReg"));
        Assert.False(ReadBool(host, caller, "FakeReg"));
        Assert.Equal("inv", ReadString(host, caller, "ReadVal"));
        Assert.Equal("invoked:root1.ping", ReadString(host, caller, "InvokeVal"));
    }

    [Fact]
    public void SafeStub_LogsWarningOncePerFunction_AndReturnsTypedDefaults()
    {
        var stubScript = TestHosts.Stub("UnknownDll", null,
            "Int Function GetCount() global native",
            "Bool Function IsReady() global native",
            "String Function GetLabel() global native",
            "Function Ping() global native");
        var callerSpec = new ScriptSpec("StubCaller",
            "Scriptname StubCaller\n" +
            "Int Property Count Auto\n" +
            "Bool Property Ready Auto\n" +
            "String Property Label Auto\n" +
            "Event OnInit()\n" +
            "  Count = UnknownDll.GetCount()\n" +
            "  Count = UnknownDll.GetCount()\n" +
            "  Ready = UnknownDll.IsReady()\n" +
            "  Ready = UnknownDll.IsReady()\n" +
            "  Label = UnknownDll.GetLabel()\n" +
            "  Label = UnknownDll.GetLabel()\n" +
            "  UnknownDll.Ping()\n" +
            "  UnknownDll.Ping()\n" +
            "EndEvent\n");

        var warnings = new List<string>();
        var compat = new F4seCompatibilityHost(warningSink: warnings.Add);

        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, stubScript, callerSpec));

        Assert.True(F4seCoreNativeAdapters.TryRegisterSafeStub(host, "UnknownDll", "GetCount", PapyrusValueKind.Int, compatHost: compat));
        Assert.True(F4seCoreNativeAdapters.TryRegisterSafeStub(host, "UnknownDll", "IsReady", PapyrusValueKind.Bool, compatHost: compat));
        Assert.True(F4seCoreNativeAdapters.TryRegisterSafeStub(host, "UnknownDll", "GetLabel", PapyrusValueKind.String, compatHost: compat));
        Assert.True(F4seCoreNativeAdapters.TryRegisterSafeStub(host, "UnknownDll", "Ping", PapyrusValueKind.None, compatHost: compat));

        var caller = host.Attach("StubCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));

        Assert.Equal(0, ReadInt(host, caller, "Count"));
        Assert.False(ReadBool(host, caller, "Ready"));
        Assert.Equal(string.Empty, ReadString(host, caller, "Label"));
        Assert.Equal(4, warnings.Count);
        Assert.Equal(4, compat.StubWarningCount);
    }

    [Fact]
    public void Enable_DoesNotClobberExistingNative()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, F4seStubSpec, F4seCallerSpec));
        host.RegisterNative(new NativeId("F4SE", "GetVersion"), _ => PapyrusValue.FromInt(99), NativeTargetKind.Static);

        var bound = F4seCoreNativeAdapters.Enable(host, onlyIfScriptLoaded: true);
        Assert.Equal(4, bound);

        var caller = host.Attach("F4seCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));
        Assert.Equal(99, ReadInt(host, caller, "Major"));
    }

    [Fact]
    public void GameSession_AutoBindsF4seNatives_WhenScriptLoaded()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, F4seStubSpec, F4seCallerSpec));
        using var session = new GameSession(host, gate);

        var caller = host.Attach("F4seCaller");
        var init = host.Initialize(caller);
        Assert.True(init.Completed, TestHosts.Describe(host, init));
        Assert.Equal(0, ReadInt(host, caller, "Major"));
        Assert.Equal(7, ReadInt(host, caller, "Minor"));
        Assert.Equal(72, ReadInt(host, caller, "Release"));
    }

    private static int ReadInt(RadicleScriptHost host, ScriptInstance instance, string name)
    {
        Assert.True(host.TryReadScalarProperty(instance, name, out var val));
        return (int)val;
    }

    private static bool ReadBool(RadicleScriptHost host, ScriptInstance instance, string name)
    {
        Assert.True(host.TryReadScalarProperty(instance, name, out var val));
        return (bool)val;
    }

    private static string ReadString(RadicleScriptHost host, ScriptInstance instance, string name)
    {
        Assert.True(host.TryReadScalarProperty(instance, name, out var val));
        return (string)val;
    }

    private sealed class FakeEmulatedPlugin(string pluginName, int emulatedVersion) : IF4seEmulatedPlugin
    {
        public string PluginName { get; } = pluginName;
        public int EmulatedVersion { get; } = emulatedVersion;
        public void RegisterPapyrusNatives(RadicleScriptHost host, IEngineServices services) { }
    }

    private sealed class FakeUiMenuService : IUiMenuService
    {
        public HashSet<string> OpenMenus { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, EngineValue> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsInMenuMode() => OpenMenus.Count > 0;
        public bool IsMenuOpen(string menuName) => OpenMenus.Contains(menuName);
        public bool OpenMenu(string menuName) => OpenMenus.Add(menuName);
        public bool CloseMenu(string menuName) => OpenMenus.Remove(menuName);
        public MenuModalMode GetActiveModalMode() => MenuModalMode.None;
        public void ShowNotification(string text) { }
        public void ShowMessageBox(string text) { }
        public void ShowInteractiveMessage(string text, Action<int> onAnswered, System.Threading.CancellationToken cancellationToken = default) { }
        public void ShowTerminalText(string text) { }

        public EngineValue GetMenuValue(string menuName, string memberPath) =>
            Values.TryGetValue($"{menuName}:{memberPath}", out var val) ? val : EngineValue.None;

        public void SetMenuValue(string menuName, string memberPath, EngineValue value) =>
            Values[$"{menuName}:{memberPath}"] = value;

        public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments) =>
            EngineValue.FromString($"invoked:{memberPath}");
    }

    private sealed class FakeEngineServices(IUiMenuService uiMenus) : IEngineServices
    {
        public IWorldQueryService WorldQuery => throw new NotImplementedException();
        public IWorldMutationService WorldMutation => throw new NotImplementedException();
        public IActorStateService ActorState => throw new NotImplementedException();
        public IActorPresentationService ActorPresentation => throw new NotImplementedException();
        public IFactionService Factions => throw new NotImplementedException();
        public IInputLayerService InputLayers => throw new NotImplementedException();
        public IInventoryService Inventory => throw new NotImplementedException();
        public IQuestSceneService QuestScenes => throw new NotImplementedException();
        public IAudioVisualService AudioVisual => throw new NotImplementedException();
        public IUiMenuService UiMenus { get; } = uiMenus;

        public bool TryGetService(EngineServiceSlot slot, out object? service)
        {
            if (slot == EngineServiceSlot.UiMenu)
            {
                service = UiMenus;
                return true;
            }

            service = null;
            return false;
        }
    }
}
