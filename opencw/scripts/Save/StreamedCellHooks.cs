using System;
using Godot;

namespace OpenCommonwealth;

public static class StreamedCellHooks
{
    public static event Action<Node>? CellRemembering;
    public static event Action<Node>? CellRestoring;

    internal static Action<Node3D>? AdoptCell { get; set; }

    internal static Action<Node>? ResolveLeveled { get; set; }

    internal static Action<Node3D, string>? AttachNav { get; set; }

    internal static Action<Node>? SpawnActors { get; set; }

    internal static Action<Node>? DespawnActors { get; set; }

    internal static Action? ResetActorBake { get; set; }

    internal static void NotifyCellRemembering(Node cellRoot) => CellRemembering?.Invoke(cellRoot);

    internal static void NotifyCellRestoring(Node cellRoot) => CellRestoring?.Invoke(cellRoot);
}
