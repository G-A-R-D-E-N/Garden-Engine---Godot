using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Interaction;

[Flags]
public enum PlayerControlMask
{
    None = 0,
    Movement = 1 << 0,
    Fighting = 1 << 1,
    CamSwitch = 1 << 2,
    Looking = 1 << 3,
    Sneaking = 1 << 4,
    Menu = 1 << 5,
    Activate = 1 << 6,
    JournalTabs = 1 << 7,
    Journal = JournalTabs,
    Vats = 1 << 8,
    Favorites = 1 << 9,
    Running = 1 << 10,
    Sprinting = 1 << 11,
    ZKey = 1 << 12,
    All = Movement | Fighting | CamSwitch | Looking | Sneaking | Menu | Activate | JournalTabs | Vats | Favorites | Running,
    AllControls = All | Sprinting | ZKey,
}

public sealed record InputEnableLayerEntry(string Id, PlayerControlMask Mask, bool FastTravelDisabled = false);

public sealed class PlayerControlLock
{
    public const string GameLayerId = "Game:PlayerControls";
    public const string AiDrivenLayerId = "Game:PlayerAiDriven";
    public const string LayerPrefix = "InputEnableLayer:";
    public const string SectionName = "input.enable.layers.json";
    public const int CurrentVersion = 1;

    private static readonly PlayerControlMask[] FlagOrder =
    [
        PlayerControlMask.Movement,
        PlayerControlMask.Fighting,
        PlayerControlMask.CamSwitch,
        PlayerControlMask.Looking,
        PlayerControlMask.Sneaking,
        PlayerControlMask.Menu,
        PlayerControlMask.Activate,
        PlayerControlMask.JournalTabs,
        PlayerControlMask.Vats,
        PlayerControlMask.Favorites,
        PlayerControlMask.Running,
    ];

    private readonly Dictionary<string, PlayerControlMask> _layers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _fastTravelLayers = new(StringComparer.OrdinalIgnoreCase);
    private long _nextLayerId;

    public static PlayerControlLock Current { get; } = new();

    public int LayerCount => _layers.Count;

    public bool ShowFirstPersonGeometry { get; set; } = true;

    public Action<double, double>? CameraShakeHandler { get; set; }

    public Action? ForceFirstPersonHandler { get; set; }

    public Action? ForceThirdPersonHandler { get; set; }

    public PlayerControlMask ActiveMask
    {
        get
        {
            var mask = PlayerControlMask.None;
            foreach (var held in _layers.Values) mask |= held;
            return mask;
        }
    }

    public bool IsDisabled(PlayerControlMask flag) => (ActiveMask & flag) != 0;

    public bool IsEnabled(PlayerControlMask flag) => !IsDisabled(flag);

    public int RefCount(PlayerControlMask flag)
    {
        if (flag == PlayerControlMask.None) return 0;
        int count = 0;
        foreach (var held in _layers.Values)
            if ((held & flag) == flag) count++;
        return count;
    }

    public bool IsLayerFlagEnabled(string layerId, PlayerControlMask flag) =>
        string.IsNullOrWhiteSpace(layerId) || !_layers.TryGetValue(layerId, out var mask) || (mask & flag) == 0;

    public bool IsPlayerAiDriven => _layers.ContainsKey(AiDrivenLayerId);

    public void SetPlayerAiDriven(bool driven)
    {
        if (driven) Disable(AiDrivenLayerId, PlayerControlMask.AllControls);
        else Delete(AiDrivenLayerId);
    }

    public bool MovementDisabled => IsDisabled(PlayerControlMask.Movement);

    public bool FightingDisabled => IsDisabled(PlayerControlMask.Fighting);

    public bool CamSwitchDisabled => IsDisabled(PlayerControlMask.CamSwitch);

    public bool LookingDisabled => IsDisabled(PlayerControlMask.Looking);

    public bool SneakingDisabled => IsDisabled(PlayerControlMask.Sneaking);

    public bool MenuDisabled => IsDisabled(PlayerControlMask.Menu);

    public bool ActivateDisabled => IsDisabled(PlayerControlMask.Activate);

    public bool JournalDisabled => IsDisabled(PlayerControlMask.JournalTabs);

    public bool VatsDisabled => IsDisabled(PlayerControlMask.Vats);

    public bool FavoritesDisabled => IsDisabled(PlayerControlMask.Favorites);

    public bool RunningDisabled => IsDisabled(PlayerControlMask.Running);

    public bool SprintingDisabled => IsDisabled(PlayerControlMask.Sprinting);

    public bool ZKeyDisabled => IsDisabled(PlayerControlMask.ZKey);

    public string AllocateLayerId()
    {
        var id = $"{LayerPrefix}{Interlocked.Increment(ref _nextLayerId)}";
        _layers.Add(id, PlayerControlMask.None);
        return id;
    }

    public bool TryGetLayer(string id, out PlayerControlMask mask, out bool fastTravelDisabled)
    {
        fastTravelDisabled = _fastTravelLayers.Contains(id);
        return _layers.TryGetValue(id, out mask);
    }

    public bool SetLayer(string id, PlayerControlMask mask, bool fastTravelDisabled)
    {
        if (!_layers.ContainsKey(id)) return false;
        _layers[id] = mask & PlayerControlMask.AllControls;
        if (fastTravelDisabled) _fastTravelLayers.Add(id);
        else _fastTravelLayers.Remove(id);
        return true;
    }

    public bool FastTravelDisabled => _fastTravelLayers.Count != 0;

    public void Disable(string layerId, PlayerControlMask mask)
    {
        if (string.IsNullOrWhiteSpace(layerId) || mask == PlayerControlMask.None) return;
        ObserveLayerId(layerId);
        _layers.TryGetValue(layerId, out var existing);
        _layers[layerId] = existing | (mask & PlayerControlMask.AllControls);
    }

    public void Enable(string layerId, PlayerControlMask mask)
    {
        if (string.IsNullOrWhiteSpace(layerId) || !_layers.TryGetValue(layerId, out var existing)) return;
        var next = existing & ~mask;
        if (next == PlayerControlMask.None && !_fastTravelLayers.Contains(layerId) && !layerId.StartsWith(LayerPrefix, StringComparison.OrdinalIgnoreCase)) _layers.Remove(layerId);
        else _layers[layerId] = next;
    }

    public void SetFlag(string layerId, PlayerControlMask flag, bool enabled)
    {
        if (enabled) Enable(layerId, flag);
        else Disable(layerId, flag);
    }

    public void SetFastTravel(string layerId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(layerId)) return;
        if (enabled)
        {
            _fastTravelLayers.Remove(layerId);
            if (_layers.TryGetValue(layerId, out var existing) && existing == PlayerControlMask.None && !layerId.StartsWith(LayerPrefix, StringComparison.OrdinalIgnoreCase))
                _layers.Remove(layerId);
            return;
        }
        ObserveLayerId(layerId);
        _layers.TryAdd(layerId, PlayerControlMask.None);
        _fastTravelLayers.Add(layerId);
    }

    public void Reset(string layerId)
    {
        if (!string.IsNullOrWhiteSpace(layerId) && _layers.ContainsKey(layerId))
        {
            _fastTravelLayers.Remove(layerId);
            if (layerId.StartsWith(LayerPrefix, StringComparison.OrdinalIgnoreCase)) _layers[layerId] = PlayerControlMask.None;
            else _layers.Remove(layerId);
        }
    }

    public bool Delete(string layerId)
    {
        if (string.IsNullOrWhiteSpace(layerId)) return false;
        _fastTravelLayers.Remove(layerId);
        return _layers.Remove(layerId);
    }

    public void ResetAllLayers()
    {
        foreach (var id in _layers.Keys.ToArray())
            Reset(id);
        _fastTravelLayers.Clear();
        ShowFirstPersonGeometry = true;
    }

    public void ReleaseAllLayers()
    {
        _layers.Clear();
        _fastTravelLayers.Clear();
        ShowFirstPersonGeometry = true;
    }

    public void Clear()
    {
        _layers.Clear();
        _fastTravelLayers.Clear();
        _nextLayerId = 0;
        ShowFirstPersonGeometry = true;
    }

    public IReadOnlyList<InputEnableLayerEntry> Capture() =>
        _layers
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new InputEnableLayerEntry(pair.Key, pair.Value, _fastTravelLayers.Contains(pair.Key)))
            .ToArray();

    public void Restore(IEnumerable<InputEnableLayerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _layers.Clear();
        _fastTravelLayers.Clear();
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Id)) continue;
            ObserveLayerId(entry.Id);
            _layers[entry.Id] = entry.Mask & PlayerControlMask.AllControls;
            if (entry.FastTravelDisabled) _fastTravelLayers.Add(entry.Id);
        }
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var entries = Capture();
        if (entries.Count == 0 && _nextLayerId == 0 && ShowFirstPersonGeometry) return new Dictionary<string, byte[]>();
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(entries, _nextLayerId, ShowFirstPersonGeometry)) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var entries = Read(sections);
        var nextLayerId = sections.TryGetValue(SectionName, out var payload) ? ReadNextLayerId(Encoding.UTF8.GetString(payload)) : 0;
        _nextLayerId = 0;
        Restore(entries);
        _nextLayerId = Math.Max(_nextLayerId, nextLayerId);
        ShowFirstPersonGeometry = sections.TryGetValue(SectionName, out payload) ? ReadGeometry(Encoding.UTF8.GetString(payload)) : true;
    }

    public static IReadOnlyList<InputEnableLayerEntry> Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload)
            ? Deserialize(Encoding.UTF8.GetString(payload))
            : Array.Empty<InputEnableLayerEntry>();

    public static string Serialize(IReadOnlyList<InputEnableLayerEntry> entries, long nextLayerId = 0, bool showFirstPersonGeometry = true)
    {
        var layers = new JsonArray(entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Id))
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .Select(entry => (JsonNode)new JsonObject
            {
                ["id"] = entry.Id,
                ["mask"] = (int)(entry.Mask & PlayerControlMask.AllControls),
                ["fastTravelDisabled"] = entry.FastTravelDisabled,
            })
            .ToArray());
        return new JsonObject
        {
            ["version"] = CurrentVersion,
            ["nextLayerId"] = nextLayerId,
            ["showFirstPersonGeometry"] = showFirstPersonGeometry,
            ["layers"] = layers,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
    }

    public static IReadOnlyList<InputEnableLayerEntry> Deserialize(string json)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
                ?? throw new FormatException("input enable layers must be a JSON object");
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new FormatException("input enable layers are not valid JSON", error);
        }
        ReadNextLayerId(json);
        ReadGeometry(json);
        var version = root["version"] is JsonValue v && v.TryGetValue<int>(out var number)
            ? number
            : throw new FormatException("input enable layers need an integer version");
        if (version != CurrentVersion)
            throw new FormatException($"unsupported input enable layers version {version}");
        if (root["layers"] is not JsonArray array)
            throw new FormatException("input enable layers need a layers array");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<InputEnableLayerEntry>();
        foreach (var node in array)
        {
            if (node is not JsonObject item)
                throw new FormatException("an input enable layer entry must be an object");
            var id = item["id"] is JsonValue idVal && idVal.TryGetValue<string>(out var rawId) && !string.IsNullOrWhiteSpace(rawId)
                ? rawId
                : throw new FormatException("an input enable layer entry needs a non-empty id");
            if (!seen.Add(id))
                throw new FormatException($"input enable layer {id} appears twice");
            if (item["mask"] is not JsonValue maskVal || !maskVal.TryGetValue<int>(out var rawMask) || rawMask < 0 || (rawMask & ~(int)PlayerControlMask.AllControls) != 0)
                throw new FormatException($"input enable layer {id} has an invalid mask");
            bool fastTravelDisabled = false;
            if (item.TryGetPropertyValue("fastTravelDisabled", out var fastNode) &&
                (fastNode is not JsonValue fastValue || !fastValue.TryGetValue<bool>(out fastTravelDisabled)))
                throw new FormatException($"input enable layer {id} has an invalid fast travel flag");
            entries.Add(new InputEnableLayerEntry(id, (PlayerControlMask)rawMask, fastTravelDisabled));
        }
        return entries;
    }

    private static bool ReadGeometry(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("input enable layers must be a JSON object");
        if (!root.TryGetPropertyValue("showFirstPersonGeometry", out var node)) return true;
        if (node is not JsonValue value || !value.TryGetValue<bool>(out var show))
            throw new FormatException("input enable layers have an invalid geometry flag");
        return show;
    }

    private static long ReadNextLayerId(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("input enable layers must be a JSON object");
        if (!root.TryGetPropertyValue("nextLayerId", out var node)) return 0;
        if (node is not JsonValue value || !value.TryGetValue<long>(out var id) || id < 0 || id == long.MaxValue)
            throw new FormatException("input enable layers have an invalid next layer id");
        return id;
    }

    public static PlayerControlMask ParseFlags(IReadOnlyList<bool> flags)
    {
        var mask = PlayerControlMask.None;
        for (int i = 0; i < FlagOrder.Length; i++)
        {
            bool set = i < flags.Count ? flags[i] : true;
            if (set) mask |= FlagOrder[i];
        }
        return mask;
    }

    private void ObserveLayerId(string layerId)
    {
        if (!layerId.StartsWith(LayerPrefix, StringComparison.OrdinalIgnoreCase)) return;
        if (!long.TryParse(layerId.AsSpan(LayerPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return;
        long current;
        while ((current = Volatile.Read(ref _nextLayerId)) < id)
            if (Interlocked.CompareExchange(ref _nextLayerId, id, current) == current) break;
    }
}
