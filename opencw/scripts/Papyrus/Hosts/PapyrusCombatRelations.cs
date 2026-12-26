using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PapyrusCombatRelations
{
    internal static IPlayerEnemyFactions Enemies => CrimeLedger.Current;

    internal static void ResetRelations()
    {
        if (ActorRelations.Source is not PlayerEnemyRelations)
            ActorRelations.Source = new PlayerEnemyRelations(ActorRelations.Source, new PlayerEnemyFactions(), new RadicleActorFactions(),
                crimes: CrimeLedger.Current, crimeFaction: RadicleCrimeFactions.FactionOfActor);
    }

    internal static IActorRelations CreateRelationLookup() => new LiveRelations();

    internal static IActorValueFormLookup CreateAvifLookup() => new AvifForms();

    private sealed class LiveRelations : IActorRelations
    {
        public int? ReactionOf(string actorKey, string otherKey) =>
            SceneActorLookup.FindActor(actorKey) is { } actor && GodotObject.IsInstanceValid(actor.Node)
            && SceneActorLookup.FindActor(otherKey) is { } other && GodotObject.IsInstanceValid(other.Node)
                ? ActorRelations.Source.Between(actor, other) switch
                {
                    ActorRelation.Unknown => null,
                    ActorRelation.Enemy => 1,
                    ActorRelation.Ally => 2,
                    ActorRelation.Friend => 3,
                    _ => 0,
                }
                : null;
    }

    private sealed class AvifForms : IActorValueFormLookup
    {
        public string? FormKeyOf(string editorId) =>
            PlayRecordAccess.TryReadActiveRecords<string?>(
                records => records.FindEditorId(editorId, "AVIF") is { } avif ? RecordKey.Format(records.Info(avif).FormKey) : null, out var key)
                ? key
                : null;
    }
}
