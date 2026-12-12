using Newtonsoft.Json.Linq;

namespace OpenCommonwealth.Services;

public static class ManifestCellStamp
{
    public const string Field = "compileStamp";
    public const string PluginsField = "pluginsFingerprint";

    private static readonly string[] CarriedFields = { "standIns", "compilerVersion", "hlodSourceHash", "terrainMaterials", PluginsField };

    public static void Apply(JObject entry, bool hasScene, JObject? fresh, JObject? previous)
    {
        if (!hasScene) return;
        if ((fresh ?? previous) is { } source)
            foreach (var field in CarriedFields)
                if (source[field] is { } value) entry[field] = value.DeepClone();
        Write(entry, Field, fresh != null, (string?)fresh?[Field], previous);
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
