using System.Linq;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class NpcCombatAid
{
    private sealed record Setup(string ItemKey, float ThresholdPercent, float TimerSeconds, float HealPercent);

    private const float SetupRetrySeconds = 1f;

    private Setup? _setup;
    private bool _read;
    private float _retryAt = float.NegativeInfinity;
    private float _lastUseAt = float.NegativeInfinity;
    private float _carryCheckAt = float.NegativeInfinity;

    public void Tick(ActorIdentity actor, ActorState state, bool engaged, float clock)
    {
        if (!engaged || state.Health is not { } health || state.MaxHealth is not { } max) return;
        if (!_read && clock >= _retryAt)
        {
            _read = TryReadSetup(out _setup);
            _retryAt = clock + SetupRetrySeconds;
        }
        if (_setup is not { } aid || !NpcCombatAidRules.ShouldHealNow(health / max, aid.ThresholdPercent, clock - _lastUseAt, aid.TimerSeconds)) return;
        if (TryHeal(aid, actor, state, clock)) _lastUseAt = clock;
    }

    private static bool TryReadSetup(out Setup? setup)
    {
        var decoded = true;
        return PlayRecordAccess.TryReadRecords(
            records =>
            {
                var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"NpcCombatAid record decode failed: {ex.Message}") };
                var found = ReadFrom(reader);
                decoded = reader.FailureCount == 0;
                return found;
            },
            out setup,
            ex => GD.PushWarning($"NpcCombatAid record read failed: {ex.Message}")) && (decoded || setup is not null);
    }

    private static Setup? ReadFrom(IRecordReader reader)
    {
        var threshold = GmstSettings.Int(reader, "iAICombatRestoreHealthPercentage");
        var timer = GmstSettings.FloatOrNull(reader, "fCombatItemRestoreTimer");
        var item = PlayerVitalsBinding.AidItem(reader, AidKind.Stimpak);
        var magic = new RecordMagicEffects(reader);
        var heal = item is null ? null : new RecordAlchEffects(reader).Read(item)?.FirstOrDefault(effect => magic.Of(effect.EffectId)?.Archetype == MagicEffectKind.Stimpak);
        return threshold is { } percent && timer is { } seconds && item is not null && heal is { Magnitude: > 0, Duration: > 0 }
            ? new Setup(item, percent, seconds, (float)(heal.Magnitude * heal.Duration))
            : null;
    }

    private bool TryHeal(Setup aid, ActorIdentity actor, ActorState state, float clock)
    {
        if (!state.CanAct || state.Health is not { } health || state.MaxHealth is not { } max) return false;
        var ledger = ContainerLedger.Current;
        var held = ledger.Find(actor.RefKey);
        if (held is null)
        {
            if (clock < _carryCheckAt) return false;
            _carryCheckAt = clock + SetupRetrySeconds;
            if (CarriedStacks(actor) is not { } carried || !carried.Any(stack => string.Equals(stack.Id, aid.ItemKey, StringComparison.OrdinalIgnoreCase))) return false;
            held = ledger.Freeze(actor.RefKey, carried);
        }
        if (held.CountOf(aid.ItemKey) == 0 || !state.RestoreHealth(health + aid.HealPercent * max / 100f, ActorLife.Alive)) return false;
        held.Remove(aid.ItemKey, 1);
        ledger.ReconcileHeld(actor.RefKey, aid.ItemKey);
        return true;
    }

    private static IReadOnlyList<InventoryStack>? CarriedStacks(ActorIdentity actor) =>
        PlayRecordAccess.TryReadRecords(
                records => new RadicleNpcInventoryRecords(records, PlayerLevelSource.Current, dead: false, LeveledSpawnHost.Current, LeveledSpawnHost.Hours).Read(actor.RefKey, actor.NpcKey),
                out var setup,
                ex => GD.PushWarning($"NpcCombatAid inventory read failed: {ex.Message}"))
            && setup is { Complete: true } inventory
            ? inventory.Stacks
            : null;
}
