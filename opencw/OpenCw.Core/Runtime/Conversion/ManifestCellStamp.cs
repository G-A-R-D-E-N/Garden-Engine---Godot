using Newtonsoft.Json.Linq;

namespace OpenCommonwealth.Services;

public static class ManifestCellStamp
{
    public const int LegacyFormatVersion = 1;
    public const int CurrentFormatVersion = 2;
    public const string VersionField = "manifestVersion";
    public const string Field = "compileStamp";
    public const string PluginsField = "pluginsFingerprint";
    public const string CellPluginsField = "cellPluginsFingerprint";

    private static readonly string[] CarriedFields = { "standIns", "compilerVersion", "hlodSourceHash", "terrainMaterials", PluginsField, CellPluginsField };

    public static void Apply(JObject entry, bool hasScene, JObject? fresh, JObject? previous)
    {
        if (!hasScene) return;
        if ((fresh ?? previous) is { } source)
            foreach (var field in CarriedFields)
                if (source[field] is { } value) entry[field] = value.DeepClone();
        var legacyPerCell = fresh == null && DemoteLegacyPerCell(entry, previous);
        Write(entry, Field, fresh != null, (string?)fresh?[Field], legacyPerCell ? null : previous);
    }

    private static bool DemoteLegacyPerCell(JObject entry, JObject? previous)
    {
        if (previous?[PluginsField] is not JValue { Type: JTokenType.String, Value: string plugins }
            || !CellPluginStamp.IsPerCell(plugins))
            return false;
        entry.Remove(PluginsField);
        if (entry[CellPluginsField] is null or JValue { Type: JTokenType.Null } && CellPluginStamp.IsValidPerCell(plugins))
            entry[CellPluginsField] = plugins;
        return true;
    }

    public static void Write(JObject entry, string field, bool compiledNow, string? stamp, JObject? previous)
    {
        if (compiledNow)
        {
            if (stamp != null) entry[field] = stamp;
            else entry.Remove(field);
        }
        else if (previous?[field] is { } old) entry[field] = old.DeepClone();
    }
}
