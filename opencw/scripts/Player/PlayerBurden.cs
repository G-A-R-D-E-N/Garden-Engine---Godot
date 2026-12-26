using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class PlayerBurden
{
    private const ulong StrengthRefreshMs = 1000;
    private const string CarryWeightValue = "CarryWeight";
    private const string StrengthValue = "Strength";

    private static double? _strength;
    private static ulong _strengthReadAt;
    private static bool _strengthRead;
    private static PlayerVitals? _strengthVitals;
    private static UiDataSources? _strengthSources;
    private static UiDataSources? _capacitySources;
    private static CarryCapacitySettings? _capacity;

    public static void Invalidate()
    {
        _strengthRead = false;
    }

    public static double? Capacity()
    {
        var now = Time.GetTicksMsec();
        var vitals = PlayerHealth.Current;
        var sources = UiRecordSources.Current();
        if (!_strengthRead || now - _strengthReadAt >= StrengthRefreshMs || !ReferenceEquals(vitals, _strengthVitals) || !ReferenceEquals(sources, _strengthSources))
        {
            _strength = PlayerWeaponRecords.PlayerBaseStatValue(StrengthValue);
            _strengthReadAt = now;
            _strengthRead = true;
            _strengthVitals = vitals;
            _strengthSources = sources;
        }
        return _strength is { } strength
            ? Settings()?.Capacity(PlayerWeaponRecords.ApplyActiveStatBuff(strength, vitals?.Buff(StrengthValue) ?? 0), vitals?.Buff(CarryWeightValue) ?? 0)
            : null;
    }

    private static CarryCapacitySettings? Settings()
    {
        var sources = UiRecordSources.Current();
        if (ReferenceEquals(sources, _capacitySources)) return _capacity;
        _capacitySources = sources;
        _capacity = sources is null ? null : CarryCapacitySettings.Read(sources.Records);
        return _capacity;
    }
}
