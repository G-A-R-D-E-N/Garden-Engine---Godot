#if TOOLS
using System.Globalization;
using Godot;
using Godot.Collections;
using Radicle.Interop;

namespace OpenCommonwealth.Editor;

public partial class RecordProxy : RefCounted
{
    private const string ValueName = "value";
    private const string Absent = "(not set)";
    private const string NoCopyName = "why_read_only";

    private readonly ObjectBrowser? _browser;
    private readonly FormKey _key;
    private readonly string? _title;
    private System.Collections.Generic.Dictionary<string, RecordField> _fields = new();
    private string? _noCopy;

    public RecordProxy()
    {
    }

    public RecordProxy(ObjectBrowser browser, FormKey key, string? title = null)
    {
        _browser = browser;
        _key = key;
        _title = title;
    }

    public FormKey Key => _key;

    private GlobalRow? Row => EditorGatewayHost.Gateway is { IsLoaded: true, IsLoading: false } gateway ? gateway.Global(_key) : null;

    public bool _dont_undo_redo() => true;

    public override Array<Dictionary> _GetPropertyList()
    {
        if (_title is not null) return FieldList();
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
        if (_title is not null && property == NoCopyName) return _noCopy is { } why ? (Variant)why : default;
        if (_title is not null)
            return _fields.TryGetValue(property, out var field) ? field.Text is { } text ? ToVariant(field, text) : field.WhyReadOnly ?? Absent : default;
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
        if (_title is not null)
        {
            if (!_fields.TryGetValue(property, out var field) || _browser is null) return false;
            _browser.CommitField(_key, $"{_title} {field.Name}", field, ToText(value));
            return true;
        }
        if (property != ValueName || Row is not { } row || _browser is null) return false;
        _browser.Commit(row, ToText(value));
        return true;
    }

    public override bool _PropertyCanRevert(StringName property)
    {
        if (_title is not null)
            return _fields.TryGetValue(property, out var field) && field is { WhyReadOnly: null, MasterText: { } master, Text: { } text }
                && !ToVariant(field, master).Equals(ToVariant(field, text));
        return property == ValueName && Row is { } row && Master(row) is { } globalMaster && globalMaster != Normal(row.Type, row.Value);
    }

    public override Variant _PropertyGetRevert(StringName property)
    {
        if (_title is not null)
            return _fields.TryGetValue(property, out var field) && field.MasterText is { } master ? ToVariant(field, master) : default;
        return property == ValueName && Row is { } row && Master(row) is { } globalMaster ? ToVariant(row.Type, globalMaster) : default;
    }

    private Array<Dictionary> FieldList()
    {
        var list = new Array<Dictionary>();
        _fields = new();
        var gateway = EditorGatewayHost.Gateway;
        if (gateway is not { IsLoaded: true, IsLoading: false } || gateway.Fields(_key) is not { } fields) return list;
        list.Add(Property(_title!, Variant.Type.Nil, PropertyUsageFlags.Category));
        _noCopy = gateway.WhyNoCopy(_key);
        if (_noCopy is not null) list.Add(Property(NoCopyName, Variant.Type.String, PropertyUsageFlags.Editor | PropertyUsageFlags.ReadOnly));
        var noPlugin = gateway.ActivePlugin is null;
        foreach (var field in fields)
        {
            _fields[field.Name] = field;
            var typed = field.WhyReadOnly is null;
            var type = typed ? field.Shape switch
            {
                FieldShape.Integer or FieldShape.Choice or FieldShape.Flags => Variant.Type.Int,
                FieldShape.Decimal => Variant.Type.Float,
                _ => Variant.Type.String,
            } : Variant.Type.String;
            var entry = Property(field.Name, type, typed && !noPlugin ? PropertyUsageFlags.Editor : PropertyUsageFlags.Editor | PropertyUsageFlags.ReadOnly);
            if (typed && field.Shape is FieldShape.Choice or FieldShape.Flags && field.Names.Count > 0)
            {
                entry["hint"] = (int)(field.Shape == FieldShape.Choice ? PropertyHint.Enum : PropertyHint.Flags);
                entry["hint_string"] = string.Join(",", field.Names.Select(n => $"{n.Name.Replace(",", " ").Replace(":", " ")}:{n.Value.ToString(CultureInfo.InvariantCulture)}"));
            }
            else if (typed && field.Shape == FieldShape.Integer)
            {
                entry["hint"] = (int)PropertyHint.Range;
                entry["hint_string"] = string.Format(CultureInfo.InvariantCulture, "{0:0},{1:0}", field.Minimum, field.Maximum);
            }
            list.Add(entry);
        }
        return list;
    }

    private static Variant ToVariant(RecordField field, string text)
    {
        var invariant = CultureInfo.InvariantCulture;
        return field.Shape switch
        {
            FieldShape.Integer or FieldShape.Choice or FieldShape.Flags when field.WhyReadOnly is null && long.TryParse(text, NumberStyles.Integer, invariant, out var n) => n,
            FieldShape.Decimal when field.WhyReadOnly is null && double.TryParse(text, NumberStyles.Float, invariant, out var f) => f,
            _ => text,
        };
    }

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
            GlobalType.Boolean when double.TryParse(text, NumberStyles.Float, invariant, out var b) => b != 0,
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
