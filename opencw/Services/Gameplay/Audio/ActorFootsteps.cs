using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Audio;

public static class ActorFootsteps
{
    private static readonly SessionRecordCache<(string Npc, string Ref, string Wearing), string> Cache = new("actor footstep set");

    public static string? OfPlayer(IEnumerable<string> worn)
    {
        var ids = worn.ToArray();
        return Cache.Get(("", PlayerIdentity.PlayerRefKey, string.Join(',', ids)), records =>
            LoadSession.PlayerBaseKey(records) is { } player ? Resolve(records, player, RecordKey.Format(player), ids) : null);
    }

    public static string? OfPowerArmor(PowerArmorFrame frame)
    {
        var standing = string.Join(',', frame.Parts.Where(part => !part.IsBroken).Select(part => $"{part.Id}={frame.PieceOf(part.Id)}"));
        return Cache.Get(("", PlayerIdentity.PlayerRefKey, $"pa:{frame.RefKey}:{frame.BaseKey}:{standing}"), records =>
        {
            if (NpcPowerArmor.DefaultObject(records, "PowerArmorRace_DO") is not { } race) return null;
            var reader = new RadicleRecordReader(records);
            IEnumerable<string> worn = PlayerDamageResistanceService.ActivePieceKeys(reader, records, frame);
            if (PowerArmorStrength.FrameArmor(records, frame) is { } frameArmor) worn = worn.Prepend(frameArmor);
            return ActorFootstepSets.Of(reader, null, RecordKey.Format(race), worn);
        });
    }

    public static string? OfNpc(ActorIdentity actor)
    {
        if (!GameLoader.TryParseKey(actor.NpcKey, out var npc)) return null;
        var outfit = NpcPuppetSpawner.OutfitFor(actor.Node, actor.RefKey);
        var level = NpcPuppetSpawner.LevelOf(actor.NpcKey, npc).Level;
        return Cache.Get((actor.NpcKey, actor.RefKey, outfit ?? ""), records =>
        {
            if (records.Winner(npc) is not { } record) return null;
            var reader = new RadicleRecordReader(records);
            var dressed = outfit ?? reader.FormLinks(
                RecordKey.Format(PlayRecordAccess.ReadNpcTemplateSource(records, record, NpcTemplateSlot.Inventory).Source), NpcLootPlan.DefaultOutfitLink).FirstOrDefault();
            var worn = ActorFootstepSets.OutfitItems(reader, dressed, level, NpcPuppetSpawner.SeedFor(actor.RefKey));
            return Resolve(records, npc, RecordKey.Format(PlayRecordAccess.ReadNpcTemplateSource(records, record, NpcTemplateSlot.Traits).Source), worn);
        });
    }

    private static string? Resolve(RecordSource records, FormKey npc, string traits, IEnumerable<string> worn) =>
        CombatSounds.NpcRaceResolver?.Invoke(records, npc) is { } race
            ? ActorFootstepSets.Of(new RadicleRecordReader(records), traits, RecordKey.Format(race), worn)
            : null;
}
