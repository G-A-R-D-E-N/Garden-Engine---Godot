#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

[Tool]
public partial class ReferenceInspectorDock : VBoxContainer
{
    private const string RefFormKeyMeta = "fo4_form_key";

    private ReferenceInspector _inspector = null!;
    private EditorSelection? _selection;

    private string? _cachedCellId;
    private EditorRecordHandle? _cachedEnv;
    private Dictionary<string, ReferenceProperties> _cache = new();
    private Dictionary<string, ReferenceProperties> _saved = new();
    private Dictionary<string, UsedByInfo> _usedBy = new();
    private CellDetails? _cell;
    private int _savedRevision = -1;
    private int _requestToken;
    private Node3D? _selected;

    public override void _Ready()
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        _inspector = new ReferenceInspector();
        _inspector.TransformEdited += OnTransformEdited;
        _inspector.Committed += OnCommitted;
        AddChild(_inspector);

        _selection = EditorInterface.Singleton.GetSelection();
        _selection.SelectionChanged += OnSelectionChanged;
        OnSelectionChanged();
    }

    public override void _ExitTree()
    {
        if (_selection != null && IsInstanceValid(_selection))
            _selection.SelectionChanged -= OnSelectionChanged;
        _selection = null;
    }

    private void OnSelectionChanged()
    {
        var token = ++_requestToken;

        var node = _selection?.GetSelectedNodes().OfType<Node>().FirstOrDefault();
        var carrier = FindReferenceNode(node);
        _selected = carrier as Node3D;
        if (carrier == null)
        {
            _inspector.ShowMessage(node == null ? "No reference selected" : "Not a Fallout 4 reference");
            return;
        }

        var formKey = carrier.GetMeta(RefFormKeyMeta).AsString();
        var cellId = CellIdOf(carrier);
        if (string.IsNullOrEmpty(cellId))
        {
            _inspector.ShowMessage("Scene has no cell FormKey - recompile it");
            return;
        }

        if (EditorRecordSession.ActiveHandle is not { } environment)
        {
            _inspector.ShowMessage("Load an environment in the Cell Viewer first");
            return;
        }

        if (_cachedCellId == cellId && EditorRecordHandle.Same(_cachedEnv, environment))
        {
            Present(formKey);
            return;
        }

        _inspector.ShowMessage("Reading cell...");
        LoadCell(cellId!, formKey, token);
    }

    private void LoadCell(string cellId, string formKey, int token)
    {
        var env = EditorRecordSession.ActiveHandle;
        Task.Run(() =>
        {
            Dictionary<string, ReferenceProperties> loaded;
            CellDetails? cell = null;
            string? error = null;
            try
            {
                (error, loaded) = EditorCellPipeline.ReadReferences(cellId, env);
                if (error == null)
                {
                    try { cell = EditorCellPipeline.ReadCellDetails(cellId, env); }
                    catch (Exception ex) { GD.PushWarning($"Cell details: {ex.Message}"); }
                }
            }
            catch (Exception ex)
            {
                loaded = new Dictionary<string, ReferenceProperties>();
                error = ex.Message;
            }

            Callable.From(() =>
            {
                if (token != _requestToken || !IsInstanceValid(this)) return;
                if (error != null) { _inspector.ShowMessage(error); return; }
                ClearSavedOnSessionChange();
                foreach (var (key, reference) in _saved)
                    if (loaded.ContainsKey(key)) loaded[key] = reference;
                _cache = loaded;
                _usedBy.Clear();
                _cell = cell;
                _cachedCellId = cellId;
                if (env != null) _cachedEnv = env;
                Present(formKey);
            }).CallDeferred();
        });
    }

    private void OnTransformEdited()
    {
        var edit = _inspector.Edit;
        if (edit == null || _selected == null || !IsInstanceValid(_selected)) return;

        var position = new Vector3(edit.Position.X, edit.Position.Z, -edit.Position.Y) * WorldScale.Fo4ToGodot;
        var rotation = edit.RotationRadians;
        var basis = EditorCellPipeline.PlacementBasis(rotation.X, rotation.Y, rotation.Z);
        if (edit.Scale > 0f) basis = basis.Scaled(Vector3.One * edit.Scale);

        _selected.Transform = new Transform3D(basis, position);
    }

    private void ClearSavedOnSessionChange()
    {
        var revision = EditorRecordSession.Revision;
        if (_savedRevision == revision) return;
        _savedRevision = revision;
        _saved.Clear();
        _usedBy.Clear();
    }

    private void OnCommitted(ReferenceProperties saved)
    {
        ClearSavedOnSessionChange();
        _saved[saved.FormKey] = saved;
        _cache[saved.FormKey] = saved;
    }

    private void Present(string formKey)
    {
        if (!_cache.TryGetValue(formKey, out var reference))
        {
            _inspector.ShowMessage($"{formKey} is not in this cell's records");
            return;
        }

        _inspector.Cell = _cell;
        _inspector.UsedBy = _usedBy.GetValueOrDefault(formKey);
        _inspector.Show(reference);
        if (reference.Details == null && _cachedEnv is { } env) LoadDetails(formKey, reference, env);
        if (_usedBy.ContainsKey(formKey)) return;
        if (_cachedEnv is { } usedByEnv) LoadUsedBy(formKey, usedByEnv);
        else _inspector.SetUsedBy(formKey, null);
    }

    private void LoadUsedBy(string formKey, EditorRecordHandle env)
    {
        var token = _requestToken;
        Task.Run(() =>
        {
            UsedByInfo? info = null;
            try
            {
                info = EditorCellPipeline.ReadUsedBy(formKey, env);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"Reference links: {ex.Message}");
            }

            Callable.From(() =>
            {
                if (token != _requestToken || !IsInstanceValid(this)) return;
                if (info != null) _usedBy[formKey] = info;
                _inspector.SetUsedBy(formKey, info);
            }).CallDeferred();
        });
    }

    private void LoadDetails(string formKey, ReferenceProperties reference, EditorRecordHandle env)
    {
        var token = _requestToken;
        Task.Run(() =>
        {
            ReferenceDetails? details = null;
            try
            {
                details = EditorCellPipeline.ReadReferenceDetails(formKey, env);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"Reference details: {ex.Message}");
            }

            if (details == null) return;
            Callable.From(() =>
            {
                if (token != _requestToken || !IsInstanceValid(this)) return;
                if (!_cache.TryGetValue(formKey, out var current) || !ReferenceEquals(current, reference)) return;
                var updated = reference with { Details = details };
                _cache[formKey] = updated;
                if (_saved.ContainsKey(formKey)) _saved[formKey] = updated;
                if (_inspector.Edit is not { IsDirty: true }) _inspector.Show(updated);
            }).CallDeferred();
        });
    }

    private static Node? FindReferenceNode(Node? node)
    {
        while (node != null)
        {
            if (node.HasMeta(RefFormKeyMeta)) return node;
            node = node.GetParent();
        }
        return null;
    }

    private static string? CellIdOf(Node node)
    {
        var root = node.Owner ?? EditorInterface.Singleton.GetEditedSceneRoot();
        while (root != null)
        {
            if (root.HasMeta(EditorCellPipeline.CellFormKeyMetadata))
                return root.GetMeta(EditorCellPipeline.CellFormKeyMetadata).AsString();
            root = root.GetParent();
        }
        return null;
    }
}
#endif
