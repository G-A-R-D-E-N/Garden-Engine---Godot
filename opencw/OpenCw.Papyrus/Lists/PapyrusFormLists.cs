namespace OpenCommonwealth.Services.Papyrus.Lists
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

public static class RuntimeFormKey
{
    public static string? Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var text = key.Trim();
        if (text.Contains('#')) return null;
        if (text.StartsWith("Dynamic:", StringComparison.OrdinalIgnoreCase))
            return text["Dynamic:".Length..].Length > 0 ? $"Dynamic:{text["Dynamic:".Length..].ToUpperInvariant()}" : null;
        if (text.StartsWith("Built:", StringComparison.OrdinalIgnoreCase))
            return text["Built:".Length..].Length > 0 ? $"Built:{text["Built:".Length..]}" : null;
        if (text.StartsWith("Dropped:", StringComparison.OrdinalIgnoreCase))
            return text["Dropped:".Length..].Length > 0 ? $"Dropped:{text["Dropped:".Length..].ToUpperInvariant()}" : null;
        var split = text.IndexOf(':');
        if (split < 0)
        {
            if (text.Length == 8 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rawDynamic) && rawDynamic >= 0xFF000000u)
                return $"{rawDynamic:X8}:Dynamic";
            return null;
        }
        if (split == 0 || split == text.Length - 1) return null;
        if (!uint.TryParse(text.AsSpan(0, split), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var local)) return null;
        if (local >= 0xFF000000u)
            return $"{local:X8}:{text[(split + 1)..]}";
        if (local > 0xFFFFFF) return null;
        return $"{local:X6}:{text[(split + 1)..]}";
    }

    internal static JsonObject Root(string json, string what, int version)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException($"the {what} must be a JSON object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException($"the {what} are not valid JSON", error); }
        var found = root["version"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : throw new FormatException($"the {what} need an integer version");
        if (found != version) throw new FormatException($"unsupported {what} version {found}");
        return root;
    }

    internal static IEnumerable<JsonObject> Items(JsonObject node, string key) =>
        node[key] is null ? Array.Empty<JsonObject>()
        : node[key] is JsonArray array ? array.Select(item => item as JsonObject ?? throw new FormatException($"every '{key}' entry must be an object")).ToArray()
        : throw new FormatException($"'{key}' must be an array");

    internal static string Key(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<string>(out var text) && Normalize(text) is { } normalized
            ? normalized : throw new FormatException($"an entry needs a form key '{key}'");

    internal static int Int(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : throw new FormatException($"an entry needs an integer '{key}'");

    internal static double Hours(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<double>(out var hours) && double.IsFinite(hours) && hours >= 0
            ? hours : throw new FormatException($"an entry needs a finite non-negative '{key}'");

    internal static byte[] Bytes(JsonObject root) => Encoding.UTF8.GetBytes(root.ToJsonString());
}

// Requires: BaseForms answers the winning FLST\Items links decoded by Radicle, or null when the key is not a FormList; Garden never reads FLST bytes.
public interface IFormListSource
{
    IReadOnlyList<string>? BaseForms(string listKey);
}

// Invariant: only script-added forms are held and saved; the base list stays the immutable plugin list from the source.
public sealed class FormListRuntime(IFormListSource source)
{
    public const string SectionName = "papyrus.formlists.json";
    public const int SectionVersion = 1;
    public const int MaxLists = 4096;
    public const int MaxAddedPerList = 4096;

    private readonly Dictionary<string, List<string>> _added = new(StringComparer.OrdinalIgnoreCase);

    public int ListsWithAdditions => _added.Count;
    public bool HasMutations { get; private set; }

    public bool IsFormList(string? listKey) => RuntimeFormKey.Normalize(listKey) is { } key && source.BaseForms(key) is not null;

    public IReadOnlyList<string> BaseForms(string? listKey) =>
        RuntimeFormKey.Normalize(listKey) is { } key && source.BaseForms(key) is { } forms ? forms : Array.Empty<string>();

    public IReadOnlyList<string> AddedForms(string? listKey) =>
        RuntimeFormKey.Normalize(listKey) is { } key && _added.TryGetValue(key, out var added) ? added.ToArray() : Array.Empty<string>();

    public IReadOnlyList<string> Members(string? listKey)
    {
        if (RuntimeFormKey.Normalize(listKey) is not { } key || source.BaseForms(key) is not { } baseForms)
            return Array.Empty<string>();
        var baseKeys = new HashSet<string>(baseForms.Select(RuntimeFormKey.Normalize).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        return baseForms.Concat(AddedForms(key).Where(form => !baseKeys.Contains(form))).ToArray();
    }

    public int Size(string? listKey) => Members(listKey).Count;

    public string? At(string? listKey, int index)
    {
        var members = Members(listKey);
        return index >= 0 && index < members.Count ? members[index] : null;
    }

    public int Find(string? listKey, string? form)
    {
        if (RuntimeFormKey.Normalize(form) is not { } key) return -1;
        var members = Members(listKey);
        for (var i = 0; i < members.Count; i++)
            if (string.Equals(RuntimeFormKey.Normalize(members[i]), key, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    public bool HasForm(string? listKey, string? form) => Find(listKey, form) >= 0;

    public bool AddForm(string? listKey, string? form)
    {
        if (RuntimeFormKey.Normalize(listKey) is not { } key || RuntimeFormKey.Normalize(form) is not { } member || source.BaseForms(key) is null) return false;
        if (HasForm(key, member)) return false;
        if (!_added.TryGetValue(key, out var added))
        {
            if (_added.Count >= MaxLists) return false;
            _added[key] = added = new List<string>();
        }
        if (added.Count >= MaxAddedPerList) return false;
        added.Add(member);
        HasMutations = true;
        return true;
    }

    public bool RemoveAddedForm(string? listKey, string? form)
    {
        if (RuntimeFormKey.Normalize(listKey) is not { } key || RuntimeFormKey.Normalize(form) is not { } member || !_added.TryGetValue(key, out var added)) return false;
        var removed = added.RemoveAll(item => string.Equals(item, member, StringComparison.OrdinalIgnoreCase)) > 0;
        if (added.Count == 0) _added.Remove(key);
        HasMutations |= removed;
        return removed;
    }

    public int Revert(string? listKey)
    {
        if (RuntimeFormKey.Normalize(listKey) is not { } key || !_added.Remove(key, out var added)) return 0;
        HasMutations = true;
        return added.Count;
    }

    public void Clear() => _added.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_added.Count == 0) return new Dictionary<string, byte[]>();
        var lists = new JsonArray(_added.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => (JsonNode)new JsonObject { ["list"] = pair.Key, ["added"] = new JsonArray(pair.Value.Select(form => (JsonNode)JsonValue.Create(form)).ToArray()) }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = RuntimeFormKey.Bytes(new JsonObject { ["version"] = SectionVersion, ["lists"] = lists }) };
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (!sections.TryGetValue(SectionName, out var payload)) return held;
        var root = RuntimeFormKey.Root(Encoding.UTF8.GetString(payload), "form list additions", SectionVersion);
        foreach (var node in RuntimeFormKey.Items(root, "lists"))
        {
            var list = RuntimeFormKey.Key(node, "list");
            if (held.ContainsKey(list)) throw new FormatException($"the form list {list} appears twice");
            var added = node["added"] is JsonArray array
                ? array.Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) && RuntimeFormKey.Normalize(text) is { } form
                    ? form : throw new FormatException($"the form list {list} holds an entry that is not a form key")).ToArray()
                : throw new FormatException($"the form list {list} needs an 'added' array");
            if (added.Length > MaxAddedPerList) throw new FormatException($"the form list {list} holds {added.Length} added forms, more than {MaxAddedPerList}");
            if (added.Distinct(StringComparer.OrdinalIgnoreCase).Count() != added.Length) throw new FormatException($"the form list {list} holds a form twice");
            held[list] = added;
        }
        if (held.Count > MaxLists) throw new FormatException($"the save holds {held.Count} changed form lists, more than {MaxLists}");
        return held;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = Parse(sections);
        _added.Clear();
        foreach (var (list, added) in held)
            if (added.Count > 0) _added[list] = added.ToList();
    }
}
}
