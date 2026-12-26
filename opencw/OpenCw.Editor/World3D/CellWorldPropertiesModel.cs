using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Editor.Studio;
using Radicle.Interop;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.World3D;

public enum CellWorldRecordKind
{
    Cell,
    Worldspace,
}

public sealed record CellWorldPropertiesSnapshot(
    string EditorId,
    string Name,
    string LightingTemplate,
    float WaterHeight,
    string AcousticSpace,
    string MusicType,
    string EncounterZone,
    string ImageSpace,
    string Climate,
    string Weather);

/// <summary>
/// Editable staged model for CELL and WRLD record properties with dirty tracking,
/// reset support, EditJournal command wrapping, and PluginFile writeback.
/// </summary>
public sealed class CellWorldPropertiesModel
{
    public const string FieldEditorId = "EditorId";
    public const string FieldName = "Name";
    public const string FieldLightingTemplate = "LightingTemplate";
    public const string FieldWaterHeight = "WaterHeight";
    public const string FieldAcousticSpace = "AcousticSpace";
    public const string FieldMusicType = "MusicType";
    public const string FieldEncounterZone = "EncounterZone";
    public const string FieldImageSpace = "ImageSpace";
    public const string FieldClimate = "Climate";
    public const string FieldWeather = "Weather";

    private CellWorldPropertiesSnapshot _original;
    private CellWorldPropertiesSnapshot _current;

    public FormKey RecordKey { get; private set; }
    public CellWorldRecordKind Kind { get; private set; }
    public string Signature => Kind == CellWorldRecordKind.Cell ? "CELL" : "WRLD";

    public string EditorId => _current.EditorId;
    public string Name => _current.Name;
    public string LightingTemplate => _current.LightingTemplate;
    public float WaterHeight => _current.WaterHeight;
    public string AcousticSpace => _current.AcousticSpace;
    public string MusicType => _current.MusicType;
    public string EncounterZone => _current.EncounterZone;
    public string ImageSpace => _current.ImageSpace;
    public string Climate => _current.Climate;
    public string Weather => _current.Weather;

    public CellWorldPropertiesSnapshot Original => _original;
    public CellWorldPropertiesSnapshot Current => _current;

    public bool IsDirty => DirtyFieldCount > 0;

    public int DirtyFieldCount
    {
        get
        {
            int count = 0;
            if (!string.Equals(_original.EditorId, _current.EditorId, StringComparison.Ordinal)) count++;
            if (!string.Equals(_original.Name, _current.Name, StringComparison.Ordinal)) count++;
            if (!string.Equals(_original.LightingTemplate, _current.LightingTemplate, StringComparison.Ordinal)) count++;
            if (MathF.Abs(_original.WaterHeight - _current.WaterHeight) > 0.0001f) count++;
            if (!string.Equals(_original.AcousticSpace, _current.AcousticSpace, StringComparison.Ordinal)) count++;
            if (!string.Equals(_original.MusicType, _current.MusicType, StringComparison.Ordinal)) count++;
            if (!string.Equals(_original.EncounterZone, _current.EncounterZone, StringComparison.Ordinal)) count++;
            if (!string.Equals(_original.ImageSpace, _current.ImageSpace, StringComparison.Ordinal)) count++;
            if (!string.Equals(_original.Climate, _current.Climate, StringComparison.Ordinal)) count++;
            if (!string.Equals(_original.Weather, _current.Weather, StringComparison.Ordinal)) count++;
            return count;
        }
    }

    public event Action<CellWorldPropertiesModel>? Changed;

    public CellWorldPropertiesModel(
        FormKey recordKey = default,
        CellWorldRecordKind kind = CellWorldRecordKind.Cell,
        CellWorldPropertiesSnapshot? initial = null)
    {
        RecordKey = recordKey;
        Kind = kind;
        var seed = initial ?? new CellWorldPropertiesSnapshot(
            EditorId: string.Empty,
            Name: string.Empty,
            LightingTemplate: string.Empty,
            WaterHeight: 0f,
            AcousticSpace: string.Empty,
            MusicType: string.Empty,
            EncounterZone: string.Empty,
            ImageSpace: string.Empty,
            Climate: string.Empty,
            Weather: string.Empty);
        _original = seed;
        _current = seed;
    }

    public void Load(FormKey recordKey, CellWorldRecordKind kind, CellWorldPropertiesSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        RecordKey = recordKey;
        Kind = kind;
        _original = snapshot;
        _current = snapshot;
        Changed?.Invoke(this);
    }

    public bool IsFieldDirty(string fieldName)
    {
        if (fieldName == FieldEditorId) return !string.Equals(_original.EditorId, _current.EditorId, StringComparison.Ordinal);
        if (fieldName == FieldName) return !string.Equals(_original.Name, _current.Name, StringComparison.Ordinal);
        if (fieldName == FieldLightingTemplate) return !string.Equals(_original.LightingTemplate, _current.LightingTemplate, StringComparison.Ordinal);
        if (fieldName == FieldWaterHeight) return MathF.Abs(_original.WaterHeight - _current.WaterHeight) > 0.0001f;
        if (fieldName == FieldAcousticSpace) return !string.Equals(_original.AcousticSpace, _current.AcousticSpace, StringComparison.Ordinal);
        if (fieldName == FieldMusicType) return !string.Equals(_original.MusicType, _current.MusicType, StringComparison.Ordinal);
        if (fieldName == FieldEncounterZone) return !string.Equals(_original.EncounterZone, _current.EncounterZone, StringComparison.Ordinal);
        if (fieldName == FieldImageSpace) return !string.Equals(_original.ImageSpace, _current.ImageSpace, StringComparison.Ordinal);
        if (fieldName == FieldClimate) return !string.Equals(_original.Climate, _current.Climate, StringComparison.Ordinal);
        if (fieldName == FieldWeather) return !string.Equals(_original.Weather, _current.Weather, StringComparison.Ordinal);
        return false;
    }

    public string GetFieldString(string fieldName)
    {
        if (fieldName == FieldEditorId) return _current.EditorId;
        if (fieldName == FieldName) return _current.Name;
        if (fieldName == FieldLightingTemplate) return _current.LightingTemplate;
        if (fieldName == FieldWaterHeight) return _current.WaterHeight.ToString("0.###", CultureInfo.InvariantCulture);
        if (fieldName == FieldAcousticSpace) return _current.AcousticSpace;
        if (fieldName == FieldMusicType) return _current.MusicType;
        if (fieldName == FieldEncounterZone) return _current.EncounterZone;
        if (fieldName == FieldImageSpace) return _current.ImageSpace;
        if (fieldName == FieldClimate) return _current.Climate;
        if (fieldName == FieldWeather) return _current.Weather;
        return string.Empty;
    }

    public bool SetFieldString(string fieldName, string value)
    {
        value ??= string.Empty;
        CellWorldPropertiesSnapshot updated;
        if (fieldName == FieldEditorId)
        {
            updated = _current with { EditorId = value };
        }
        else if (fieldName == FieldName)
        {
            updated = _current with { Name = value };
        }
        else if (fieldName == FieldLightingTemplate)
        {
            updated = _current with { LightingTemplate = value };
        }
        else if (fieldName == FieldWaterHeight)
        {
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedWater)
                || !float.IsFinite(parsedWater))
                return false;
            updated = _current with { WaterHeight = parsedWater };
        }
        else if (fieldName == FieldAcousticSpace)
        {
            updated = _current with { AcousticSpace = value };
        }
        else if (fieldName == FieldMusicType)
        {
            updated = _current with { MusicType = value };
        }
        else if (fieldName == FieldEncounterZone)
        {
            updated = _current with { EncounterZone = value };
        }
        else if (fieldName == FieldImageSpace)
        {
            updated = _current with { ImageSpace = value };
        }
        else if (fieldName == FieldClimate)
        {
            updated = _current with { Climate = value };
        }
        else if (fieldName == FieldWeather)
        {
            updated = _current with { Weather = value };
        }
        else
        {
            return false;
        }

        if (Equals(updated, _current))
            return false;

        _current = updated;
        Changed?.Invoke(this);
        return true;
    }

    public bool SetWaterHeight(float waterHeight)
    {
        if (!float.IsFinite(waterHeight) || MathF.Abs(_current.WaterHeight - waterHeight) <= 0.0001f)
            return false;

        _current = _current with { WaterHeight = waterHeight };
        Changed?.Invoke(this);
        return true;
    }

    public IStudioEditCommand CreateEditCommand(string fieldName, string newValue)
    {
        string previous = GetFieldString(fieldName);
        return new CellWorldPropertyEditCommand(this, fieldName, previous, newValue);
    }

    public void Reset()
    {
        if (!IsDirty)
            return;
        _current = _original;
        Changed?.Invoke(this);
    }

    public void MarkCommitted()
    {
        _original = _current;
        Changed?.Invoke(this);
    }

    public IReadOnlyDictionary<string, string> DirtyFieldPaths()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (IsFieldDirty(FieldEditorId)) map["EDID"] = _current.EditorId;
        if (IsFieldDirty(FieldName)) map["FULL"] = _current.Name;
        if (IsFieldDirty(FieldLightingTemplate)) map["LTMP"] = _current.LightingTemplate;
        if (IsFieldDirty(FieldWaterHeight)) map["XCLW"] = _current.WaterHeight.ToString("0.###", CultureInfo.InvariantCulture);
        if (IsFieldDirty(FieldAcousticSpace)) map["XCAS"] = _current.AcousticSpace;
        if (IsFieldDirty(FieldMusicType)) map["XCMO"] = _current.MusicType;
        if (IsFieldDirty(FieldEncounterZone)) map["XEZN"] = _current.EncounterZone;
        if (IsFieldDirty(FieldImageSpace)) map["XCIM"] = _current.ImageSpace;
        if (IsFieldDirty(FieldClimate)) map["CNAM"] = _current.Climate;
        if (IsFieldDirty(FieldWeather)) map["WNAM"] = _current.Weather;
        return map;
    }

    public int ApplyTo(PluginFile plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        int applied = 0;
        foreach (var (path, value) in DirtyFieldPaths())
        {
            if (plugin.SetField(RecordKey, path, value))
                applied++;
        }
        return applied;
    }
}

public sealed class CellWorldPropertyEditCommand : IStudioEditCommand
{
    private readonly CellWorldPropertiesModel _model;
    private readonly string _fieldName;
    private readonly string _previousValue;
    private string _newValue;

    public CellWorldPropertyEditCommand(
        CellWorldPropertiesModel model,
        string fieldName,
        string previousValue,
        string newValue)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _fieldName = fieldName ?? throw new ArgumentNullException(nameof(fieldName));
        _previousValue = previousValue ?? string.Empty;
        _newValue = newValue ?? string.Empty;
    }

    public string Description => $"Edit {_model.Signature} {_fieldName}";
    public string? CoalesceKey => $"cellprop:{_model.RecordKey}:{_fieldName}";

    public void Apply() => _model.SetFieldString(_fieldName, _newValue);

    public void Undo() => _model.SetFieldString(_fieldName, _previousValue);

    public bool TryCoalesce(IStudioEditCommand next)
    {
        if (next is not CellWorldPropertyEditCommand other)
            return false;
        if (!ReferenceEquals(_model, other._model))
            return false;
        if (!string.Equals(_fieldName, other._fieldName, StringComparison.Ordinal))
            return false;

        _newValue = other._newValue;
        return true;
    }
}
