using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Workshop;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopDamageNatives(WorkshopNativeContext ctx)
{
    public void Bind()
    {
        ctx.Reg("ObjectReference", "DamageObject", (r, a) => Done(() => Damage(ctx.Self(r), Number(a, 0, 0))));
        ctx.Reg("ObjectReference", "Repair", (r, _) => Done(() => Repair(ctx.Self(r))));
        ctx.Reg("ObjectReference", "ClearDestruction", (r, _) => Done(() => ClearDestruction(ctx.Self(r))));
        ctx.Reg("ObjectReference", "GetCurrentDestructionStage", (r, _) => PapyrusValue.FromInt(DestructibleHost.StageOf(ctx.Self(r))));
        ctx.Reg("ObjectReference", "GetResourceDamage", (r, a) => PapyrusValue.FromFloat(ResourceDamage(ctx.Self(r), AvKey(a), required: true)));
        ctx.Reg("ObjectReference", "GetWorkshopResourceDamage", (r, a) => PapyrusValue.FromFloat(WorkshopDamage(ctx.Self(r), AvKey(a))));
    }

    private static void Damage(string refKey, double amount)
    {
        if (!double.IsFinite(amount) || amount < 0)
            throw Refused("ObjectReference.DamageObject", "the damage amount is not a finite non-negative number", RefusalReason.InvalidArgument);
        if (ActorRegistry.Find(refKey) is not { } actor)
        {
            if (!NativeWorldState.Current.AddDamage(refKey, amount))
                throw Refused("ObjectReference.DamageObject", "the damage total is not finite", RefusalReason.InvalidArgument);
            if (DestructibleHost.TryFind(refKey, out var target)) DestructibleHost.Damage(target, amount, DamageType.Ballistic, bypass: true, null);
        }
        else if (actor.Kind == ActorKind.Player) PlayerHealth.Target?.Change(TrackedActorValue.Health, -amount);
        else ActorCombat.Of(actor.Node)?.Damage((float)amount, null, null, new ActorDamageSpec());
    }

    private static void ClearDestruction(string refKey)
    {
        var destroyed = DestroyedReferences.Current.Contains(refKey);
        DestructibleHost.Clear(refKey);
        DestroyedReferences.Current.Set(refKey, false);
        if (!ClearDamage(refKey) && destroyed) BuiltObjectLedger.Current.Repair(refKey);
    }

    private static void Repair(string refKey)
    {
        DestructibleHost.Repair(refKey);
        ClearDamage(refKey);
    }

    private static bool ClearDamage(string refKey)
    {
        var damaged = NativeWorldState.Current.DamageOf(refKey) > 0;
        NativeWorldState.Current.ClearDamage(refKey);
        if (damaged) BuiltObjectLedger.Current.Repair(refKey);
        return damaged;
    }

    private double ResourceDamage(string refKey, string av, bool required)
    {
        if (ctx.Services.ActorState.TryGetActorValue(refKey, av, out var entry)) return Math.Max(0, -entry.DamageDelta);
        return required ? throw Refused("ObjectReference.GetResourceDamage", $"the actor value {av} on {refKey} has no readable base") : 0;
    }

    // RecalculateResources puts every object's lost amount on the workshop, so the objects are not added again.
    private double WorkshopDamage(string workshop, string av) => ResourceDamage(workshop, av, required: false);
}
