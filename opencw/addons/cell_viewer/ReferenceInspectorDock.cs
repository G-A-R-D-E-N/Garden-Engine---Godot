#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Services;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth;

[Tool]
public partial class ReferenceInspectorDock : VBoxContainer
{
    private const string RefFormKeyMeta = "fo4_form_key";

    private ReferenceInspector _inspector = null!;
    private EditorSelection? _selection;

    private string? _cachedCellId;
    private RadicleEnvironment? _cachedEnv;
    private Dictionary<string, ReferenceProperties> _cache = new();
    private Dictionary<string, ReferenceProperties> _saved = new();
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

        if (EditorRecordSession.ActiveEnvironment is not { } environment)
        {
            _inspector.ShowMessage("Load an environment in the Cell Viewer first");
            return;
        }

        if (_cachedCellId == cellId && ReferenceEquals(_cachedEnv, environment))
        {
            Present(formKey);
            return;
        }

        _inspector.ShowMessage("Reading cell...");
        LoadCell(cellId!, formKey, token);
    }

    private void LoadCell(string cellId, string formKey, int token)
    {
        var env = EditorRecordSession.ActiveEnvironment;
        Task.Run(() =>
        {
            Dictionary<string, ReferenceProperties> loaded;
            string? error = null;
            try
            {
                (error, loaded) = EditorCellPipeline.ReadReferences(cellId, env);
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
    }

    private void OnCommitted(ReferenceProperties saved)
    {
        ClearSavedOnSessionChange();
        _saved[saved.FormKey] = saved;
        _cache[saved.FormKey] = saved;
    }

    private void Present(string formKey)
    {
        if (_cache.TryGetValue(formKey, out var reference)) _inspector.Show(reference);
        else _inspector.ShowMessage($"{formKey} is not in this cell's records");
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
