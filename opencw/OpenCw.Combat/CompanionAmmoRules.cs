using System;

namespace OpenCommonwealth.Services.Combat;

public readonly record struct CompanionWeaponChoice(
    string? ActiveWeaponKey,
    bool UsesInventoryAmmo,
    bool FellBackToDefault);

public static class CompanionAmmoRules
{
    public static CompanionWeaponChoice ResolveShotWeapon(
        string? equippedWeaponKey,
        string? ammoKey,
        string? defaultWeaponKey,
        Func<string, int> countAmmo,
        Action<string, int> consumeAmmo,
        bool isCompanion)
    {
        ArgumentNullException.ThrowIfNull(countAmmo);
        ArgumentNullException.ThrowIfNull(consumeAmmo);
        if (!isCompanion || string.IsNullOrEmpty(equippedWeaponKey))
            return new CompanionWeaponChoice(equippedWeaponKey, UsesInventoryAmmo: false, FellBackToDefault: false);
        var isDefault = !string.IsNullOrEmpty(defaultWeaponKey)
            && string.Equals(equippedWeaponKey, defaultWeaponKey, StringComparison.OrdinalIgnoreCase);
        if (isDefault || string.IsNullOrEmpty(ammoKey))
            return new CompanionWeaponChoice(equippedWeaponKey, UsesInventoryAmmo: false, FellBackToDefault: false);
        if (countAmmo(ammoKey) > 0)
        {
            consumeAmmo(ammoKey, 1);
            return new CompanionWeaponChoice(equippedWeaponKey, UsesInventoryAmmo: true, FellBackToDefault: false);
        }
        return new CompanionWeaponChoice(defaultWeaponKey ?? equippedWeaponKey, UsesInventoryAmmo: false, FellBackToDefault: !string.IsNullOrEmpty(defaultWeaponKey));
    }

    public static bool HasGrenadeAmmo(string? grenadeKey, Func<string, int>? countItem, bool isCompanion)
    {
        if (string.IsNullOrEmpty(grenadeKey)) return false;
        if (countItem is null) return !isCompanion;
        return countItem(grenadeKey) > 0;
    }
}
