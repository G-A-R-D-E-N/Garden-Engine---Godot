using System;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Registers the built-in Workshop QoL Suite (Place Everywhere, Unlimited Build Size,
/// Flycam, Daylight Builder, Wireless Power, Blueprints, Prefabs, Groups) into
/// <see cref="EngineModRegistry"/> so all toggles live in the unified MODS menu.
/// </summary>
public sealed class WorkshopQolModProvider(EngineModsPrefStore prefs) : IEngineModProvider
{
    public const string ModId = "garden.workshop.qol_suite";

    public const string KeyPlaceInRed = "place_in_red";
    public const string KeyUnlimitedSize = "unlimited_size";
    public const string KeyOutsideArea = "outside_area";
    public const string KeyFreeBuild = "free_build";
    public const string KeyExtendedReach = "extended_reach";
    public const string KeyGridSnap = "grid_snap";
    public const string KeyFlycam = "flycam";
    public const string KeyAlignSurface = "align_surface";
    public const string KeyScrapAnything = "scrap_anything";
    public const string KeyFreezeTime = "freeze_time";
    public const string KeyBuildDaylight = "build_daylight";
    public const string KeyWirelessPower = "wireless_power";
    public const string KeyLongWires = "long_wires";

    private readonly EngineModsPrefStore _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));

    public void RegisterMods(EngineModRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(new EngineModEntry(
            id: ModId,
            name: "Workshop QoL Suite",
            category: EngineModCategory.Workshop,
            summary: "Place in Red, Unlimited Build Size, Flycam, Daylight Builder, Blueprints, Prefabs, Multi-Select Groups, and Wireless Power.",
            defaultEnabled: true,
            statusBadge: "BUILT-IN",
            enabledGetter: () => _prefs.GetEnabled(ModId, true),
            enabledSetter: v => _prefs.SetEnabled(ModId, v),
            settings: new[]
            {
                Toggle(KeyPlaceInRed, "Place in Red", "Allow placing objects even when overlapping walls, terrain, or other items (F1).", true),
                Toggle(KeyUnlimitedSize, "Unlimited Build Size", "Remove the settlement build size/budget limit (F2).", true),
                Toggle(KeyOutsideArea, "Build Outside Area", "Allow building past settlement borders with no auto-exit timer (F4).", false),
                Toggle(KeyFreeBuild, "Free Build (No Materials)", "Build any workshop object without consuming materials or requiring perks.", false),
                Toggle(KeyExtendedReach, "Extended Reach (24m)", "Triple workshop placement reach from 8m to 24m.", true),
                Toggle(KeyGridSnap, "Grid Snap (0.5m)", "Snap placed objects to a clean grid (F3 toggle, F8 cycle size).", false),
                Toggle(KeyFlycam, "Start in Build Flycam", "Automatically enter free-flying camera when opening workshop mode (F5).", false),
                Toggle(KeyAlignSurface, "Align to Surface Slope", "Tilt placed objects to match sloped roofs and terrain (F7).", false),
                Toggle(KeyScrapAnything, "Scrap Anything (Safe)", "Allow safely removing non-recipe clutter inside settlements (F9).", false),
                Toggle(KeyFreezeTime, "Freeze Time While Building", "Pause the game clock while inside workshop mode.", true),
                Toggle(KeyBuildDaylight, "Daylight Builder Mode", "Switch to clear midday lighting while building and restore on exit (F10).", false),
                Toggle(KeyWirelessPower, "Wireless Settlement Power", "Distribute settlement generator power wirelessly without wires.", false),
                Toggle(KeyLongWires, "Extended Wire Length", "Bypass maximum wire run distance limits when stringing power lines.", true),
            }));
    }

    public static WorkshopBuildOptions ReadOptions(EngineModsPrefStore? prefs)
    {
        if (prefs is null || !prefs.GetEnabled(ModId, true))
            return new WorkshopBuildOptions();
        return new WorkshopBuildOptions
        {
            PlaceInRed = ReadBool(prefs, KeyPlaceInRed, true),
            UnlimitedBuildLimit = ReadBool(prefs, KeyUnlimitedSize, true),
            AllowOutsideArea = ReadBool(prefs, KeyOutsideArea, false),
            FreeBuild = ReadBool(prefs, KeyFreeBuild, false),
            ExtendedReach = ReadBool(prefs, KeyExtendedReach, true),
            SnapToGrid = ReadBool(prefs, KeyGridSnap, false),
            Flycam = ReadBool(prefs, KeyFlycam, false),
            AlignToSurface = ReadBool(prefs, KeyAlignSurface, false),
            ScrapAnything = ReadBool(prefs, KeyScrapAnything, false),
            FreezeTime = ReadBool(prefs, KeyFreezeTime, true),
            BuildDaylight = ReadBool(prefs, KeyBuildDaylight, false),
            WirelessPower = ReadBool(prefs, KeyWirelessPower, false),
            LongWires = ReadBool(prefs, KeyLongWires, true),
        };
    }

    private EngineModSetting Toggle(string key, string label, string description, bool defaultValue) =>
        new(
            id: key,
            label: label,
            description: description,
            kind: EngineModSettingKind.Toggle,
            defaultValue: EngineModValue.FromBool(defaultValue),
            getter: () => EngineModValue.FromBool(ReadBool(_prefs, key, defaultValue)),
            setter: value => _prefs.SetSetting(ModId, key, value.ToSerializedString()));

    private static bool ReadBool(EngineModsPrefStore prefs, string key, bool defaultValue) =>
        prefs.TryGetSetting(ModId, key, out var raw) && bool.TryParse(raw, out var parsed) ? parsed : defaultValue;
}
