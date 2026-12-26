using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class LiveConditionActorValues
{
    private static bool IsPlayerKey(string actorKey) =>
        string.Equals(actorKey, LiveStateStore.PlayerKey, StringComparison.Ordinal)
        || string.Equals(actorKey, SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase);

    // Constraint: main thread only (scene tree and script value overlay); the player keeps the primed values, its vitals live outside the overlay.
    public static double? Of(string actorKey, FormKey actorValue)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return null;
        if (IsPlayerKey(actorKey)) return PlayerVitalValue(actorValue, permanent: false);
        if (ActorRegistry.Find(actorKey)?.Node is not { } node || !GodotObject.IsInstanceValid(node)) return null;
        var key = RecordKey.Format(actorValue);
        if (IsNamedActorValue(key, "Health"))
            return ActorCombat.Of(node)?.State.Health;
        return TryEntry(node, actorKey, key, out var entry) && double.IsFinite(entry.CurrentValue) ? entry.CurrentValue : null;
    }

    public static double? BaseOf(string actorKey, FormKey actorValue)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return null;
        if (IsPlayerKey(actorKey)) return PlayerVitalValue(actorValue, permanent: true);
        if (ActorRegistry.Find(actorKey)?.Node is not { } node || !GodotObject.IsInstanceValid(node)) return null;
        var key = RecordKey.Format(actorValue);
        if (IsNamedActorValue(key, "Health"))
            return ActorCombat.Of(node)?.State.MaxHealth;
        return TryEntry(node, actorKey, key, out var entry) && double.IsFinite(entry.BaseValue) ? entry.BaseValue : null;
    }

    public static double? PermanentOf(string actorKey, FormKey actorValue)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return null;
        if (IsPlayerKey(actorKey)) return PlayerVitalValue(actorValue, permanent: true);
        if (ActorRegistry.Find(actorKey)?.Node is not { } node || !GodotObject.IsInstanceValid(node)) return null;
        var key = RecordKey.Format(actorValue);
        if (IsNamedActorValue(key, "Health"))
            return ActorCombat.Of(node)?.State.MaxHealth;
        if (!TryEntry(node, actorKey, key, out var entry)) return null;
        var perm = entry.BaseValue + entry.PermDelta;
        return double.IsFinite(perm) ? perm : null;
    }

    public static double? PercentOf(string actorKey, FormKey actorValue)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return null;
        var key = RecordKey.Format(actorValue);
        if (IsPlayerKey(actorKey))
        {
            if (PlayerHealth.Current is not { } vitals) return null;
            if (IsNamedActorValue(key, "Health"))
                return vitals.MaxHealth > 0 ? vitals.Health / vitals.MaxHealth : null;
            if (IsNamedActorValue(key, "ActionPoints"))
                return vitals.MaxActionPoints > 0 ? vitals.ActionPoints / vitals.MaxActionPoints : null;
            return null;
        }
        if (ActorRegistry.Find(actorKey)?.Node is not { } node || !GodotObject.IsInstanceValid(node)) return null;
        if (IsNamedActorValue(key, "Health"))
        {
            var state = ActorCombat.Of(node)?.State;
            return state?.MaxHealth is > 0 and { } max ? state.Health / max : null;
        }
        if (!TryEntry(node, actorKey, key, out var entry)) return null;
        var denom = entry.BaseValue + entry.PermDelta + entry.TempDelta;
        if (denom <= 0) denom = entry.BaseValue + entry.PermDelta;
        return denom > 0 && double.IsFinite(entry.CurrentValue) ? entry.CurrentValue / denom : null;
    }

    private static double? PlayerVitalValue(FormKey actorValue, bool permanent)
    {
        if (PlayerHealth.Current is not { } vitals) return null;
        var key = RecordKey.Format(actorValue);
        if (IsNamedActorValue(key, "Health"))
            return permanent ? vitals.PermanentMaxHealth : vitals.Health;
        if (IsNamedActorValue(key, "ActionPoints"))
            return permanent ? vitals.MaxActionPoints : vitals.ActionPoints;
        return null;
    }

    private static bool IsNamedActorValue(string key, string editorId) =>
        PlayRecordAccess.TryReadRecords(records => ActorValues.KeyFor(records, editorId), out var resolved,
            ex => GD.PushWarning($"LiveConditionActorValues {editorId} key read failed: {ex.Message}"))
        && string.Equals(key, resolved, StringComparison.OrdinalIgnoreCase);

    private static bool TryEntry(Node node, string actorKey, string avKey, out ActorValueEntry entry)
    {
        entry = default;
        return ScriptRuntimeAccess.Of(node)?.Session?.Services?.ActorState is { } actors
            && actors.TryGetActorValue(actorKey, avKey, out entry);
    }
}
