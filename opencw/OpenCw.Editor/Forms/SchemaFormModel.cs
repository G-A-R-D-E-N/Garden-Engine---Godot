using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Editor.Studio;
using Radicle.Interop;
using FieldKind = Radicle.Interop.Native.FieldKind;

namespace OpenCommonwealth.Editor.Forms;

public sealed record SchemaFieldEdit(
    FormKey RecordKey,
    string Path,
    string PreviousValue,
    string NewValue);

public sealed record SchemaFieldSection(
    string Name,
    IReadOnlyList<SchemaFieldItem> Fields);

public sealed class SchemaFieldItem
{
    public SchemaFieldItem(
        string path,
        string label,
        string section,
        FieldKind kind,
        string? subrecord,
        bool canInsert,
        bool repeated,
        bool localized,
        double minimum,
        double maximum,
        IReadOnlyList<string> enumNames,
        string originalValue)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
        Label = label ?? path;
        Section = section ?? "General";
        Kind = kind;
        Subrecord = subrecord;
        CanInsert = canInsert;
        Repeated = repeated;
        Localized = localized;
        Minimum = minimum;
        Maximum = maximum;
        EnumNames = enumNames ?? [];
        OriginalValue = originalValue ?? string.Empty;
        CurrentValue = OriginalValue;
    }

    public string Path { get; }
    public string Label { get; }
    public string Section { get; }
    public FieldKind Kind { get; }
    public string? Subrecord { get; }
    public bool CanInsert { get; }
    public bool Repeated { get; }
    public bool Localized { get; }
    public double Minimum { get; }
    public double Maximum { get; }
    public IReadOnlyList<string> EnumNames { get; }

    public string OriginalValue { get; internal set; }
    public string CurrentValue { get; internal set; }
    public bool IsDirty => !string.Equals(OriginalValue, CurrentValue, StringComparison.Ordinal);
}

/// <summary>
/// Generic schema-driven form editor model backed by Radicle's RecordFieldSchemaEx metadata.
/// Groups fields into logical sections, stages edits with undo/redo metadata, and applies
/// committed changes through Radicle PluginFile.SetField.
/// </summary>
public sealed class SchemaFormModel
{
    private readonly List<SchemaFieldItem> _fields;
    private readonly Dictionary<string, SchemaFieldItem> _byPath;
    private readonly List<SchemaFieldSection> _sections;

    public FormKey RecordKey { get; }
    public string Signature { get; }
    public string SourcePlugin { get; }
    public IReadOnlyList<SchemaFieldItem> Fields => _fields;
    public IReadOnlyList<SchemaFieldSection> Sections => _sections;

    public int DirtyFieldCount => _fields.Count(f => f.IsDirty);
    public bool IsDirty => _fields.Any(f => f.IsDirty);

    public event Action<SchemaFormModel>? Changed;

    private SchemaFormModel(
        FormKey recordKey,
        string signature,
        string sourcePlugin,
        List<SchemaFieldItem> fields)
    {
        RecordKey = recordKey;
        Signature = signature ?? throw new ArgumentNullException(nameof(signature));
        SourcePlugin = sourcePlugin ?? string.Empty;
        _fields = fields;
        _byPath = new Dictionary<string, SchemaFieldItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
            _byPath[field.Path] = field;

        _sections = _fields
            .GroupBy(f => f.Section, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SchemaFieldSection(g.Key, g.ToArray()))
            .ToList();
    }

    public static SchemaFormModel LoadFromSchema(
        FormKey recordKey,
        string signature,
        string sourcePlugin,
        IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(signature);
        var entries = RecordFieldSchemaEx.For(signature);
        return FromSchemaEntries(recordKey, signature, sourcePlugin, entries, values);
    }

    public static SchemaFormModel FromSchemaEntries(
        FormKey recordKey,
        string signature,
        string sourcePlugin,
        IReadOnlyList<FieldSchemaExEntry> schema,
        IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(values);

        var items = new List<SchemaFieldItem>(schema.Count);
        foreach (var entry in schema)
        {
            var initial = LookupValue(values, entry.Path) ?? string.Empty;
            var label = FormatLabel(entry.Path);
            var section = ClassifySection(entry);
            items.Add(new SchemaFieldItem(
                path: entry.Path,
                label: label,
                section: section,
                kind: entry.Kind,
                subrecord: entry.Subrecord,
                canInsert: entry.CanInsert,
                repeated: entry.Repeated,
                localized: entry.Localized,
                minimum: entry.Minimum,
                maximum: entry.Maximum,
                enumNames: entry.Names,
                originalValue: initial));
        }

        return new SchemaFormModel(recordKey, signature, sourcePlugin, items);
    }

    public SchemaFieldItem? GetField(string path) =>
        string.IsNullOrWhiteSpace(path) ? null : _byPath.GetValueOrDefault(path);

    public SchemaFieldSection? GetSection(string name) =>
        _sections.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool StageEdit(string path, string newValue, out SchemaFieldEdit? edit)
    {
        ArgumentNullException.ThrowIfNull(path);
        newValue ??= string.Empty;

        if (!_byPath.TryGetValue(path, out var item))
        {
            edit = null;
            return false;
        }

        if (string.Equals(item.CurrentValue, newValue, StringComparison.Ordinal))
        {
            edit = null;
            return false;
        }

        var previous = item.CurrentValue;
        item.CurrentValue = newValue;
        edit = new SchemaFieldEdit(RecordKey, item.Path, previous, newValue);
        Changed?.Invoke(this);
        return true;
    }

    public IStudioEditCommand CreateEditCommand(string path, string newValue)
    {
        ArgumentNullException.ThrowIfNull(path);
        var item = GetField(path) ?? throw new KeyNotFoundException($"Field not found in schema: {path}");
        return new SchemaFieldEditCommand(this, path, item.CurrentValue, newValue ?? string.Empty);
    }

    public bool RevertField(string path)
    {
        if (!_byPath.TryGetValue(path, out var item) || !item.IsDirty)
            return false;

        item.CurrentValue = item.OriginalValue;
        Changed?.Invoke(this);
        return true;
    }

    public void ResetAll()
    {
        var any = false;
        foreach (var item in _fields)
        {
            if (item.IsDirty)
            {
                item.CurrentValue = item.OriginalValue;
                any = true;
            }
        }

        if (any)
            Changed?.Invoke(this);
    }

    public void MarkCommitted()
    {
        var any = false;
        foreach (var item in _fields)
        {
            if (item.IsDirty)
            {
                item.OriginalValue = item.CurrentValue;
                any = true;
            }
        }

        if (any)
            Changed?.Invoke(this);
    }

    public IReadOnlyList<SchemaFieldEdit> GetStagedEdits() =>
        _fields
            .Where(f => f.IsDirty)
            .Select(f => new SchemaFieldEdit(RecordKey, f.Path, f.OriginalValue, f.CurrentValue))
            .ToArray();

    /// <summary>
    /// Writes all staged field edits into the provided Radicle PluginFile.
    /// Does not mark the model committed until the caller confirms persistence/save.
    /// </summary>
    public int ApplyToPlugin(PluginFile plugin, FormKey? targetKey = null)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var key = targetKey ?? RecordKey;
        var applied = 0;
        foreach (var item in _fields)
        {
            if (!item.IsDirty)
                continue;
            if (plugin.SetField(key, item.Path, item.CurrentValue))
                applied++;
        }
        return applied;
    }

    private static string ClassifySection(FieldSchemaExEntry entry)
    {
        var path = entry.Path;
        if (path.EndsWith("EditorId", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("EDID", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("Name", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("FULL", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("Description", StringComparison.OrdinalIgnoreCase))
            return "Identity";

        if (entry.Kind is FieldKind.FormlinkList or FieldKind.CountedArray)
            return "Lists";

        if (entry.Kind == FieldKind.SubrecordGroup)
            return "Groups";

        if (entry.Kind == FieldKind.Formlink)
            return "Links";

        if (entry.Names.Count > 0)
            return "Flags & Enums";

        if (entry.Kind == FieldKind.String)
            return "Text";

        return "Values";
    }

    private static string FormatLabel(string path)
    {
        var sep = path.LastIndexOf('\\');
        if (sep >= 0 && sep < path.Length - 1)
            return path[(sep + 1)..];
        var dot = path.LastIndexOf('.');
        if (dot >= 0 && dot < path.Length - 1)
            return path[(dot + 1)..];
        return path;
    }

    private static string? LookupValue(IReadOnlyDictionary<string, string?> values, string path)
    {
        if (values.TryGetValue(path, out var exact))
            return exact;
        foreach (var kv in values)
        {
            if (string.Equals(kv.Key, path, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }
}

/// <summary>
/// Undoable EditJournal command wrapping a single staged field edit on a <see cref="SchemaFormModel"/>.
/// Supports coalescing rapid edits to the same record field.
/// </summary>
public sealed class SchemaFieldEditCommand : IStudioEditCommand
{
    private readonly SchemaFormModel _model;
    private readonly string _path;
    private readonly string _previousValue;
    private string _newValue;

    public SchemaFieldEditCommand(SchemaFormModel model, string path, string previousValue, string newValue)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _previousValue = previousValue ?? string.Empty;
        _newValue = newValue ?? string.Empty;
    }

    public string Description => $"Edit {_model.Signature} {_model.RecordKey} {_path}";
    public string CoalesceKey => $"{_model.RecordKey}|{_path}";

    public void Apply() => _model.StageEdit(_path, _newValue, out _);

    public void Undo() => _model.StageEdit(_path, _previousValue, out _);

    public bool TryCoalesce(IStudioEditCommand next)
    {
        if (next is not SchemaFieldEditCommand other)
            return false;
        if (!ReferenceEquals(_model, other._model))
            return false;
        if (!string.Equals(_path, other._path, StringComparison.OrdinalIgnoreCase))
            return false;

        _newValue = other._newValue;
        return true;
    }
}
