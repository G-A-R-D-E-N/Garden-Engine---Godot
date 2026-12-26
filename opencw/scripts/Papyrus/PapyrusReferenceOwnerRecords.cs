using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Records;
using ActorFactions = OpenCommonwealth.Services.Ui.Character.ActorFactions;
using NpcFaction = Radicle.Interop.NpcFaction;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal sealed class PapyrusReferenceOwnerRecords(GameSession session) : IReferenceOwnerRecords
{
    public RecordedOwner OwnerOf(string refKey)
    {
        PlayRecordAccess.TryReadRecords(records =>
        {
            IRecordReader reader = new RadicleRecordReader(records) { OnFailure = ex => Warn($"ownership read of {refKey} failed: {ex.Message}") };
            var placed = reader.Ownership(refKey);
            if (placed?.OwnerKey is { } own) return new RecordedOwner(own, placed.Value.NoCrime == true, placed.Value.Rank ?? 0);
            var baseKey = reader.PlacedBase(refKey);
            var baseSig = baseKey is not null ? reader.Signature(baseKey) : null;
            var hasPa = baseKey is not null
                && CellOwnership.ResolvePowerArmorKeyword(reader) is { } paKw
                && reader.KeywordsOf(baseKey).Contains(paKw, StringComparer.OrdinalIgnoreCase);
            if (!CellOwnership.CanInherit(baseSig, hasPa))
                return new RecordedOwner(null, placed?.NoCrime == true, 0);
            var cellKey = reader.CellOf(refKey);
            if (cellKey is not null && ReferenceOverrides.Current.TryGetOwner(cellKey, out var held))
                return new RecordedOwner(held.Owner, placed?.NoCrime == true, 0);
            var cell = cellKey is not null ? reader.CellOwner(cellKey) : null;
            return new RecordedOwner(cell?.OwnerKey, placed?.NoCrime == true, cell?.Rank ?? 0);
        }, out var found, ex => Warn($"ownership read of {refKey} failed: {ex.Message}"));
        return found;
    }

    public bool IsFaction(string ownerKey)
    {
        PlayRecordAccess.TryReadRecords(records => ((IRecordReader)new RadicleRecordReader(records) { OnFailure = ex => Warn($"owner read of {ownerKey} failed: {ex.Message}") }).Signature(ownerKey) == "FACT",
            out var faction, ex => Warn($"owner read of {ownerKey} failed: {ex.Message}"));
        return faction;
    }

    public string? ActorBaseOf(string actorRefKey)
    {
        PlayRecordAccess.TryReadRecords(records =>
        {
            if (LiveFactionOwner.IsPlayer(actorRefKey)) return PlayerOwnership.PlayerBaseKey(records) is { } player ? RecordKey.Format(player) : null;
            return LiveActorRecordFacts.NpcOf(records, actorRefKey) is { } npc && !npc.Equals(PlayerOwnership.PlayerBaseKey(records)) ? RecordKey.Format(npc) : null;
        }, out var key, ex => Warn($"actor base read of {actorRefKey} failed: {ex.Message}"));
        return key;
    }

    public bool Owns(string actorRefKey, string ownerKey, int rank)
    {
        if (!GameLoader.TryParseKey(ownerKey, out RadicleKey owner)) return false;
        if (LiveFactionOwner.IsPlayer(actorRefKey)) return PlayerOwnership.Allows(owner, rank);
        bool isTeammateOrCommanded = OpenCommonwealth.Services.Ui.Trade.ContainerLedger.Current.Companions.IsTeammate(actorRefKey, false)
            || string.Equals(PlayerOwnership.CommandedActorRefKey?.Invoke(), actorRefKey, StringComparison.OrdinalIgnoreCase);
        PlayRecordAccess.TryReadRecords(records =>
        {
            if (LiveActorRecordFacts.NpcOf(records, actorRefKey) is not { } npc) return false;
            if (owner.Equals(npc)) return true;
            var recorded = RadicleNpcRecords.For(records).FactsOf(npc).Factions ?? new Dictionary<RadicleKey, int>();
            var factions = ActorFactions.Current.Merge(actorRefKey, recorded).Select(pair => new NpcFaction(pair.Key, pair.Value)).ToArray();
            if (records.OwnershipAllowed(owner, npc, factions, rank))
                return true;
            return isTeammateOrCommanded && PlayerOwnership.AllowsHeld(owner, rank, 0, null);
        }, out var owns, ex => Warn($"ownership test of {ownerKey} failed: {ex.Message}"));
        return owns;
    }

    public string? ResolveAlias(string questKey, int aliasId) => session.ResolveQuestAlias?.Invoke(questKey, aliasId);

    public void Warn(string message) => PapyrusBinderLog.Warn(message);
}
