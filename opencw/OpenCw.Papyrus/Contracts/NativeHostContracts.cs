using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IEnableNativeHost
{
    void SetEnabled(string reference, bool enabled);
    bool CanDelete { get; }
    void DeleteReference(string reference);
    bool CanQueryEnabled { get; }
    bool IsEnabled(string reference);
    bool CanResolveAlias { get; }
    string? ResolveAlias(string quest, int aliasId);
}

public interface IActivationNativeHost
{
    void SetBlocked(string reference, bool blocked, bool defaultProcessingOnly);
    bool IsBlocked(string reference);
    bool CanResolveAlias { get; }
    string? ResolveAlias(string quest, int aliasId);
}

public interface IAliasReferenceHost
{
    EngineObjectReference? ResolveReference(string key);
}

public interface IAliasLocationSource
{
    bool TryLocationOfAlias(string quest, int alias, out string? location);
}

public interface ILooksMenuNativeHost
{
    bool Open(int mode, Action closed);
}

public interface IReferenceActivationHost
{
    string? ResolveAlias(string quest, int alias);
    bool ProcessDefault(string refKey, PapyrusValue activator, bool defaultOnly);
}

public interface IReferenceLocationWorkshopHost
{
    bool IsWithinBuildableArea(string workshopKey, string targetKey);
    void Log(string message);
}

public interface IWorkshopNativeHost
{
    string? WorkshopKey(string refKey);
    IReadOnlyDictionary<string, int>? ComponentYield(string itemKey);
    IReadOnlyList<string> ObjectsOwnedBy(string workshopKey, string actorKey);
}

public interface IActorFactions
{
    int? Rank(string actor, string faction);
    void SetRank(string actor, string faction, int rank);
    void Leave(string actor, string faction);
}

public interface IFactionNativeHost
{
    bool IsPlayer(string actor);
    int RankOf(string faction);
    bool SetRank(string faction, int rank);
    bool Leave(string faction);
    IActorFactions? Actors { get; }
}

public interface IPerkNativeHost
{
    bool IsPlayer(string actor);
    bool Has(string perk);
    bool Add(string perk);
    bool Remove(string perk);
}

public interface ITeammateNativeHost
{
    void SetTeammate(string actor, bool on);
    bool IsTeammate(string actor);
    void GiveXp(string actor, bool on);
}

public interface IXpNativeHost
{
    void Reward(long amount, bool direct);
    long TotalForLevel(int level);
}

public interface IActorCombatHost
{
    EquipSlot? SlotOf(string itemKey);
    IReadOnlyCollection<string>? RecordKeywords(string itemKey);
    void OnEquip(string actor, string? item);
}

internal sealed class DelegateActorCombatHost(
    EquipSlotReader slotOf,
    Func<string, IReadOnlyCollection<string>?> recordKeywords,
    Action<string, string?>? onEquip) : IActorCombatHost
{
    public EquipSlot? SlotOf(string itemKey) => slotOf(itemKey);
    public IReadOnlyCollection<string>? RecordKeywords(string itemKey) => recordKeywords(itemKey);
    public void OnEquip(string actor, string? item) => onEquip?.Invoke(actor, item);
}

internal sealed record FactionNativeHost(Func<string, bool> IsPlayer, Func<string, int> RankOf, Func<string, int, bool> SetRank, Func<string, bool> Leave, IActorFactions? Actors = null) : IFactionNativeHost
{
    bool IFactionNativeHost.IsPlayer(string actor) => IsPlayer(actor);
    int IFactionNativeHost.RankOf(string faction) => RankOf(faction);
    bool IFactionNativeHost.SetRank(string faction, int rank) => SetRank(faction, rank);
    bool IFactionNativeHost.Leave(string faction) => Leave(faction);
}

public sealed record PerkNativeHost(Func<string, bool> IsPlayer, Func<string, bool> Has, Func<string, bool> Add, Func<string, bool> Remove) : IPerkNativeHost
{
    bool IPerkNativeHost.IsPlayer(string actor) => IsPlayer(actor);
    bool IPerkNativeHost.Has(string perk) => Has(perk);
    bool IPerkNativeHost.Add(string perk) => Add(perk);
    bool IPerkNativeHost.Remove(string perk) => Remove(perk);
}

public sealed record TeammateNativeHost(Action<string, bool> SetTeammate, Func<string, bool> IsTeammate, Action<string, bool>? GiveXp = null) : ITeammateNativeHost
{
    void ITeammateNativeHost.SetTeammate(string actor, bool on) => SetTeammate(actor, on);
    bool ITeammateNativeHost.IsTeammate(string actor) => IsTeammate(actor);
    void ITeammateNativeHost.GiveXp(string actor, bool on) => GiveXp?.Invoke(actor, on);
}

public sealed record XpNativeHost(Action<long, bool> Reward, Func<int, long> TotalForLevel) : IXpNativeHost
{
    void IXpNativeHost.Reward(long amount, bool direct) => Reward(amount, direct);
    long IXpNativeHost.TotalForLevel(int level) => TotalForLevel(level);
}
