using OpenCommonwealth.Services.Papyrus.F4se;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests.F4se;

public sealed class WorkshopFrameworkNativePluginTests : HostFixture
{
    private sealed class RecordingBridge : IWorkshopFrameworkBridge
    {
        public string? LastRepairWorkshop { get; private set; }
        public string? LastResetWorkshop { get; private set; }
        public string? LastForceWorkshop { get; private set; }
        public (string? Workshop, bool Start)? LastStartWorkshop { get; private set; }

        public bool RepairPowerGrid(string? workshopKey) { LastRepairWorkshop = workshopKey; return true; }
        public bool ResetPowerGrid(string? workshopKey) { LastResetWorkshop = workshopKey; return true; }
        public string ScanPowerGrid(string? workshopKey) => $"scanned:{workshopKey}";
        public bool ForcePowerTransmission(string? workshopKey) { LastForceWorkshop = workshopKey; return true; }
        public bool StartWorkshop(string? workshopKey, bool start) { LastStartWorkshop = (workshopKey, start); return true; }
    }

    private static ScriptSpec PowerGridToolsStub => TestHosts.Stub("PowerGridTools", null,
        "Int Function GetVersion() global native",
        "Bool Function RepairPowerGrid(String workshopKey) global native",
        "Bool Function ResetPowerGrid(String workshopKey) global native",
        "String Function ScanPowerGrid(String workshopKey) global native",
        "Bool Function ForcePowerTransmission(String workshopKey) global native");

    private static ScriptSpec WsfwIdentifierStub => TestHosts.Stub("wsfw_identifier", null,
        "Int Function GetVersion() global native",
        "Bool Function IsInstalled() global native");

    private static readonly ScriptSpec CallerSpec = new("WsfwNativeCaller",
        "Scriptname WsfwNativeCaller\n" +
        "Int Property PgtVer Auto\n" +
        "Int Property WsfwVer Auto\n" +
        "Bool Property WsfwInstalled Auto\n" +
        "Bool Property Repaired Auto\n" +
        "String Property ScanReport Auto\n" +
        "Event OnInit()\n" +
        "  PgtVer = PowerGridTools.GetVersion()\n" +
        "  WsfwVer = wsfw_identifier.GetVersion()\n" +
        "  WsfwInstalled = wsfw_identifier.IsInstalled()\n" +
        "  Repaired = PowerGridTools.RepairPowerGrid(\"000250FE:Fallout4.esm\")\n" +
        "  ScanReport = PowerGridTools.ScanPowerGrid(\"000250FE:Fallout4.esm\")\n" +
        "EndEvent\n");

    [Fact]
    public void Compatibility_host_emulates_power_grid_tools_and_wsfw_identifier_natively()
    {
        var compat = new F4seCompatibilityHost();
        Assert.Equal(1, compat.GetPluginVersion("PowerGridTools"));
        Assert.Equal(1, compat.GetPluginVersion("wsfw_identifier"));
    }

    [Fact]
    public void Power_grid_tools_and_wsfw_identifier_natives_dispatch_from_papyrus()
    {
        var previous = F4seWorkshopFrameworkBridge.Current;
        var bridge = new RecordingBridge();
        F4seWorkshopFrameworkBridge.Current = bridge;
        try
        {
            var gate = TestHosts.Gate();
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, PowerGridToolsStub, WsfwIdentifierStub, CallerSpec));
            var compat = new F4seCompatibilityHost();
            F4seCoreNativeAdapters.Enable(host, compatHost: compat, onlyIfScriptLoaded: false);

            var caller = host.Attach("WsfwNativeCaller");
            var init = host.Initialize(caller);
            Assert.True(init.Completed, TestHosts.Describe(host, init));

            Assert.Equal(1, ReadInt(host, caller, "PgtVer"));
            Assert.Equal(1, ReadInt(host, caller, "WsfwVer"));
            Assert.True(ReadBool(host, caller, "WsfwInstalled"));
            Assert.True(ReadBool(host, caller, "Repaired"));
            Assert.Equal("scanned:000250FE:Fallout4.esm", ReadString(host, caller, "ScanReport"));
            Assert.Equal("000250FE:Fallout4.esm", bridge.LastRepairWorkshop);
        }
        finally
        {
            F4seWorkshopFrameworkBridge.Current = previous;
        }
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
}
