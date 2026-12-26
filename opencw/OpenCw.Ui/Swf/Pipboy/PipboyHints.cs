namespace OpenCommonwealth.Services.Ui.Swf;

using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;

public static class PipboyHints
{
    public const string SortKey = "$SORT";
    public const string FastTravelKey = "$FastTravel";
    public const string PlaceMarkerKey = "$PLACEMARKER";
    public const string FavouriteKey = "$FAV";
    public const string AcceptKey = "$ACCEPT";
    public const string CancelKey = "$CANCEL";
    public const string ShowEffectsKey = "$SHOW EFFECTS";
    public const string HideEffectsKey = "$HIDE EFFECTS";
    public const string ShowOnMapKey = "$Show on Map";
    public const string ToggleActiveKey = "$ToggleActive";
    public const string TuneKey = "$TuneToStation";
    public const string RadioOffKey = "$RadioOff";
    public const string HolotapeStopKey = "$HolotapeStop";
    public const string LocalMapKey = "$Local Map";
    public const string WorldMapKey = "$World Map";
    public const string PerkChartKey = "$PERK CHART";
    public const string ComponentViewKey = "$COMPONENT VIEW";
    public const string ItemViewKey = "$ITEM VIEW";
    public const string TagForSearchKey = "$TAG FOR SEARCH";
    public const string PrevRankKey = "$PREV RANK";
    public const string NextRankKey = "$NEXT RANK";

    public static IReadOnlyList<MenuHint> Real(PipBoyTab tab, IReadOnlyList<MenuHint> hints, SwfTranslations words)
    {
        var real = new List<MenuHint>();
        foreach (var hint in hints)
        {
            if (KeyFor(tab, hint) is not { } key)
                continue;
            var label = words.Resolve(key);
            if (real.All(existing => existing.Label != label))
                real.Add(hint with { Label = label });
        }
        return real;
    }

    private static string? KeyFor(PipBoyTab tab, MenuHint hint) => (tab, hint.Action) switch
    {
        (PipBoyTab.Inventory, MenuInputAction.Sort) => SortKey,
        (PipBoyTab.Inventory, MenuInputAction.Favourite) => FavouriteKey,
        (PipBoyTab.Inventory, MenuInputAction.Compare) when hint.Label == InventoryListView.ComponentViewHint => ComponentViewKey,
        (PipBoyTab.Inventory, MenuInputAction.Compare) when hint.Label == InventoryListView.ItemViewHint => ItemViewKey,
        (PipBoyTab.Inventory, MenuInputAction.Accept) when hint.Label == InventoryListView.TagForSearchHint => TagForSearchKey,
        (PipBoyTab.Inventory, MenuInputAction.Accept) when hint.Label == "Accept" => AcceptKey,
        (PipBoyTab.Inventory, MenuInputAction.Back) when hint.Label == "Cancel" => CancelKey,
        (PipBoyTab.Stats, MenuInputAction.Favourite) when hint.Label == "Show effects" => ShowEffectsKey,
        (PipBoyTab.Stats, MenuInputAction.Favourite) when hint.Label == "Hide effects" => HideEffectsKey,
        (PipBoyTab.Stats, MenuInputAction.Compare) when hint.Label == "Previous rank" => PrevRankKey,
        (PipBoyTab.Stats, MenuInputAction.Favourite) when hint.Label == "Next rank" => NextRankKey,
        (PipBoyTab.Stats, MenuInputAction.SwitchView) when hint.Label == StatusListView.PerkChartHint => PerkChartKey,
        (PipBoyTab.Data, MenuInputAction.Compare) when hint.Label == "Show on map" => ShowOnMapKey,
        (PipBoyTab.Data, MenuInputAction.Accept) when hint.Label == "Show on map" => ShowOnMapKey,
        (PipBoyTab.Data, MenuInputAction.Accept) when hint.Label is "Track" or "Stop tracking" => ToggleActiveKey,
        (PipBoyTab.Map, MenuInputAction.Accept) when hint.Label == "Fast travel" => FastTravelKey,
        (PipBoyTab.Map, MenuInputAction.Accept) when hint.Label == "Place marker" => PlaceMarkerKey,
        (PipBoyTab.Map, MenuInputAction.Favourite) when hint.Label is MapModel.SatelliteHint or MapModel.IsometricHint => hint.Label.ToUpperInvariant(),
        (PipBoyTab.Map, MenuInputAction.Favourite) when hint.Label is LocalMap.IsometricHint or LocalMap.BlueprintHint => hint.Label.ToUpperInvariant(),
        (PipBoyTab.Map, MenuInputAction.SwitchView) when hint.Label == MapTravelFlow.LocalMapHint => LocalMapKey,
        (PipBoyTab.Map, MenuInputAction.SwitchView) when hint.Label == MapTravelFlow.WorldMapHint => WorldMapKey,
        (PipBoyTab.Radio, MenuInputAction.Accept) when hint.Label == "Play" => TuneKey,
        (PipBoyTab.Radio, MenuInputAction.Accept) when hint.Label == "Stop" => RadioOffKey,
        (PipBoyTab.Radio, MenuInputAction.Accept) when hint.Label == "Stop tape" => HolotapeStopKey,
        _ => null,
    };
}
