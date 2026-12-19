using System.Numerics;
using OpenCommonwealth.Services.Vfx;
using Radicle.Interop;
using Xunit;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class AddOnMarkerTests
{
    private static NifNode Node(string type, int parent, Vector3 translation = default, int? value = null) => new()
    {
        Block = 0,
        Type = type,
        Name = type,
        ParentIndex = parent,
        ChildBlocks = [],
        Children = [],
        Translation = translation,
        Rotation = [1, 0, 0, 0, 1, 0, 0, 0, 1],
        Scale = 1f,
        Value = value,
    };

    [Fact]
    public void ValueNodeUnderTheRootCarriesItsWorldTranslation()
    {
        var markers = AddOnMarkers.In(
        [
            Node("BSFadeNode", -1, new Vector3(1, 0, 0)),
            Node("NiNode", 0, new Vector3(0, 2, 0)),
            Node("BSValueNode", 1, new Vector3(0, 0, 3), 6),
        ]);

        var marker = Assert.Single(markers);
        Assert.Equal(6u, marker.NodeIndex);
        Assert.Equal(new Vector3(1, 2, 3), marker.World.Translation);
    }

    [Fact]
    public void DetachedDamageStageAndSwitchedValueNodesDoNotEmit()
    {
        var markers = AddOnMarkers.In(
        [
            Node("BSFadeNode", -1),
            Node("BSValueNode", -1, value: 4),
            Node("NiNode", -1),
            Node("BSValueNode", 2, value: 5),
            Node("NiSwitchNode", 0),
            Node("BSValueNode", 4, value: 6),
            Node("BSValueNode", 0),
        ]);

        Assert.Empty(markers);
    }
}
