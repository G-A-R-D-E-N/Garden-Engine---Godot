#if TOOLS
using System.Globalization;
using Godot;
using Godot.Collections;
using Radicle.Interop;

namespace OpenCommonwealth.Editor;

public partial class RecordProxy : RefCounted
{
    private const string ValueName = "value";

    private readonly ObjectBrowser? _browser;
    private readonly FormKey _key;

    public RecordProxy()
    {
    }

    public RecordProxy(ObjectBrowser browser, FormKey key)
    {
        _browser = browser;
        _key = key;
    }

    public FormKey Key => _key;

    private GlobalRow? Row => EditorGatewayHost.Gateway is { IsLoaded: true, IsLoading: false } gateway ? gateway.Global(_key) : null;

    public bool _dont_undo_redo() => true;

    public override Array<Dictionary> _GetPropertyList()
    {
        var list = new Array<Dictionary>();
        if (Row is not { } row) return list;
        list.Add(Property($"GLOB {row.EditorId}", Variant.Type.Nil, PropertyUsageFlags.Category));
        foreach (var name in new[] { "editor_id", "form_id", "type", "plugin" })
            list.Add(Property(name, Variant.Type.String, PropertyUsageFlags.Editor | PropertyUsageFlags.ReadOnly));
        var usage = _browser?.WhyNotEditable(row) is null ? PropertyUsageFlags.Editor : PropertyUsageFlags.Editor | PropertyUsageFlags.ReadOnly;
        var value = Property(ValueName, TypeOf(row.Type), usage);
        if (row.Type == GlobalType.Short)
        {
            value["hint"] = (int)PropertyHint.Range;
            value["hint_string"] = "-32768,32767";
        }
        list.Add(value);
        return list;
    }

    public override Variant _Get(StringName property)
    {
        if (Row is not { } row) return default;
        return property.ToString() switch
        {
            "editor_id" => row.EditorId,
            "form_id" => row.Key.ToString(),
            "type" => row.Type.ToString(),
            "plugin" => row.Plugin,
            ValueName => ToVariant(row.Type, row.Value),
            _ => default,
        };
    }

    public override bool _Set(StringName property, Variant value)
    {
        if (property != ValueName || Row is not { } row || _browser is null) return false;
        _browser.Commit(row, ToText(value));
        return true;
    }

    public override bool _PropertyCanRevert(StringName property) =>
        property == ValueName && Row is { } row && Master(row) is { } master && master != Normal(row.Type, row.Value);

    public override Variant _PropertyGetRevert(StringName property) =>
        property == ValueName && Row is { } row && Master(row) is { } master ? ToVariant(row.Type, master) : default;

    private static string? Master(GlobalRow row) =>
        EditorGatewayHost.Gateway?.MasterValue(row.Key) is { } text ? Normal(row.Type, text) : null;

    private static string? Normal(GlobalType type, string text) =>
        GlobalsEditorModel.TryParse(type, text, out var value, out _) ? value : null;

    private static Dictionary Property(string name, Variant.Type type, PropertyUsageFlags usage) =>
        new() { ["name"] = name, ["type"] = (int)type, ["usage"] = (int)usage };

    private static Variant.Type TypeOf(GlobalType type) => type switch
    {
        GlobalType.Short or GlobalType.Long => Variant.Type.Int,
        GlobalType.Float => Variant.Type.Float,
        GlobalType.Boolean => Variant.Type.Bool,
        _ => Variant.Type.String,
    };

    private static Variant ToVariant(GlobalType type, string text)
    {
        var invariant = CultureInfo.InvariantCulture;
        return type switch
        {
            GlobalType.Short or GlobalType.Long when long.TryParse(text, NumberStyles.Integer, invariant, out var n) => n,
            GlobalType.Float when double.TryParse(text, NumberStyles.Float, invariant, out var f) => f,
            GlobalType.Boolean => text == "1",
            _ => text,
        };
    }

    private static string ToText(Variant value) => value.VariantType switch
    {
        Variant.Type.Bool => value.AsBool() ? "1" : "0",
        Variant.Type.Int => value.AsInt64().ToString(CultureInfo.InvariantCulture),
        Variant.Type.Float => value.AsDouble().ToString("R", CultureInfo.InvariantCulture),
        _ => value.AsString(),
    };
}
#endif
