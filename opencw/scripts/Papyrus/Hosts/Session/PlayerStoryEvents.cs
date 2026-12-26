using Godot;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal static class PlayerStoryEvents
{
    public static PapyrusValue ActorReference(string refKey) =>
        PapyrusValue.FromObject(ActorRegistry.Find(refKey)?.Owner is { } owner
            ? new EngineObjectReference(owner) { ScriptType = "Actor" }
            : new EngineObjectReference(refKey) { ScriptType = "Actor" });

    public static PapyrusValue PlayerLocation() => LocationOfCell(PlayerCellLocation.CellKey());

    public static PapyrusValue ActorLocation(string refKey) =>
        ActorRegistry.Find(refKey)?.Node is { } node && GodotObject.IsInstanceValid(node)
            ? LocationOfCell(PlayerCellLocation.CellKeyOf(node))
            : PlayerLocation();

    private static PapyrusValue LocationOfCell(string? cellKey)
    {
        var locationKey = string.IsNullOrEmpty(cellKey) ? null : PlayerCellLocation.LocationOf(cellKey);
        return string.IsNullOrEmpty(locationKey)
            ? PapyrusValue.None
            : PapyrusValue.FromObject(new EngineObjectReference(locationKey) { ScriptType = "Location" });
    }

    public static PapyrusValue[] ItemAdded(string itemKey, string? sourceRefKey, bool stolen) =>
    [
        PapyrusValue.None,
        string.IsNullOrWhiteSpace(sourceRefKey) ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(sourceRefKey)),
        PlayerLocation(),
        PapyrusValue.FromObject(new EngineObjectReference(itemKey)),
        PapyrusValue.FromInt(stolen ? 1 : 0),
    ];
}
