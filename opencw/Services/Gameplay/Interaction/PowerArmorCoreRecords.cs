using System.Globalization;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

internal sealed class PowerArmorCoreRecords
{
    private readonly RecordSource _records;
    private FormKey? _battery;
    private bool _resolved;

    public PowerArmorCoreRecords(RecordSource records)
    {
        _records = records;
    }

    public bool IsFusionCore(FormKey item)
    {
        var keyword = Battery;
        return keyword.HasValue && KeywordsOf(item).Contains(keyword.Value);
    }

    private FormKey? Battery
    {
        get
        {
            if (_resolved) return _battery;
            _battery = BatteryKeyword();
            _resolved = true;
            return _battery;
        }
    }

    public double? CoreCapacity(FormKey item)
    {
        try
        {
            if (_records.Winner(item) is not { } record || _records.Info(record).Signature != "AMMO") return null;
            return Number(_records.GetField(record, "AMMO\\Health")) is { } health && health > 0 ? health : null;
        }
        catch (RadicleException) { return null; }
    }

    private FormKey? BatteryKeyword()
    {
        try { return _records.FindEditorId(PowerArmorRecords.BatteryKeywordDefaultObject, "DFOB") is { } dfob ? _records.LinkKey(dfob, "DFOB\\Object") : null; }
        catch (RadicleException) { return null; }
    }

    private IReadOnlyList<FormKey> KeywordsOf(FormKey item)
    {
        try { return _records.Winner(item) is { } record ? _records.Keywords(record) : []; }
        catch (RadicleException) { return []; }
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}
