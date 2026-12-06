using System;
using Godot;

namespace OpenCommonwealth;

public static class StreamedCellHooks
{
    public static event Action<Node>? CellRemembering;
    public static event Action<Node>? CellRestoring;

    internal static void NotifyCellRemembering(Node cellRoot) => CellRemembering?.Invoke(cellRoot);

    internal static void NotifyCellRestoring(Node cellRoot) => CellRestoring?.Invoke(cellRoot);
}
