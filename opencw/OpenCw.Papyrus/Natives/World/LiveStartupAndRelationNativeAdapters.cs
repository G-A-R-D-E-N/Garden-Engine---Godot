using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class LiveStartupAndRelationNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "GetDifficulty"),
        new("InstanceNamingRules", "MergeWith"),
        new("ObjectReference", "SetLockLevel"),
        new("Faction", "SetEnemy"),
        new("Faction", "SetAlly"),
    };

    [PapyrusNative("Game", "GetDifficulty", IsGlobal = true)]
    public static int GetDifficulty(IActorStateService actors) => actors.GetDifficulty();

    [PapyrusNative("InstanceNamingRules", "MergeWith")]
    public static void MergeWith(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, EngineValue source)
    {
        var targetKey = FormKey(receiver, "InstanceNamingRules.MergeWith");
        if (source.Kind == EngineValueKind.None) return;
        world.MergeNamingRules(targetKey, FormKey(source, "InstanceNamingRules.MergeWith"));
    }

    [PapyrusNative("ObjectReference", "SetLockLevel")]
    public static void SetLockLevel(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, int lockLevel) =>
        world.SetLockLevel(RefKey(receiver, "ObjectReference.SetLockLevel"), lockLevel);

    [PapyrusNative("Faction", "SetEnemy")]
    public static void SetEnemy(IFactionService factions, [PapyrusReceiver] EngineValue receiver, EngineValue other,
        bool selfIsNeutralToOther = false, bool otherIsNeutralToSelf = false)
    {
        var left = FormKey(receiver, "Faction.SetEnemy");
        if (other.Kind == EngineValueKind.None) return;
        SetDirectional(factions, left, FormKey(other, "Faction.SetEnemy"), enemy: true, selfIsNeutralToOther, otherIsNeutralToSelf);
    }

    [PapyrusNative("Faction", "SetAlly")]
    public static void SetAlly(IFactionService factions, [PapyrusReceiver] EngineValue receiver, EngineValue other,
        bool selfIsFriendToOther = false, bool otherIsFriendToSelf = false)
    {
        var left = FormKey(receiver, "Faction.SetAlly");
        if (other.Kind == EngineValueKind.None) return;
        SetDirectional(factions, left, FormKey(other, "Faction.SetAlly"), enemy: false, selfIsFriendToOther, otherIsFriendToSelf);
    }

    private static void SetDirectional(IFactionService factions, string self, string other, bool enemy, bool selfDowngraded, bool otherDowngraded)
    {
        ApplyDirection(factions, self, other, enemy, selfDowngraded);
        ApplyDirection(factions, other, self, enemy, otherDowngraded);
    }

    private static void ApplyDirection(IFactionService factions, string from, string to, bool enemy, bool downgraded)
    {
        if (downgraded) factions.ClearFactionRelation(from, to);
        FactionStances.Current.Set(from, to, enemy
            ? downgraded ? FactionStance.Neutral : FactionStance.Enemy
            : downgraded ? FactionStance.Friend : FactionStance.Ally);
        if (!downgraded)
        {
            if (enemy) factions.SetFactionEnemy(from, to, oneWay: true);
            else factions.SetFactionAlly(from, to, oneWay: true);
        }
    }

    private static string RefKey(EngineValue value, string operation)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException($"{operation}: the receiver is not an object reference");
        if (value.Reference.OwnerKind is { } ownerKind)
            return ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference)
                ? value.Reference.RefKey
                : throw new InvalidOperationException($"{operation}: unsupported owner kind {ownerKind}");
        var key = value.Reference.RefKey;
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException($"{operation}: receiver identity is not a reference form key");
        return key;
    }

    private static string FormKey(EngineValue value, string operation)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException($"{operation}: expected a form");
        if (value.Reference.OwnerKind is { } ownerKind && ownerKind != nameof(PapyrusOwnerKind.Form))
            throw new InvalidOperationException($"{operation}: unsupported owner kind {ownerKind}");
        var key = value.Reference.RefKey;
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException($"{operation}: identity is not a form key");
        return key;
    }
}
