using OpenCommonwealth;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PackageAnchorNoteTests
{
    [Theory]
    [InlineData(PackageLocationType.NearSelf, false)]
    [InlineData(PackageLocationType.NearPackageStart, false)]
    [InlineData(PackageLocationType.InCell, true)]
    [InlineData(PackageLocationType.LocationHandle, true)]
    public void OnlyATravelWhoseDestinationIsMissingIsReported(PackageLocationType type, bool reported)
    {
        var location = new PackageLocation(0, (int)type, 0, 0, null, null);

        var note = PackageTreeTravel.UnanchoredNote("pack", PackageTreeTravel.IsOwnPosition(location));

        Assert.Equal(reported, note is not null);
    }
}
