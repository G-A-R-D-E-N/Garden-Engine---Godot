using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;

namespace OpenCommonwealth;

internal static class ActorLimbsRules
{
    internal const string IgnoreCrippledValue = "IgnoreCrippledLimbs";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ActorLimbs, object> Attached = new();

    internal static void Ensure(ActorLimbs limbs)
    {
        ArgumentNullException.ThrowIfNull(limbs);
        limbs.IgnoresCrippling = static owner => IgnoresCrippling(owner.Discriminator);
        PlayerLimbs.Current.IgnoresCrippling = static () => IgnoresCrippling(PlayerIdentity.PlayerRefKey);
        if (Attached.TryGetValue(limbs, out _) || !PlayRecordAccess.HasRecords) return;
        if (!PlayRecordAccess.TryReadRecords(records => new RadicleActorBodyPartSource(records.Environment, () => Services.LoadSession.IsCurrent(records.Environment) ? records.Strings : null), out var source,
                ex => GD.PushWarning($"ActorLimbsRules.Ensure record read failed: {ex.Message}")))
            return;
        limbs.AttachRules(source);
        Attached.Add(limbs, limbs);
        if (PlayRecordAccess.TryReadRecords(records => Math.Clamp(
                Services.Ui.Records.GmstSettings.Float(new Services.Ui.Records.RadicleRecordReader(records), LimbGameSettings.CrippleLimitSetting, 0f) / 100f, 0f, 1f),
                out var fraction,
                ex => GD.PushWarning($"ActorLimbsRules.Ensure cripple limit read failed: {ex.Message}")))
            limbs.CrippleFraction = fraction;
    }

    private static bool IgnoresCrippling(string refKey)
    {
        var player = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        return !string.IsNullOrEmpty(refKey)
            && ScriptRuntimeAccess.Of(player)?.Session?.Services?.ActorState is { } actors
            && PlayRecordAccess.TryReadActiveRecords(records => ActorValues.KeyFor(records, IgnoreCrippledValue), out var key,
                ex => GD.PushWarning($"ActorLimbsRules: {IgnoreCrippledValue} record read failed: {ex.Message}"))
            && actors.TryGetActorValue(refKey, key!, out var entry) && entry.CurrentValue != 0;
    }
}
