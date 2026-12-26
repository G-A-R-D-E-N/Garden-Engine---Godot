using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.Dialogue;

public sealed class SaidLines
{
    public const string SectionName = "player.saidlines.json";

    private sealed record Saved(Dictionary<string, double?> Said, string[] Round, string[]? Held = null, Dictionary<string, string>? Quests = null);

    // Invariant: conversations are built on a worker thread while the main thread marks lines.
    private readonly ConcurrentDictionary<string, double?> _said = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _round = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _held = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _quests = new(StringComparer.OrdinalIgnoreCase);

    public static SaidLines Current { get; } = new();

    public bool IsEmpty => _said.Count == 0;

    public void Mark(FormKey info, double? atGameHours, FormKey? quest = null)
    {
        var key = info.ToString();
        if (quest is { } owner) _quests[key] = owner.ToString();
        _said[key] = atGameHours is { } hours && double.IsFinite(hours) ? hours : null;
        _round[key] = 0;
    }

    public void Speak(DialogueInfoData info, double? atGameHours)
    {
        Mark(info.Key, atGameHours, info.Quest);
        if (info.GroupChain is { Count: > 0 } chain)
        {
            var holdLine = false;
            foreach (var level in chain)
            {
                if ((level.Flags & DialogueRules.GroupRepeats) == 0) holdLine = true;
                if ((level.Flags & DialogueRules.GroupMarksSaid) != 0) Mark(level.Key, atGameHours, info.Quest);
            }
            if (holdLine) _held[info.Key.ToString()] = 0;
            return;
        }
        if (info.GroupFlags is not { } head) return;
        if ((head & DialogueRules.GroupRepeats) == 0) _held[info.Key.ToString()] = 0;
        if ((head & DialogueRules.GroupMarksSaid) != 0 && info.Info.InfoGroup is { } group) Mark(group, atGameHours, info.Quest);
    }

    public bool HeldInGroup(FormKey info) => _held.ContainsKey(info.ToString());

    public void EmptyGroup(IEnumerable<FormKey> infos)
    {
        foreach (var info in infos) _held.TryRemove(info.ToString(), out _);
    }

    public void ForgetQuest(FormKey quest)
    {
        var owner = quest.ToString();
        foreach (var key in _quests.Where(pair => string.Equals(pair.Value, owner, StringComparison.OrdinalIgnoreCase)).Select(pair => pair.Key).ToArray())
        {
            _said.TryRemove(key, out _);
            _round.TryRemove(key, out _);
            _held.TryRemove(key, out _);
            _quests.TryRemove(key, out _);
        }
    }

    public bool Said(FormKey info) => _said.ContainsKey(info.ToString());

    public bool SaidWithin(FormKey info, double periodHours, double? nowGameHours) =>
        _said.GetValueOrDefault(info.ToString()) is { } at && nowGameHours is { } now && now - at < periodHours;

    public bool InRound(FormKey info) => _round.ContainsKey(info.ToString());

    public void NewRound(IEnumerable<FormKey> infos)
    {
        foreach (var info in infos) _round.TryRemove(info.ToString(), out _);
    }

    public void Clear()
    {
        _said.Clear();
        _round.Clear();
        _held.Clear();
        _quests.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections() => IsEmpty
        ? new Dictionary<string, byte[]>()
        : new Dictionary<string, byte[]> { [SectionName] = JsonSerializer.SerializeToUtf8Bytes(new Saved(new Dictionary<string, double?>(_said), _round.Keys.ToArray(), _held.Keys.ToArray(), new Dictionary<string, string>(_quests))) };

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        Saved? saved = null;
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try { saved = JsonSerializer.Deserialize<Saved>(payload); }
            catch (JsonException ex) { throw new FormatException("said dialogue lines are malformed", ex); }
            if (saved?.Said is null || saved.Round is null || saved.Round.Contains(null) || saved.Held?.Contains(null) == true
                || saved.Quests?.ContainsValue(null!) == true)
                throw new FormatException("said dialogue lines are malformed");
        }
        Clear();
        if (saved is null) return;
        foreach (var (line, at) in saved.Said) _said[line] = at;
        foreach (var line in saved.Round) _round[line] = 0;
        foreach (var line in saved.Held ?? []) _held[line] = 0;
        foreach (var (line, quest) in saved.Quests ?? []) _quests[line] = quest;
    }
}
