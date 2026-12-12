using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Combat
{
public enum AddictionPhase
{
    None,
    Buffed,
    Withdrawing,
}

public readonly record struct AddictionState(string ChemId, string? GroupKey, AddictionPhase Phase);

public readonly record struct ChemWithdrawal(string GroupKey, string ActorValue, double Amount);

public readonly record struct ChemDefinition(
    string ChemId,
    string GroupKey,
    double AddictionChance,
    IReadOnlyList<ChemWithdrawal> Withdrawal,
    bool CuresAddiction = false,
    string? EffectGroupKey = null)
{
    public static ChemDefinition None => default;
}

public interface IChemRecords
{
    ChemDefinition? Of(string itemId);
}

public sealed class ChemAddictionTracker
{
    private readonly List<AddictionState> _states = [];

    public IReadOnlyList<AddictionState> States => _states;

    public bool IsAddicted(string groupKey) => _states.Exists(state => Same(state.GroupKey ?? state.ChemId, groupKey));

    public bool TryGet(string groupKey, out AddictionState state)
    {
        var index = _states.FindIndex(s => Same(s.GroupKey ?? s.ChemId, groupKey));
        state = index < 0 ? default : _states[index];
        return index >= 0;
    }

    public bool RollAddiction(ChemDefinition chem, double roll)
    {
        if (string.IsNullOrWhiteSpace(chem.ChemId)) return false;
        var group = GroupOf(chem);
        if (IsAddicted(group)) return false;
        if (!double.IsFinite(chem.AddictionChance) || chem.AddictionChance <= 0 || chem.AddictionChance > 1) return false;
        if (!double.IsFinite(roll) || roll < 0 || roll >= 1) return false;
        if (roll >= chem.AddictionChance) return false;
        _states.Add(new AddictionState(chem.ChemId, GroupOf(chem), AddictionPhase.Buffed));
        return true;
    }

    public bool SuppressWithdrawal(string groupKey)
    {
        var index = _states.FindIndex(s => Same(s.GroupKey ?? s.ChemId, groupKey));
        if (index < 0 || _states[index].Phase == AddictionPhase.Buffed) return false;
        _states[index] = _states[index] with { Phase = AddictionPhase.Buffed };
        return true;
    }

    public bool BeginWithdrawal(string groupKey)
    {
        var index = _states.FindIndex(s => Same(s.GroupKey ?? s.ChemId, groupKey));
        if (index < 0 || _states[index].Phase != AddictionPhase.Buffed) return false;
        _states[index] = _states[index] with { Phase = AddictionPhase.Withdrawing };
        return true;
    }

    public int Cure(string? groupKey = null)
    {
        if (string.IsNullOrWhiteSpace(groupKey))
        {
            var count = _states.Count;
            _states.Clear();
            return count;
        }
        var removed = _states.RemoveAll(s => Same(s.GroupKey ?? s.ChemId, groupKey));
        return removed;
    }

    public void Restore(IReadOnlyList<AddictionState> states)
    {
        _states.Clear();
        if (states is null) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var state in states)
        {
            if (string.IsNullOrWhiteSpace(state.ChemId) || !Enum.IsDefined(state.Phase) || state.Phase == AddictionPhase.None) continue;
            var group = string.IsNullOrWhiteSpace(state.GroupKey) ? state.ChemId : state.GroupKey;
            if (!seen.Add(group)) continue;
            _states.Add(new AddictionState(state.ChemId, group, state.Phase));
        }
    }

    internal static string GroupOf(ChemDefinition chem) => string.IsNullOrWhiteSpace(chem.GroupKey) ? chem.ChemId : chem.GroupKey;

    internal static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
}
