using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Editor.Studio;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.World3D;

public readonly record struct Vec3D(float X, float Y, float Z)
{
    public static readonly Vec3D Zero = new(0f, 0f, 0f);

    public static Vec3D operator +(Vec3D a, Vec3D b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3D operator -(Vec3D a, Vec3D b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
}

public sealed record PlacedRefDraft(
    FormKey RefKey,
    FormKey BaseKey,
    string BaseSignature,
    string EditorId,
    Vec3D Position,
    Vec3D RotationRad,
    float Scale = 1f,
    bool IsDeleted = false);

public sealed record RefTransformSnapshot(
    FormKey RefKey,
    Vec3D Position,
    Vec3D RotationRad,
    float Scale);

public sealed class LevelDesignSettings
{
    public bool GridSnapEnabled { get; set; } = true;
    public float GridStep { get; set; } = 32f;
    public bool AngleSnapEnabled { get; set; } = true;
    public float AngleStepDeg { get; set; } = 15f;
    public bool ShowMarkers { get; set; } = true;
    public bool ShowLighting { get; set; } = true;
    public bool ShowCollision { get; set; }
    public bool ShowNavmesh { get; set; }

    public LevelDesignSettings Clone() => new()
    {
        GridSnapEnabled = GridSnapEnabled,
        GridStep = GridStep,
        AngleSnapEnabled = AngleSnapEnabled,
        AngleStepDeg = AngleStepDeg,
        ShowMarkers = ShowMarkers,
        ShowLighting = ShowLighting,
        ShowCollision = ShowCollision,
        ShowNavmesh = ShowNavmesh,
    };
}

/// <summary>
/// Pure C# controller model for 3D reference placement, snapping, drop-to-ground,
/// duplicate/delete, viewport overlay settings, and undoable EditJournal commands.
/// </summary>
public sealed class PlacementControllerModel
{
    public static readonly float[] SupportedGridSteps = [16f, 32f, 64f, 128f];
    public static readonly float[] SupportedAngleStepsDeg = [15f, 45f, 90f];

    private readonly List<PlacedRefDraft> _references = new();
    private readonly Dictionary<FormKey, int> _indexByKey = new();
    private uint _nextLocalRefId = 1;

    public EditJournal Journal { get; }
    public LevelDesignSettings Settings { get; } = new();
    public IReadOnlyList<PlacedRefDraft> References => _references;
    public FormKey? SelectedRefKey { get; private set; }

    public event Action? Changed;

    public PlacementControllerModel(EditJournal? journal = null)
    {
        Journal = journal ?? new EditJournal();
    }

    public static Vec3D SnapPosition(Vec3D pos, float gridStep, bool enabled)
    {
        if (!enabled || gridStep <= 0f || !float.IsFinite(gridStep))
            return pos;

        return new Vec3D(
            MathF.Round(pos.X / gridStep) * gridStep,
            MathF.Round(pos.Y / gridStep) * gridStep,
            MathF.Round(pos.Z / gridStep) * gridStep);
    }

    public static float SnapAngleDegrees(float deg, float angleStep, bool enabled)
    {
        if (!enabled || angleStep <= 0f || !float.IsFinite(angleStep))
            return deg;

        return MathF.Round(deg / angleStep) * angleStep;
    }

    public static Vec3D SnapRotationRadians(Vec3D rotRad, float angleStepDeg, bool enabled)
    {
        if (!enabled || angleStepDeg <= 0f || !float.IsFinite(angleStepDeg))
            return rotRad;

        const float radToDeg = 180f / MathF.PI;
        const float degToRad = MathF.PI / 180f;

        return new Vec3D(
            SnapAngleDegrees(rotRad.X * radToDeg, angleStepDeg, true) * degToRad,
            SnapAngleDegrees(rotRad.Y * radToDeg, angleStepDeg, true) * degToRad,
            SnapAngleDegrees(rotRad.Z * radToDeg, angleStepDeg, true) * degToRad);
    }

    public static Vec3D DropToSurface(Vec3D pos, float surfaceY, float boundsMinY)
    {
        float deltaY = surfaceY - boundsMinY;
        return new Vec3D(pos.X, pos.Y + deltaY, pos.Z);
    }

    public FormKey AllocateRefKey(string pluginName = "Active.esp")
    {
        string plugin = string.IsNullOrWhiteSpace(pluginName) ? "Active.esp" : pluginName;
        FormKey candidate;
        do
        {
            candidate = new FormKey(plugin, _nextLocalRefId++);
        }
        while (_indexByKey.ContainsKey(candidate));
        return candidate;
    }

    public PlacedRefDraft? Get(FormKey refKey) =>
        _indexByKey.TryGetValue(refKey, out int idx) ? _references[idx] : null;

    public bool TryGet(FormKey refKey, out PlacedRefDraft draft)
    {
        if (_indexByKey.TryGetValue(refKey, out int idx))
        {
            draft = _references[idx];
            return true;
        }
        draft = null!;
        return false;
    }

    public IReadOnlyList<PlacedRefDraft> GetActiveReferences() =>
        _references.Where(r => !r.IsDeleted).ToList();

    public void Select(FormKey? refKey)
    {
        if (refKey.HasValue && (!_indexByKey.ContainsKey(refKey.Value) || _references[_indexByKey[refKey.Value]].IsDeleted))
            refKey = null;

        if (Equals(SelectedRefKey, refKey))
            return;

        SelectedRefKey = refKey;
        Changed?.Invoke();
    }

    public void NotifySettingsChanged() => Changed?.Invoke();

    public void Clear()
    {
        _references.Clear();
        _indexByKey.Clear();
        SelectedRefKey = null;
        Changed?.Invoke();
    }

    public PlacedRefDraft Place(
        FormKey baseKey,
        string baseSignature,
        string editorId,
        Vec3D position,
        Vec3D? rotationRad = null,
        float scale = 1f,
        string pluginName = "Active.esp")
    {
        var snappedPos = SnapPosition(position, Settings.GridStep, Settings.GridSnapEnabled);
        var snappedRot = SnapRotationRadians(rotationRad ?? Vec3D.Zero, Settings.AngleStepDeg, Settings.AngleSnapEnabled);
        var draft = new PlacedRefDraft(
            RefKey: AllocateRefKey(pluginName),
            BaseKey: baseKey,
            BaseSignature: baseSignature ?? string.Empty,
            EditorId: string.IsNullOrWhiteSpace(editorId) ? baseKey.ToString() : editorId,
            Position: snappedPos,
            RotationRad: snappedRot,
            Scale: MathF.Max(0.01f, scale),
            IsDeleted: false);

        Journal.Execute(new PlaceReferenceCommand(this, draft));
        return draft;
    }

    public bool Transform(FormKey refKey, Vec3D newPosition, Vec3D newRotationRad, float newScale, string? coalesceKey = null)
    {
        if (!TryGet(refKey, out var current) || current.IsDeleted)
            return false;

        var after = new RefTransformSnapshot(refKey, newPosition, newRotationRad, MathF.Max(0.01f, newScale));
        var before = new RefTransformSnapshot(refKey, current.Position, current.RotationRad, current.Scale);
        Journal.Execute(new TransformReferenceCommand(this, before, after, coalesceKey));
        return true;
    }

    public bool DropSelectedToSurface(float surfaceY, float boundsMinY)
    {
        if (!SelectedRefKey.HasValue || !TryGet(SelectedRefKey.Value, out var current) || current.IsDeleted)
            return false;

        var dropped = DropToSurface(current.Position, surfaceY, boundsMinY);
        return Transform(current.RefKey, dropped, current.RotationRad, current.Scale);
    }

    public PlacedRefDraft? Duplicate(FormKey sourceRefKey, Vec3D? offset = null, string? pluginName = null)
    {
        if (!TryGet(sourceRefKey, out var source) || source.IsDeleted)
            return null;

        var delta = offset ?? new Vec3D(Settings.GridStep, 0f, 0f);
        var targetPos = SnapPosition(source.Position + delta, Settings.GridStep, Settings.GridSnapEnabled);
        var targetKey = AllocateRefKey(pluginName ?? source.RefKey.Plugin);
        var duplicate = source with
        {
            RefKey = targetKey,
            EditorId = $"{source.EditorId}_Copy",
            Position = targetPos,
            IsDeleted = false,
        };

        Journal.Execute(new DuplicateReferenceCommand(this, sourceRefKey, duplicate));
        return duplicate;
    }

    public bool Delete(FormKey refKey)
    {
        if (!TryGet(refKey, out var current) || current.IsDeleted)
            return false;

        Journal.Execute(new DeleteReferenceCommand(this, refKey));
        return true;
    }

    internal void InsertOrRestoreInternal(PlacedRefDraft draft)
    {
        if (_indexByKey.TryGetValue(draft.RefKey, out int idx))
        {
            _references[idx] = draft with { IsDeleted = false };
        }
        else
        {
            _indexByKey[draft.RefKey] = _references.Count;
            _references.Add(draft);
        }

        SelectedRefKey = draft.RefKey;
        Changed?.Invoke();
    }

    internal void RemoveHardInternal(FormKey refKey)
    {
        if (!_indexByKey.TryGetValue(refKey, out int idx))
            return;

        _references.RemoveAt(idx);
        _indexByKey.Clear();
        for (int i = 0; i < _references.Count; i++)
            _indexByKey[_references[i].RefKey] = i;

        if (Equals(SelectedRefKey, refKey))
            SelectedRefKey = null;

        Changed?.Invoke();
    }

    internal void SetDeletedInternal(FormKey refKey, bool isDeleted)
    {
        if (!_indexByKey.TryGetValue(refKey, out int idx))
            return;

        _references[idx] = _references[idx] with { IsDeleted = isDeleted };
        if (isDeleted && Equals(SelectedRefKey, refKey))
            SelectedRefKey = null;
        else if (!isDeleted)
            SelectedRefKey = refKey;

        Changed?.Invoke();
    }

    internal void ApplyTransformInternal(RefTransformSnapshot snapshot)
    {
        if (!_indexByKey.TryGetValue(snapshot.RefKey, out int idx))
            return;

        _references[idx] = _references[idx] with
        {
            Position = snapshot.Position,
            RotationRad = snapshot.RotationRad,
            Scale = MathF.Max(0.01f, snapshot.Scale),
        };
        Changed?.Invoke();
    }
}

public sealed class PlaceReferenceCommand : IStudioEditCommand
{
    private readonly PlacementControllerModel _model;
    private readonly PlacedRefDraft _draft;

    public PlaceReferenceCommand(PlacementControllerModel model, PlacedRefDraft draft)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _draft = draft ?? throw new ArgumentNullException(nameof(draft));
    }

    public string Description => $"Place {_draft.EditorId} ({_draft.RefKey})";

    public void Apply() => _model.InsertOrRestoreInternal(_draft);

    public void Undo() => _model.RemoveHardInternal(_draft.RefKey);
}

public sealed class TransformReferenceCommand : IStudioEditCommand
{
    private readonly PlacementControllerModel _model;
    private readonly RefTransformSnapshot _before;
    private RefTransformSnapshot _after;
    private readonly string? _coalesceKey;

    public TransformReferenceCommand(
        PlacementControllerModel model,
        RefTransformSnapshot before,
        RefTransformSnapshot after,
        string? coalesceKey = null)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _before = before ?? throw new ArgumentNullException(nameof(before));
        _after = after ?? throw new ArgumentNullException(nameof(after));
        _coalesceKey = string.IsNullOrWhiteSpace(coalesceKey) ? $"transform:{before.RefKey}" : coalesceKey;
    }

    public string Description => $"Transform {_before.RefKey}";
    public string? CoalesceKey => _coalesceKey;

    public void Apply() => _model.ApplyTransformInternal(_after);

    public void Undo() => _model.ApplyTransformInternal(_before);

    public bool TryCoalesce(IStudioEditCommand next)
    {
        if (next is not TransformReferenceCommand other)
            return false;
        if (!ReferenceEquals(_model, other._model))
            return false;
        if (!Equals(_before.RefKey, other._before.RefKey))
            return false;

        _after = other._after;
        return true;
    }
}

public sealed class DuplicateReferenceCommand : IStudioEditCommand
{
    private readonly PlacementControllerModel _model;
    private readonly FormKey _sourceRefKey;
    private readonly PlacedRefDraft _duplicate;

    public DuplicateReferenceCommand(
        PlacementControllerModel model,
        FormKey sourceRefKey,
        PlacedRefDraft duplicate)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _sourceRefKey = sourceRefKey;
        _duplicate = duplicate ?? throw new ArgumentNullException(nameof(duplicate));
    }

    public string Description => $"Duplicate {_sourceRefKey} -> {_duplicate.RefKey}";

    public void Apply() => _model.InsertOrRestoreInternal(_duplicate);

    public void Undo()
    {
        _model.RemoveHardInternal(_duplicate.RefKey);
        _model.Select(_sourceRefKey);
    }
}

public sealed class DeleteReferenceCommand : IStudioEditCommand
{
    private readonly PlacementControllerModel _model;
    private readonly FormKey _refKey;

    public DeleteReferenceCommand(PlacementControllerModel model, FormKey refKey)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _refKey = refKey;
    }

    public string Description => $"Delete {_refKey}";

    public void Apply() => _model.SetDeletedInternal(_refKey, true);

    public void Undo() => _model.SetDeletedInternal(_refKey, false);
}

public sealed class BatchTransformCommand : IStudioEditCommand
{
    private readonly PlacementControllerModel _model;
    private readonly IReadOnlyList<(RefTransformSnapshot Before, RefTransformSnapshot After)> _items;

    public BatchTransformCommand(
        PlacementControllerModel model,
        IReadOnlyList<(RefTransformSnapshot Before, RefTransformSnapshot After)> items)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _items = items ?? throw new ArgumentNullException(nameof(items));
    }

    public string Description => $"Transform {_items.Count} references";

    public void Apply()
    {
        foreach (var item in _items)
            _model.ApplyTransformInternal(item.After);
    }

    public void Undo()
    {
        for (int i = _items.Count - 1; i >= 0; i--)
            _model.ApplyTransformInternal(_items[i].Before);
    }
}
