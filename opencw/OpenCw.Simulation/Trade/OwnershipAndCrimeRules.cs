using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Trade;

public readonly record struct FavorPointSettings(
    int Lover,
    int Ally,
    int Confidant,
    int Friend,
    int Acquaintance,
    int FreeItemValueThreshold,
    int TrespassGold)
{
    public static readonly FavorPointSettings Default = new(
        Lover: 400,
        Ally: 300,
        Confidant: 200,
        Friend: 100,
        Acquaintance: 0,
        FreeItemValueThreshold: 3,
        TrespassGold: 5);

    public int ForRank(int normalizedRank) => normalizedRank switch
    {
        >= 4 => Lover,
        3 => Ally,
        2 => Confidant,
        1 => Friend,
        0 => Acquaintance,
        _ => 0,
    };

    public static FavorPointSettings Read(IRecordReader? reader)
    {
        if (reader is null) return Default;
        return new FavorPointSettings(
            ReadInt(reader, "iFavorLoverValue", Default.Lover),
            ReadInt(reader, "iFavorAllyValue", Default.Ally),
            ReadInt(reader, "iFavorConfidantValue", Default.Confidant),
            ReadInt(reader, "iFavorFriendValue", Default.Friend),
            ReadInt(reader, "iFavorAcquaintanceValue", Default.Acquaintance),
            ReadInt(reader, "iCrimeStealDontCareValue", Default.FreeItemValueThreshold),
            ReadInt(reader, "iCrimeGoldTrespass", Default.TrespassGold));
    }

    private static int ReadInt(IRecordReader reader, string editorId, int fallback) =>
        GmstSettings.Int(reader, editorId) ?? fallback;
}

public readonly record struct OwnershipCheckContext(
    bool HasOwner,
    bool RequiresOwner = false,
    bool IsPlayer = false,
    bool IsPlayerTeammate = false,
    bool IsActorDoingPlayerCommand = false,
    bool OwnerIsActorRef = false,
    bool ActorRefMatchesOwner = false,
    bool ActorBaseMatchesOwner = false,
    bool OwnerIsPlayer = false,
    bool OwnerIsFaction = false,
    bool UseFaction = true,
    bool ActorInOwnerFaction = false,
    int ActorFactionRank = -1,
    int RequiredFactionRank = 0,
    bool PlayerInOwnerFaction = false,
    int PlayerFriendshipFavorPoints = 0,
    int ItemValue = 0,
    string? BaseSignatureOrType = null,
    int FreeItemValueThreshold = 3,
    bool IsLockedContainerOrDoorWithKey = false,
    bool HasOwnershipGlobal = false,
    float OwnershipGlobalValue = 0f);

public static class OwnershipRules
{
    private static readonly HashSet<string> FreeThresholdTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ARMO", "Armor",
        "BOOK", "Book",
        "INGR", "Ingredient",
        "LIGH", "Light",
        "MISC", "MiscItem", "Misc",
        "WEAP", "Weapon",
        "AMMO", "Ammo",
        "KEYM", "Key",
        "ALCH", "Ingestible", "Alchemy",
        "NOTE", "Holotape", "Note",
    };

    public static bool IsFreeItemForPlayer(string? baseSignatureOrType, int itemValue, bool isPlayer, int freeValueThreshold = 3) =>
        isPlayer
        && itemValue >= 0
        && itemValue <= freeValueThreshold
        && !string.IsNullOrWhiteSpace(baseSignatureOrType)
        && FreeThresholdTypes.Contains(baseSignatureOrType);

    public static bool IsFriendAnOwner(
        bool ownerIsPlayer,
        bool ownerIsFaction,
        bool playerInOwnerFaction,
        int itemValue,
        int relationshipFavorPoints)
    {
        if (ownerIsPlayer) return true;
        var friendCoversValue = itemValue >= 0 && relationshipFavorPoints > 1 && itemValue <= relationshipFavorPoints;
        if (ownerIsFaction)
            return friendCoversValue || playerInOwnerFaction;
        return friendCoversValue;
    }

    public static bool IsAnOwner(OwnershipCheckContext ctx)
    {
        if (IsFreeItemForPlayer(ctx.BaseSignatureOrType, ctx.ItemValue, ctx.IsPlayer, ctx.FreeItemValueThreshold))
            return true;
        if (ctx.IsLockedContainerOrDoorWithKey)
            return true;
        if (ctx.HasOwnershipGlobal && ctx.OwnershipGlobalValue != 0f)
            return true;
        if (!ctx.HasOwner)
            return !ctx.RequiresOwner;

        if (ctx.OwnerIsActorRef)
            return ctx.ActorRefMatchesOwner;
        if (ctx.ActorBaseMatchesOwner)
            return true;

        bool result = false;
        if (ctx.UseFaction && ctx.OwnerIsFaction && ctx.ActorInOwnerFaction)
            result = ctx.ActorFactionRank >= ctx.RequiredFactionRank;

        if (!result && (ctx.IsActorDoingPlayerCommand || ctx.IsPlayerTeammate))
        {
            if (ctx.OwnerIsPlayer)
                return true;
            if (IsFriendAnOwner(false, ctx.OwnerIsFaction, ctx.PlayerInOwnerFaction, ctx.ItemValue, ctx.PlayerFriendshipFavorPoints))
                return true;
        }

        if (!result && ctx.IsPlayer)
        {
            result = IsFriendAnOwner(ctx.OwnerIsPlayer, ctx.OwnerIsFaction, ctx.PlayerInOwnerFaction, ctx.ItemValue, ctx.PlayerFriendshipFavorPoints);
        }

        return result;
    }

    public static bool DoorLockIsAnOwner(
        bool hasOwner,
        bool actorMatchesOwner,
        bool ownerIsFaction,
        bool useFaction,
        bool isPlayer,
        int actorFactionRank,
        int requiredFactionRank,
        int relationshipFavorPoints,
        int trespassGold,
        bool hasOwnershipGlobal,
        float ownershipGlobalValue)
    {
        if (!hasOwner) return false;
        if (actorMatchesOwner) return true;

        bool isOwner = true;
        if (!ownerIsFaction || !useFaction)
        {
            if (isPlayer)
            {
                if (relationshipFavorPoints > 1 && trespassGold <= relationshipFavorPoints)
                    isOwner = true;
                else if (hasOwnershipGlobal && ownershipGlobalValue != 0f)
                    isOwner = true;
                else
                    isOwner = false;
            }
            else if (!hasOwnershipGlobal || ownershipGlobalValue == 0f)
            {
                isOwner = false;
            }
        }
        if (ownerIsFaction)
        {
            if (actorFactionRank < requiredFactionRank)
            {
                isOwner = false;
                if (isPlayer && trespassGold <= relationshipFavorPoints)
                    isOwner = true;
                return isOwner;
            }
            return isOwner;
        }
        return isOwner;
    }
}

public readonly record struct ActivationCrimeContext(
    string? BaseSignatureOrType,
    bool OwnedNoCrime = false,
    bool IsActorReference = false,
    bool HasOwner = false,
    bool PlayerIsOwner = false,
    bool HasCommandedActor = false,
    bool CommandedActorIsOwner = false,
    bool IsLocked = false,
    bool HasLockKey = false,
    bool PlayerHasLockKey = false,
    bool CanActorIgnoreLock = false,
    bool HasTeleport = false,
    bool TeleportCellHasOwner = false,
    bool TeleportCellIsInterior = false,
    bool TeleportCellIsPublic = false,
    bool PlayerOwnsTeleportCell = false,
    bool CanSleepOn = false,
    bool BedExempt = false,
    bool PlayerIsSneaking = false,
    bool TargetIsDead = false,
    int ItemValue = -1,
    int FreeItemValueThreshold = 3);

public static class ActivationCrimeRules
{
    public static bool IsCrimeToActivate(ActivationCrimeContext ctx)
    {
        if (ctx.OwnedNoCrime || ctx.IsActorReference)
            return false;

        var kind = NormalizeBaseKind(ctx.BaseSignatureOrType);
        if (kind == BaseKind.Door)
        {
            if (ctx.PlayerIsOwner || (ctx.HasCommandedActor && ctx.CommandedActorIsOwner))
            {
                if (!ctx.HasTeleport)
                    return false;
                return ctx.TeleportCellHasOwner
                    && ctx.TeleportCellIsInterior
                    && !ctx.TeleportCellIsPublic
                    && !ctx.PlayerOwnsTeleportCell
                    && !(ctx.HasLockKey && ctx.PlayerHasLockKey);
            }

            if (ctx.CanActorIgnoreLock)
                return false;

            if (ctx.IsLocked)
                return !(ctx.HasLockKey && ctx.PlayerHasLockKey);

            if (ctx.HasTeleport)
                return ctx.TeleportCellHasOwner && ctx.TeleportCellIsInterior && !ctx.TeleportCellIsPublic;

            return false;
        }

        if (kind == BaseKind.Furniture)
        {
            if (!ctx.CanSleepOn)
                return false;
            return ctx.HasOwner && !ctx.PlayerIsOwner && !ctx.BedExempt;
        }

        if (kind == BaseKind.Terminal)
        {
            return ctx.HasOwner && !ctx.PlayerIsOwner;
        }

        if (kind == BaseKind.Npc)
        {
            return ctx.PlayerIsSneaking
                && !ctx.TargetIsDead
                && !ctx.PlayerIsOwner
                && !(ctx.HasCommandedActor && ctx.CommandedActorIsOwner);
        }

        if (OwnershipRules.IsFreeItemForPlayer(ctx.BaseSignatureOrType, ctx.ItemValue, isPlayer: true, ctx.FreeItemValueThreshold))
            return false;

        return ctx.HasOwner
            && !ctx.PlayerIsOwner
            && !(ctx.HasCommandedActor && ctx.CommandedActorIsOwner);
    }

    private enum BaseKind { Other, Door, Furniture, Terminal, Npc }

    private static BaseKind NormalizeBaseKind(string? baseType)
    {
        if (string.IsNullOrWhiteSpace(baseType)) return BaseKind.Other;
        if (baseType.Equals("DOOR", StringComparison.OrdinalIgnoreCase) || baseType.Equals("Door", StringComparison.OrdinalIgnoreCase))
            return BaseKind.Door;
        if (baseType.Equals("FURN", StringComparison.OrdinalIgnoreCase) || baseType.Equals("Furniture", StringComparison.OrdinalIgnoreCase))
            return BaseKind.Furniture;
        if (baseType.Equals("TERM", StringComparison.OrdinalIgnoreCase) || baseType.Equals("Terminal", StringComparison.OrdinalIgnoreCase))
            return BaseKind.Terminal;
        if (baseType.Equals("NPC_", StringComparison.OrdinalIgnoreCase) || baseType.Equals("Npc", StringComparison.OrdinalIgnoreCase))
            return BaseKind.Npc;
        return BaseKind.Other;
    }
}
