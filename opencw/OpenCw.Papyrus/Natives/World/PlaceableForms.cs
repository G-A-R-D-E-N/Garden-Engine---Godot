using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public enum PlacedFormKind { Actor, LeveledActor, Item, LeveledItem, Object }

public static class PlaceableForms
{
    public static PlacedFormKind? KindOf(string? signature) => signature switch
    {
        "NPC_" => PlacedFormKind.Actor,
        "LVLN" => PlacedFormKind.LeveledActor,
        "LVLI" => PlacedFormKind.LeveledItem,
        "ACTI" or "CONT" or "DOOR" or "EXPL" or "FLOR" or "FURN" or "IDLM" or "LIGH" or "MSTT" or "SCOL" or "SOUN" or "STAT" or "TACT" or "TERM" or "TREE" => PlacedFormKind.Object,
        _ => ItemRecordTypes.PickupBaseType(signature) is null ? null : PlacedFormKind.Item,
    };

    public static string ScriptType(PlacedFormKind kind) =>
        kind is PlacedFormKind.Actor or PlacedFormKind.LeveledActor ? "Actor" : "ObjectReference";
}
