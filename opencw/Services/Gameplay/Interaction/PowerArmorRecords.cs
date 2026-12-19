using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public sealed class PowerArmorRecords
{
    public const string BatteryKeywordDefaultObject = "PowerArmorBatteryKeyword_DO";

    private readonly IPowerArmorRecordSource _source;
    private FormKey? _battery;
    private bool _resolved;

    public PowerArmorRecords(IPowerArmorRecordSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public bool IsFusionCore(FormKey item)
    {
        if (!_resolved)
        {
            _battery = _source.BatteryKeyword();
            _resolved = true;
        }
        return _battery is { } keyword && _source.KeywordsOf(item).Contains(keyword);
    }

    public IReadOnlyList<PowerArmorPartId>? PartsOf(FormKey furniture) => _source.PartsOf(furniture);

    public double? CoreCapacity(FormKey core) => _source.CoreCapacity(core);

    public IReadOnlyDictionary<PowerArmorPartId, PowerArmorPieceFacts>? PieceFactsOf(FormKey furniture) => _source.PieceFactsOf(furniture);

    public static PowerArmorRecords Of(RecordSource records) => new(new RadiclePowerArmorRecordSource(records));
}
