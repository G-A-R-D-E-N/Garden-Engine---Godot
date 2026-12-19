using System;
using Godot;

namespace OpenCommonwealth;

internal interface IActivePlayCell
{
    string? PauseSaveDirectory(Node3D? player);
    Func<string, bool>? PauseLoadReader(Node3D? player, string directory);
    bool CanTravel(string? cellKey);
    bool Travel(string? cellKey, string doorKey, Transform3D landing);
}

internal static class ActivePlayCell
{
    internal static IActivePlayCell? Current { get; set; }

    internal static bool HasActive => Live is not null;

    internal static string PauseSaveDirectory(Node3D? player) =>
        Live?.PauseSaveDirectory(player) ?? SaveSlotConstants.DefaultDirectory;

    internal static Func<string, bool>? PauseLoadReader(Node3D? player, string directory) =>
        Live?.PauseLoadReader(player, directory);

    internal static bool CanTravelActive(string? cellKey) =>
        Live?.CanTravel(cellKey) == true;

    internal static bool TravelActive(string? cellKey, string doorKey, Transform3D landing) =>
        Live?.Travel(cellKey, doorKey, landing) == true;

    private static IActivePlayCell? Live => Current is GodotObject host && GodotObject.IsInstanceValid(host) ? Current : null;
}
