using System.Globalization;
using System.Text;
using OpenCommonwealth.Services.Materials.OpenPbr;
using OpenCommonwealth.Services.Visibility;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class RoomLeakPrep
{
    public const string VersionMeta = "oc_room_leaks_version";
    public const string LeaksMeta = "oc_room_leaks";
    public const int CacheFormatVersion = 1;

    public const int CullModeBack = 0;
    public const int CullModeFront = 1;
    public const int CullModeDisabled = 2;

    public static readonly string[] MovableMetadataKeys =
    [
        "fo4_enable_parent",
        "fo4_initially_disabled",
        "fo4_scripts",
    ];

    public static bool IsValidLeakRow(int[] row, int roomCount, int selfRoom)
    {
        ArgumentNullException.ThrowIfNull(row);
        for (int i = 0; i < row.Length; i++)
        {
            int target = row[i];
            if (target < 0 || target >= roomCount || target == selfRoom)
                return false;
        }
        return true;
    }

    public static bool HasMovableMetadata(Func<string, bool> hasMeta)
    {
        ArgumentNullException.ThrowIfNull(hasMeta);
        for (int i = 0; i < MovableMetadataKeys.Length; i++)
        {
            if (hasMeta(MovableMetadataKeys[i]))
                return true;
        }
        return false;
    }

    public static (bool Front, bool Back) ClassifyCullModeSides(int cullMode) => cullMode switch
    {
        CullModeDisabled => (true, true),
        CullModeFront => (false, true),
        _ => (true, false),
    };

    public static (bool Front, bool Back) ClassifyShaderSides(string shaderPath, string shaderCode)
    {
        string path = shaderPath ?? "";
        if (OpenPbrShaderVariant.TryParse(path, out _, out bool doubleSided, out _))
            return doubleSided ? (true, true) : (true, false);
        string code = shaderCode ?? "";
        if (code.Contains("cull_front", StringComparison.Ordinal))
            return (false, true);
        if (code.Contains("cull_disabled", StringComparison.Ordinal)
            || path.Contains("double_sided", StringComparison.OrdinalIgnoreCase))
            return (true, true);
        return (true, false);
    }

    public static string InsertLeakMetadata(string scene, int[][] leaks, string formatMetadata = CompiledCellFormat.FormatMetadata)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(leaks);
        var lines = scene.Split('\n').ToList();
        lines.RemoveAll(l => l.StartsWith($"metadata/{LeaksMeta}", StringComparison.Ordinal));
        int root = lines.FindIndex(l =>
            l.StartsWith("[node ", StringComparison.Ordinal)
            && !l.Contains(" parent=\"", StringComparison.Ordinal));
        string format = $"metadata/{formatMetadata} = ";
        int at = root < 0 ? -1 : lines.FindIndex(root + 1, l => l.StartsWith(format, StringComparison.Ordinal) || l.StartsWith('['));
        if (at < 0 || !lines[at].StartsWith(format, StringComparison.Ordinal))
            throw new InvalidOperationException($"the scene root has no {formatMetadata} line");
        lines.Insert(at + 1, $"metadata/{LeaksMeta} = {FormatLeaksArray(leaks)}");
        lines.Insert(at + 1, $"metadata/{VersionMeta} = {CacheFormatVersion}");
        return string.Join('\n', lines);
    }

    public static string FormatLeaksArray(int[][] leaks)
    {
        ArgumentNullException.ThrowIfNull(leaks);
        var value = new StringBuilder("[");
        for (int r = 0; r < leaks.Length; r++)
        {
            if (r > 0) value.Append(", ");
            value.Append("PackedInt32Array(");
            for (int i = 0; i < leaks[r].Length; i++)
            {
                if (i > 0) value.Append(", ");
                value.Append(leaks[r][i].ToString(CultureInfo.InvariantCulture));
            }
            value.Append(')');
        }
        value.Append(']');
        return value.ToString();
    }

    public static string FormatBakeSummary(LeakResult result, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(result);
        int sampleSum = 0;
        for (int i = 0; i < result.Samples.Length; i++)
            sampleSum += result.Samples[i];
        return string.Create(CultureInfo.InvariantCulture,
            $"seen-from bake: {result.Leaks.Length} rooms, {sampleSum} of {result.Candidates} sample points inside, " +
            $"{result.Rays} rays over {result.Triangles} triangles, {result.Pairs} room pairs, " +
            $"{result.EmptyRooms} rooms without samples (they see every room), {elapsedSeconds:F1} s; " +
            $"{VersionMeta} {CacheFormatVersion}");
    }
}
