using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Natives.Mcm;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class McmChangeLoggerTests
{
    [Fact]
    public void LogWriteVerification_MatchesCaseInsensitiveAndFloatTolerance_RoutesToInfoSink()
    {
        var infoLines = new List<string>();
        var warnLines = new List<string>();
        var logger = new McmChangeLogger(infoSink: infoLines.Add, warnSink: warnLines.Add);

        var floatEntry = logger.LogWriteVerification(
            origin: "UI",
            modId: "SurvivalOptions",
            sourceKind: "GlobalValue",
            target: "GLOB:00022B61:Fallout4.esm",
            oldValue: "1.0",
            requestedValue: "1.50",
            readBackValue: "1.5");

        var textEntry = logger.LogWriteVerification(
            origin: "UI",
            modId: "SurvivalOptions",
            sourceKind: "IniValue",
            target: "INI:Settings.ini:General.bEnabled",
            oldValue: "false",
            requestedValue: "True",
            readBackValue: "true");

        Assert.True(floatEntry.Verified);
        Assert.True(textEntry.Verified);
        Assert.Equal(2, infoLines.Count);
        Assert.Empty(warnLines);
        Assert.Contains("[MCM-VERIFY] OK origin=UI mod=SurvivalOptions kind=GlobalValue target=GLOB:00022B61:Fallout4.esm old=1.0 requested=1.50 readback=1.5", infoLines[0]);
        Assert.Contains("[MCM-VERIFY] OK origin=UI mod=SurvivalOptions kind=IniValue target=INI:Settings.ini:General.bEnabled old=false requested=True readback=true", infoLines[1]);
    }

    [Fact]
    public void LogWriteVerification_Mismatch_RoutesToWarnSinkAndNotInfoSink()
    {
        var infoLines = new List<string>();
        var warnLines = new List<string>();
        var logger = new McmChangeLogger(infoSink: infoLines.Add, warnSink: warnLines.Add);

        var entry = logger.LogWriteVerification(
            origin: "UI",
            modId: "TestMod",
            sourceKind: "GameSetting",
            target: "GMST:fJumpHeightMin",
            oldValue: "90",
            requestedValue: "150",
            readBackValue: "90",
            detail: "read-only setting");

        Assert.False(entry.Verified);
        Assert.Empty(infoLines);
        Assert.Single(warnLines);
        Assert.Contains("[MCM-VERIFY] MISMATCH origin=UI mod=TestMod kind=GameSetting target=GMST:fJumpHeightMin old=90 requested=150 readback=90 detail=read-only setting", warnLines[0]);
    }

    [Fact]
    public void LogAction_LogEvent_LogLegacySuppression_FormatAndRouteProperly()
    {
        var infoLines = new List<string>();
        var warnLines = new List<string>();
        var logged = new List<McmChangeLogEntry>();
        var logger = new McmChangeLogger(infoSink: infoLines.Add, warnSink: warnLines.Add);
        logger.EntryLogged += logged.Add;

        var okAction = logger.LogAction("Action", "MyMod", "MyQuest.ResetStats", succeeded: true, detail: "invoked");
        var failedAction = logger.LogAction("Action", "MyMod", "MyQuest.BrokenFn", succeeded: false, detail: "missing");
        var okEvent = logger.LogEvent("MyMod", "OnMCMSettingChange|MyMod", dispatched: true, detail: "1 listener");
        var skippedEvent = logger.LogEvent("MyMod", "OnMCMHotkey|MyMod", dispatched: false, detail: "no registry");
        var suppressed = logger.LogLegacySuppression("suppressed SWF menu MCM.swf");

        Assert.True(okAction.Verified);
        Assert.False(failedAction.Verified);
        Assert.True(okEvent.Verified);
        Assert.False(skippedEvent.Verified);
        Assert.True(suppressed.Verified);

        Assert.Equal(5, logged.Count);
        Assert.Equal(3, infoLines.Count);
        Assert.Equal(2, warnLines.Count);

        Assert.Contains("[MCM-VERIFY] ACTION OK", infoLines[0]);
        Assert.Contains("[MCM-VERIFY] EVENT OK", infoLines[1]);
        Assert.Contains("target=EVENT:OnMCMSettingChange|MyMod", infoLines[1]);
        Assert.Contains("[MCM-VERIFY] LEGACY-SUPPRESS", infoLines[2]);

        Assert.Contains("[MCM-VERIFY] ACTION FAILED", warnLines[0]);
        Assert.Contains("[MCM-VERIFY] EVENT SKIPPED", warnLines[1]);
        Assert.Contains("dispatched=false", warnLines[1]);
    }

    [Fact]
    public void PersistentFileAppend_UsesUtf8NoBom_AndRotatesOverTwoMegabytes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "mcm-change-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logger = new McmChangeLogger(userRoot: tempRoot);
            var expectedPath = Path.Combine(tempRoot, "MCM", "Logs", "mcm-runtime.log");
            Assert.Equal(expectedPath, logger.LogFilePath);

            logger.LogWriteVerification("UI", "ModA", "GlobalValue", "GLOB:00000001:ModA.esp", "0", "1", "1");
            logger.LogWriteVerification("UI", "ModA", "GlobalValue", "GLOB:00000001:ModA.esp", "1", "2", "2");

            Assert.True(File.Exists(expectedPath));
            var bytes = File.ReadAllBytes(expectedPath);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

            var lines = File.ReadAllLines(expectedPath, Encoding.UTF8);
            Assert.Equal(2, lines.Length);

            // Seed > 2 MB file to verify safe rotation to .1
            File.WriteAllBytes(expectedPath, new byte[McmChangeLogger.MaxLogFileBytes + 128]);
            logger.LogAction("ResetMod", "ModA", "ModA:All", succeeded: true, detail: "rotated");

            var rotatedPath = expectedPath + ".1";
            Assert.True(File.Exists(rotatedPath));
            Assert.True(new FileInfo(rotatedPath).Length > McmChangeLogger.MaxLogFileBytes);
            var afterRotation = File.ReadAllLines(expectedPath, Encoding.UTF8);
            Assert.Single(afterRotation);
            Assert.Contains("detail=rotated", afterRotation[0]);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void RingBuffer_CapsAtDefault250_KeepingNewestEntries()
    {
        var logger = new McmChangeLogger();

        for (var i = 0; i < 300; i++)
        {
            logger.LogWriteVerification(
                origin: "UI",
                modId: "BulkMod",
                sourceKind: "IniValue",
                target: $"INI:Bulk.ini:Section.Key{i}",
                oldValue: (i - 1).ToString(),
                requestedValue: i.ToString(),
                readBackValue: i.ToString());
        }

        var entries = logger.RecentEntries;
        Assert.Equal(McmChangeLogger.DefaultCapacity, entries.Count);
        Assert.Equal("INI:Bulk.ini:Section.Key50", entries[0].Target);
        Assert.Equal("INI:Bulk.ini:Section.Key299", entries[^1].Target);
    }

    [Fact]
    public void CurrentSingleton_ConfigureUpdatesSinksAndPath()
    {
        var infoLines = new List<string>();
        var warnLines = new List<string>();
        var tempRoot = Path.Combine(Path.GetTempPath(), "mcm-current-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            McmChangeLogger.Current.Clear();
            McmChangeLogger.Current.Configure(tempRoot, infoLines.Add, warnLines.Add);

            McmChangeLogger.Current.LogWriteVerification("Hotkey", "HKMod", "Keybind", "KEY:Toggle", "0", "44", "44");

            Assert.Single(infoLines);
            Assert.Empty(warnLines);
            Assert.Single(McmChangeLogger.Current.RecentEntries);
            Assert.True(File.Exists(McmChangeLogger.Current.LogFilePath));
        }
        finally
        {
            McmChangeLogger.Current.Configure(null, null, null);
            McmChangeLogger.Current.Clear();
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void McmPapyrusNatives_DiagnosticSink_ReportsWritesAndRegistryAttachment()
    {
        var prevSink = McmPapyrusNatives.DiagnosticSink;
        var prevEvents = McmPapyrusNatives.CurrentCustomEvents;
        var lines = new List<string>();
        try
        {
            McmPapyrusNatives.DiagnosticSink = new ListDiagnosticSink(lines);
            McmPapyrusNatives.CurrentCustomEvents = null;

            Assert.False(McmPapyrusNatives.DispatchSettingChanged("NoRegMod", "bFlag:Main"));
            Assert.Contains(lines, l => l.Contains("[MCM-VERIFY] EVENT SKIPPED") && l.Contains("registryAttached=false"));

            var registry = new CustomEventRegistry();
            McmPapyrusNatives.CurrentCustomEvents = registry;
            Assert.True(McmPapyrusNatives.DispatchSettingChanged("LiveMod", "bFlag:Main"));
            Assert.Contains(lines, l => l.Contains("[MCM-VERIFY] EVENT OK") && l.Contains("registryAttached=true") && l.Contains("dispatched=true"));
        }
        finally
        {
            McmPapyrusNatives.DiagnosticSink = prevSink;
            McmPapyrusNatives.CurrentCustomEvents = prevEvents;
        }
    }

    private sealed class ListDiagnosticSink(List<string> lines) : IMcmDiagnosticSink
    {
        public void Log(string message) => lines.Add(message);
    }

    [Fact]
    public void LogRawDiagnostic_RoutesWarnings_RecordsInRingBuffer_AndPersistsToFile()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "mcm-raw-diag-" + Guid.NewGuid().ToString("N"));
        var infoLines = new List<string>();
        var warnLines = new List<string>();
        try
        {
            var logger = new McmChangeLogger(userRoot: tempRoot, infoSink: infoLines.Add, warnSink: warnLines.Add);

            var ok = logger.LogRawDiagnostic("2026-12-25T01:00:00.000Z [MCM-VERIFY] OK origin=Papyrus mod=Demo kind=PapyrusInt target=iCount:Main old=1 requested=5 readback=5");
            var mismatch = logger.LogRawDiagnostic("2026-12-25T01:00:01.000Z [MCM-VERIFY] MISMATCH origin=Papyrus mod=Demo kind=PapyrusInt target=iCount:Main old=5 requested=9 readback=5");
            var skipped = logger.LogRawDiagnostic("2026-12-25T01:00:02.000Z [MCM-VERIFY] EVENT SKIPPED origin=Papyrus target=EVENT:OnMCMSettingChange|Demo dispatched=false registryAttached=false");

            Assert.True(ok.Verified);
            Assert.Equal("Papyrus", ok.Origin);
            Assert.Equal("Demo", ok.ModId);
            Assert.Equal("iCount:Main", ok.Target);
            Assert.False(mismatch.Verified);
            Assert.False(skipped.Verified);

            Assert.Single(infoLines);
            Assert.Equal(2, warnLines.Count);
            Assert.Equal(3, logger.RecentEntries.Count);

            Assert.NotNull(logger.LogFilePath);
            var persisted = File.ReadAllLines(logger.LogFilePath!, Encoding.UTF8);
            Assert.Equal(3, persisted.Length);
            Assert.Contains("requested=9 readback=5", persisted[1]);
            Assert.Contains("EVENT SKIPPED", persisted[2]);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
