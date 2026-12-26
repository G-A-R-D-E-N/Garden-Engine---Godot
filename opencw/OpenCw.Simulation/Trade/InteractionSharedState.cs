using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Interaction
{
public enum CompanionState { Follow, Wait }

public enum CompanionDistance { Near, Medium, Far }

public enum CompanionStance { Defensive, Aggressive }

public sealed record CompanionSpot(string Cell, float X, float Y, float Z);

public sealed record CompanionEntry(string RefKey, string BaseKey, CompanionState State, CompanionDistance Distance, CompanionStance Stance, double? Affinity = null, CompanionSpot? Spot = null);

public sealed class CompanionRoster
{
    private readonly HashSet<string> _hasBeen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _disallowed = new(StringComparer.Ordinal);
    private CompanionEntry? _current;

    public event Action? Changed;

    public event Action<string>? Released;

    public CompanionEntry? Current => _current;

    public bool IsCompanion(string refKey) => refKey.Length > 0 && _current?.RefKey == refKey;

    public bool IsTeammate(string refKey, bool setByScript) => setByScript || IsCompanion(refKey);

    public bool HasBeenCompanion(string refKey) => _hasBeen.Contains(refKey);

    public bool IsDisallowed(string refKey) => _disallowed.Contains(refKey);

    public void SetDisallowed(string refKey, bool disallowed)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        if (disallowed) _disallowed.Add(refKey);
        else _disallowed.Remove(refKey);
    }

    public bool Recruit(string refKey, string baseKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(refKey);
        ArgumentException.ThrowIfNullOrEmpty(baseKey);
        if (_disallowed.Contains(refKey) || IsCompanion(refKey)) return false;
        var displaced = _current?.RefKey;
        _current = new CompanionEntry(refKey, baseKey, CompanionState.Follow, CompanionDistance.Medium, CompanionStance.Defensive);
        _hasBeen.Add(refKey);
        if (!refKey.StartsWith(SpawnedActorRow.DynamicPrefix, StringComparison.Ordinal)) PlacedRows.Actors.Remove(refKey);
        Changed?.Invoke();
        if (displaced is not null) Released?.Invoke(displaced);
        return true;
    }

    public bool Dismiss(string refKey)
    {
        if (!IsCompanion(refKey)) return false;
        _current = null;
        Changed?.Invoke();
        Released?.Invoke(refKey);
        return true;
    }

    public bool Configure(string refKey, CompanionState state, CompanionDistance distance, CompanionStance stance)
    {
        if (_current is not { } entry || !IsCompanion(refKey)) return false;
        _current = entry with { State = state, Distance = distance, Stance = stance, Spot = state == CompanionState.Wait ? entry.Spot : null };
        Changed?.Invoke();
        return true;
    }

    public bool SetSpot(string refKey, CompanionSpot spot)
    {
        if (_current is not { State: CompanionState.Wait } entry || !IsCompanion(refKey)) return false;
        _current = entry with { Spot = spot };
        Changed?.Invoke();
        return true;
    }

    public bool SetAffinity(string refKey, double? affinity)
    {
        if (!IsCompanion(refKey) || affinity is { } value && !double.IsFinite(value)) return false;
        if (_current!.Affinity == affinity) return false;
        _current = _current with { Affinity = affinity };
        Changed?.Invoke();
        return true;
    }

    public void Restore(CompanionEntry? entry)
    {
        _current = entry;
        if (entry is not null) _hasBeen.Add(entry.RefKey);
        Changed?.Invoke();
    }

    public void Clear()
    {
        _current = null;
        _hasBeen.Clear();
        _disallowed.Clear();
        Changed?.Invoke();
    }
}

public static class PowerArmorParts
{
    public const int Count = 6;
    public const string NoPowerWarning = "No power";
    public const double FullCondition = 1;

    public const double DefaultLowConditionFraction = 0.25;

    public static readonly IReadOnlyDictionary<string, PowerArmorPartId> Keywords = new Dictionary<string, PowerArmorPartId>(StringComparer.OrdinalIgnoreCase)
    {
        ["dn_PowerArmor_Helmet"] = PowerArmorPartId.Head,
        ["dn_PowerArmor_Torso"] = PowerArmorPartId.Torso,
        ["dn_PowerArmor_LeftArm"] = PowerArmorPartId.LeftArm,
        ["dn_PowerArmor_RightArm"] = PowerArmorPartId.RightArm,
        ["dn_PowerArmor_LeftLeg"] = PowerArmorPartId.LeftLeg,
        ["dn_PowerArmor_RightLeg"] = PowerArmorPartId.RightLeg,
    };

    public static IReadOnlyList<PowerArmorPartId> Present(IEnumerable<IEnumerable<string>> pieceKeywordNames)
    {
        ArgumentNullException.ThrowIfNull(pieceKeywordNames);
        var present = new List<PowerArmorPartId>();
        foreach (var piece in pieceKeywordNames)
            if (PartOf(piece) is { } part && !present.Contains(part)) present.Add(part);
        return present;
    }

    public static PowerArmorPartId? PartOf(IEnumerable<string> keywordEditorIds)
    {
        ArgumentNullException.ThrowIfNull(keywordEditorIds);
        foreach (var id in keywordEditorIds)
            if (id is not null && Keywords.TryGetValue(id, out var part)) return part;
        return null;
    }

    public static PowerArmorPartId? PartOfNames(IEnumerable<string> keywordEditorIds) => PartOf(keywordEditorIds);
}

public static class NpcStates
{
    public const int NormalKnock = 0;
    public const int DownKnock = 7;
    public const int SneakingStance = 1;

    public static bool KnockedOut(int knockState) => knockState != NormalKnock && knockState != DownKnock;

    public static bool IsSneaking(int stance, bool swimming, bool inPowerArmor) =>
        stance == SneakingStance && (!swimming || inPowerArmor);
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
public enum BarterSide
{
    Player,
    Vendor,
}

public sealed record BarterStack(string Id, string Name, int Count, ItemState? State = null)
{
    public TradeCategory Category { get; init; } = TradeCategory.Misc;
}

public sealed record BarterLine(BarterSide Side, string ItemId, int Count, ItemState? State = null);

public sealed record BarterQuote(int PlayerNet, bool CanCommit, string Refusal = "");
}
