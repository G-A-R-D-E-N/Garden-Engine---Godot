using OpenCommonwealth;
using OpenCommonwealth.Services.Compression;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public class NpcSpawnAndVramBudgetTests
{
    [Fact]
    public void VramResidencyGovernor_IsStepDue_throttles_between_intervals_and_wakes_on_config_change()
    {
        var gov = new VramResidencyGovernor();
        var budget = CompressionOptions.BudgetFor(CompressionTier.High);
        var snap = new VramResidencySnapshot(256L << 20, 64L << 20, 64L << 20, 0, 512L << 20);

        Assert.True(gov.IsStepDue(0.016, 4096, CompressionTier.High));
        var first = gov.Step(0.016, budget, 4096, snap);
        Assert.True(first.Changed);

        Assert.False(gov.IsStepDue(0.10, 4096, CompressionTier.High));
        Assert.False(gov.IsStepDue(0.10, 4096, CompressionTier.High));
        Assert.True(gov.IsStepDue(0.10, 4096, CompressionTier.High));

        var second = gov.Step(0.10, budget, 4096, snap);
        Assert.False(second.Changed);

        Assert.False(gov.IsStepDue(0.05, 4096, CompressionTier.High));
        Assert.True(gov.IsStepDue(0.01, 2048, CompressionTier.Low));
    }

    [Fact]
    public void VramResidencyGovernor_ShouldFlushAfterLoad_enforces_cooldown_and_afterLoad_flag()
    {
        double last = double.NegativeInfinity;

        Assert.False(VramResidencyGovernor.ShouldFlushAfterLoad(false, 10.0, ref last));
        Assert.True(double.IsNegativeInfinity(last));

        Assert.True(VramResidencyGovernor.ShouldFlushAfterLoad(true, 10.0, ref last));
        Assert.Equal(10.0, last);

        Assert.False(VramResidencyGovernor.ShouldFlushAfterLoad(true, 12.0, ref last));
        Assert.Equal(10.0, last);

        Assert.True(VramResidencyGovernor.ShouldFlushAfterLoad(true, 15.0, ref last));
        Assert.Equal(15.0, last);

        Assert.False(VramResidencyGovernor.ShouldFlushAfterLoad(true, double.NaN, ref last));
    }

    [Theory]
    [InlineData(false, 10, 50.0, false)]
    [InlineData(true, 0, 50.0, false)]
    [InlineData(true, 1, 50.0, false)]
    [InlineData(true, 2, 1.0, false)]
    [InlineData(true, 2, 2.5, true)]
    [InlineData(true, 5, 10.0, true)]
    public void NpcSpawnFrameBudget_ShouldDeferCellMarker_respects_defer_flag_minimum_immediate_and_ms_budget(
        bool deferBakes, int spawnedInCell, double elapsedMs, bool expected)
    {
        Assert.Equal(expected, NpcSpawnFrameBudget.ShouldDeferCellMarker(deferBakes, spawnedInCell, elapsedMs));
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(false, 0, false)]
    [InlineData(false, 1, true)]
    [InlineData(true, 1, true)]
    public void NpcSpawnFrameBudget_ShouldDeferUnbakedMarker_holds_during_streaming_and_after_bake_cap(
        bool worldStreaming, int bakesThisFrame, bool expected)
    {
        Assert.Equal(expected, NpcSpawnFrameBudget.ShouldDeferUnbakedMarker(worldStreaming, bakesThisFrame));
    }

    [Theory]
    [InlineData(0, 0, 10.0, true)]
    [InlineData(1, 0, 1.0, true)]
    [InlineData(1, 0, 2.5, false)]
    [InlineData(1, 1, 0.5, false)]
    public void NpcSpawnFrameBudget_CanContinuePump_stops_on_bake_cap_or_frame_budget(
        int processedCount, int bakesThisFrame, double elapsedMs, bool expected)
    {
        Assert.Equal(expected, NpcSpawnFrameBudget.CanContinuePump(processedCount, bakesThisFrame, elapsedMs));
    }
}

public sealed class NpcBakeRetryLedgerTests
{
    [Fact]
    public void SpawnRetryBudgetEnforcesLimitAndResetsPerKeyOrAll()
    {
        var budget = new SpawnRetryBudget(2);
        Assert.Equal(2, budget.RetryLimit);
        Assert.Equal(0, budget.Used("00000100:Fallout4.esm"));

        Assert.True(budget.TryTake("00000100:Fallout4.esm"));
        Assert.True(budget.TryTake("00000100:FALLOUT4.ESM"));
        Assert.False(budget.TryTake("00000100:Fallout4.esm"));
        Assert.Equal(2, budget.Used("00000100:Fallout4.esm"));

        budget.Reset("00000100:Fallout4.esm");
        Assert.Equal(0, budget.Used("00000100:Fallout4.esm"));
        Assert.True(budget.TryTake("00000100:Fallout4.esm"));

        budget.Clear();
        Assert.Equal(0, budget.Used("00000100:Fallout4.esm"));
    }

    [Fact]
    public void NpcBakeFailureLedgerTracksOutfitAndNpcFailuresCaseInsensitively()
    {
        var ledger = new NpcBakeFailureLedger();
        Assert.Null(ledger.LastFailedKey);
        Assert.Null(ledger.Wearable("npcA", null));
        Assert.Equal("outfit1", ledger.Wearable("npcA", "outfit1"));

        ledger.RecordOutfitFailure("npcA", "outfit1");
        Assert.Null(ledger.Wearable("NPCA", "OUTFIT1"));
        Assert.Equal("outfit2", ledger.Wearable("npcA", "outfit2"));
        Assert.False(ledger.HasFailed("npcA"));

        ledger.RecordNpcFailure("npcA");
        Assert.True(ledger.HasFailed("NPCA"));
        Assert.Equal("npcA", ledger.LastFailedKey);

        ledger.ResetLastFailure();
        Assert.Null(ledger.LastFailedKey);

        Assert.False(ledger.ClearFailure(null));
        Assert.True(ledger.ClearFailure("NPCA"));
        Assert.False(ledger.HasFailed("npcA"));

        ledger.RecordNpcFailure("npcB");
        ledger.Clear();
        Assert.False(ledger.HasFailed("npcB"));
    }
}
