using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Workshop;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopResourceNatives(WorkshopNativeContext ctx)
{
    public void Bind()
    {
        ctx.Reg("ObjectReference", "GetWorkshopResourceObjects", (r, a) => ResourceObjects(ctx.Self(r), a));
        ctx.Reg("ObjectReference", "RecalculateResources", (r, _) => Done(() => Recalculate(ctx.Self(r))));
        ctx.Reg("ObjectReference", "WaitForWorkshopResourceRecalc", (_, _) => PapyrusValue.None);
        ctx.Reg("ObjectReference", "CanProduceForWorkshop", (r, _) => PapyrusValue.FromBool(CanProduce(ctx.Self(r))));
    }

    private bool CanProduce(string refKey)
    {
        const string Key = "ObjectReference.CanProduceForWorkshop";
        var member = WorkshopResourceMembers.One(Key, refKey);
        return Produces(member, WorkshopResourceRecords.BasesOf(Key, [member.Base])[member.Base]);
    }

    private PapyrusValue ResourceObjects(string workshop, IReadOnlyList<PapyrusValue> arguments)
    {
        const string Key = "ObjectReference.GetWorkshopResourceObjects";
        var option = Number(arguments, 1, 0);
        var av = OptionalForm(arguments, 0, "actor value");
        if (option is not (0 or 1 or 2) || (option == 1 && av is null))
            throw Refused(Key, "the option must be 0, 2, or 1 with an actor value", RefusalReason.InvalidArgument);
        var (members, bases) = Read(Key, workshop);
        var objects = members.Where(member =>
        {
            var found = bases[member.Base];
            var values = found.Amounts.Where(row => row.Value != 0 && (av is null || SceneActorLookup.SameForm(row.Key, av))).Select(row => row.Key).ToArray();
            return found.IsResource && (av is null || values.Length > 0)
                && ResourceTotals.Listed(option, IsBroken(member.Ref), values, value => DamageOf(member.Ref, value));
        });
        return PapyrusValue.FromArray(objects.Select(member => Form(member.Ref, "ObjectReference")).ToArray());
    }

    private static (IReadOnlyList<WorkshopMember> Members, IReadOnlyDictionary<string, ResourceBase> Bases) Read(string native, string workshop)
    {
        var members = WorkshopResourceMembers.Of(native, workshop);
        return (members, WorkshopResourceRecords.BasesOf(native, members.Select(member => member.Base)));
    }

    private void Recalculate(string workshop)
    {
        const string Key = "ObjectReference.RecalculateResources";
        var (members, bases) = Read(Key, workshop);
        var totals = ResourceTotals.Of(members.Where(member => bases[member.Base].IsResource).Select(member =>
            new ResourceObject(bases[member.Base].Amounts, value => DamageOf(member.Ref, value), Produces(member, bases[member.Base]))));
        var state = NativeWorldState.Current.Workshop;
        var actors = ctx.Services.ActorState;
        bool Write(string av, double? total) =>
            total is { } amount
                ? actors.SetActorValueBase(workshop, av, amount) && SetDamage(workshop, av, totals.Lost.GetValueOrDefault(av))
                : SetDamage(workshop, av, totals.Lost.GetValueOrDefault(av)) && actors.ClearActorValueBase(workshop, av);
        if (state.PublishResources(workshop, totals.Installed, Write,
                av => actors.TryGetActorValue(workshop, av, out var entry) ? new ActorValueMark(entry.BaseValue, actors.ActorValueRevision(workshop, av)) : null) is { } failed)
            throw Refused(Key, $"the actor value '{failed}' cannot be written on {workshop}");
        SyncLiveStats(workshop, actors);
    }

    private static void SyncLiveStats(string workshop, IActorStateService actors)
    {
        int? ReadAv(string editorId) =>
            actors.ActorValueFormKey(editorId) is { } key && actors.TryGetLiveActorValue(workshop, key, out var entry) && double.IsFinite(entry.CurrentValue)
                ? (int)Math.Round(entry.CurrentValue) : null;
        var existing = SettlementLiveStats.Current.Get(workshop);
        var people = ReadAv(SettlementResourceFacts.PopulationAvEditorId) ?? 0;
        var food = ReadAv(SettlementResourceFacts.FoodAvEditorId) ?? 0;
        var water = ReadAv(SettlementResourceFacts.WaterAvEditorId) ?? 0;
        var power = ReadAv(SettlementResourceFacts.PowerAvEditorId) ?? 0;
        var defense = ReadAv(SettlementResourceFacts.SafetyAvEditorId) ?? 0;
        var beds = ReadAv(SettlementResourceFacts.BedAvEditorId) ?? 0;
        var happiness = ReadAv(SettlementResourceFacts.HappinessAvEditorId);
        var target = ReadAv(WorkshopBenchRatings.HappinessTargetAvEditorId);
        var shared = SharedWorkshopPool.SurplusFor(workshop, otherId =>
        {
            if (string.Equals(otherId, workshop, StringComparison.OrdinalIgnoreCase)) return new SettlementSurplus(0, 0);
            var other = SettlementLiveStats.Current.Get(otherId);
            return other is null ? new SettlementSurplus(0, 0) : new SettlementSurplus(Math.Max(0, other.Food - other.People), Math.Max(0, other.Water - other.People));
        }, SupplyLineGraph.Current);
        SettlementLiveStats.Current.Update(
            workshop, existing?.Name ?? workshop, people, food, water, power, defense, beds,
            happiness ?? existing?.Happiness ?? 50.0,
            target ?? existing?.HappinessTarget ?? 50.0,
            SettlementAttackService.Current.IsUnderAttack(workshop),
            (int)Math.Floor(Math.Max(0, shared.Food)),
            (int)Math.Floor(Math.Max(0, shared.Water)));
    }

    private bool SetDamage(string workshop, string av, double lost)
    {
        var actors = ctx.Services.ActorState;
        if (!actors.TryGetActorValue(workshop, av, out var entry)) return lost == 0;
        var change = -lost - entry.DamageDelta;
        return change == 0 || actors.ModifyActorValue(workshop, av, ActorValueModifierKind.Damage, change);
    }

    private static bool IsBroken(string refKey) =>
        NativeWorldState.Current.Destruction.Of(refKey) is not null || DestroyedReferences.Current.Contains(refKey);

    private double DamageOf(string refKey, string av) =>
        ctx.Services.ActorState.TryGetLiveActorValue(refKey, av, out var entry) ? Math.Max(0, -entry.DamageDelta) : 0;

    private bool Produces(WorkshopMember member, ResourceBase found)
    {
        if (IsBroken(member.Ref)) return false;
        if (WorkshopPowerGrid.Current.NodeOf(member.Ref) is { Kind: PowerNodeKind.Consumer, Powered: false } or { Kind: PowerNodeKind.Switch, SwitchOn: false })
            return false;
        return !found.WorkObject || HasLivingOwner(member.Ref);
    }

    private bool HasLivingOwner(string refKey)
    {
        if (SettlerAssignments.Current.OwnerOf(refKey) is { } settler && !ctx.Services.ActorState.IsActorDead(settler)) return true;
        return ReferenceOverrides.Current.TryGetOwner(refKey, out var held) && held.ActorRef is { } actor && !ctx.Services.ActorState.IsActorDead(actor);
    }
}
