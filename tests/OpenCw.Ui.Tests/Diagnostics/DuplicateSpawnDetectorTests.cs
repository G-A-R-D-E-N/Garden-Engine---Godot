using OpenCommonwealth.Core.Diagnostics;
using Xunit;

namespace OpenCommonwealth.Tests.Diagnostics;

public sealed class DuplicateSpawnDetectorTests
{
    [Fact]
    public void DetectsDuplicateRefFormKey()
    {
        var detector = new DuplicateSpawnDetector();

        var first = detector.RegisterSpawn("inst-1", "000A7D35:Fallout4.esm", "000A7D34:Fallout4.esm", "Nora");
        Assert.Empty(first);

        var second = detector.RegisterSpawn("inst-2", "000A7D35:Fallout4.esm", "000A7D34:Fallout4.esm", "Nora");
        var report = Assert.Single(second);
        Assert.Equal(DuplicateSpawnKind.RefFormKey, report.Kind);
        Assert.Equal("000A7D35:Fallout4.esm", report.Key);
        Assert.Equal("inst-2", report.NewInstanceId);
        Assert.Equal(["inst-1"], report.ExistingInstanceIds);
        Assert.Equal(2, report.ActiveCountForKey);
    }

    [Fact]
    public void DetectsDuplicateUniqueBaseActorSuchAsDuplicateNatePuppets()
    {
        var detector = new DuplicateSpawnDetector();

        var first = detector.RegisterSpawn("nate-1", "000A7D36:Fallout4.esm", "000A7D33:Fallout4.esm", "Nate", isUniqueActor: true);
        Assert.Empty(first);

        var second = detector.RegisterSpawn("nate-2", "000A7D99:Fallout4.esm", "000A7D33:Fallout4.esm", "NateBedroom", isUniqueActor: true);
        var report = Assert.Single(second);
        Assert.Equal(DuplicateSpawnKind.BaseActorFormKey, report.Kind);
        Assert.Equal("000A7D33:Fallout4.esm", report.Key);
        Assert.Equal("nate-2", report.NewInstanceId);
        Assert.Equal(["nate-1"], report.ExistingInstanceIds);
        Assert.Equal(2, report.ActiveCountForKey);
    }

    [Fact]
    public void AllowsMultipleNonUniqueActorsWithSameBaseFormKey()
    {
        var detector = new DuplicateSpawnDetector();

        Assert.Empty(detector.RegisterSpawn("raider-1", "00010001:Fallout4.esm", "00020000:Fallout4.esm", "Raider", isUniqueActor: false));
        Assert.Empty(detector.RegisterSpawn("raider-2", "00010002:Fallout4.esm", "00020000:Fallout4.esm", "Raider", isUniqueActor: false));
        Assert.Equal(2, detector.ActiveCount);
    }

    [Fact]
    public void UnregisteringRemovesDuplicateConflictAndReRegisterSameInstanceIsIdempotent()
    {
        var detector = new DuplicateSpawnDetector();

        Assert.Empty(detector.RegisterSpawn("nate-1", "000A7D36:Fallout4.esm", "000A7D33:Fallout4.esm", "Nate", isUniqueActor: true));
        Assert.Empty(detector.RegisterSpawn("nate-1", "000A7D36:Fallout4.esm", "000A7D33:Fallout4.esm", "Nate", isUniqueActor: true));
        Assert.Equal(1, detector.ActiveCount);

        Assert.True(detector.UnregisterSpawn("nate-1"));
        Assert.Equal(0, detector.ActiveCount);

        Assert.Empty(detector.RegisterSpawn("nate-2", "000A7D36:Fallout4.esm", "000A7D33:Fallout4.esm", "Nate", isUniqueActor: true));
    }
}
