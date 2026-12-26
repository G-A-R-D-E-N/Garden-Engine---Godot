using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Character;

public enum GameSettingValueKind
{
    Float,
    Int,
    String,
}

public readonly record struct GameSettingValue
{
    public GameSettingValueKind Kind { get; }
    public float FloatValue { get; }
    public int IntValue { get; }
    public string StringValue { get; }

    private GameSettingValue(GameSettingValueKind kind, float floatValue, int intValue, string stringValue)
    {
        Kind = kind;
        FloatValue = floatValue;
        IntValue = intValue;
        StringValue = stringValue;
    }

    public static GameSettingValue FromFloat(float value) => new(GameSettingValueKind.Float, value, 0, string.Empty);

    public static GameSettingValue FromInt(int value) => new(GameSettingValueKind.Int, 0f, value, string.Empty);

    public static GameSettingValue FromString(string value) => new(GameSettingValueKind.String, 0f, 0, value ?? string.Empty);
}

public sealed class GameSettingOverrides
{
    public const string SectionName = "gmst.json";
    public const int SectionVersion = 1;

    private readonly Dictionary<string, GameSettingValue> _values = new(StringComparer.OrdinalIgnoreCase);

    public static GameSettingOverrides Current { get; } = new();

    public bool IsEmpty => _values.Count == 0;

    public IReadOnlyDictionary<string, GameSettingValue> Overrides => _values;

    public static string Normalise(string? name) => name?.Trim() ?? string.Empty;

    public bool Set(string name, GameSettingValue value)
    {
        var key = Normalise(name);
        if (key.Length == 0) return false;
        if (value.Kind == GameSettingValueKind.Float && !float.IsFinite(value.FloatValue)) return false;
        _values[key] = value;
        return true;
    }

    public bool Set(string name, float value) => Set(name, GameSettingValue.FromFloat(value));

    public bool Set(string name, int value) => Set(name, GameSettingValue.FromInt(value));

    public bool Set(string name, string value)
    {
        if (value is null) return false;
        return Set(name, GameSettingValue.FromString(value));
    }

    public GameSettingValue? Get(string name)
    {
        var key = Normalise(name);
        return key.Length > 0 && _values.TryGetValue(key, out var value) ? value : null;
    }

    public float? GetFloat(string name) =>
        Get(name) is { Kind: GameSettingValueKind.Float } value ? value.FloatValue : null;

    public int? GetInt(string name) =>
        Get(name) is { Kind: GameSettingValueKind.Int } value ? value.IntValue : null;

    public string? GetString(string name) =>
        Get(name) is { Kind: GameSettingValueKind.String } value ? value.StringValue : null;

    public bool Reset(string name)
    {
        var key = Normalise(name);
        return key.Length > 0 && _values.Remove(key);
    }

    public void Clear() => _values.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_values.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_values.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (JsonNode)SerializeRow(pair.Key, pair.Value)).ToArray());
        var root = new JsonObject { ["version"] = SectionVersion, ["rows"] = rows };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public static Dictionary<string, GameSettingValue> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        var held = new Dictionary<string, GameSettingValue>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                ?? throw new FormatException("game setting overrides are not an object");
            if ((int?)root["version"] != SectionVersion)
                throw new FormatException("unsupported game setting overrides version");
            foreach (var node in root["rows"] as JsonArray ?? throw new FormatException("game setting overrides have no list"))
            {
                var name = node?["name"]?.GetValue<string>();
                var type = node?["type"]?.GetValue<string>();
                var valueNode = node?["value"];
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(type) || valueNode is null)
                    throw new FormatException("game setting override row is malformed");

                GameSettingValue parsed = type switch
                {
                    "float" => ParseFloat(valueNode),
                    "int" => GameSettingValue.FromInt(valueNode.GetValue<int>()),
                    "string" => GameSettingValue.FromString(valueNode.GetValue<string>()),
                    _ => throw new FormatException($"unsupported game setting value type '{type}'"),
                };
                held[Normalise(name)] = parsed;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            throw ex is FormatException ? ex : new FormatException("game setting overrides are malformed", ex);
        }
        return held;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections);
        _values.Clear();
        foreach (var (name, value) in held) _values[name] = value;
    }

    private static JsonObject SerializeRow(string name, GameSettingValue value) => value.Kind switch
    {
        GameSettingValueKind.Float => new JsonObject { ["name"] = name, ["type"] = "float", ["value"] = value.FloatValue },
        GameSettingValueKind.Int => new JsonObject { ["name"] = name, ["type"] = "int", ["value"] = value.IntValue },
        GameSettingValueKind.String => new JsonObject { ["name"] = name, ["type"] = "string", ["value"] = value.StringValue },
        _ => throw new InvalidOperationException($"Unsupported GameSettingValueKind '{value.Kind}'."),
    };

    private static GameSettingValue ParseFloat(JsonNode valueNode)
    {
        var number = valueNode.GetValue<float>();
        if (!float.IsFinite(number))
            throw new FormatException("game setting float override must be finite");
        return GameSettingValue.FromFloat(number);
    }
}
