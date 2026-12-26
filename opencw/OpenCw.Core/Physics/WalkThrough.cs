using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Physics;

public static partial class WalkThrough
{
    public const string SourceMeta = "oc_collision";
    public const string RenderNone = "render-none";
    public const string RenderUnread = "render-unread";
    public const string WalkMeta = "oc_walk_through";
    public const string BodyName = "Collision";
    public const string FormKeyMeta = "fo4_form_key";

    public const string V1 = "V1";
    public const string D1 = "D1";
    public const string Later = "1b";
    public const string Building = "B";
    public const string Unread = "U";
    public const string Unplaced = "N";
    public const string Marker = "X";
    public const string Unknown = "UNKNOWN";

    public const double ThinMetres = 0.15;
    public const double SmallMetres = 1.0;
    public const double FloorAreaM2 = 4;
    public const double FloorHeightMetres = 0.25;
    public const double WallAreaM2 = 3;
    public const int SiblingCount = 3;
    public const double SiblingHavokShare = 0.8;

    public static readonly string[] VetoTokens =
        ["wall", "floor", "stair", "bridge", "pier", "dock", "roof", "ramp", "walkway", "platform", "deck", "road", "curb", "ledge", "beam", "column", "scaffold"];

    public static readonly string[] LaterWalks =
        ["setdressing/barnacle01", "setdressing/barnacle02", "setdressing/deadfish/fishdead01", "setdressing/deadfish/fishdead02",
         "setdressing/deadfish/fishdead03", "dlc03/setdressing/fishracks/fishdead01_dlc03", "dlc03/setdressing/fishracks/fishdead02_dlc03",
         "dlc03/setdressing/fishracks/fishdead03_dlc03", "landscape/water/marshscuml01", "landscape/water/marshscumm01",
         "landscape/water/marshscums01"];

    private const string MeshesSegment = "/meshes/";
    private static readonly string[] UnplacedFolders = ["lod/", "actors/", "cameras/", "sky/", "interface/", "loadscreenart/"];
    private static readonly string[] LaterFolders =
        ["landscape/plants/", "landscape/grass/", "landscape/grassmounds/", "landscape/forest/", "landscape/trees/", "landscape/water/",
         "landscape/glowingseamuckpools/", "setdressing/lightfixtures/", "setdressing/cluttergeneric/"];
    private static readonly string[] LaterNames = ["deadfish", "fishdead", "marshscum", "waterdebris", "driftwood", "branch", "leafpile", "moss", "decal", "stain"];
    private static readonly string[] BuildingFolders =
        ["architecture/", "interiors/", "landscape/roads/", "landscape/sidewalks/", "landscape/retainingwall/", "landscape/pier/",
         "landscape/bridges/", "landscape/rocks/", "landscape/riverbeds/", "landscape/cliffs/", "setdressing/building/",
         "setdressing/junkwalls/", "setdressing/fencesgrates/", "setdressing/scaffold/", "setdressing/skybridge/"];
    private static readonly string[] MarkerFolders = ["markers/", "effects/"];

    public readonly record struct Measures(double MinExtent, double MaxExtent, double Height, double UpArea, double WallCluster, int Siblings, int HavokSiblings);

    public static string? ModelKey(string? sceneFilePath)
    {
        if (string.IsNullOrEmpty(sceneFilePath)) return null;
        var path = sceneFilePath.Replace('\\', '/').ToLowerInvariant();
        int meshes = path.LastIndexOf(MeshesSegment, StringComparison.Ordinal);
        var suffix = SceneSuffix().Match(path);
        if (meshes < 0 || !suffix.Success || suffix.Index <= meshes + MeshesSegment.Length) return null;
        return path[(meshes + MeshesSegment.Length)..suffix.Index];
    }

    public static bool Decide(string? stamp, bool hasCollisionBody, string? key, string? formKey, string? parentFormKey, List list) =>
        stamp == RenderNone && hasCollisionBody && key != null && list.Models.Contains(key)
        && !list.Keeps(formKey) && !(!string.IsNullOrEmpty(parentFormKey) && list.Keeps($"{parentFormKey}|{key}"));

    public static string Kind(string key, bool unread = false)
    {
        var path = DlcFolder().Replace(key, "");
        bool dlc = path.Length != key.Length;
        var folder = path[..(path.LastIndexOf('/') + 1)];
        var name = path[folder.Length..];
        if (Starts(path, UnplacedFolders)) return Unplaced;
        if ((Starts(folder, "landscape/plants/") || dlc && Starts(folder, "landscape/")) && Has(name, "seaweed", "kelp", "vine")) return V1;
        if (Starts(folder, "setdressing/posters/") || Starts(folder, "setdressing/signage/") && name.Contains("poster")
            || Starts(name, "paperdebris", "officepaperdebris")) return D1;
        if (Starts(folder, LaterFolders) || Starts(path, "setdressing/barnacle") || Has(name, LaterNames)) return Later;
        if (Starts(folder, MarkerFolders) || Starts(folder, "critters/") && name.Contains("marker")) return Marker;
        if (Starts(folder, BuildingFolders) || TokenTrips(key)) return Building;
        return unread ? Unread : Unknown;
    }

    public static bool Walkable(string kind, string key) => kind is V1 or D1 || (kind == Later && Array.IndexOf(LaterWalks, key) >= 0);

    public static string[] Trips(string kind, string key, Measures m)
    {
        var tripped = new List<string>(5);
        if (TokenTrips(key)) tripped.Add("token");
        if (kind == D1 && SizeTrips(m.MinExtent, m.MaxExtent)) tripped.Add("size");
        if (kind == V1 && WallTrips(m.WallCluster)) tripped.Add("wall");
        if (FloorTrips(m.UpArea, m.Height)) tripped.Add("floor");
        if (SiblingTrips(m.Siblings, m.HavokSiblings)) tripped.Add("sibling");
        return tripped.Count == 0 ? Array.Empty<string>() : tripped.ToArray();
    }

    public static bool TokenTrips(string key) => Has(key.AsSpan(key.LastIndexOf('/') + 1), VetoTokens);

    public static bool SizeTrips(double minExtent, double maxExtent) => minExtent > ThinMetres && maxExtent > SmallMetres;

    public static bool FloorTrips(double upArea, double height) => upArea >= FloorAreaM2 && height >= FloorHeightMetres;

    public static bool WallTrips(double wallCluster) => wallCluster >= WallAreaM2;

    public static bool SiblingTrips(int siblings, int havokSiblings) => siblings >= SiblingCount && havokSiblings >= SiblingHavokShare * siblings;

    private static bool Starts(string text, params string[] prefixes)
    {
        for (int i = 0; i < prefixes.Length; i++)
            if (text.StartsWith(prefixes[i], StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool Has(ReadOnlySpan<char> text, params string[] tokens)
    {
        for (int i = 0; i < tokens.Length; i++)
            if (text.IndexOf(tokens[i].AsSpan(), StringComparison.Ordinal) >= 0) return true;
        return false;
    }

    public sealed class List
    {
        public List(IEnumerable<string> models, IEnumerable<string> keepRefs)
        {
            Models = new HashSet<string>(models, StringComparer.OrdinalIgnoreCase);
            KeepRefs = new HashSet<string>(keepRefs, StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlySet<string> Models { get; }
        public IReadOnlySet<string> KeepRefs { get; }
        public bool IsEmpty => Models.Count == 0;

        public bool Keeps(string? reference) => !string.IsNullOrEmpty(reference) && KeepRefs.Contains(reference);

        public static List Parse(string? models, string? keepRefs) => new(FirstColumn(models), FirstColumn(keepRefs));

        public static IEnumerable<string> FirstColumn(string? tsv)
        {
            if (string.IsNullOrEmpty(tsv)) yield break;
            int start = 0;
            while (start <= tsv.Length)
            {
                int nl = tsv.IndexOf('\n', start);
                int end = nl < 0 ? tsv.Length : nl;
                ReadOnlySpan<char> line = tsv.AsSpan(start, end - start);
                int tab = line.IndexOf('\t');
                ReadOnlySpan<char> cell = (tab < 0 ? line : line[..tab]).Trim();
                if (cell.Length > 0 && cell[0] != '#') yield return cell.ToString();
                if (nl < 0) break;
                start = nl + 1;
            }
        }
    }

    public static List LoadShippedList() =>
        List.Parse(ReadShippedResource("walk_through_models.tsv"), ReadShippedResource("walk_through_keep_refs.tsv"));

    public static string ReadShippedResource(string resource)
    {
        var assembly = typeof(WalkThrough).Assembly;
        string suffix = "." + resource;
        string? name = null;
        foreach (var candidate in assembly.GetManifestResourceNames())
        {
            if (candidate.EndsWith(suffix, StringComparison.Ordinal)) { name = candidate; break; }
        }
        if (name == null) return "";
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"(\.swap-[0-9a-f]{12})?\.scn$")]
    private static partial Regex SceneSuffix();

    [GeneratedRegex(@"^dlc\d+/")]
    private static partial Regex DlcFolder();
}

public static class HavokLayers
{
    public const uint NonCollidable = 15;

    public const string NonCollidableName = "L_NONCOLLIDABLE";

    public const string DataDefinedName = "L_NAVCUT";

    public static readonly IReadOnlySet<uint> VanillaCollidesWithNothing = new HashSet<uint>
    {
        12, 16, 18, 19, 21, 22, 23, 24, 25, 34, 36, 37, 42, 44, 45, 47, 48, 49, 51, 52, 54,
    };

    public static readonly IReadOnlySet<string> CollidesWithNothingNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "L_TRIGGER", "L_CLOUDTRAP", "L_PORTAL", "L_DEBRIS_SMALL", "L_ACOUSTIC_SPACE", "L_ACTORZONE", "L_PROJECTILEZONE",
        "L_GASTRAP", "L_SHELLCASING", "L_AVOIDBOX", "L_CAMERASPHERE", "L_DOORDETECTION", "L_PATHINGPICK", "L_FXCOLLIDER",
        "L_SPELLEXPLOSION", "L_DEADACTORZONE", "L_TRIGGER_FALLINGTRAP", "L_NAVCUT", "L_SPELLTRIGGER",
        "L_LIVING_AND_DEAD_ACTORS", "L_TRAP_TRIGGER",
    };

    public static readonly IReadOnlyDictionary<string, int> GodotLayerByName = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["L_WATER"] = PhysicsLayers.Water,
        ["L_CLUTTER"] = PhysicsLayers.Clutter,
        ["L_CLUTTER_LARGE"] = PhysicsLayers.Clutter,
        ["L_CLUTTER_NOCUT"] = PhysicsLayers.Clutter,
        ["L_DEBRIS_LARGE"] = PhysicsLayers.Debris,
        ["L_PROJECTILE"] = PhysicsLayers.Projectile,
        ["L_CONEPROJECTILE"] = PhysicsLayers.Projectile,
        ["L_DETECTION"] = PhysicsLayers.WalkThrough,
        [NonCollidableName] = PhysicsLayers.PickOnly,
        ["L_BIPED"] = PhysicsLayers.CombatActor,
        ["L_DEADBIP"] = PhysicsLayers.CombatActor,
        ["L_CRITTER"] = PhysicsLayers.CombatActor,
    };

    public static readonly IReadOnlyDictionary<uint, int> VanillaGodotLayers = new Dictionary<uint, int>
    {
        [4] = PhysicsLayers.Clutter,
        [6] = PhysicsLayers.Projectile,
        [8] = PhysicsLayers.CombatActor,
        [11] = PhysicsLayers.Water,
        [NonCollidable] = PhysicsLayers.PickOnly,
        [20] = PhysicsLayers.Debris,
        [29] = PhysicsLayers.Clutter,
        [32] = PhysicsLayers.CombatActor,
        [38] = PhysicsLayers.Projectile,
        [50] = PhysicsLayers.CombatActor,
        [53] = PhysicsLayers.WalkThrough,
        [55] = PhysicsLayers.Clutter,
    };

    public static IReadOnlySet<uint> CollidesWithNothingLayers => VanillaCollidesWithNothing;

    public static bool CollidesWithNothing(uint layer) => CollidesWithNothingLayers.Contains(layer);

    public static bool PickOnly(uint layer) => layer == NonCollidable;
}

public sealed record HavokLayerSet(IReadOnlySet<uint> CollidesWithNothing, uint NonCollidable,
    IReadOnlyDictionary<uint, int>? GodotLayerMap = null)
{
    public static readonly HavokLayerSet Vanilla = new(HavokLayers.VanillaCollidesWithNothing, HavokLayers.NonCollidable,
        HavokLayers.VanillaGodotLayers);

    public bool CollidesWithNothingLayer(uint layer) => CollidesWithNothing.Contains(layer);

    public bool PickOnlyLayer(uint layer) => layer == NonCollidable;

    public int GodotLayer(uint layer)
    {
        if (GodotLayerMap != null && GodotLayerMap.TryGetValue(layer, out int mapped)) return mapped;
        return layer == NonCollidable ? PhysicsLayers.PickOnly : PhysicsLayers.Default;
    }

    public uint GodotCollisionLayerMask(IEnumerable<uint> havokLayers)
    {
        uint mask = 0;
        foreach (var layer in havokLayers)
        {
            if (CollidesWithNothingLayer(layer)) continue;
            mask |= PhysicsLayers.Bit(GodotLayer(layer));
        }
        return mask;
    }

    public static HavokLayerSet FromNames(int layerCount, Func<uint, string?> layerName, Func<uint, IReadOnlyCollection<uint>>? collidesWith = null)
    {
        var nothing = new HashSet<uint>();
        var emptyList = new HashSet<uint>();
        var listed = new HashSet<uint>();
        var godotMap = new Dictionary<uint, int>();
        uint? nonCollidable = null;
        bool vanillaNamed = false;
        bool bucketNamed = false;
        for (uint layer = 0; layer < layerCount; layer++)
        {
            var name = layerName(layer);
            if (name == null) continue;
            bool dataDefined = collidesWith != null && name == HavokLayers.DataDefinedName;
            if (HavokLayers.CollidesWithNothingNames.Contains(name))
            {
                vanillaNamed = true;
                if (!dataDefined) nothing.Add(layer);
            }
            else if (name == HavokLayers.NonCollidableName)
            {
                vanillaNamed = true;
                nonCollidable = layer;
            }
            if (HavokLayers.GodotLayerByName.TryGetValue(name, out int godotLayer))
            {
                bucketNamed = true;
                godotMap[layer] = godotLayer;
            }
            if (collidesWith == null) continue;
            var list = collidesWith(layer);
            listed.UnionWith(list);
            if (name != HavokLayers.NonCollidableName && list.Count == 0) emptyList.Add(layer);
        }
        if (!vanillaNamed)
        {
            return bucketNamed
                ? new HavokLayerSet(HavokLayers.VanillaCollidesWithNothing, HavokLayers.NonCollidable, godotMap)
                : Vanilla;
        }
        foreach (var layer in emptyList)
            if (!listed.Contains(layer)) nothing.Add(layer);
        return new HavokLayerSet(nothing, nonCollidable ?? HavokLayers.NonCollidable, godotMap);
    }
}

public static class PhysicsLayers
{
    public const int Default = 1;
    public const int OpenDoor = 2;
    public const int TerrainDetail = 3;
    public const int Water = 4;
    public const int Clutter = 5;
    public const int Debris = 6;
    public const int Projectile = 7;
    public const int WalkThrough = 9;
    public const int PickOnly = 10;
    public const int CombatActor = 11;
    public const int TriggerActor = 12;

    public static readonly uint PlayerMask = Bit(Default) | Bit(TerrainDetail);
    public static readonly uint TriggerActorMask = Bit(TriggerActor);
    public static readonly uint ReachMask = uint.MaxValue & ~Bit(WalkThrough);
    public static readonly uint ReachPastDoorsMask = ReachMask & ~Bit(OpenDoor);
    public static readonly uint FlightMask = ReachPastDoorsMask & ~Bit(PickOnly) & ~Bit(CombatActor) & ~TriggerActorMask;

    public static uint Bit(int layer) =>
        layer is >= 1 and <= 32 ? 1u << (layer - 1) : throw new ArgumentOutOfRangeException(nameof(layer), layer, "physics layers are 1 to 32");
}

public enum PickRule { None, Activatable, Harvestable }

public static class PickRules
{
    public const string Flora = "FLOR";

    public static readonly IReadOnlySet<string> ActivatableRecords = new HashSet<string>(ItemRecordTypes.Core)
    {
        "ACTI", "CONT", "DOOR", Flora, "FURN", "TACT", "TERM",
    };

    public static PickRule Of(IReadOnlyCollection<string>? recordTypes)
    {
        if (recordTypes is null || recordTypes.Count == 0) return PickRule.None;
        bool activatable = false;
        foreach (var type in recordTypes)
        {
            if (type == Flora) return PickRule.Harvestable;
            if (ActivatableRecords.Contains(type)) activatable = true;
        }
        return activatable ? PickRule.Activatable : PickRule.None;
    }
}

public static class BehindOpenDoorRule
{
    private static readonly HashSet<string> Groups = new(StringComparer.Ordinal)
    {
        "containers", "actors", "terminals", "furniture", "activators", "movable",
    };

    public static bool Wins(IEnumerable<string> groups, string? baseType)
    {
        foreach (var g in groups)
            if (Groups.Contains(g)) return true;
        return baseType != null && ItemRecordTypes.PickupBaseTypes.Contains(baseType);
    }
}

public sealed class ModelRecords
{
    private readonly Dictionary<string, HashSet<string>> _types = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string model, string signature)
    {
        if (!_types.TryGetValue(model, out var types)) _types[model] = types = new HashSet<string>();
        types.Add(signature);
    }

    public PickRule PickRuleOf(string model) => PickRules.Of(_types.GetValueOrDefault(model));
}
