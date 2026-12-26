using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services;

public sealed class DynamicFormIdAllocator
{
    public const string SectionName = "dynamic.formids.json";
    public const int CurrentVersion = 1;
    public const uint RangeStart = 0xFF000000u;
    public const uint RangeEnd = 0xFFFFFFFFu;
    public const string DynamicPluginTag = "Dynamic";

    private readonly object _gate = new();
    private readonly Dictionary<string, uint> _tokenToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _idToToken = new();
    private uint _next = RangeStart;
    private bool _exhausted;

    public static DynamicFormIdAllocator Current { get; } = new();

    public bool IsEmpty
    {
        get
        {
            lock (_gate) return !_exhausted && _next == RangeStart && _tokenToId.Count == 0;
        }
    }

    public uint NextId
    {
        get
        {
            lock (_gate) return _next;
        }
    }

    public static bool IsDynamicFormId(uint formId) => formId >= RangeStart;

    public static string Format(uint formId) =>
        $"{formId:X8}:{DynamicPluginTag}";

    public static bool TryParseDynamic(string? key, out uint formId)
    {
        formId = 0;
        if (string.IsNullOrWhiteSpace(key)) return false;
        var text = key.Trim();
        var split = text.IndexOf(':');
        if (split == 0 || split == text.Length - 1) return false;
        var hex = split < 0 ? text.AsSpan() : text.AsSpan(0, split);
        if (hex.Length != 8) return false;
        if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed) || parsed < RangeStart)
            return false;
        formId = parsed;
        return true;
    }

    public uint Allocate()
    {
        lock (_gate) return AllocateLocked();
    }

    public uint Bind(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("token must be non-empty", nameof(token));
        var normalized = token.Trim();
        lock (_gate)
        {
            if (_tokenToId.TryGetValue(normalized, out var existing)) return existing;
            uint id = TryParseDynamic(normalized, out var embedded) && !_idToToken.ContainsKey(embedded)
                ? embedded
                : AllocateLocked();
            if (id >= _next && id < RangeEnd) _next = id + 1;
            else if (id == RangeEnd) { _next = RangeEnd; _exhausted = true; }
            _tokenToId[normalized] = id;
            _idToToken[id] = normalized;
            return id;
        }
    }

    public void Reserve(uint formId)
    {
        if (formId < RangeStart) return;
        lock (_gate)
        {
            if (formId >= _next && formId < RangeEnd) _next = formId + 1;
            else if (formId == RangeEnd) { _next = RangeEnd; _exhausted = true; }
        }
    }

    public uint? FormIdOf(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var normalized = token.Trim();
        lock (_gate)
        {
            if (_tokenToId.TryGetValue(normalized, out var id)) return id;
        }
        return TryParseDynamic(normalized, out var embedded) ? embedded : null;
    }

    public string? TokenOf(uint formId)
    {
        lock (_gate) return _idToToken.GetValueOrDefault(formId);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _next = RangeStart;
            _exhausted = false;
            _tokenToId.Clear();
            _idToToken.Clear();
        }
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        lock (_gate)
        {
            if (!_exhausted && _next == RangeStart && _tokenToId.Count == 0) return new Dictionary<string, byte[]>();
            var mappings = new JsonArray();
            foreach (var pair in _tokenToId.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                mappings.Add(new JsonObject
                {
                    ["token"] = pair.Key,
                    ["id"] = pair.Value.ToString("X8", CultureInfo.InvariantCulture),
                });
            }
            var root = new JsonObject
            {
                ["version"] = CurrentVersion,
                ["next"] = _next.ToString("X8", CultureInfo.InvariantCulture),
                ["mappings"] = mappings,
            };
            if (_exhausted) root["exhausted"] = true;
            return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
        }
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var next = RangeStart;
        var exhausted = false;
        var tokenToId = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var idToToken = new Dictionary<uint, string>();
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("dynamic formid state must be an object");
                var version = root["version"]?.GetValue<int>() ?? throw new FormatException("dynamic formid state needs version");
                if (version != CurrentVersion) throw new FormatException($"unsupported dynamic formid version {version}");
                if (root["next"]?.GetValue<string>() is { } nextHex
                    && uint.TryParse(nextHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsedNext)
                    && parsedNext >= RangeStart)
                {
                    next = parsedNext;
                }
                else
                {
                    throw new FormatException("dynamic formid next counter is invalid");
                }
                exhausted = root["exhausted"]?.GetValue<bool>() ?? false;
                if (root["mappings"] is JsonArray mappings)
                {
                    foreach (var node in mappings)
                    {
                        var token = node?["token"]?.GetValue<string>();
                        var idHex = node?["id"]?.GetValue<string>();
                        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(idHex)
                            || !uint.TryParse(idHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
                            || id < RangeStart)
                        {
                            throw new FormatException("dynamic formid mapping is malformed");
                        }
                        if (!tokenToId.TryAdd(token, id) || !idToToken.TryAdd(id, token))
                            throw new FormatException("dynamic formid mapping is duplicated");
                        if (id >= next && id < RangeEnd) next = id + 1;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("dynamic formid state is malformed", ex);
            }
        }
        lock (_gate)
        {
            _next = next;
            _exhausted = exhausted;
            _tokenToId.Clear();
            _idToToken.Clear();
            foreach (var (token, id) in tokenToId)
            {
                _tokenToId[token] = id;
                _idToToken[id] = token;
            }
        }
    }

    private uint AllocateLocked()
    {
        if (_exhausted) throw new InvalidOperationException("dynamic FormID space exhausted");
        while (_idToToken.ContainsKey(_next))
        {
            if (_next == RangeEnd) throw new InvalidOperationException("dynamic FormID space exhausted");
            _next++;
        }
        var allocated = _next;
        if (_next < RangeEnd) _next++;
        else _exhausted = true;
        return allocated;
    }
}
