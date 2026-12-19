using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth;

internal static class PlayerPerkAbilities
{
    private static PlayerVitals? _applied;
    private static bool _dirty = true;
    private static ulong _retryAt;

    static PlayerPerkAbilities() => PlayerPerks.Current.Changed += () => _dirty = true;

    public static void Refresh()
    {
        if (PlayerHealth.Current is not { } vitals || (!_dirty && ReferenceEquals(vitals, _applied)) || Time.GetTicksMsec() < _retryAt || !PlayRecordAccess.HasRecords) return;
        RadicleRecordReader? reader = null;
        if (!PlayRecordAccess.TryReadRecords(
                records => PerkAbilities.Read(reader = new RadicleRecordReader(records) { OnFailure = Warn }, PlayerPerks.Current.Ranks, Facts(reader)),
                out var buffs, Warn)
            || reader!.FailureCount > 0)
        {
            _retryAt = Time.GetTicksMsec() + 1000;
            return;
        }
        _dirty = false;
        _applied = vitals;
        vitals.SetAbilities(buffs);
    }

    private static IRecipeFacts Facts(IRecordReader reader) => new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current,
        records: () => reader, keywords: () => EngineLiveState.Store.Keywords);

    private static void Warn(Exception ex) => GD.PushWarning($"PlayerPerkAbilities record read failed: {ex.Message}");
}
