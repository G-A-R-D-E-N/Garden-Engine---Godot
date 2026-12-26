using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Combat;

public sealed class CombatGroups
{
    private sealed class Record(CombatTargetMemory memory)
    {
        public CombatTargetMemory Memory { get; } = memory;
        public HashSet<string> Seers { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Group
    {
        public HashSet<string> Members { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Fleeing { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Record> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, Group> _byMember = new(StringComparer.OrdinalIgnoreCase);
    private ulong _frame = ulong.MaxValue;

    public double Now { get; private set; }

    public void Advance(ulong frame, double delta)
    {
        if (frame == _frame) return;
        _frame = frame;
        Now += delta;
    }

    public bool Contains(string member) => _byMember.ContainsKey(member);

    public bool HasAllies(string member) => _byMember.TryGetValue(member, out var group) && group.Members.Count > 1;

    public IReadOnlyList<string> MembersOf(string member) =>
        _byMember.TryGetValue(member, out var group) ? new List<string>(group.Members) : [member];

    public CombatTargetMemory? Find(string member, string target) => RecordOf(member, target)?.Memory;

    public CombatTargetMemory Track(string member, string target, CombatMemoryRules rules, Vector3 seed)
    {
        var group = GroupOf(member);
        if (!group.Targets.TryGetValue(target, out var record))
            group.Targets[target] = record = new Record(new CombatTargetMemory(rules, seed, Now));
        return record.Memory;
    }

    public void Sighted(string member, string target, Vector3 position, bool fighting)
    {
        if (Find(member, target) is { } memory && (fighting && !HasAllies(member) || memory.State(Now, false) == CombatMemoryState.Dropped))
            memory.Detect(position, Now);
    }

    public void Update(string member, string target, Vector3 observer, Vector3 position, bool sees)
    {
        if (RecordOf(member, target) is not { } record) return;
        foreach (var other in _byMember[member].Targets.Values) other.Seers.Remove(member);
        if (sees) record.Seers.Add(member);
        else if (record.Seers.Count > 0) return;
        record.Memory.Update(observer, position, sees, Now);
    }

    public CombatMemoryState State(string member, string target, bool fleeing)
    {
        if (RecordOf(member, target) is not { } record) return CombatMemoryState.Untracked;
        var group = _byMember[member];
        if (fleeing) group.Fleeing.Add(member);
        else group.Fleeing.Remove(member);
        return record.Memory.State(Now, group.Fleeing.Count == group.Members.Count);
    }

    public void Join(string helper, string ally)
    {
        var into = GroupOf(ally);
        var from = GroupOf(helper);
        if (into == from) return;
        if (from.Members.Count > into.Members.Count) (into, from) = (from, into);
        foreach (var member in from.Members)
        {
            into.Members.Add(member);
            _byMember[member] = into;
        }
        into.Fleeing.UnionWith(from.Fleeing);
        foreach (var (target, record) in from.Targets)
        {
            if (!into.Targets.TryGetValue(target, out var held))
            {
                into.Targets[target] = record;
                continue;
            }
            var (fresh, stale) = record.Memory.UpdatedAt > held.Memory.UpdatedAt ? (record, held) : (held, record);
            fresh.Seers.UnionWith(stale.Seers);
            into.Targets[target] = fresh;
        }
    }

    public void Leave(string member)
    {
        if (!_byMember.Remove(member, out var group)) return;
        group.Members.Remove(member);
        group.Fleeing.Remove(member);
        foreach (var record in group.Targets.Values) record.Seers.Remove(member);
    }

    private Record? RecordOf(string member, string target) =>
        _byMember.TryGetValue(member, out var group) && group.Targets.TryGetValue(target, out var record) ? record : null;

    private Group GroupOf(string member)
    {
        if (_byMember.TryGetValue(member, out var group)) return group;
        group = new Group();
        group.Members.Add(member);
        return _byMember[member] = group;
    }
}
