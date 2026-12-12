using System.Linq;
using OpenCommonwealth.Services.Graphics;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;

namespace OpenCw.Ui.Tests;

public class ShaderWarmupPlanTests
{
    [Fact]
    public void CandidatesCoverSkyAndSpatial()
    {
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Sky && e.ResourcePath.Contains("atmosphere_sky"));
        Assert.Contains(ShaderWarmupPlan.Candidates, e => e.Kind == ShaderWarmupKind.Spatial);
    }

    [Fact]
    public void FilterExistingKeepsOrderAndSkipsMissingEntries()
    {
        var filtered = ShaderWarmupPlan.FilterExisting(path => path.Contains("atmosphere_sky") || path.Contains("openpbr.gdshader"));
        Assert.Equal(2, filtered.Count);
        Assert.Equal("res://shaders/openpbr/openpbr.gdshader", filtered[0].ResourcePath);
        Assert.Equal("res://shaders/lighting/atmosphere_sky.gdshader", filtered[1].ResourcePath);
    }

    [Fact]
    public void WorkerProgressAndDoneLinesRoundTripCleanly()
    {
        string progress = ShaderWarmupPlan.FormatWorkerProgress(3, 16, "fo4_terrain", 145);
        Assert.True(ShaderWarmupPlan.TryParseWorkerProgress(progress, out int done, out int total, out long elapsedMs, out string name));
        Assert.Equal(3, done);
        Assert.Equal(16, total);
        Assert.Equal(145, elapsedMs);
        Assert.Equal("fo4_terrain", name);

        string doneLine = ShaderWarmupPlan.FormatWorkerDone(16, 4200);
        Assert.True(ShaderWarmupPlan.TryParseWorkerDone(doneLine, out int doneTotal, out long totalMs));
        Assert.Equal(16, doneTotal);
        Assert.Equal(4200, totalMs);

        Assert.False(ShaderWarmupPlan.TryParseWorkerProgress("random log line", out _, out _, out _, out _));
        Assert.False(ShaderWarmupPlan.TryParseWorkerDone("random log line", out _, out _));
    }

    [Fact]
    public void ComputeStampChangesWithEngineGpuMethodTierAndCount()
    {
        var baseline = ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 16);
        Assert.Equal(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.1", "RTX 4070", "forward_plus", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 5090", "forward_plus", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "mobile", 3, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 4, 16));
        Assert.NotEqual(baseline, ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 15));
    }

    [Fact]
    public void NeedsWarmupSkipsMatchingSavedStampUnlessForced()
    {
        var stamp = ShaderWarmupPlan.ComputeStamp("4.8.dev", "RTX 4070", "forward_plus", 3, 16);
        Assert.True(ShaderWarmupPlan.NeedsWarmup(null, stamp, force: false));
        Assert.True(ShaderWarmupPlan.NeedsWarmup("   ", stamp, force: false));
        Assert.True(ShaderWarmupPlan.NeedsWarmup("stale", stamp, force: false));
        Assert.False(ShaderWarmupPlan.NeedsWarmup(stamp, stamp, force: false));
        Assert.False(ShaderWarmupPlan.NeedsWarmup($" {stamp}\n", stamp, force: false));
        Assert.True(ShaderWarmupPlan.NeedsWarmup(stamp, stamp, force: true));
    }

    [Fact]
    public void MainMenuModelDisablesEntriesAndShowsNoticeWhileBlocked()
    {
        const string notice = "COMPILING SHADERS FOR YOUR GPU. MENU WILL UNLOCK WHEN FINISHED.";
        var model = new MainMenuModel(new InMemorySaveStore());
        Assert.True(model.Entries.Any(e => e.Enabled));

        model.SetInteractionBlocked(true, notice);
        Assert.True(model.InteractionBlocked);
        Assert.Equal(notice, model.Notice);
        Assert.All(model.Entries, entry =>
        {
            Assert.False(entry.Enabled);
            Assert.Equal(notice, entry.DisabledReason);
        });
        Assert.Null(model.Activate());
        Assert.False(model.Select(MainMenuAction.NewGame));

        model.Refresh();
        Assert.Equal(notice, model.Notice);
        Assert.All(model.Entries, entry => Assert.False(entry.Enabled));

        model.SetInteractionBlocked(false);
        Assert.False(model.InteractionBlocked);
        Assert.Equal(string.Empty, model.Notice);
        Assert.True(model.Select(MainMenuAction.NewGame));
        Assert.Equal(MainMenuAction.NewGame, model.Activate()?.Action);
    }
}
