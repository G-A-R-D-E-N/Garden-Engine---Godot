using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed class ActorTemplateRow
{
    public string? Leveled { get; set; }
    public bool Rolled { get; set; }
    public bool Drawn { get; set; }
    public string? Npc { get; set; }
    public uint TemplateFlags { get; set; }
    public string? Legendary { get; set; }
    public Dictionary<NpcTemplateSlot, string>? LegendarySlots { get; set; }
    public Dictionary<string, string> Picks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

// Constraint: main thread; the one owner of a reference's template choices, so stats, inventory and weapons read the same actor.
public sealed class ActorTemplateChoices
{
    public const string SectionName = "actors.templates.json";

    public static ActorTemplateChoices Current { get; } = new();

    private readonly Dictionary<string, ActorTemplateRow> _rows = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Replaced;

    public bool IsEmpty => _rows.Count == 0;

    public string? Leveled(string refKey) => _rows.GetValueOrDefault(refKey)?.Leveled;

    public void SetLeveled(string refKey, string npcKey) => Row(refKey).Leveled = npcKey;

    public string? Pick(string refKey, string listKey) => _rows.GetValueOrDefault(refKey)?.Picks.GetValueOrDefault(listKey);

    public void SetPick(string refKey, string listKey, string npcKey) => Row(refKey).Picks[listKey] = npcKey;

    public bool Rolled(string refKey) => _rows.GetValueOrDefault(refKey)?.Rolled == true;

    public bool Drawn(string refKey) => _rows.GetValueOrDefault(refKey)?.Drawn == true;

    // Invariant: a won draw is kept until a legendary NPC_ is chosen for it.
    public void SetDrawn(string refKey) => Row(refKey).Drawn = true;

    public void SetRolled(string refKey, string npcKey, uint templateFlags, string? legendary, Dictionary<NpcTemplateSlot, string>? slots = null)
    {
        var row = Row(refKey);
        row.Rolled = true;
        row.Npc = npcKey;
        row.TemplateFlags = templateFlags;
        row.Legendary = legendary;
        row.LegendarySlots = slots;
    }

    public string? LegendaryOf(string refKey) => _rows.GetValueOrDefault(refKey)?.Legendary;

    // Invariant: only the categories the original NPC_ templates come from the legendary NPC_; the rest stay on the original.
    public string Root(string npcKey, string? refKey, NpcTemplateSlot slot)
    {
        if (string.IsNullOrEmpty(refKey) || _rows.GetValueOrDefault(refKey) is not { Legendary: { } legendary } row
            || !Same(row.Npc, npcKey)
            || (row.TemplateFlags & 1u << (int)slot) == 0) return npcKey;
        return row.LegendarySlots?.GetValueOrDefault(slot) ?? legendary;
    }

    public void Forget(string refKey) => _rows.Remove(refKey);

    public void Clear()
    {
        _rows.Clear();
        Replaced?.Invoke();
    }

    public IReadOnlyDictionary<string, byte[]> Sections() =>
        IsEmpty
            ? new Dictionary<string, byte[]>()
            : new Dictionary<string, byte[]> { [SectionName] = JsonSerializer.SerializeToUtf8Bytes(_rows) };

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        Dictionary<string, ActorTemplateRow> rows = [];
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try { rows = JsonSerializer.Deserialize<Dictionary<string, ActorTemplateRow>>(payload) ?? []; }
            catch (JsonException ex) { throw new FormatException("actor template choices are malformed: " + ex.Message, ex); }
        }
        if (rows.Any(row => string.IsNullOrWhiteSpace(row.Key) || row.Value?.Picks is null))
            throw new FormatException("actor template choice row is malformed");
        _rows.Clear();
        foreach (var (refKey, row) in rows)
        {
            row.Picks = new Dictionary<string, string>(row.Picks, StringComparer.OrdinalIgnoreCase);
            _rows[refKey] = row;
        }
        Replaced?.Invoke();
    }

    private static bool Same(string? left, string right) =>
        RecordKey.TryParse(left, out var leftPlugin, out var leftId) && RecordKey.TryParse(right, out var rightPlugin, out var rightId)
        && leftId == rightId && string.Equals(leftPlugin, rightPlugin, StringComparison.OrdinalIgnoreCase);

    private ActorTemplateRow Row(string refKey)
    {
        if (!_rows.TryGetValue(refKey, out var row)) _rows[refKey] = row = new ActorTemplateRow();
        return row;
    }
}
