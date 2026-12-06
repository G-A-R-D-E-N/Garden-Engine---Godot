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
    private const int Version = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(string? sex)
    {
        if (!Known(sex)) return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = Version, ["sex"] = sex };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static IReadOnlyDictionary<string, byte[]> AppearanceSections(CharGenAppearanceState? state)
    {
        if (state is null || !Known(state.Sex)) return new Dictionary<string, byte[]>();
        var weights = BodyTriangleMath.Normalize(state.BodyWeights.Thin, state.BodyWeights.Muscular, state.BodyWeights.Large);
        var morphsObj = new JsonObject();
        foreach (var pair in state.FaceMorphs)
        {
            var clamped = pair.Value.Clamped();
            morphsObj[pair.Key.ToString()] = new JsonObject
            {
                ["type"] = clamped.TypeIndex,
                ["position"] = clamped.Position,
                ["scale"] = clamped.Scale,
                ["angle"] = clamped.Angle,
            };
        }
        var extrasArr = new JsonArray();
        foreach (var layer in state.Extras)
        {
            extrasArr.Add(new JsonObject
            {
                ["id"] = layer.Id,
                ["category"] = layer.Category.ToString(),
                ["color"] = layer.ColorFormKey,
                ["opacity"] = Math.Clamp(layer.Opacity, 0f, 1f),
            });
        }
        var root = new JsonObject
        {
            ["version"] = Version,
            ["sex"] = state.Sex,
            ["playerName"] = state.PlayerName,
            ["presetId"] = state.PresetId,
            ["hairFormKey"] = state.HairFormKey,
            ["eyebrowFormKey"] = state.EyebrowFormKey,
            ["facialHairFormKey"] = string.Equals(state.Sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) ? null : state.FacialHairFormKey,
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
        };
        return new Dictionary<string, byte[]> { [AppearanceSectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static string? Read(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) return null;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player body is not an object");
            if (root["version"]?.GetValue<int>() != Version) throw new FormatException("player body has an unknown version");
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
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("player appearance is not an object");
            if (root["version"]?.GetValue<int>() != Version) throw new FormatException("player appearance has an unknown version");
            var sex = root["sex"]?.GetValue<string>() ?? throw new FormatException("player appearance sex is missing");
            if (!Known(sex)) throw new FormatException("player appearance sex is unknown");
            var playerName = root["playerName"]?.GetValue<string>() ?? CharGenDefaults.DefaultNameFor(sex);
            var presetId = root["presetId"]?.GetValue<string>() ?? CharGenDefaults.DefaultPresetId;
            var hair = root["hairFormKey"]?.GetValue<string>();
            var eyebrows = root["eyebrowFormKey"]?.GetValue<string>();
            var facialHair = string.Equals(sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase)
                ? null
                : root["facialHairFormKey"]?.GetValue<string>();
            var hairColor = root["hairColorFormKey"]?.GetValue<string>();

            var weights = BodyWeights.Balanced;
            if (root["bodyWeights"] is JsonObject bw)
            {
                weights = BodyTriangleMath.Normalize(
                    bw["thin"]?.GetValue<float>() ?? 0f,
                    bw["muscular"]?.GetValue<float>() ?? 0f,
                    bw["large"]?.GetValue<float>() ?? 0f);
            }

            var morphs = new Dictionary<FaceMorphRegion, FaceMorphRegionState>();
            if (root["faceMorphs"] is JsonObject fm)
            {
                foreach (var pair in fm)
                {
                    if (!Enum.TryParse<FaceMorphRegion>(pair.Key, ignoreCase: true, out var region) || pair.Value is not JsonObject entry)
                        continue;
                    morphs[region] = new FaceMorphRegionState(
                        region,
                        entry["type"]?.GetValue<int>() ?? 0,
                        entry["position"]?.GetValue<float>() ?? 0f,
                        entry["scale"]?.GetValue<float>() ?? 0f,
                        entry["angle"]?.GetValue<float>() ?? 0f).Clamped();
                }
            }

            var extras = new List<CharGenExtraLayer>();
            if (root["extras"] is JsonArray exArr)
            {
                foreach (var item in exArr)
                {
                    if (item is not JsonObject obj) continue;
                    var id = obj["id"]?.GetValue<string>();
                    var catText = obj["category"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(id) || !Enum.TryParse<CharGenExtraCategory>(catText, ignoreCase: true, out var category))
                        continue;
                    var color = obj["color"]?.GetValue<string>() ?? string.Empty;
                    var opacity = Math.Clamp(obj["opacity"]?.GetValue<float>() ?? 0f, 0f, 1f);
                    if (opacity > 0f)
                        extras.Add(new CharGenExtraLayer(id, category, color, opacity));
                }
            }

            return new CharGenAppearanceState(
                sex,
                playerName,
                presetId,
                hair,
                eyebrows,
                facialHair,
                hairColor,
                weights,
                morphs,
                extras,
                root["eyePresetId"]?.GetValue<string>());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException("player appearance is malformed", ex);
        }
    }

    private static bool Known(string? sex) => sex is PlayerBodyLooks.Male or PlayerBodyLooks.Female;
}
