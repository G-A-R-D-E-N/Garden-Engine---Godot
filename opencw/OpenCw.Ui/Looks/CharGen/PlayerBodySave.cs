using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Looks;

public static class PlayerBodySave
{
    public const string SectionName = "player.body.json";
    public const string AppearanceSectionName = "player.appearance.json";
    private const int BodyVersion = 1;
    private const int AppearanceVersion = 2;

    public static IReadOnlyDictionary<string, byte[]> Sections(string? sex)
    {
        if (!Known(sex)) return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = BodyVersion, ["sex"] = sex };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static IReadOnlyDictionary<string, byte[]> AppearanceSections(CharGenAppearanceState? state)
    {
        if (state is null || !Known(state.Sex)) return new Dictionary<string, byte[]>();
        var weights = BodyTriangleMath.Normalize(state.BodyWeights.Thin, state.BodyWeights.Muscular, state.BodyWeights.Large);
        var morphsObj = new JsonObject();
        foreach (var pair in state.FaceMorphs)
        {
            var clamped = pair.Value.Clamped(limit: FaceMorphLimits.ExtendedAxis);
            var entry = new JsonObject
            {
                ["type"] = clamped.TypeIndex,
                ["position"] = clamped.Position,
                ["scale"] = clamped.Scale,
                ["angle"] = clamped.Angle,
            };
            if (clamped.Asymmetry != 0f) entry["asymmetry"] = clamped.Asymmetry;
            if (clamped.Shape is not null) entry["shape"] = clamped.Shape;
            morphsObj[pair.Key.ToString()] = entry;
        }
        var extrasArr = new JsonArray();
        foreach (var layer in state.Extras)
        {
            extrasArr.Add(new JsonObject
            {
                ["id"] = layer.Id,
                ["category"] = layer.Category.ToString(),
                ["color"] = layer.ColorFormKey,
                ["opacity"] = float.IsFinite(layer.Opacity) ? Math.Clamp(layer.Opacity, 0f, 1f) : 0f,
            });
        }
        var root = new JsonObject
        {
            ["version"] = AppearanceVersion,
            ["sex"] = state.Sex,
            ["playerName"] = state.PlayerName,
            ["presetId"] = state.PresetId,
            ["hairFormKey"] = state.HairFormKey,
            ["eyebrowFormKey"] = state.EyebrowFormKey,
            ["facialHairFormKey"] = string.Equals(state.Sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) ? null : state.FacialHairFormKey,
            ["eyeFormKey"] = state.EyeFormKey,
            ["hairColorFormKey"] = state.HairColorFormKey,
            ["bodyWeights"] = new JsonObject
            {
                ["thin"] = weights.Thin,
                ["muscular"] = weights.Muscular,
                ["large"] = weights.Large,
            },
            ["faceMorphs"] = morphsObj,
            ["extras"] = extrasArr,
            ["eyePresetId"] = state.EyePresetId,
            ["eyeFormKey"] = state.EyeFormKey,
            ["facialHairColorFormKey"] = string.Equals(state.Sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) ? null : state.FacialHairColorFormKey,
            ["skinToneFormKey"] = state.SkinToneFormKey,
            ["hairCleared"] = state.HairCleared,
            ["eyebrowsCleared"] = state.EyebrowsCleared,
            ["facialHairCleared"] = !string.Equals(state.Sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) && state.FacialHairCleared,
            ["eyesCleared"] = state.EyesCleared,
        };
        return new Dictionary<string, byte[]> { [AppearanceSectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static string? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player body is not an object");
            if (root["version"]?.GetValue<int>() != BodyVersion) throw new FormatException("player body has an unknown version");
            var sex = root["sex"]?.GetValue<string>() ?? throw new FormatException("player body sex is missing");
            if (!Known(sex)) throw new FormatException("player body sex is unknown");
            return sex;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("player body is malformed", ex);
        }
    }

    public static CharGenAppearanceState? ReadAppearance(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(AppearanceSectionName, out var payload)) return null;
        try
        {
            var root = ParseAppearanceRoot(payload);
            var sex = ReadSex(root);
            return new CharGenAppearanceState(
                sex,
                ReadPlayerName(root),
                ReadPresetId(root),
                ReadString(root, "hairFormKey"),
                ReadString(root, "eyebrowFormKey"),
                ReadFacialHair(root, sex),
                ReadString(root, "hairColorFormKey"),
                ReadBodyWeights(root),
                ReadFaceMorphs(root),
                ReadExtras(root),
                ReadString(root, "eyePresetId"),
                ReadString(root, "skinToneFormKey"),
                ReadBool(root, "hairCleared"),
                ReadBool(root, "eyebrowsCleared"),
                !string.Equals(sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) && ReadBool(root, "facialHairCleared"),
                ReadString(root, "eyeFormKey"),
                ReadBool(root, "eyesCleared"),
                string.Equals(sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) ? null : ReadString(root, "facialHairColorFormKey"));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("player appearance is malformed", ex);
        }
    }

    private static JsonObject ParseAppearanceRoot(byte[] payload)
    {
        var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player appearance is not an object");
        var version = root["version"]?.GetValue<int>();
        if (version is null or < 1 or > AppearanceVersion) throw new FormatException("player appearance has an unknown version");
        return root;
    }

    private static string ReadSex(JsonObject root)
    {
        var sex = root["sex"]?.GetValue<string>() ?? throw new FormatException("player appearance sex is missing");
        if (!Known(sex)) throw new FormatException("player appearance sex is unknown");
        return sex;
    }

    private static string ReadPlayerName(JsonObject root)
    {
        var name = ReadString(root, "playerName");
        return string.IsNullOrWhiteSpace(name) ? string.Empty : name;
    }

    private static string ReadPresetId(JsonObject root) => ReadString(root, "presetId") ?? CharGenDefaults.DefaultPresetId;

    private static string? ReadFacialHair(JsonObject root, string sex) =>
        string.Equals(sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) ? null : ReadString(root, "facialHairFormKey");

    private static BodyWeights ReadBodyWeights(JsonObject root)
    {
        if (root["bodyWeights"] is not JsonObject bw) return BodyWeights.Balanced;
        return BodyTriangleMath.Normalize(
            bw["thin"]?.GetValue<float>() ?? 0f,
            bw["muscular"]?.GetValue<float>() ?? 0f,
            bw["large"]?.GetValue<float>() ?? 0f);
    }

    private static Dictionary<FaceMorphRegion, FaceMorphRegionState> ReadFaceMorphs(JsonObject root)
    {
        var morphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState>();
        if (root["faceMorphs"] is not JsonObject fm) return morphs;
        foreach (var pair in fm)
        {
            if (!Enum.TryParse<FaceMorphRegion>(pair.Key, ignoreCase: true, out var region) || pair.Value is not JsonObject entry)
                continue;
            morphs[region] = new FaceMorphRegionState(
                region,
                entry["type"]?.GetValue<int>() ?? 0,
                entry["position"]?.GetValue<float>() ?? 0f,
                entry["scale"]?.GetValue<float>() ?? 0f,
                entry["angle"]?.GetValue<float>() ?? 0f)
            {
                Asymmetry = entry["asymmetry"]?.GetValue<float>() ?? 0f,
                Shape = ReadString(entry, "shape"),
            }.Clamped(limit: FaceMorphLimits.ExtendedAxis);
        }
        return morphs;
    }

    private static List<CharGenExtraLayer> ReadExtras(JsonObject root)
    {
        var extras = new List<CharGenExtraLayer>();
        if (root["extras"] is not JsonArray exArr) return extras;
        foreach (var item in exArr)
        {
            if (item is not JsonObject obj) continue;
            if (TryReadExtra(obj) is { } layer) extras.Add(layer);
        }
        return extras;
    }

    private static CharGenExtraLayer? TryReadExtra(JsonObject obj)
    {
        var id = obj["id"]?.GetValue<string>();
        var catText = obj["category"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(id) || !Enum.TryParse<CharGenExtraCategory>(catText, ignoreCase: true, out var category))
            return null;
        var color = obj["color"]?.GetValue<string>() ?? string.Empty;
        var opacity = Math.Clamp(obj["opacity"]?.GetValue<float>() ?? 0f, 0f, 1f);
        return opacity > 0f ? new CharGenExtraLayer(id, category, color, opacity) : null;
    }

    private static string? ReadString(JsonObject root, string field) => root[field]?.GetValue<string>();

    private static bool ReadBool(JsonObject root, string field) => root[field]?.GetValue<bool>() ?? false;

    private static bool Known(string? sex) => sex is PlayerBodyLooks.Male or PlayerBodyLooks.Female;
}
