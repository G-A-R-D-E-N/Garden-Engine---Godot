namespace OpenCommonwealth.Services
{
using System.Globalization;
using Radicle.Interop;


public readonly struct RecordView
{
    private readonly RecordSource _source;

    public Record Record { get; }

    public string Signature { get; }

    public RecordView(RecordSource source, Record record, string signature)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(signature);
        _source = source;
        Record = record;
        Signature = signature;
    }

    public static RecordView? Of(RecordSource source, FormKey key, string signature) =>
        source.Winner(key) is { } record && source.Info(record).Signature == signature ? new RecordView(source, record, signature) : null;

    public string Path(string field) => Signature + "\\" + field;

    public string? Text(string field) => _source.GetField(Record, Path(field));

    public uint? UInt(string field) =>
        uint.TryParse(Text(field), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    public double? Float(string field) =>
        double.TryParse(Text(field), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    public FormKey? Link(string field) => _source.LinkKey(Record, Path(field));

    public IReadOnlyList<FormKey> Links(string listField) => _source.LinkKeys(Record, Path(listField));
}
}

namespace OpenCommonwealth.Services
{
using Radicle.Interop;


public readonly struct NpcView
{
    public const string Signature = "NPC_";
    public const string TemplateFlagsField = "TemplateFlags";
    public const string CrimeFactionField = "CrimeFaction";
    public const string RaceField = "Race";

    private readonly RecordView _view;

    private NpcView(RecordView view) => _view = view;

    public static NpcView? Of(RecordSource source, FormKey key) =>
        RecordView.Of(source, key, Signature) is { } view ? new NpcView(view) : null;

    public uint? TemplateFlags => _view.UInt(TemplateFlagsField);

    public FormKey? CrimeFaction => _view.Link(CrimeFactionField) is { LocalId: not 0 } key ? key : null;

    public FormKey? Race => _view.Link(RaceField);
}

public readonly struct RaceView
{
    public const string Signature = "RACE";
    public const string FlagsField = "Flags";
    public const string FlagsPath = Signature + "\\" + FlagsField;

    private readonly RecordView _view;

    private RaceView(RecordView view) => _view = view;

    public static RaceView? Of(RecordSource source, FormKey key) =>
        RecordView.Of(source, key, Signature) is { } view ? new RaceView(view) : null;

    public uint? Flags => _view.UInt(FlagsField);
}

public readonly struct GmstView
{
    public const string Signature = "GMST";
    public const string FloatValueField = "FloatValue";

    private readonly RecordView _view;

    public GmstView(RecordSource source, Record record) => _view = new RecordView(source, record, Signature);

    public double? FloatValue => _view.Float(FloatValueField);
}
}
