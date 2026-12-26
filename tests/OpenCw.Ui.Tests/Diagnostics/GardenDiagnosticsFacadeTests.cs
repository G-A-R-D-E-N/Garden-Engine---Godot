using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services.Ui.Hud;
using Xunit;

namespace OpenCommonwealth.Tests.Diagnostics;

[CollectionDefinition("GardenDiagnosticsStatic", DisableParallelization = true)]
public sealed class GardenDiagnosticsStaticCollection;

[Collection("GardenDiagnosticsStatic")]
public sealed class GardenDiagnosticsFacadeTests : IDisposable
{
    private readonly List<(GardenLogLevel Level, string Message)> _capturedLogs = [];

    public GardenDiagnosticsFacadeTests()
    {
        GardenDiagnostics.Reset();
        GardenLog.SetSink((level, msg) => _capturedLogs.Add((level, msg)));
    }

    public void Dispose()
    {
        GardenLog.SetSink(null);
        GardenDiagnostics.Reset();
    }

    [Fact]
    public void MasterToggleAndCategoryTogglesFilterEvents()
    {
        GardenDiagnostics.SetEnabled(false);
        Assert.Null(GardenDiagnostics.Record(DiagnosticCategory.Anim, DiagnosticSeverity.Warn, "Test", "ignored"));
        Assert.Empty(_capturedLogs);

        GardenDiagnostics.SetEnabled(true);
        GardenDiagnostics.SetCategories(DiagnosticCategory.AiNav | DiagnosticCategory.Media);
        Assert.True(GardenDiagnostics.IsEnabled(DiagnosticCategory.AiNav));
        Assert.False(GardenDiagnostics.IsEnabled(DiagnosticCategory.Anim));

        Assert.Null(GardenDiagnostics.Record(DiagnosticCategory.Anim, DiagnosticSeverity.Warn, "Test", "filtered"));
        Assert.NotNull(GardenDiagnostics.Record(DiagnosticCategory.Media, DiagnosticSeverity.Warn, "StationUntuned", "untuned"));
        Assert.Single(GardenDiagnostics.Buffer.Snapshot());

        GardenDiagnostics.EnableCategory(DiagnosticCategory.Anim);
        Assert.True(GardenDiagnostics.IsEnabled(DiagnosticCategory.Anim));
        GardenDiagnostics.DisableCategory(DiagnosticCategory.AiNav);
        Assert.False(GardenDiagnostics.IsEnabled(DiagnosticCategory.AiNav));
    }

    [Fact]
    public void ConfigureFromEnvironmentAppliesToggleCategoriesAndThreshold()
    {
        var env = new Dictionary<string, string?>
        {
            [GardenDiagnostics.EnvEnabled] = "true",
            [GardenDiagnostics.EnvCategories] = "FrameHitch,Spawn",
            [GardenDiagnostics.EnvHitchThresholdMs] = "75.5",
        };

        GardenDiagnostics.ConfigureFromEnvironment(k => env.TryGetValue(k, out var v) ? v : null);

        Assert.True(GardenDiagnostics.Enabled);
        Assert.Equal(DiagnosticCategory.FrameHitch | DiagnosticCategory.Spawn, GardenDiagnostics.EnabledCategories);
        Assert.Equal(75.5, GardenDiagnostics.FrameHitch.ThresholdMs);

        env[GardenDiagnostics.EnvEnabled] = "0";
        GardenDiagnostics.ConfigureFromEnvironment(k => env.TryGetValue(k, out var v) ? v : null);
        Assert.False(GardenDiagnostics.Enabled);
    }

    [Fact]
    public void EmitsStructuredGreppableLogsAcrossAllSixCategories()
    {
        var observed = new List<DiagnosticEvent>();
        void OnEvent(DiagnosticEvent e) => observed.Add(e);
        GardenDiagnostics.EventRecorded += OnEvent;
        try
        {
            Assert.NotNull(GardenDiagnostics.CheckFrameHitch(135.4, "PrewarSanctuary", 980, "Root"));

            GardenDiagnostics.ReportPackageTransition("Nora", "MirrorPkg", "1989DD:Fallout4.esm", "Sequence");
            GardenDiagnostics.ReportUnsupportedProcedure("Nora", "1989DD:Fallout4.esm", "Sequence(Patrol)");
            GardenDiagnostics.ReportPathQueryFailure("Nora", "no navmesh polygon", 2.4, "LivingRoom");
            GardenDiagnostics.ReportDoorBlock("Nora", "BathroomDoor", "closed without open-door link");
            GardenDiagnostics.UpdateActorMovement("Nora", new DiagVector3(0, 0, 0), new DiagVector3(3, 0, 0), 0.0, "Travel");
            Assert.NotNull(GardenDiagnostics.UpdateActorMovement("Nora", new DiagVector3(0.01, 0, 0), new DiagVector3(3, 0, 0), 2.5, "Travel", blockedByDoor: true));

            GardenDiagnostics.ReportAnimEventDispatch("Nora", "IdleMirrorStart", handled: true, source: "MQ101");
            GardenDiagnostics.ReportAnimEventMissing("Nora", "MirrorWave", context: "MQ101_001");
            GardenDiagnostics.ReportAnimNoOp("Nora", "ChangeAnimFaceArchetype", "Neutral", "nothing redrawn");

            GardenDiagnostics.ReportInteractHit("CoffeeMaker", "0003251C:Fallout4.esm", "ACTI", 1.2, accepted: true);
            GardenDiagnostics.ReportInteractRejected("CribShaun", "000A7D38:Fallout4.esm", "FURN", InteractRejectReason.NoCollider, 1.1, "missing StaticBody3D");

            GardenDiagnostics.ReportSpeakerResolutionFailure("LivingRoomTV", "0E0B60:Fallout4.esm", "radio speaker none");
            GardenDiagnostics.ReportUntunedStationWarning("LivingRoomTV", "0E0B5E:Fallout4.esm", 98.5);

            GardenDiagnostics.TrackPuppetSpawn("nate-1", "000A7D36:Fallout4.esm", "000A7D33:Fallout4.esm", "Nate", isUniqueActor: true);
            var dupes = GardenDiagnostics.TrackPuppetSpawn("nate-2", "000A7D99:Fallout4.esm", "000A7D33:Fallout4.esm", "NateBedroom", isUniqueActor: true);
            Assert.Single(dupes);
        }
        finally
        {
            GardenDiagnostics.EventRecorded -= OnEvent;
        }

        Assert.Equal(14, observed.Count);
        Assert.Equal(14, _capturedLogs.Count);

        var recent = GardenDiagnostics.DumpRecent();
        Assert.Contains(recent, line => line.StartsWith("[Diag:FrameHitch] [Warn] FrameStall:", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:AiNav] [Warn] ActorStuck:", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:AiNav] [Warn] UnsupportedProcedure:", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:Anim] [Warn] AnimEventMissing:", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:Anim] [Warn] AnimNoOp:", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:Interact] [Warn] InteractRejected:", StringComparison.Ordinal) && line.Contains("reason=NoCollider", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:Media] [Warn] SpeakerUnresolved:", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:Media] [Warn] StationUntuned:", StringComparison.Ordinal));
        Assert.Contains(recent, line => line.StartsWith("[Diag:Spawn] [Error] DuplicateSpawn:", StringComparison.Ordinal) && line.Contains("kind=BaseActorFormKey", StringComparison.Ordinal));
    }

    [Fact]
    public void EachRunOfNonFiniteHudTicksWarnsOnceAndReportsWhenTicksResume()
    {
        var hud = new HudState();
        foreach (var dt in new[] { double.NaN, double.NaN, 0.016, double.NaN }) hud.Tick(dt);
        var lines = _capturedLogs.Select(l => l.Message).Where(m => m.StartsWith("[HudState]", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, lines.Count);
        Assert.Contains("resumed after 2 non-finite deltas", lines[1], StringComparison.Ordinal);
        Assert.Contains("dropped a non-finite", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void WindowsPrivateMemoryReaderOverrideCanBeSetAndCleared()
    {
        var previous = GardenDiagnostics.WindowsPrivateMemoryReader;
        try
        {
            GardenDiagnostics.WindowsPrivateMemoryReader = (out long bytes) => { bytes = 123456; return true; };
            Assert.NotNull(GardenDiagnostics.WindowsPrivateMemoryReader);
            Assert.True(GardenDiagnostics.WindowsPrivateMemoryReader!(out long sample));
            Assert.Equal(123456, sample);

            GardenDiagnostics.WindowsPrivateMemoryReader = null;
            Assert.Null(GardenDiagnostics.WindowsPrivateMemoryReader);
        }
        finally
        {
            GardenDiagnostics.WindowsPrivateMemoryReader = previous;
        }
    }
}
