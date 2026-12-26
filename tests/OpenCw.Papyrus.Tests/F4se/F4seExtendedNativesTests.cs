using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Papyrus.F4se;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests.F4se;

public sealed class F4seExtendedNativesTests : HostFixture
{
    private static ScriptSpec ConsoleUtilStub => TestHosts.Stub("ConsoleUtil", null,
        "Int Function GetVersion() global native",
        "Function ExecuteCommand(String command) global native",
        "Function PrintMessage(String message) global native",
        "String Function ReadMessage() global native",
        "String Function GetSelectedReference() global native",
        "Function SetSelectedReference(String refKey) global native");

    private static ScriptSpec SupF4seStub => TestHosts.Stub("SUP_F4SE", null,
        "Float Function GetSUPF4SEVersion() global native",
        "Int Function StringFind(String haystack, String needle, Int start = 0) global native",
        "String Function StringReplace(String text, String oldVal, String newVal) global native",
        "String Function StringTrim(String text) global native",
        "Float Function MathClamp(Float val, Float minVal, Float maxVal) global native",
        "Float Function GetDistanceBetweenPoints(Float x1, Float y1, Float z1, Float x2, Float y2, Float z2) global native",
        "Bool Function WriteStringToFile(String path, String text, Bool append = false) global native",
        "Bool Function FileExists(String path) global native",
        "String Function ReadStringFromFile(String path) global native");

    private static ScriptSpec LighthouseStub => TestHosts.Stub("Lighthouse", null,
        "Int Function GetVersion() global native",
        "Bool Function StringContains(String text, String sub) global native",
        "String Function GetFormIdHex(Int formId) global native",
        "Bool Function IsPluginInstalled(String plugin) global native");

    [Fact]
    public void F4seCompatibilityHost_AdvertisesWave1EmulatedPlugins()
    {
        var host = new F4seCompatibilityHost();

        Assert.Equal(4, host.GetPluginVersion("ConsoleUtilF4"));
        Assert.Equal(1000, host.GetPluginVersion("SUP_F4SE"));
        Assert.Equal(200, host.GetPluginVersion("Lighthouse"));
        Assert.Equal(-1, host.GetPluginVersion("mcm"));
        Assert.Equal(-1, host.GetPluginVersion("f4ee"));
    }

    [Fact]
    public void ConsoleUtil_ExecutesCommandsPrintsReadsAndTracksSelectedReference()
    {
        var executed = new List<string>();
        var printed = new List<string>();
        string? selected = "0x00000014";

        F4seConsoleBridge.Attach(
            commandExecutor: cmd =>
            {
                executed.Add(cmd);
                return $"OK:{cmd}";
            },
            messagePrinter: msg => printed.Add(msg),
            selectedReferenceGetter: () => selected,
            selectedReferenceSetter: key => selected = key);

        try
        {
            var callerSpec = new ScriptSpec("ConsoleUtilCaller",
                "Scriptname ConsoleUtilCaller\n" +
                "Int Property Ver Auto\n" +
                "String Property AfterExec Auto\n" +
                "String Property AfterPrint Auto\n" +
                "Event OnInit()\n" +
                "  Ver = ConsoleUtil.GetVersion()\n" +
                "  ConsoleUtil.ExecuteCommand(\"tgm\")\n" +
                "  AfterExec = ConsoleUtil.ReadMessage()\n" +
                "  ConsoleUtil.PrintMessage(\"Hello Wasteland\")\n" +
                "  AfterPrint = ConsoleUtil.ReadMessage()\n" +
                "  ConsoleUtil.SetSelectedReference(\"0x0001A4D7\")\n" +
                "EndEvent\n");

            var gate = TestHosts.Gate();
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, ConsoleUtilStub, callerSpec));
            var bound = F4seCoreNativeAdapters.Enable(host, onlyIfScriptLoaded: true);
            Assert.True(bound >= 6);

            var caller = host.Attach("ConsoleUtilCaller");
            var init = host.Initialize(caller);
            Assert.True(init.Completed, TestHosts.Describe(host, init));

            Assert.Equal(4, ReadInt(host, caller, "Ver"));
            Assert.Equal(new[] { "tgm" }, executed);
            Assert.Equal("OK:tgm", ReadString(host, caller, "AfterExec"));
            Assert.Equal(new[] { "Hello Wasteland" }, printed);
            Assert.Equal("Hello Wasteland", ReadString(host, caller, "AfterPrint"));
            Assert.Equal("0x0001A4D7", selected);
        }
        finally
        {
            F4seConsoleBridge.Reset();
        }
    }

    [Fact]
    public void SupF4se_StringMathAndSandboxedFileNativesWorkAndRejectTraversal()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ge-sup-f4se-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        SupF4seNativePlugin.FileSandboxRoot = tempDir;

        try
        {
            var callerSpec = new ScriptSpec("SupCaller",
                "Scriptname SupCaller\n" +
                "Int Property FoundIdx Auto\n" +
                "String Property Replaced Auto\n" +
                "String Property Trimmed Auto\n" +
                "Bool Property WroteOk Auto\n" +
                "Bool Property ExistsOk Auto\n" +
                "String Property ReadBack Auto\n" +
                "Bool Property TraversalBlocked Auto\n" +
                "Event OnInit()\n" +
                "  FoundIdx = SUP_F4SE.StringFind(\"Hello Wasteland\", \"waste\", 0)\n" +
                "  Replaced = SUP_F4SE.StringReplace(\"Hello Wasteland\", \"Wasteland\", \"Commonwealth\")\n" +
                "  Trimmed = SUP_F4SE.StringTrim(\"  abc  \")\n" +
                "  WroteOk = SUP_F4SE.WriteStringToFile(\"notes/test.txt\", \"line1\", false)\n" +
                "  ExistsOk = SUP_F4SE.FileExists(\"notes/test.txt\")\n" +
                "  ReadBack = SUP_F4SE.ReadStringFromFile(\"notes/test.txt\")\n" +
                "  TraversalBlocked = !SUP_F4SE.WriteStringToFile(\"../escape.txt\", \"bad\", false)\n" +
                "EndEvent\n");

            var gate = TestHosts.Gate();
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, SupF4seStub, callerSpec));
            F4seCoreNativeAdapters.Enable(host, onlyIfScriptLoaded: true);

            var caller = host.Attach("SupCaller");
            var init = host.Initialize(caller);
            Assert.True(init.Completed, TestHosts.Describe(host, init));

            Assert.Equal(6, ReadInt(host, caller, "FoundIdx"));
            Assert.Equal("Hello Commonwealth", ReadString(host, caller, "Replaced"));
            Assert.Equal("abc", ReadString(host, caller, "Trimmed"));
            Assert.True(ReadBool(host, caller, "WroteOk"));
            Assert.True(ReadBool(host, caller, "ExistsOk"));
            Assert.Equal("line1", ReadString(host, caller, "ReadBack"));
            Assert.True(ReadBool(host, caller, "TraversalBlocked"));
        }
        finally
        {
            SupF4seNativePlugin.FileSandboxRoot = null;
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Lighthouse_UtilityNativesWorkAndQueryLoadedPlugins()
    {
        LighthouseNativePlugin.PluginLoadedQuery = p => p.Equals("Fallout4.esm", StringComparison.OrdinalIgnoreCase);

        try
        {
            var callerSpec = new ScriptSpec("LighthouseCaller",
                "Scriptname LighthouseCaller\n" +
                "Int Property Ver Auto\n" +
                "Bool Property HasSub Auto\n" +
                "String Property HexId Auto\n" +
                "Bool Property HasMaster Auto\n" +
                "Bool Property HasMissing Auto\n" +
                "Event OnInit()\n" +
                "  Ver = Lighthouse.GetVersion()\n" +
                "  HasSub = Lighthouse.StringContains(\"Vault111\", \"111\")\n" +
                "  HexId = Lighthouse.GetFormIdHex(107735)\n" +
                "  HasMaster = Lighthouse.IsPluginInstalled(\"Fallout4.esm\")\n" +
                "  HasMissing = Lighthouse.IsPluginInstalled(\"Missing.esp\")\n" +
                "EndEvent\n");

            var gate = TestHosts.Gate();
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, LighthouseStub, callerSpec));
            F4seCoreNativeAdapters.Enable(host, onlyIfScriptLoaded: true);

            var caller = host.Attach("LighthouseCaller");
            var init = host.Initialize(caller);
            Assert.True(init.Completed, TestHosts.Describe(host, init));

            Assert.Equal(200, ReadInt(host, caller, "Ver"));
            Assert.True(ReadBool(host, caller, "HasSub"));
            Assert.Equal("0001A4D7", ReadString(host, caller, "HexId"));
            Assert.True(ReadBool(host, caller, "HasMaster"));
            Assert.False(ReadBool(host, caller, "HasMissing"));
        }
        finally
        {
            LighthouseNativePlugin.PluginLoadedQuery = null;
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
