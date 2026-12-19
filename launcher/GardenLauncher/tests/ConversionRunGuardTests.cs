using OpenCommonwealth.Launcher;
using Xunit;

namespace OpenCommonwealth.Launcher.Tests;

public sealed class ConversionRunGuardTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), $"garden-run-guard-{Guid.NewGuid():N}");
    private readonly string _records;

    public ConversionRunGuardTests()
    {
        _records = Path.Combine(_cache, "garden", "cache");
        Directory.CreateDirectory(_records);
    }

    public void Dispose()
    {
        if (Directory.Exists(_cache))
            Directory.Delete(_cache, true);
    }

    private void WriteRecord(string name, string json, TimeSpan age)
    {
        string path = Path.Combine(_records, name);
        File.WriteAllText(path, json);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - age);
    }

    [Fact]
    public void UnfinishedUntilTheConverterReportsItFinished()
    {
        Assert.Null(ConversionRunGuard.Unfinished(_cache));

        WriteRecord(".convert_progress.json", "{\"done\":1,\"total\":2,\"running\":true}", TimeSpan.FromMinutes(1));
        Assert.NotNull(ConversionRunGuard.Unfinished(_cache));

        ConversionRunGuard.MarkFinished(_cache);
        Assert.Null(ConversionRunGuard.Unfinished(_cache));

        ConversionRunGuard.MarkStarted(_cache);
        Assert.NotNull(ConversionRunGuard.Unfinished(_cache));

        ConversionRunGuard.MarkFinished(_cache);
        WriteRecord(".convert_stage_hkx.json", "{\"Running\":true}", TimeSpan.FromMinutes(-1));
        Assert.NotNull(ConversionRunGuard.Unfinished(_cache));
    }

    [Fact]
    public void AFinishedCacheWithFailedItemsStillLaunches()
    {
        WriteRecord(".convert_progress.json", "{\"done\":75780,\"total\":75780,\"failed\":395,\"missing_sources\":395,\"running\":false}", TimeSpan.FromHours(2));
        WriteRecord(".convert_stage_ba2.json", "{\"Done\":6381,\"Total\":7307,\"Failed\":926,\"Running\":false}", TimeSpan.FromHours(2));
        Assert.Null(ConversionRunGuard.Unfinished(_cache));

        ConversionRunGuard.MarkFinished(_cache);
        Assert.Null(ConversionRunGuard.Unfinished(_cache));
    }

    [Fact]
    public void AHalfConvertedCacheNeverLaunches()
    {
        ConversionRunGuard.MarkStarted(_cache);
        Assert.NotNull(ConversionRunGuard.Unfinished(_cache));

        File.Delete(Path.Combine(_cache, ConversionRunGuard.StateFileName));
        WriteRecord(".convert_stage_cells.json", "{\"Done\":3,\"Total\":9,\"Failed\":0,\"Running\":true}", TimeSpan.FromMinutes(5));
        Assert.NotNull(ConversionRunGuard.Unfinished(_cache));
    }

    [Theory]
    [InlineData("[convert_all] Completed: 4 stages", true)]
    [InlineData("[convert_all] some outputs failed and will be retried on the next run; meshes: 3 of 9 failed", false)]
    [InlineData("[convert_all] Failed: Meshes: exit code 1", false)]
    [InlineData("[convert_all] Cancelled: stopped", false)]
    public void OnlyACompletedRunCountsAsHavingRunEveryStage(string line, bool expected) =>
        Assert.Equal(expected, ConversionRunGuard.RanAllStages(line));

    [Fact]
    public void TheSpaceCheckLeavesAMissingCacheFolderAlone()
    {
        string fresh = Path.Combine(_cache, "not-yet");
        ConversionRunGuard.CheckDiskSpace(fresh);
        Assert.False(Directory.Exists(fresh));
    }

    [Fact]
    public void SweepRemovesOnlyUnfinishedPacks()
    {
        string finished = Path.Combine(_records, "a_01.gpak");
        string unfinished = Path.Combine(_records, "a_02.gpak.1.2.3.tmp");
        File.WriteAllBytes(finished, new byte[3]);
        File.WriteAllBytes(unfinished, new byte[7]);

        ConversionRunGuard.CheckDiskSpace(_cache);
        Assert.Equal((3L, 7L), ConversionRunGuard.MeasureCache(_cache));
        Assert.True(File.Exists(unfinished));

        ConversionRunGuard.SweepTempPacks(_cache);
        Assert.True(File.Exists(finished));
        Assert.False(File.Exists(unfinished));
    }

    [Fact]
    public void LowSpaceCountsWhatIsAlreadyConverted()
    {
        Assert.NotNull(ConversionRunGuard.LowSpaceWarning(ConversionRunGuard.RequiredBytes - 1, 0));
        Assert.Null(ConversionRunGuard.LowSpaceWarning(ConversionRunGuard.RequiredBytes - 1, 1));
    }

    [Fact]
    public void ReusableSpaceExcludesReplacedMeshAndTexturePacksAndUnfinishedTemps()
    {
        File.WriteAllBytes(Path.Combine(_records, "Fallout4 - Meshes.gpak"), new byte[11]);
        File.WriteAllBytes(Path.Combine(_records, "Fallout4 - Meshes_r0002.gpak"), new byte[12]);
        File.WriteAllBytes(Path.Combine(_records, "Fallout4 - Textures_r0001.gpak"), new byte[13]);
        File.WriteAllBytes(Path.Combine(_records, "meshes_01.gpak"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_records, "textures_01.gpak"), new byte[20]);
        File.WriteAllBytes(Path.Combine(_records, "audio_01.gpak"), new byte[5]);
        File.WriteAllBytes(Path.Combine(_records, "Fallout4 - Meshes_r0003.gpak.1.tmp"), new byte[15]);

        Assert.Equal(71L, ConversionRunGuard.MeasureReusableBytes(_cache, replacingMeshAndTexturePacks: false));
        Assert.Equal(5L, ConversionRunGuard.MeasureReusableBytes(_cache, replacingMeshAndTexturePacks: true));
    }

    [Fact]
    public void MissingOrMismatchedMarkersTriggerMeshAndTexturePackReplacement()
    {
        Assert.True(ConversionRunGuard.WillReplaceMeshAndTexturePacks(_cache));

        File.WriteAllText(Path.Combine(_records, ConversionRunGuard.FormatMarkerFile), "57");
        File.WriteAllText(Path.Combine(_records, ConversionRunGuard.RecordsStampFile), "radicle abcdef1234\nabi 700698\nrecords deadbeef\n");

        Assert.True(ConversionRunGuard.WillReplaceMeshAndTexturePacks(_cache));
        Assert.False(ConversionRunGuard.WillReplaceMeshAndTexturePacks(_cache, expectedRadicleCommit: "abcdef1234567890", expectedFormat: "57"));
        Assert.True(ConversionRunGuard.WillReplaceMeshAndTexturePacks(_cache, expectedRadicleCommit: "1111111111111111", expectedFormat: "57"));
        Assert.True(ConversionRunGuard.WillReplaceMeshAndTexturePacks(_cache, expectedRadicleCommit: "abcdef1234567890", expectedFormat: "58"));
        Assert.True(ConversionRunGuard.WillReplaceMeshAndTexturePacks(_cache, expectedRecordsStamp: "radicle abcdef1234\nabi 700698\nrecords cafebabe\n"));
    }
}
