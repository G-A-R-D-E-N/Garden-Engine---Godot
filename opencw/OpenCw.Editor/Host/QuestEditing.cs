using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Quest;
using QuestStoredAlias = Radicle.Interop.QuestStoredAlias;
using QuestStoredLog = Radicle.Interop.QuestStoredLog;
using QuestStoredObjective = Radicle.Interop.QuestStoredObjective;
using QuestStoredStage = Radicle.Interop.QuestStoredStage;
using QuestStoredStructure = Radicle.Interop.QuestStoredStructure;
using QuestStoredTarget = Radicle.Interop.QuestStoredTarget;
using QuestStoredText = Radicle.Interop.QuestStoredText;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using QuestAliasEdit = Radicle.Interop.QuestAliasEdit;
using QuestFillType = Radicle.Interop.Native.QuestFillType;
using QuestStoredCondition = Radicle.Interop.QuestStoredCondition;
using QuestStoredConditionList = Radicle.Interop.QuestStoredConditionList;
using System.IO;
using PluginFile = Radicle.Interop.PluginFile;
using RadicleException = Radicle.Interop.RadicleException;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services;

public sealed class QuestEditModel
{
    private readonly Encoding _encoding;
    private readonly Func<string, uint, string?>? _lookup;

    public QuestEditModel(QuestDefinition original, Encoding encoding, Func<string, uint, string?>? lookup = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(encoding);
        Original = Current = original;
        _encoding = encoding;
        _lookup = lookup;
    }

    public QuestDefinition Original { get; private set; }

    public QuestDefinition Current { get; private set; }

    public IReadOnlyList<QuestStoredStage> Stages => Current.Structure.Stages;

    public IReadOnlyList<QuestStoredObjective> Objectives => Current.Structure.Objectives;

    public IReadOnlyList<QuestStoredAlias> Aliases => Current.Structure.Aliases;

    public QuestEditPlan Preview() => QuestEditPlan.Between(Original, Current, _encoding);

    public bool Dirty => Preview() is { Edits.Count: > 0 } or { Refused.Count: > 0 };

    public void Reset() => Current = Original;

    public WritebackResult Save(string path, RadicleEnvironment? env)
    {
        var result = QuestWriteback.Save(path, Original, Current, _encoding, env);
        if (result.Ok) Original = Current;
        return result;
    }

    public string LogText(ushort stage, int log) =>
        Stages.FirstOrDefault(s => s.Index == stage) is { } found && log >= 0 && log < found.Logs.Count ? Show("CNAM", found.Logs[log].Text) : "";

    public string ObjectiveText(ushort index) =>
        Objectives.FirstOrDefault(o => o.Index == index) is { } found ? Show("NNAM", found.Text) : "";

    public string AliasName(uint id) =>
        Aliases.FirstOrDefault(a => a.Id == id) is { NameBytes: { } name } ? _encoding.GetString(name) : "";

    public bool SetLogText(ushort stage, int log, string text)
    {
        var at = Stages.ToList().FindIndex(s => s.Index == stage);
        if (at < 0 || log < 0 || log >= Stages[at].Logs.Count || !Writable(text)) return false;
        if (LogText(stage, log) == text) return true;
        var found = Stages[at];
        return Change(s => s with { Stages = With(s.Stages, at, found with { Logs = With(found.Logs, log, found.Logs[log] with { Text = Stored(text) }) }) });
    }

    public bool AddLog(ushort stage, string text)
    {
        var at = Stages.ToList().FindIndex(s => s.Index == stage);
        if (at < 0 || !Writable(text)) return false;
        var found = Stages[at];
        return Change(s => s with { Stages = With(s.Stages, at, found with { Logs = found.Logs.Append(new QuestStoredLog(0, Stored(text), null)).ToList() }) });
    }

    public bool AddStage(ushort index) =>
        Stages.All(s => s.Index != index)
        && Change(s => s with { Stages = s.Stages.Append(new QuestStoredStage(index, 0, 0, Array.Empty<QuestStoredLog>())).ToList() });

    public bool RemoveStage(ushort index) =>
        Stages.Any(s => s.Index == index) && Change(s => s with { Stages = s.Stages.Where(x => x.Index != index).ToList() });

    public bool MoveStage(ushort index, int to) =>
        Moved(Stages, Stages.ToList().FindIndex(s => s.Index == index), to) is { } moved && Change(s => s with { Stages = moved });

    public bool SetObjectiveText(ushort index, string text)
    {
        var at = Objectives.ToList().FindIndex(o => o.Index == index);
        if (at < 0 || !Writable(text)) return false;
        if (ObjectiveText(index) == text) return true;
        return Change(s => s with { Objectives = With(s.Objectives, at, Objectives[at] with { Text = Stored(text) }) });
    }

    public bool AddObjective(ushort index, string text) =>
        Objectives.All(o => o.Index != index) && Writable(text)
        && Change(s => s with { Objectives = s.Objectives.Append(new QuestStoredObjective(index, 0, Stored(text), Array.Empty<QuestStoredTarget>())).ToList() });

    public bool RemoveObjective(ushort index) =>
        Objectives.Any(o => o.Index == index) && Change(s => s with { Objectives = s.Objectives.Where(x => x.Index != index).ToList() });

    public bool MoveObjective(ushort index, int to) =>
        Moved(Objectives, Objectives.ToList().FindIndex(o => o.Index == index), to) is { } moved && Change(s => s with { Objectives = moved });

    public bool AddTarget(ushort objective, int alias)
    {
        var at = Objectives.ToList().FindIndex(o => o.Index == objective);
        if (at < 0) return false;
        var found = Objectives[at];
        return Change(s => s with { Objectives = With(s.Objectives, at, found with { Targets = found.Targets.Append(new QuestStoredTarget(alias, 0, null)).ToList() }) });
    }

    public bool SetTargetAlias(ushort objective, int target, int alias)
    {
        var at = Objectives.ToList().FindIndex(o => o.Index == objective);
        if (at < 0 || target < 0 || target >= Objectives[at].Targets.Count) return false;
        if (Objectives[at].Targets[target].Alias == alias) return true;
        var found = Objectives[at];
        return Change(s => s with { Objectives = With(s.Objectives, at, found with { Targets = With(found.Targets, target, found.Targets[target] with { Alias = alias }) }) });
    }

    public bool RemoveTarget(ushort objective, int target)
    {
        var at = Objectives.ToList().FindIndex(o => o.Index == objective);
        if (at < 0 || target < 0 || target >= Objectives[at].Targets.Count) return false;
        var found = Objectives[at];
        return Change(s => s with { Objectives = With(s.Objectives, at, found with { Targets = found.Targets.Where((_, i) => i != target).ToList() }) });
    }

    public bool RenameAlias(uint id, string name)
    {
        var at = Aliases.ToList().FindIndex(a => a.Id == id);
        if (at < 0 || !Writable(name)) return false;
        if (AliasName(id) == name) return true;
        return Change(s => s with { Aliases = With(s.Aliases, at, Aliases[at] with { NameBytes = name.Length == 0 ? null : _encoding.GetBytes(name) }) });
    }

    private bool Change(Func<QuestStoredStructure, QuestStoredStructure> change)
    {
        Current = Current with { Structure = change(Current.Structure) };
        return true;
    }

    private bool Writable(string text) => !text.Contains('\0') && _encoding.GetString(_encoding.GetBytes(text)) == text;

    private QuestStoredText? Stored(string text) => text.Length == 0 ? null : new QuestStoredText(null, _encoding.GetBytes(text));

    private string Show(string subrecord, QuestStoredText? text) => text switch
    {
        null => "",
        { MalformedBytes: not null } => "<unreadable text>",
        { StringId: { } id } => _lookup?.Invoke(subrecord, id) ?? $"<string {id}>",
        { InlineBytes: { } inline } => _encoding.GetString(inline),
        _ => "",
    };

    private static List<T> With<T>(IReadOnlyList<T> list, int at, T item)
    {
        var copy = list.ToList();
        copy[at] = item;
        return copy;
    }

    private static List<T>? Moved<T>(IReadOnlyList<T> list, int from, int to)
    {
        if (from < 0 || to < 0 || to >= list.Count) return null;
        var copy = list.ToList();
        var item = copy[from];
        copy.RemoveAt(from);
        copy.Insert(to, item);
        return copy;
    }
}

public sealed record QuestEditPlan(IReadOnlyList<QuestEdit> Edits, IReadOnlyList<string> Refused)
{
    public static QuestEditPlan Between(QuestDefinition before, QuestDefinition after, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(encoding);
        var planner = new Planner(encoding);
        planner.Run(before, after);
        return new QuestEditPlan(planner.Edits, planner.Refused);
    }

    private sealed class Planner(Encoding encoding)
    {
        public readonly List<QuestEdit> Edits = new();
        public readonly List<string> Refused = new();

        public void Run(QuestDefinition before, QuestDefinition after)
        {
            if (before.Key != after.Key) Refused.Add($"the edited quest is {after.Key}, not {before.Key}");
            if (before.StartGameEnabled != after.StartGameEnabled) Refused.Add("start game enabled has no quest writer");
            var old = before.Structure;
            var now = after.Structure;
            Section("stages", old.StagesSupported, () => Keyed("stage", old.Stages, now.Stages, stage => stage.Index,
                index => QuestEdit.RemoveStage(index), AddStage, ChangeStage, (index, to) => QuestEdit.ReorderStage(index, to)));
            Section("objectives", old.ObjectivesSupported, () => Keyed("objective", old.Objectives, now.Objectives, objective => objective.Index,
                index => QuestEdit.RemoveObjective(index), AddObjective, ChangeObjective, (index, to) => QuestEdit.ReorderObjective(index, to)));
            Section("aliases", old.AliasesSupported, () => Aliases(old.Aliases, now.Aliases));
            if (!ConditionsSame(old.ConditionLists, now.ConditionLists)) Refused.Add("condition lists have no quest writer");
        }

        private void Section(string name, bool supported, Action plan)
        {
            var start = Edits.Count;
            var refused = Refused.Count;
            plan();
            if (supported || (Edits.Count == start && Refused.Count == refused)) return;
            Edits.RemoveRange(start, Edits.Count - start);
            Refused.Add($"the quest {name} are not editable here (Radicle reports them as unsupported)");
        }

        private void Keyed<T, TKey>(string what, IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, TKey> key,
            Func<TKey, QuestEdit> remove, Action<T> add, Action<T, T> change, Func<TKey, int, QuestEdit> move) where TKey : notnull
        {
            var beforeKeys = before.Select(key).ToList();
            var afterKeys = after.Select(key).ToList();
            if (beforeKeys.Distinct().Count() != beforeKeys.Count || afterKeys.Distinct().Count() != afterKeys.Count)
            {
                Refused.Add($"a {what} id repeats, so edits cannot be matched to it");
                return;
            }

            var current = new List<TKey>();
            foreach (var old in before)
                if (afterKeys.Contains(key(old))) current.Add(key(old));
                else Edits.Add(remove(key(old)));
            foreach (var item in after)
            {
                var index = beforeKeys.IndexOf(key(item));
                if (index >= 0) change(before[index], item);
                else
                {
                    add(item);
                    current.Add(key(item));
                }
            }

            for (var to = 0; to < afterKeys.Count; to++)
            {
                if (EqualityComparer<TKey>.Default.Equals(current[to], afterKeys[to])) continue;
                Edits.Add(move(afterKeys[to], to));
                current.Remove(afterKeys[to]);
                current.Insert(to, afterKeys[to]);
            }
        }

        private void AddStage(QuestStoredStage stage)
        {
            if (stage.OpaqueByte != 0) Refused.Add($"new stage {stage.Index} carries an opaque byte no quest writer stores");
            CheckStartup(stage);
            Edits.Add(QuestEdit.AddStage(stage.Index, stage.Flags));
            Logs(stage.Index, Array.Empty<QuestStoredLog>(), stage.Logs);
        }

        private void CheckStartup(QuestStoredStage stage)
        {
            if (stage.IsStartup != ((stage.Flags & 2) != 0)) Refused.Add($"stage {stage.Index} startup mark disagrees with its flags, and Radicle derives the mark from flag bit 2");
        }

        private void ChangeStage(QuestStoredStage old, QuestStoredStage now)
        {
            if (old.OpaqueByte != now.OpaqueByte) Refused.Add($"stage {now.Index} opaque byte has no quest writer");
            if (old.Flags != now.Flags || old.IsStartup != now.IsStartup) CheckStartup(now);
            if (old.Flags != now.Flags) Edits.Add(QuestEdit.SetStageFlags(now.Index, now.Flags));
            Logs(now.Index, old.Logs, now.Logs);
        }

        private void Logs(ushort stage, IReadOnlyList<QuestStoredLog> old, IReadOnlyList<QuestStoredLog> now)
        {
            if (now.Count < old.Count)
            {
                Refused.Add($"stage {stage} loses log entries and no quest writer removes one");
                return;
            }

            for (var i = 0; i < now.Count; i++)
            {
                var previous = i < old.Count ? old[i] : null;
                if (previous is not null && previous.Flags == now[i].Flags && TextSame(previous.Text, now[i].Text) && BytesSame(previous.NoteBytes, now[i].NoteBytes)) continue;
                if (!TryText(previous?.Text, now[i].Text, $"stage {stage} log entry {i}", out var inline, out var id)) continue;
                string? note = null;
                if (!BytesSame(previous?.NoteBytes, now[i].NoteBytes))
                {
                    if (now[i].NoteBytes is null)
                    {
                        Refused.Add($"stage {stage} log entry {i} loses its note and no quest writer clears one");
                        continue;
                    }

                    note = encoding.GetString(now[i].NoteBytes!);
                }

                Edits.Add(previous is null
                    ? QuestEdit.AddLogEntry(stage, now[i].Flags, inline, id, note)
                    : QuestEdit.SetLogEntry(stage, i, now[i].Flags, inline, id, note));
            }
        }

        private void AddObjective(QuestStoredObjective objective)
        {
            if (TryText(null, objective.Text, $"objective {objective.Index}", out var inline, out var id))
                Edits.Add(QuestEdit.AddObjective(objective.Index, objective.Flags, inline, id));
            Targets(objective.Index, Array.Empty<QuestStoredTarget>(), objective.Targets);
        }

        private void ChangeObjective(QuestStoredObjective old, QuestStoredObjective now)
        {
            if (old.Flags != now.Flags || !TextSame(old.Text, now.Text))
                if (TryText(old.Text, now.Text, $"objective {now.Index}", out var inline, out var id))
                    Edits.Add(QuestEdit.SetObjective(now.Index, now.Flags, inline, id));
            Targets(now.Index, old.Targets, now.Targets);
        }

        private void Targets(ushort objective, IReadOnlyList<QuestStoredTarget> old, IReadOnlyList<QuestStoredTarget> now)
        {
            for (var i = 0; i < now.Count; i++)
            {
                if (i >= old.Count) Edits.Add(QuestEdit.AddTarget(objective, now[i].Alias, now[i].Flags, now[i].Keyword));
                else if (old[i] != now[i]) Edits.Add(QuestEdit.SetTarget(objective, i, now[i].Alias, now[i].Flags, now[i].Keyword));
            }

            for (var i = old.Count - 1; i >= now.Count; i--) Edits.Add(QuestEdit.RemoveTarget(objective, i));
        }

        private void Aliases(IReadOnlyList<QuestStoredAlias> old, IReadOnlyList<QuestStoredAlias> now)
        {
            if (old.Concat(now).Any(alias => alias.Id is null))
            {
                if (!old.SequenceEqual(now, AliasComparer.Instance)) Refused.Add("a quest with collection aliases has no alias writer keyed by id");
                return;
            }

            Keyed("alias", old, now, alias => alias.Id!.Value, id => QuestEdit.RemoveAlias(id),
                AddAlias, ChangeAlias, (id, to) => QuestEdit.ReorderAlias(id, to));
        }

        private void AddAlias(QuestStoredAlias alias)
        {
            if (!alias.Fill.Supported)
            {
                Refused.Add($"new alias {alias.Id} has fill data Radicle reports as unsupported, so it cannot be written");
                return;
            }
            Edits.Add(QuestEdit.AddAlias(ToEdit(alias)));
            if (alias.Packages.Count > 0) Edits.Add(QuestEdit.SetAliasPackages(alias.Id!.Value, alias.Packages));
        }

        private void ChangeAlias(QuestStoredAlias old, QuestStoredAlias now)
        {
            if (AliasComparer.Instance.Equals(old, now)) return;
            if (!AliasComparer.Instance.Equals(old with { Packages = now.Packages }, now))
            {
                var cleared = new List<string>();
                if (old.NameBytes is not null && now.NameBytes is null) cleared.Add("name");
                if (old.ForceIntoAlias is not null && now.ForceIntoAlias is null) cleared.Add("force into alias");
                if (old.ClosestToAlias is not null && now.ClosestToAlias is null) cleared.Add("closest to alias");
                if (old.Fill.Type != QuestFillType.None && now.Fill.Type == QuestFillType.None) cleared.Add("fill");
                if (cleared.Count > 0)
                {
                    Refused.Add($"alias {now.Id} clears its {string.Join(", ", cleared)} and a Radicle alias replace keeps members it does not write");
                    return;
                }
                if (!now.Fill.Supported)
                {
                    Refused.Add($"alias {now.Id} has fill data Radicle reports as unsupported, so it cannot be rewritten");
                    return;
                }
                Edits.Add(QuestEdit.ReplaceAlias(now.Id!.Value, ToEdit(now)));
            }
            if (!old.Packages.SequenceEqual(now.Packages)) Edits.Add(QuestEdit.SetAliasPackages(now.Id!.Value, now.Packages));
        }

        private QuestAliasEdit ToEdit(QuestStoredAlias alias) =>
            new(alias.Kind, alias.Id!.Value)
            {
                Name = alias.NameBytes is null ? null : encoding.GetString(alias.NameBytes),
                Flags = alias.Flags ?? 0,
                ForceIntoAlias = alias.ForceIntoAlias,
                ClosestToAlias = alias.ClosestToAlias,
                FillType = alias.Fill.Type,
                Target = alias.Fill.Target,
                SecondaryTarget = alias.Fill.SecondaryTarget,
                FillAlias = alias.Fill.Alias,
                CreateMode = alias.Fill.CreateMode,
                Level = alias.Fill.Level ?? 0,
                NearType = alias.Fill.NearType,
                Event = alias.Fill.Event,
                EventData = alias.Fill.EventData,
                CollectionEntries = alias.CollectionEntries,
            };

        private bool TryText(QuestStoredText? old, QuestStoredText? now, string where, out string? inline, out uint? id)
        {
            inline = null;
            id = null;
            if (TextSame(old, now)) return true;
            var reason = now switch
            {
                null => "loses its text and no quest writer clears one",
                { MalformedBytes: not null } => "text is malformed and cannot be written",
                { StringId: null, InlineBytes: null } => "text is empty and no quest writer clears one",
                _ => null,
            };
            if (reason is not null)
            {
                Refused.Add($"{where} {reason}");
                return false;
            }

            id = now!.StringId;
            if (id is null) inline = encoding.GetString(now.InlineBytes!);
            return true;
        }

        private static bool TextSame(QuestStoredText? a, QuestStoredText? b) =>
            a is null ? b is null : b is not null && a.StringId == b.StringId && BytesSame(a.InlineBytes, b.InlineBytes) && BytesSame(a.MalformedBytes, b.MalformedBytes);

        private static bool BytesSame(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

        private static bool ConditionsSame(IReadOnlyList<QuestStoredConditionList> a, IReadOnlyList<QuestStoredConditionList> b) =>
            a.Count == b.Count && a.Zip(b).All(pair =>
                pair.First.Scope == pair.Second.Scope && pair.First.Primary == pair.Second.Primary && pair.First.Secondary == pair.Second.Secondary
                && pair.First.Supported == pair.Second.Supported && pair.First.Conditions.Count == pair.Second.Conditions.Count
                && pair.First.Conditions.Zip(pair.Second.Conditions).All(c => ConditionSame(c.First, c.Second)));

        private static bool ConditionSame(QuestStoredCondition a, QuestStoredCondition b) =>
            (a with { Parameter1Bytes = null, Parameter2Bytes = null }) == (b with { Parameter1Bytes = null, Parameter2Bytes = null })
            && BytesSame(a.Parameter1Bytes, b.Parameter1Bytes) && BytesSame(a.Parameter2Bytes, b.Parameter2Bytes);

        private sealed class AliasComparer : IEqualityComparer<QuestStoredAlias>
        {
            public static readonly AliasComparer Instance = new();

            public bool Equals(QuestStoredAlias? a, QuestStoredAlias? b) =>
                a is null || b is null ? a is null && b is null
                    : a.Kind == b.Kind && a.Id == b.Id && BytesSame(a.NameBytes, b.NameBytes) && a.Flags == b.Flags
                      && a.ForceIntoAlias == b.ForceIntoAlias && a.ClosestToAlias == b.ClosestToAlias && a.Fill == b.Fill
                      && a.CollectionEntries.SequenceEqual(b.CollectionEntries) && a.Packages.SequenceEqual(b.Packages);

            public int GetHashCode(QuestStoredAlias alias) => HashCode.Combine(alias.Kind, alias.Id);
        }
    }
}

public sealed record QuestEdit(string Name, Func<PluginFile, RadicleKey, bool> Apply)
{
    public static QuestEdit AddStage(ushort index, byte flags) =>
        new($"add stage {index}", (p, q) => p.AddQuestStage(q, index, flags));

    public static QuestEdit SetStageFlags(ushort index, byte flags) =>
        new($"set stage {index} flags", (p, q) => p.SetQuestStageFlags(q, index, flags));

    public static QuestEdit RemoveStage(ushort index) =>
        new($"remove stage {index}", (p, q) => p.RemoveQuestStage(q, index));

    public static QuestEdit ReorderStage(ushort index, int to) =>
        new($"move stage {index}", (p, q) => p.ReorderQuestStage(q, index, to));

    public static QuestEdit AddLogEntry(ushort stage, byte flags, string? inlineText = null, uint? textStringId = null, string? note = null) =>
        new($"add log entry to stage {stage}", (p, q) => p.AddQuestLogEntry(q, stage, flags, inlineText, textStringId, note));

    public static QuestEdit BindFragment(ushort stage, int logIndex, string script, string function) =>
        new($"bind fragment to log entry {logIndex} of stage {stage}", (p, q) => p.AddQuestFragment(q, stage, logIndex, script, function));

    public static QuestEdit SetLogEntry(ushort stage, int logIndex, byte flags, string? inlineText = null, uint? textStringId = null, string? note = null) =>
        new($"set log entry {logIndex} of stage {stage}", (p, q) => p.SetQuestLogEntry(q, stage, logIndex, flags, inlineText, textStringId, note));

    public static QuestEdit AddObjective(ushort index, uint flags, string? inlineText = null, uint? textStringId = null) =>
        new($"add objective {index}", (p, q) => p.AddQuestObjective(q, index, flags, inlineText, textStringId));

    public static QuestEdit SetObjective(ushort index, uint flags, string? inlineText = null, uint? textStringId = null) =>
        new($"set objective {index}", (p, q) => p.SetQuestObjective(q, index, flags, inlineText, textStringId));

    public static QuestEdit RemoveObjective(ushort index) =>
        new($"remove objective {index}", (p, q) => p.RemoveQuestObjective(q, index));

    public static QuestEdit ReorderObjective(ushort index, int to) =>
        new($"move objective {index}", (p, q) => p.ReorderQuestObjective(q, index, to));

    public static QuestEdit AddTarget(ushort objective, int alias, uint flags, RadicleKey? keyword = null) =>
        new($"add target to objective {objective}", (p, q) => p.AddQuestObjectiveTarget(q, objective, alias, flags, keyword));

    public static QuestEdit SetTarget(ushort objective, int targetIndex, int alias, uint flags, RadicleKey? keyword = null) =>
        new($"set target {targetIndex} of objective {objective}", (p, q) => p.SetQuestObjectiveTarget(q, objective, targetIndex, alias, flags, keyword));

    public static QuestEdit RemoveTarget(ushort objective, int targetIndex) =>
        new($"remove target {targetIndex} of objective {objective}", (p, q) => p.RemoveQuestObjectiveTarget(q, objective, targetIndex));

    public static QuestEdit AddAlias(QuestAliasEdit alias) =>
        new($"add alias {alias.Id}", (p, q) => p.AddQuestAlias(q, alias));

    public static QuestEdit ReplaceAlias(uint aliasId, QuestAliasEdit alias) =>
        new($"replace alias {aliasId}", (p, q) => p.ReplaceQuestAlias(q, aliasId, alias));

    public static QuestEdit RemoveAlias(uint aliasId) =>
        new($"remove alias {aliasId}", (p, q) => p.RemoveQuestAlias(q, aliasId));

    public static QuestEdit ReorderAlias(uint aliasId, int to) =>
        new($"move alias {aliasId}", (p, q) => p.ReorderQuestAlias(q, aliasId, to));

    public static QuestEdit SetAliasPackages(uint aliasId, IReadOnlyList<RadicleKey> packages) =>
        new($"set packages of alias {aliasId}", (p, q) => p.SetQuestAliasPackages(q, aliasId, packages));
}

public static class QuestWriteback
{
    public static WritebackResult Save(string pluginPath, QuestDefinition before, QuestDefinition after, Encoding encoding, RadicleEnvironment? env = null)
    {
        var plan = QuestEditPlan.Between(before, after, encoding);
        if (plan.Refused.Count > 0) return new WritebackResult(false, $"Cannot save {before.Key}: {string.Join("; ", plan.Refused)}.");
        return Commit(pluginPath, before.Key, plan.Edits, env);
    }

    public static WritebackResult Commit(string pluginPath, RadicleKey quest, IReadOnlyList<QuestEdit> edits, RadicleEnvironment? env = null)
    {
        if (edits.Count == 0) return new WritebackResult(true, "No changes to save.");

        try
        {
            using var plugin = File.Exists(pluginPath) ? PluginFile.Read(pluginPath) : PluginFile.Create(Path.GetFileName(pluginPath));
            if (env?.Winner(quest) is { } winner)
            {
                if (env.Info(winner).Signature != "QUST") return new WritebackResult(false, $"{quest} is not a quest.");
                plugin.CopyRecordVersion(env, winner);
            }

            foreach (var edit in edits)
                if (!edit.Apply(plugin, quest))
                    return new WritebackResult(false, $"Quest edit '{edit.Name}' found no target on {quest}; nothing was written.");

            if (env != null) plugin.SortMasters(env);
            plugin.Write(pluginPath);
            return new WritebackResult(true, $"Saved {edits.Count} quest edits to {Path.GetFileName(pluginPath)}.");
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException)
        {
            return new WritebackResult(false, $"Could not write {Path.GetFileName(pluginPath)}: {ex.Message}");
        }
    }
}
