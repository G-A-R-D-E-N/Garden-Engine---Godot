using System;
using Godot;
using OpenCommonwealth.Services.Papyrus.Actors;

namespace OpenCommonwealth;

internal static class ActorLimbsRules
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ActorLimbs, object> Attached = new();

    internal static void Ensure(ActorLimbs limbs)
    {
        ArgumentNullException.ThrowIfNull(limbs);
        if (Attached.TryGetValue(limbs, out _) || !PlayRecordAccess.HasRecords) return;
        if (!PlayRecordAccess.TryReadRecords(records => new RadicleActorBodyPartSource(records.Environment, () => Services.LoadSession.IsCurrent(records.Environment) ? records.Strings : null), out var source,
                ex => GD.PushWarning($"ActorLimbsRules.Ensure record read failed: {ex.Message}")))
            return;
        limbs.AttachRules(source);
        Attached.Add(limbs, limbs);
        if (PlayRecordAccess.TryReadRecords(records => LimbGameSettings.CrippleFraction(records.Environment), out var fraction,
                ex => GD.PushWarning($"ActorLimbsRules.Ensure cripple limit read failed: {ex.Message}")))
            limbs.CrippleFraction = fraction;
    }
}
