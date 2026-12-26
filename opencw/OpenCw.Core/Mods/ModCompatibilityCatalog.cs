using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Core.Mods;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModCompatibilityAction
{
    SuppressRedundant = 0,
    EmulateBuiltIn = 1,
    WarnUnsupportedDll = 2,
    Allow = 3,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModCompatibilityOverrideAction
{
    ForceAllow = 0,
    ForceSuppress = 1,
}

public sealed record ModCompatibilityRule(
    string Id,
    string DisplayName,
    ModCompatibilityAction Action,
    string Reason,
    IReadOnlyList<string> DllNames,
    IReadOnlyList<string> PluginNames,
    IReadOnlyList<string> FileGlobs,
    IReadOnlyList<string> ModFolderGlobs,
    IReadOnlyList<string> ScriptPrefixes,
    IReadOnlyList<int> NexusModIds);

public sealed record ModCompatibilityOverride(
    string Key,
    ModCompatibilityOverrideAction Action,
    string? Reason = null);

public sealed class ModCompatibilityCatalog
{
    public const int CurrentSchemaVersion = 1;
    public const string RelativeCatalogPath = "data/mod_compat_catalog.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly HashSet<string> ProtectedPluginSet = new(StringComparer.OrdinalIgnoreCase)
    {
        "Fallout4.esm",
        "DLCRobot.esm",
        "DLCworkshop01.esm",
        "DLCCoast.esm",
        "DLCworkshop02.esm",
        "DLCworkshop03.esm",
        "DLCNukaWorld.esm",
        "Unofficial Fallout 4 Patch.esp",
        "PRP.esp",
    };

    private static readonly Lazy<ModCompatibilityCatalog> DefaultCatalog = new(LoadDefault);

    public ModCompatibilityCatalog(int schemaVersion, IReadOnlyList<ModCompatibilityRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        SchemaVersion = schemaVersion;
        Rules = rules;
    }

    public int SchemaVersion { get; }

    public IReadOnlyList<ModCompatibilityRule> Rules { get; }

    public static ModCompatibilityCatalog Default => DefaultCatalog.Value;

    public static IReadOnlySet<string> ProtectedPlugins => ProtectedPluginSet;

    public static bool IsProtectedPlugin(string? pluginNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(pluginNameOrPath)) return false;
        var fileName = Path.GetFileName(pluginNameOrPath.Trim());
        return ProtectedPluginSet.Contains(fileName);
    }

    public static ModCompatibilityCatalog LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return LoadFromJson(File.ReadAllText(path));
    }

    public static bool TryLoadFromFile(string path, out ModCompatibilityCatalog catalog)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try
            {
                catalog = LoadFromFile(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to load mod compatibility catalog '{path}': {ex.Message}");
            }
        }

        catalog = BuiltIn();
        return false;
    }

    public static ModCompatibilityCatalog LoadFromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var doc = JsonSerializer.Deserialize<CatalogDto>(json, JsonOptions)
                  ?? throw new InvalidDataException("Catalog JSON deserialized to null.");
        if (doc.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported mod compatibility catalog schemaVersion {doc.SchemaVersion}; expected {CurrentSchemaVersion}.");
        }

        var rules = new List<ModCompatibilityRule>();
        foreach (var dto in doc.Rules ?? (IReadOnlyList<RuleDto>)Array.Empty<RuleDto>())
        {
            if (string.IsNullOrWhiteSpace(dto.Id)) continue;
            rules.Add(new ModCompatibilityRule(
                Id: dto.Id.Trim(),
                DisplayName: string.IsNullOrWhiteSpace(dto.DisplayName) ? dto.Id.Trim() : dto.DisplayName.Trim(),
                Action: dto.Action,
                Reason: dto.Reason?.Trim() ?? string.Empty,
                DllNames: NormalizeStrings(dto.DllNames),
                PluginNames: NormalizeStrings(dto.PluginNames),
                FileGlobs: NormalizeStrings(dto.FileGlobs),
                ModFolderGlobs: NormalizeStrings(dto.ModFolderGlobs),
                ScriptPrefixes: NormalizeStrings(dto.ScriptPrefixes),
                NexusModIds: dto.NexusModIds is { Count: > 0 } ids ? ids.Distinct().ToArray() : Array.Empty<int>()));
        }

        return new ModCompatibilityCatalog(doc.SchemaVersion, rules);
    }

    public static ModCompatibilityCatalog BuiltIn() => new(CurrentSchemaVersion, BuiltInRules);

    public static bool MatchesGlob(string value, string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        var normValue = value.Replace('\\', '/');
        var normPattern = pattern.Replace('\\', '/');
        return WildcardMatch(normValue.AsSpan(), normPattern.AsSpan());
    }

    private static bool WildcardMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        var ti = 0;
        var pi = 0;
        var starIdx = -1;
        var matchIdx = 0;

        while (ti < text.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToUpperInvariant(pattern[pi]) == char.ToUpperInvariant(text[ti])))
            {
                ti++;
                pi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                starIdx = pi;
                matchIdx = ti;
                pi++;
            }
            else if (starIdx != -1)
            {
                pi = starIdx + 1;
                matchIdx++;
                ti = matchIdx;
            }
            else
            {
                return false;
            }
        }

        while (pi < pattern.Length && pattern[pi] == '*')
            pi++;

        return pi == pattern.Length;
    }

    private static ModCompatibilityCatalog LoadDefault()
    {
        foreach (var candidate in CandidateCatalogPaths())
        {
            if (TryLoadFromFile(candidate, out var loaded))
                return loaded;
        }

        return BuiltIn();
    }

    private static IEnumerable<string> CandidateCatalogPaths()
    {
        var roots = new[]
        {
            Environment.CurrentDirectory,
            AppContext.BaseDirectory,
        };

        var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in roots)
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            var dir = new DirectoryInfo(start);
            for (var depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "data", "mod_compat_catalog.json");
                if (yielded.Add(path))
                    yield return path;
            }
        }
    }

    private static IReadOnlyList<string> NormalizeStrings(List<string>? values)
    {
        if (values is null || values.Count == 0) return Array.Empty<string>();
        var list = new List<string>(values.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in values)
        {
            var trimmed = item?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                list.Add(trimmed);
        }

        return list.Count == 0 ? Array.Empty<string>() : list;
    }

    private sealed class CatalogDto
    {
        public int SchemaVersion { get; set; }
        public List<RuleDto>? Rules { get; set; }
    }

    private sealed class RuleDto
    {
        public string? Id { get; set; }
        public string? DisplayName { get; set; }
        public ModCompatibilityAction Action { get; set; }
        public string? Reason { get; set; }
        public List<string>? DllNames { get; set; }
        public List<string>? PluginNames { get; set; }
        public List<string>? FileGlobs { get; set; }
        public List<string>? ModFolderGlobs { get; set; }
        public List<string>? ScriptPrefixes { get; set; }
        public List<int>? NexusModIds { get; set; }
    }

    private static readonly ModCompatibilityRule[] BuiltInRules =
    {
        new("addictol", "Addictol", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine native crash/memory patch bundle; redundant under Garden Engine.",
            ["Addictol.dll"], [], ["F4SE/Plugins/Addictol*"], ["*Addictol*"], [], []),
        new("buffout4", "Buffout 4 / NG", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine crash logger and allocator patch; redundant under Garden Engine.",
            ["Buffout4.dll", "Buffout4_NG.dll"], [], ["F4SE/Plugins/Buffout4*"], ["*Buffout 4*", "*Buffout4*"], [], [47359, 64880]),
        new("x-cell", "X-Cell", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine memory allocator and engine fix; redundant under Garden Engine.",
            ["X-Cell.dll", "X-Cell-FO4.dll", "XCell.dll"], [], ["F4SE/Plugins/X-Cell*", "F4SE/Plugins/XCell*"], ["*X-Cell*", "*XCell*"], [], [84214]),
        new("address-library", "Address Library for F4SE Plugins", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine native address offset database; suppressed from runtime loading in Garden Engine.",
            [], [], ["F4SE/Plugins/version-*.bin", "F4SE/Plugins/versionlib-*.bin"], ["*Address Library*"], [], [47327]),
        new("baka-scrapheap", "Baka ScrapHeap", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine scrap heap memory patch; redundant under Garden Engine.",
            ["BakaScrapHeap.dll"], [], ["F4SE/Plugins/BakaScrapHeap*"], ["*Baka ScrapHeap*", "*BakaScrapHeap*"], [], [46340]),
        new("baka-maxpapyrusops", "Baka MaxPapyrusOps", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine Papyrus VM frame budget patch; redundant under Garden Engine.",
            ["BakaMaxPapyrusOps.dll"], [], ["F4SE/Plugins/BakaMaxPapyrusOps*"], ["*Baka MaxPapyrusOps*", "*BakaMaxPapyrusOps*"], [], [73774]),
        new("high-fps-physics-fix", "High FPS Physics Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine frame-rate/physics decoupling patch; redundant under Garden Engine.",
            ["HighFPSPhysicsFix.dll"], [], ["F4SE/Plugins/HighFPSPhysicsFix.dll"], ["*High FPS Physics Fix*", "*HighFPSPhysicsFix*"], [], [44798]),
        new("long-loading-times-fix", "Long Loading Times Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine loading screen framerate patch; redundant under Garden Engine.",
            ["LongLoadingTimesFix.dll"], [], ["F4SE/Plugins/LongLoadingTimesFix*"], ["*Long Loading Times Fix*", "*LongLoadingTimesFix*"], [], [73469]),
        new("load-accelerator", "Load Accelerator", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine DXGI present/load-screen patch; redundant under Garden Engine.",
            ["LoadAccelerator.dll"], [], ["LoadAccelerator.ini", "F4SE/Plugins/LoadAccelerator*"], ["*Load Accelerator*", "*LoadAccelerator*"], [], [10283]),
        new("sprint-stuttering-fix", "Sprint Stuttering Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine sprint camera stutter patch; redundant under Garden Engine.",
            ["SprintStutteringFix.dll"], [], ["F4SE/Plugins/SprintStutteringFix*"], ["*Sprint Stuttering Fix*", "*SprintStutteringFix*"], [], [47760]),
        new("weapon-debris-crash-fix", "Weapon Debris Crash Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine NVIDIA Flex crash patch; redundant under Garden Engine.",
            ["WeaponDebrisCrashFix.dll"], [], ["F4SE/Plugins/WeaponDebrisCrashFix*"], ["*Weapon Debris Crash Fix*", "*WeaponDebrisCrashFix*"], [], [48078]),
        new("nvidia-reflex-support", "NVIDIA Reflex Support", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine D3D11 Reflex injector; redundant under Garden Engine.",
            ["NVIDIA_Reflex.dll", "NvidiaReflex.dll"], [], ["F4SE/Plugins/NVIDIA_Reflex*", "F4SE/Plugins/NvidiaReflex*"], ["*NVIDIA Reflex*"], [], [64459]),
        new("shadow-boost", "Shadow Boost", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine dynamic shadow distance patch; redundant under Garden Engine.",
            ["ShadowBoostFO4.dll", "ShadowBoost.dll"], [], ["F4SE/Plugins/ShadowBoost*"], ["*Shadow Boost*", "*ShadowBoost*"], [], [63482]),
        new("escape-freeze-fix", "Escape Freeze Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine pause-menu deadlock patch; redundant under Garden Engine.",
            ["EscapeFreezeFix.dll"], [], ["F4SE/Plugins/EscapeFreezeFix*"], ["*Escape Freeze Fix*", "*EscapeFreezeFix*"], [], [68149]),
        new("bass", "Backported Archive2 Support System (BASS)", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine BA2 v7/v8 backport patch; Garden Engine reads all BA2 versions natively.",
            ["BackportedBA2Support.dll"], [], ["F4SE/Plugins/BackportedBA2Support*"], ["*Backported Archive2*", "*BackportedBA2Support*"], [], [81859]),
        new("canary-save-monitor", "Canary Save File Monitor", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine co-save corruption monitor; redundant under Garden Engine's native save format.",
            ["CanarySaveFileMonitor.dll"], ["CanarySaveFileMonitor.esl", "CanarySaveFileMonitor.esp"],
            ["F4SE/Plugins/CanarySaveFileMonitor*"], ["*Canary Save File Monitor*", "*CanarySaveFileMonitor*"], ["Canary"], [44949]),
        new("xse-plugin-preloader", "xSE PluginPreloader", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine DLL proxy preloader; redundant under Garden Engine.",
            ["IpHlpAPI.dll", "winhttp.dll"], [], ["xSEPluginPreloader.xml", "IpHlpAPI.dll", "winhttp.dll"],
            ["*PluginPreloader*", "*Plugin Preloader*"], [], [33946]),
        new("mcm", "Mod Configuration Menu (MCM)", ModCompatibilityAction.SuppressRedundant,
            "Garden Engine owns Mod Configuration Menu settings natively.",
            ["mcm.dll"], ["MCM.esp", "MCM.esl", "ModConfigurationMenu.esp"],
            ["F4SE/Plugins/mcm.dll", "Interface/ModConfigMenu.swf", "Scripts/MCM.pex"],
            ["Mod Configuration Menu", "Mod Configuration Menu *"], ["MCM"], [21497]),
        new("looksmenu", "LooksMenu", ModCompatibilityAction.SuppressRedundant,
            "Garden Engine owns character appearance and LooksMenu natively.",
            ["f4ee.dll"], ["LooksMenu.esp", "LooksMenu.esl"],
            ["F4SE/Plugins/f4ee.dll"],
            ["LooksMenu", "Looks Menu"], ["F4EE", "LooksMenu"], [12631]),
        new("robco-patcher", "RobCo Patcher", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates RobCo Patcher declarative .ini rules natively; the native DLL is skipped.",
            ["RobCo_Patcher.dll"], [],
            ["F4SE/Plugins/RobCo_Patcher.dll"],
            ["*RobCo Patcher*", "*RobCo_Patcher*"], [], [69798]),
        new("spid", "Spell Perk Item Distributor (SPID)", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates SPID *_DISTR.ini distribution rules natively; the native DLL is skipped.",
            ["po3_SpellPerkItemDistributorF4.dll"], [],
            ["F4SE/Plugins/po3_SpellPerkItemDistributorF4.dll"],
            ["*Spell Perk Item Distributor*", "*SPID*"], [], [48365]),
        new("kid", "Keyword Item Distributor (KID)", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates KID *_KID.ini keyword distribution rules natively; the native DLL is skipped.",
            ["po3_KeywordItemDistributorF4.dll"], [],
            ["F4SE/Plugins/po3_KeywordItemDistributorF4.dll"],
            ["*Keyword Item Distributor*", "*KID*"], [], [55728]),
        new("mentats-f4se", "Mentats F4SE", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine memory and stability patch; redundant under Garden Engine.",
            ["MentatsF4SE.dll"], [],
            ["F4SE/Plugins/MentatsF4SE*"],
            ["*Mentats*F4SE*"], [], []),
        new("faster-archives", "Faster Archives", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine archive reader patch; Radicle has its own native C++ BA2 reader.",
            ["FasterArchives.dll"], [],
            ["F4SE/Plugins/FasterArchives*"],
            ["*Faster Archives*"], [], []),
        new("private-profile-redirector", "Private Profile Redirector", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine INI caching patch; redundant under Garden Engine.",
            ["PrivateProfileRedirector.dll"], [],
            ["F4SE/Plugins/PrivateProfileRedirector*"],
            ["*PrivateProfileRedirector*"], [], []),
        new("disk-cache-enabler", "Disk Cache Enabler", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine file I/O cache patch; redundant under Garden Engine.",
            ["DiskCacheEnabler.dll"], [],
            ["F4SE/Plugins/DiskCacheEnabler*"],
            ["*DiskCacheEnabler*"], [], []),
        new("interior-navcut-fix", "Interior NavCut Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine interior navmesh cut patch; redundant under Garden Engine.",
            ["Interior-NavCut-Fix.dll"], [],
            ["F4SE/Plugins/Interior-NavCut-Fix.dll"],
            ["*Interior NavCut Fix*"], [], []),
        new("dialogue-freeze-fix", "Dialogue Freeze Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine dialogue menu freeze patch; redundant under Garden Engine.",
            ["DialogueMenuFix.dll"], [], ["F4SE/Plugins/DialogueMenuFix.dll"], ["*Dialogue Freeze Fix*"], [], []),
        new("magic-system-fixes", "Magic Effect and Spell Engine Fixes", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine magic/spell bugfix patch; redundant under Garden Engine.",
            ["MagicSystemFixes.dll"], [], ["F4SE/Plugins/MagicSystemFixes.dll"], ["*Magic Effect and Spell Engine Fixes*"], [], []),
        new("armor-penetration-bug-fix", "Armor Penetration Bug Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine combat formula bugfix; redundant under Garden Engine.",
            ["ArmorPenetrationBugFix.dll"], [], ["F4SE/Plugins/ArmorPenetrationBugFix.dll"], ["*Armor Penetration Bug Fix*"], [], []),
        new("follower-ai-approach-fix", "Follower AI Approach Reaction Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine follower AI bugfix; redundant under Garden Engine.",
            ["FollowerAIApproachReactionFix.dll"], [], ["F4SE/Plugins/FollowerAIApproachReactionFix.dll"], ["*Follower AI Approach Reaction Fix*"], [], []),
        new("follower-stray-bullet-fix", "Companion Shoots At Player Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine companion friendly-fire bugfix; redundant under Garden Engine.",
            ["FollowerStrayBulletFix.dll"], [], ["F4SE/Plugins/FollowerStrayBulletFix.dll"], ["*Companion Shoots At Player Fix*"], [], []),
        new("facial-expression-eyetracking-fixes", "Facial Expression and Eyetracking Engine Fixes", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine facial animation bugfix; redundant under Garden Engine.",
            ["FacialExpressionAndEyeTrackingEngineFixes.dll"], [], ["F4SE/Plugins/FacialExpressionAndEyeTrackingEngineFixes.dll"], ["*Facial Expression and Eyetracking Engine Fixes*"], [], []),
        new("outfit-redress-fix", "Outfit ReDress Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine outfit persistence bugfix; redundant under Garden Engine.",
            ["Outfit-ReDress-Fix.dll"], [], ["F4SE/Plugins/Outfit-ReDress-Fix.dll"], ["*Outfit ReDress Fix*"], [], []),
        new("sprint-jump-ap-fix", "Sprint Jump AP Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine sprint-jump AP drain bugfix; redundant under Garden Engine.",
            ["GLXRM_SprintJumpAPFix.dll"], [], ["F4SE/Plugins/GLXRM_SprintJumpAPFix.dll"], ["*Sprint Jump AP Fix*"], [], []),
        new("motion-vector-fixes", "Motion Vector Fixes", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine D3D11 TAA motion vector patch; redundant under Garden Engine.",
            ["MotionVectorFixes.dll"], [], ["F4SE/Plugins/MotionVectorFixes.dll"], ["*Motion Vector Fixes*"], [], []),
        new("version-check-patcher", "Fallout 4 Version Check Patcher", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine plugin header version check patch; Garden Engine supports all plugin header versions natively.",
            ["vcheck_patcher.dll"], [], ["F4SE/Plugins/vcheck_patcher.dll"], ["*Version Check Patcher*"], [], []),
        new("moon-rotation-fix", "Moon Rotation Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine sky moon rotation bugfix; redundant under Garden Engine.",
            ["MoonRotationFix.dll"], [], ["F4SE/Plugins/MoonRotationFix.dll"], ["*Moon Rotation Fix*"], [], []),
        new("no-more-3d-loading-screen", "No More 3D Loading Screen", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine loading screen patch; redundant under Garden Engine.",
            ["NoMore3DLoadingScreen.dll"], [], ["F4SE/Plugins/NoMore3DLoadingScreen.dll"], ["*No More 3D Loading Screen*"], [], []),
        new("pipboy-light-detection-fix", "Pip-Boy Light Detection Fix", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine stealth light detection bugfix; redundant under Garden Engine.",
            ["PipBoyLightDetectionFix.dll"], [], ["F4SE/Plugins/PipBoyLightDetectionFix.dll"], ["*Pip-Boy Light Detection Fix*"], [], []),
        new("cell-offset-generator", "Cell Offset Generator", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine cell offset cache generator; redundant under Garden Engine.",
            ["CellOffsetGenerator.dll"], [], ["F4SE/Plugins/CellOffsetGenerator.dll"], ["*Cell Offset Generator*"], [], []),
        new("base-object-swapper", "Base Object Swapper (BOS)", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates Base Object Swapper *_SWAP.ini rules natively; the native DLL is skipped.",
            ["po3_BaseObjectSwapper.dll", "po3_BaseObjectSwapperF4.dll"], [],
            ["F4SE/Plugins/po3_BaseObjectSwapper.dll", "F4SE/Plugins/po3_BaseObjectSwapperF4.dll"],
            ["*Base Object Swapper*"], [], [60805]),
        new("console-util-f4", "ConsoleUtilF4", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates ConsoleUtilF4 Papyrus natives directly against the built-in console.",
            ["ConsoleUtilF4.dll"], [],
            ["F4SE/Plugins/ConsoleUtilF4.dll"],
            ["*ConsoleUtilF4*", "*ConsoleUtil*"], [], [59835]),
        new("sup-f4se", "SUP F4SE", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates core SUP F4SE Papyrus utility natives natively.",
            ["SUP_F4SE.dll"], [],
            ["F4SE/Plugins/SUP_F4SE.dll"],
            ["*SUP F4SE*", "*SUP_F4SE*"], [], [55419]),
        new("lighthouse-papyrus-extender", "Lighthouse Papyrus Extender", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates core Lighthouse Papyrus Extender natives natively.",
            ["Lighthouse.dll"], [],
            ["F4SE/Plugins/Lighthouse.dll"],
            ["*Lighthouse Papyrus Extender*"], [], [71371]),
        new("raw-input", "Raw Input", ModCompatibilityAction.EmulateBuiltIn,
            "Handled natively via Garden Engine's RawMouseInputPolicy (controls.raw_mouse_input and controls.mouse_xy_ratio).",
            ["RawInput.dll", "f4se_raw_input.dll"], [], ["F4SE/Plugins/RawInput*"], ["*Raw Input*"], [], []),
        new("rename-anything", "Rename Anything", ModCompatibilityAction.EmulateBuiltIn,
            "Handled natively via Garden Engine's CustomNameRegistry and console rename/setname/clearname commands.",
            ["RenameAnything.dll"], [], ["F4SE/Plugins/RenameAnything*"], ["*Rename Anything*"], [], []),
        new("quickloot-re", "QuickLoot RE", ModCompatibilityAction.EmulateBuiltIn,
            "Handled natively by Garden Engine's built-in QuickLoot container rollover UI.",
            ["QuickLootRE.dll", "QuickLootEE.dll"], [], ["F4SE/Plugins/QuickLoot*"], ["*QuickLoot*"], [], []),
        new("fallui-inventory", "FallUI - Inventory", ModCompatibilityAction.EmulateBuiltIn,
            "Handled natively by Garden Engine's built-in Pip-Boy and Container search, categories, and sorting.",
            [], [], ["Interface/Pipboy_InvPage.swf"], ["*FallUI*"], [], []),
        new("place-everywhere", "Place Everywhere", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine supports unrestricted workshop placement, rotation, and scaling natively.",
            ["place.dll"], [], ["F4SE/Plugins/place.dll"], ["*Place Everywhere*"], [], [9424]),
        new("transfer-settlements", "Transfer Settlements", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine supports JSON settlement blueprint export and import natively.",
            ["transfer_settlements.dll"], [], ["F4SE/Plugins/transfer_settlements.dll"], ["*Transfer Settlements*"], [], [22442]),
        new("wheel-menu", "Wheel Menu", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine includes a native radial quick-select wheel menu backed by favorites.",
            ["Fallout4WheelMenu.dll"], [], ["F4SE/Plugins/Fallout4WheelMenu.dll"], ["*Wheel Menu*"], [], [36706]),
        new("classic-holstered-weapons", "Classic Holstered Weapons System", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine supports visible holstered weapons natively via HolsteredWeaponConfig.",
            ["ClassicHolsteredWeapons.dll"], [], ["F4SE/Plugins/ClassicHolsteredWeapons.dll"], ["*Classic Holstered Weapons*"], [], [46101]),
        new("hudframework", "HUDFramework", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine emulates HUDFramework Papyrus widget registration natively via SwfStageView.",
            ["HUDFramework.dll"], [], ["F4SE/Plugins/HUDFramework.dll"], ["*HUDFramework*"], [], [20309]),
        new("simple-offence-suppression", "Simple Offence Suppression F4", ModCompatibilityAction.SuppressRedundant,
            "Garden Engine handles accidental friendly-fire suppression natively via FriendlyFirePolicy.",
            ["SimpleOffenceSuppressionF4.dll"], [], ["F4SE/Plugins/SimpleOffenceSuppressionF4.dll"], ["*Simple Offence Suppression*"], [], [75292]),
        new("achievements-mods-enabler", "Achievements Mods Enabler", ModCompatibilityAction.SuppressRedundant,
            "Creation Engine Steamworks achievement patch; not applicable under Garden Engine.",
            ["AchievementsModsEnabler.dll", "AchievementsModsEnablerLoader.dll"], [],
            ["F4SE/Plugins/AchievementsModsEnabler*.dll"], ["*Achievements*Mods*Enabler*"], [], [15639]),
        new("extended-dialogue-interface", "Extended Dialogue Interface (XDI)", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine supports full dialogue text and >4 dialogue options natively; XDI.dll is skipped.",
            ["XDI.dll"], [], ["F4SE/Plugins/XDI.dll"], ["*Extended Dialogue Interface*"], [], [27216]),
        new("fallsouls", "FallSouls - Unpaused Game Menus", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine supports unpaused gameplay menus natively via gameplay.unpaused_menus.",
            ["FallSouls.dll"], [], ["F4SE/Plugins/FallSouls.dll"], ["*FallSouls*"], [], [29119]),
        new("unlimited-survival-mode", "Unlimited Survival Mode", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine supports configurable Survival mode rules natively via gameplay.survival_allow_* settings.",
            ["UnlimitedSurvivalMode.dll"], [], ["F4SE/Plugins/UnlimitedSurvivalMode.dll"], ["*Unlimited Survival Mode*"], [], [26163]),
        new("better-console", "Better Console", ModCompatibilityAction.EmulateBuiltIn,
            "Garden Engine includes a native target inspector overlay in the built-in developer console.",
            ["BetterConsole.dll"], [], ["F4SE/Plugins/BetterConsole.dll"], ["*Better Console*"], [], [26582]),
    };
}

public sealed class ModCompatibilityOverrideStore
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Dictionary<string, ModCompatibilityOverride> _entries = new(StringComparer.OrdinalIgnoreCase);

    public static ModCompatibilityOverrideStore Empty { get; } = new();

    public IReadOnlyDictionary<string, ModCompatibilityOverride> Entries => _entries;

    public void SetOverride(string key, ModCompatibilityOverrideAction action, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var normalized = key.Trim();
        _entries[normalized] = new ModCompatibilityOverride(normalized, action, reason);
    }

    public bool RemoveOverride(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        return _entries.Remove(key.Trim());
    }

    public bool TryGetOverride(string? key, out ModCompatibilityOverride? entry)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            entry = null;
            return false;
        }

        return _entries.TryGetValue(key.Trim(), out entry);
    }

    public bool TryGetEffectiveOverride(IEnumerable<string?> keys, out ModCompatibilityOverride? entry)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ModCompatibilityOverride? suppress = null;
        foreach (var key in keys)
        {
            if (!TryGetOverride(key, out var found) || found is null) continue;
            if (found.Action == ModCompatibilityOverrideAction.ForceAllow)
            {
                entry = found;
                return true;
            }

            suppress ??= found;
        }

        entry = suppress;
        return entry is not null;
    }

    public static ModCompatibilityOverrideStore Load(string path)
    {
        var store = new ModCompatibilityOverrideStore();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return store;

        try
        {
            var json = File.ReadAllText(path);
            var doc = JsonSerializer.Deserialize<OverrideFileDto>(json, JsonOptions);
            if (doc?.Overrides is null) return store;
            foreach (var item in doc.Overrides)
            {
                if (string.IsNullOrWhiteSpace(item.Key)) continue;
                store.SetOverride(item.Key, item.Action, item.Reason);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.TraceWarning($"Failed to load mod compatibility overrides '{path}': {ex.Message}");
        }

        return store;
    }

    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var dto = new OverrideFileDto
        {
            SchemaVersion = CurrentSchemaVersion,
            Overrides = _entries.Values
                .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(dto, JsonOptions));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (IOException ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to clean temp override file '{tempPath}': {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Failed to clean temp override file '{tempPath}': {ex.Message}");
            }
        }
    }

    private sealed class OverrideFileDto
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public List<ModCompatibilityOverride>? Overrides { get; set; }
    }
}
