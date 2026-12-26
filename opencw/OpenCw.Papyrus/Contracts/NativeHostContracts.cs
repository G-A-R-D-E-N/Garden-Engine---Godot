using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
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
    void SetMenuSpouses(string? femaleRefKey, string? maleRefKey) { }
    void SetMenuVendor(string? menuTarget, string? vendor) { }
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
    IReadOnlyList<string> Followers() => throw new InvalidOperationException("Garden cannot list the player teammates");
}

public interface IXpNativeHost
{
    void Reward(long amount, bool direct);
    long TotalForLevel(int level);
    void AddPerkPoints(int points) => throw new InvalidOperationException("Garden cannot add perk points");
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

public sealed record XpNativeHost(Action<long, bool> Reward, Func<int, long> TotalForLevel, Action<int>? PerkPoints = null) : IXpNativeHost
{
    void IXpNativeHost.AddPerkPoints(int points) => (PerkPoints ?? throw new InvalidOperationException("Garden cannot add perk points"))(points);
    void IXpNativeHost.Reward(long amount, bool direct) => Reward(amount, direct);
    long IXpNativeHost.TotalForLevel(int level) => TotalForLevel(level);
}

public interface IEngineServicesSource
{
    IEngineServices? Services { get; }
}

public interface IFormPlacer
{
    bool Supports(string baseFormKey);
    string? Place(string receiverRefKey, string baseFormKey);
    string? ScriptType(string baseFormKey) => null;
}

public interface IObjectStateNativeHost
{
    bool CanSetLocked { get; }
    bool CanReadLocked { get; }
    bool CanReadLockBroken => false;
    bool CanSetLockLevel { get; }
    bool CanReadLockLevel { get; }
    bool CanSetActivateTextOverride { get; }
    bool CanPlayGamebryoAnimation { get; }
    bool CanSetFactionRelation { get; }
    void SetLocked(string key, bool locked, bool asOwner);
    bool IsLocked(string key);
    bool IsLockBroken(string key) => false;
    void SetLockLevel(string key, int level);
    int GetLockLevel(string key);
    void SetActivateTextOverride(string key, string? message);
    bool PlayGamebryoAnimation(string key, string animation, bool startOver, double ease);
    void SetFactionRelation(string left, string right, string relation, bool selfFlag, bool otherFlag);
}

public static class LooksMenuConstants
{
    public const string MenuName = "LooksMenu";
    public const string SpecialMenuName = "SPECIALMenu";
    public const string EventKind = "MenuOpenCloseEvent";
    public const string LooksMenuEventKind = "LooksMenuEvent";
}

public sealed class AliasReferenceCallbacks(Func<string, EngineObjectReference?> reference) : IAliasReferenceHost
{
    public EngineObjectReference? ResolveReference(string key) => reference(key);
}

internal sealed class DelegateEnableHost(Action<string, bool> setEnabled, Action<string>? deleteReference,
    Func<string, bool>? isEnabled, Func<string, int, string?>? resolveAlias) : IEnableNativeHost
{
    public void SetEnabled(string reference, bool enabled) => setEnabled(reference, enabled);
    public bool CanDelete => deleteReference is not null;
    public void DeleteReference(string reference) => deleteReference!(reference);
    public bool CanQueryEnabled => isEnabled is not null;
    public bool IsEnabled(string reference) => isEnabled!(reference);
    public bool CanResolveAlias => resolveAlias is not null;
    public string? ResolveAlias(string quest, int aliasId) => resolveAlias?.Invoke(quest, aliasId);
}

internal sealed class DelegateActivationHost(Action<string, bool, bool> setBlock, Func<string, bool> isBlocked,
    Func<string, int, string?>? resolveAlias) : IActivationNativeHost
{
    public void SetBlocked(string reference, bool blocked, bool defaultProcessingOnly) => setBlock(reference, blocked, defaultProcessingOnly);
    public bool IsBlocked(string reference) => isBlocked(reference);
    public bool CanResolveAlias => resolveAlias is not null;
    public string? ResolveAlias(string quest, int aliasId) => resolveAlias?.Invoke(quest, aliasId);
}

internal sealed class DelegateLooksMenuHost(Func<int, Action, bool> open) : ILooksMenuNativeHost
{
    public bool Open(int mode, Action closed) => open(mode, closed);
}

public sealed class ObjectStateHostCallbacks : IObjectStateNativeHost
{
    public Action<string, bool, bool>? SetLocked { get; init; }
    public Func<string, bool>? IsLocked { get; init; }
    public Func<string, bool>? IsLockBroken { get; init; }
    public Action<string, int>? SetLockLevel { get; init; }
    public Func<string, int>? GetLockLevel { get; init; }
    public Action<string, string?>? SetActivateTextOverride { get; init; }
    public Func<string, string, bool, double, bool>? PlayGamebryoAnimation { get; init; }
    public Action<string, string, string, bool, bool>? SetFactionRelation { get; init; }

    bool IObjectStateNativeHost.CanSetLocked => SetLocked is not null;
    bool IObjectStateNativeHost.CanReadLocked => IsLocked is not null;
    bool IObjectStateNativeHost.CanReadLockBroken => IsLockBroken is not null;
    bool IObjectStateNativeHost.CanSetLockLevel => SetLockLevel is not null;
    bool IObjectStateNativeHost.CanReadLockLevel => GetLockLevel is not null;
    bool IObjectStateNativeHost.CanSetActivateTextOverride => SetActivateTextOverride is not null;
    bool IObjectStateNativeHost.CanPlayGamebryoAnimation => PlayGamebryoAnimation is not null;
    bool IObjectStateNativeHost.CanSetFactionRelation => SetFactionRelation is not null;
    void IObjectStateNativeHost.SetLocked(string key, bool locked, bool asOwner) => SetLocked!(key, locked, asOwner);
    bool IObjectStateNativeHost.IsLocked(string key) => IsLocked!(key);
    bool IObjectStateNativeHost.IsLockBroken(string key) => IsLockBroken!(key);
    void IObjectStateNativeHost.SetLockLevel(string key, int level) => SetLockLevel!(key, level);
    int IObjectStateNativeHost.GetLockLevel(string key) => GetLockLevel!(key);
    void IObjectStateNativeHost.SetActivateTextOverride(string key, string? message) => SetActivateTextOverride!(key, message);
    bool IObjectStateNativeHost.PlayGamebryoAnimation(string key, string animation, bool startOver, double ease) => PlayGamebryoAnimation!(key, animation, startOver, ease);
    void IObjectStateNativeHost.SetFactionRelation(string left, string right, string relation, bool selfFlag, bool otherFlag) => SetFactionRelation!(left, right, relation, selfFlag, otherFlag);
}

public sealed class ServiceEnableHost(IEnableNativeHost inner, IEngineServicesSource session) : IEnableNativeHost
{
    public void SetEnabled(string reference, bool enabled)
    {
        if (!Live(enabled ? "ObjectReference.Enable" : "ObjectReference.Disable").WorldMutation.SetReferenceEnabled(reference, enabled, true))
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, enabled ? "ObjectReference.Enable" : "ObjectReference.Disable",
                "the world service declined the enable state change", RefusalReason.BlockedByState);
    }

    private IEngineServices Live(string operation) =>
        session.Services ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation, "IEngineServices", RefusalReason.MissingService);

    public bool CanDelete => inner.CanDelete;

    public void DeleteReference(string reference) => inner.DeleteReference(reference);

    public bool CanQueryEnabled => inner.CanQueryEnabled;

    public bool IsEnabled(string reference) => Live("ObjectReference.IsEnabled").WorldQuery.IsReferenceEnabled(reference);

    public bool CanResolveAlias => inner.CanResolveAlias;

    public string? ResolveAlias(string quest, int aliasId) => inner.ResolveAlias(quest, aliasId);
}
