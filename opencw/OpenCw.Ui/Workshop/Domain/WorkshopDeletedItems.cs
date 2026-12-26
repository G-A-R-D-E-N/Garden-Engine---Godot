namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed record DeletedItemInfo(string FormId, uint Count);

public sealed class WorkshopDeletedItems
{
    public const string SectionName = "workshop.deleted.json";
    public const int CurrentVersion = 1;
    public const int FormIdVersionThreshold = 66;

    private readonly Dictionary<string, List<DeletedItemInfo>> _byWorkshop = new(StringComparer.OrdinalIgnoreCase);

    public static WorkshopDeletedItems Current { get; } = new();

    public bool IsEmpty => _byWorkshop.Count == 0;

    public long Revision { get; private set; }

    public IEnumerable<string> Workshops => _byWorkshop.Keys;

    public IReadOnlyList<DeletedItemInfo> ItemsOf(string workshopId)
    {
        var key = NormalizeWorkshop(workshopId);
        return _byWorkshop.TryGetValue(key, out var list) ? list.ToArray() : Array.Empty<DeletedItemInfo>();
    }

    public int FindDeletedItem(string workshopId, string formId)
    {
        if (string.IsNullOrWhiteSpace(formId)) return -1;
        var key = NormalizeWorkshop(workshopId);
        if (!_byWorkshop.TryGetValue(key, out var list)) return -1;
        var normalized = formId.Trim();
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].FormId, normalized, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    public uint CountOf(string workshopId, string formId)
    {
        var index = FindDeletedItem(workshopId, formId);
        return index >= 0 ? _byWorkshop[NormalizeWorkshop(workshopId)][index].Count : 0;
    }

    public void AddDeletedItem(string workshopId, string formId, uint count = 1)
    {
        if (string.IsNullOrWhiteSpace(formId)) return;
        var key = NormalizeWorkshop(workshopId);
        var normalized = formId.Trim();
        var delta = count < 1u ? 1u : count;
        if (!_byWorkshop.TryGetValue(key, out var list))
        {
            list = new List<DeletedItemInfo>();
            _byWorkshop[key] = list;
        }
        var index = FindDeletedItem(key, normalized);
        if (index >= 0)
        {
            var sum = (ulong)list[index].Count + delta;
            list[index] = list[index] with { Count = sum > uint.MaxValue ? uint.MaxValue : (uint)sum };
        }
        else
        {
            list.Add(new DeletedItemInfo(normalized, delta));
        }
        Revision++;
    }

    public bool UseDeletedItem(string workshopId, string formId)
    {
        var key = NormalizeWorkshop(workshopId);
        var index = FindDeletedItem(key, formId);
        if (index < 0) return false;
        var list = _byWorkshop[key];
        var next = list[index].Count - 1u;
        if (next == 0u)
        {
            list.RemoveAt(index);
            if (list.Count == 0) _byWorkshop.Remove(key);
        }
        else
        {
            list[index] = list[index] with { Count = next };
        }
        Revision++;
        return true;
    }

    public void Clear()
    {
        if (_byWorkshop.Count == 0) return;
        _byWorkshop.Clear();
        Revision++;
    }

    public void SaveGame(string workshopId, BinaryWriter writer, Func<string, uint> encodeFormId)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(encodeFormId);
        var items = ItemsOf(workshopId);
        writer.Write((uint)items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            writer.Write(encodeFormId(items[i].FormId));
            writer.Write(items[i].Count);
        }
    }

    public void LoadGame(string workshopId, BinaryReader reader, Func<uint, string> decodeFormId, int saveVersion = FormIdVersionThreshold)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(decodeFormId);
        _ = saveVersion;
        var count = reader.ReadUInt32();
        var key = NormalizeWorkshop(workshopId);
        _byWorkshop.Remove(key);
        if (count == 0)
        {
            Revision++;
            return;
        }
        var list = new List<DeletedItemInfo>((int)Math.Min(count, 4096u));
        for (uint i = 0; i < count; i++)
        {
            var rawFormId = reader.ReadUInt32();
            var itemCount = reader.ReadUInt32();
            var formId = decodeFormId(rawFormId);
            if (!string.IsNullOrWhiteSpace(formId) && itemCount > 0)
                list.Add(new DeletedItemInfo(formId.Trim(), itemCount));
        }
        if (list.Count > 0) _byWorkshop[key] = list;
        Revision++;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_byWorkshop.Count == 0) return new Dictionary<string, byte[]>();
        var workshops = new JsonArray();
        foreach (var workshopId in _byWorkshop.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var items = _byWorkshop[workshopId];
            if (items.Count == 0) continue;
            var rows = new JsonArray();
            for (var i = 0; i < items.Count; i++)
            {
                rows.Add(new JsonObject
                {
                    ["form"] = items[i].FormId,
                    ["count"] = items[i].Count,
                });
            }
            workshops.Add(new JsonObject
            {
                ["workshop"] = workshopId,
                ["items"] = rows,
            });
        }
        if (workshops.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject
        {
            ["version"] = CurrentVersion,
            ["workshops"] = workshops,
        };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = new Dictionary<string, List<DeletedItemInfo>>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("workshop deleted items are not an object");
                if ((int?)root["version"] != CurrentVersion)
                    throw new FormatException("unsupported workshop deleted items version");
                var workshops = root["workshops"] as JsonArray
                    ?? throw new FormatException("workshop deleted items list is missing");
                foreach (var entry in workshops)
                {
                    if (entry is not JsonObject obj)
                        throw new FormatException("workshop deleted item group is malformed");
                    var workshopId = obj["workshop"]?.GetValue<string>();
                    if (workshopId is null)
                        throw new FormatException("workshop deleted item group is missing workshop id");
                    var key = NormalizeWorkshop(workshopId);
                    if (loaded.ContainsKey(key))
                        throw new FormatException("duplicate workshop in deleted items");
                    var items = obj["items"] as JsonArray
                        ?? throw new FormatException("workshop deleted item rows are malformed");
                    var list = new List<DeletedItemInfo>(items.Count);
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var row in items)
                    {
                        var form = row?["form"]?.GetValue<string>();
                        var count = row?["count"]?.GetValue<uint>();
                        if (string.IsNullOrWhiteSpace(form) || count is not > 0u || !seen.Add(form.Trim()))
                            throw new FormatException("workshop deleted item row is invalid");
                        list.Add(new DeletedItemInfo(form.Trim(), count.Value));
                    }
                    if (list.Count > 0) loaded[key] = list;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or OverflowException)
            {
                throw new FormatException("workshop deleted items are malformed", ex);
            }
        }
        _byWorkshop.Clear();
        foreach (var (key, list) in loaded) _byWorkshop[key] = list;
        Revision++;
    }

    private static string NormalizeWorkshop(string? workshopId) =>
        string.IsNullOrWhiteSpace(workshopId) ? string.Empty : workshopId.Trim();
}
}
