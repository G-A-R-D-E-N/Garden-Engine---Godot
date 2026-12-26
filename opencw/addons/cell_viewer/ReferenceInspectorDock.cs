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
    private readonly Dictionary<ulong, (Transform3D Transform, int? Revision)> _baselines = new();
    private readonly Dictionary<(string Cell, string FormKey), Transform3D> _shown = new();
    private Transform3D _seen;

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

        var nodes = _selection?.GetSelectedNodes().OfType<Node>().ToList() ?? [];
        int? revision = EditorRecordSession.ActiveHandle != null ? EditorRecordSession.Revision : null;
        // Constraint: a reopened scene may show the pre-save transform; a baseline must show the saved record.
        foreach (var picked in nodes)
            if (FindReferenceNode(picked) is Node3D placed && !_baselines.ContainsKey(placed.GetInstanceId()))
            {
                ClearSavedOnSessionChange();
                if (_shown.TryGetValue(ShownKey(placed), out var shown)) placed.Transform = shown;
                _baselines[placed.GetInstanceId()] = (placed.Transform, revision);
            }

        var node = nodes.FirstOrDefault();
        var carrier = FindReferenceNode(node);
        _selected = carrier as Node3D;
        if (_selected != null) _seen = _baselines[_selected.GetInstanceId()].Transform;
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

        if (_selected != null)
        {
            var id = _selected.GetInstanceId();
            if (_baselines[id].Revision is { } taken && taken != EditorRecordSession.Revision)
            {
                _inspector.ShowMessage("Environment changed - close and reopen the scene");
                return;
            }
            _baselines[id] = (_baselines[id].Transform, EditorRecordSession.Revision);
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

    public override void _Process(double delta)
    {
        if (_selected == null || !IsInstanceValid(_selected) || _selected.Transform == _seen || Edited() is not { } target) return;
        _seen = target.Node.Transform;
        ReferenceGizmo.Read(target.Edit, _baselines[target.Node.GetInstanceId()].Transform, _seen);
        _inspector.RefreshTransform();
    }

    private (Node3D Node, ReferenceEdit Edit)? Edited() =>
        _inspector.Edit is { } edit && _selected != null && IsInstanceValid(_selected)
        && _selected.GetMeta(RefFormKeyMeta).AsString() == edit.Original.FormKey
            ? (_selected, edit)
            : null;

    private void OnTransformEdited()
    {
        if (Edited() is not { } target) return;
        _seen = ReferenceGizmo.NodeTransform(target.Edit, _baselines[target.Node.GetInstanceId()].Transform);
        target.Node.Transform = _seen;
    }

    private void ClearSavedOnSessionChange()
    {
        var revision = EditorRecordSession.Revision;
        if (_savedRevision == revision) return;
        _savedRevision = revision;
        _saved.Clear();
        _usedBy.Clear();
        _shown.Clear();
    }

    private void OnCommitted(ReferenceProperties saved)
    {
        if (Edited() is { } target)
        {
            OnTransformEdited();
            _baselines[target.Node.GetInstanceId()] = (target.Node.Transform, EditorRecordSession.Revision);
        }
        ClearSavedOnSessionChange();
        if (Edited() is { } edited) _shown[ShownKey(edited.Node)] = edited.Node.Transform;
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
        _inspector.Session = _cachedEnv;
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

    private static (string, string) ShownKey(Node node) => (CellIdOf(node) ?? "", node.GetMeta(RefFormKeyMeta).AsString());
}
#endif
