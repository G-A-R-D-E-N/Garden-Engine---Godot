namespace OpenCommonwealth.Services.Vfx;

using System.Numerics;
using Radicle.Interop;

public readonly record struct AddOnMarker(uint NodeIndex, Matrix4x4 World);

public static class AddOnMarkers
{
    public const string ValueNodeType = "BSValueNode";
    public const string SwitchNodeType = "NiSwitchNode";

    public static IReadOnlyList<AddOnMarker> In(IReadOnlyList<NifNode> nodes)
    {
        var markers = new List<AddOnMarker>();
        foreach (var node in nodes)
            if (node.Type == ValueNodeType && node.Value is int value && value >= 0 && WorldFromRoot(nodes, node) is { } world)
                markers.Add(new AddOnMarker((uint)value, world));
        return markers;
    }

    /* Constraint: damage-stage value nodes have no node parent; only chains that reach the root (first node) may emit. */
    private static Matrix4x4? WorldFromRoot(IReadOnlyList<NifNode> nodes, NifNode node)
    {
        var world = node.LocalMatrix;
        var index = node.ParentIndex;
        for (var steps = 0; index >= 0 && index < nodes.Count && steps < nodes.Count; steps++)
        {
            var parent = nodes[index];
            if (parent.Type == SwitchNodeType) return null;
            world *= parent.LocalMatrix;
            if (index == 0) return world;
            index = parent.ParentIndex;
        }
        return null;
    }
}
