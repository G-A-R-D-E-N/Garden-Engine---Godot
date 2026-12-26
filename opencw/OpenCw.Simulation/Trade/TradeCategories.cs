using System;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Trade;

public enum TradeCategory
{
    All = 0,
    Weapons = 1,
    Apparel = 2,
    Aid = 3,
    Misc = 4,
    Junk = 5,
    Mods = 6,
    Ammo = 7,
}

public static class TradeCategories
{
    public const int Count = 8;

    public static TradeCategory Step(TradeCategory current, int delta)
    {
        int next = (((int)current + delta) % Count + Count) % Count;
        return (TradeCategory)next;
    }

    public static bool Matches(TradeCategory filter, TradeCategory item) =>
        filter == TradeCategory.All || filter == item;

    public static TradeCategory FromSignature(string? signature) =>
        FromItemCategory(ItemRecordTypes.Category(signature));

    public static TradeCategory FromItemCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
            return TradeCategory.Misc;
        if (category.Equals("Weapons", StringComparison.OrdinalIgnoreCase)) return TradeCategory.Weapons;
        if (category.Equals("Apparel", StringComparison.OrdinalIgnoreCase)) return TradeCategory.Apparel;
        if (category.Equals("Aid", StringComparison.OrdinalIgnoreCase)) return TradeCategory.Aid;
        if (category.Equals(ItemRecordTypes.JunkCategory, StringComparison.OrdinalIgnoreCase)) return TradeCategory.Junk;
        if (category.Equals(ItemRecordTypes.ModsCategory, StringComparison.OrdinalIgnoreCase)) return TradeCategory.Mods;
        if (category.Equals("Ammo", StringComparison.OrdinalIgnoreCase)) return TradeCategory.Ammo;
        return TradeCategory.Misc;
    }

    public static string TranslationKey(TradeCategory category) => category switch
    {
        TradeCategory.Weapons => "$InventoryCategoryWeapons",
        TradeCategory.Apparel => "$InventoryCategoryApparel",
        TradeCategory.Aid => "$InventoryCategoryAid",
        TradeCategory.Misc => "$InventoryCategoryMisc",
        TradeCategory.Junk => "$InventoryCategoryJunk",
        TradeCategory.Mods => "$InventoryCategoryMods",
        TradeCategory.Ammo => "$InventoryCategoryAmmo",
        _ => "$INVENTORY",
    };

    public static string FallbackLabel(TradeCategory category) => category switch
    {
        TradeCategory.Weapons => "WEAPONS",
        TradeCategory.Apparel => "APPAREL",
        TradeCategory.Aid => "AID",
        TradeCategory.Misc => "MISC",
        TradeCategory.Junk => "JUNK",
        TradeCategory.Mods => "MODS",
        TradeCategory.Ammo => "AMMO",
        _ => "ALL",
    };
}
