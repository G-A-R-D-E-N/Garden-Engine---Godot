#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Editor.Scripting;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.Scripting;

/// <summary>
/// Docked Havok .hkx Behavior Graph Studio combining a GraphEdit visualizer,
/// searchable hierarchy Tree, and staged property inspector (replaces floating BehaviorGraphWindow).
/// </summary>
[Tool]
public partial class BehaviorGraphStudioDock : VBoxContainer
{
    public const string PanelId = "garden_studio.behavior_graph";

    private readonly BehaviorGraphStudioModel _model = new();
    private readonly LineEdit _filterEdit;
    private readonly Tree _hierarchyTree;
    private readonly GraphEdit _graphEdit;
    private readonly Tree _propertyTree;
    private readonly Label _statusPill;

    private string? _selectedNodeId;

    public BehaviorGraphStudioModel Model => _model;

    public event Action<int>? EditsApplied;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Behavior Graph",
        IconName = "world",
        FallbackEditorIcon = "AnimationTree",
        Category = StudioCategory.World3D,
        DefaultSlot = EditorDock.DockSlot.Bottom,
        Workspaces = [StudioWorkspaceId.Scripting],
        Order = 30,
        Factory = () => new BehaviorGraphStudioDock(),
    };

    public BehaviorGraphStudioDock()
    {
        Name = "BehaviorGraphStudioDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        // Top toolbar
        var toolbar = new HBoxContainer();
        toolbar.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _filterEdit = StudioTheme.Field("Filter behavior nodes or class...", "Search");
        _filterEdit.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _filterEdit.TextChanged += _ => RefreshHierarchy();
        toolbar.AddChild(_filterEdit);

        var applyBtn = StudioTheme.PrimaryButton("Apply Edits", StudioTheme.CategoryAccent(StudioCategory.World3D), 100);
        applyBtn.Pressed += OnApplyEdits;
        toolbar.AddChild(applyBtn);

        var revertBtn = StudioTheme.SecondaryButton("Revert");
        revertBtn.Pressed += OnRevertEdits;
        toolbar.AddChild(revertBtn);

        _statusPill = StudioTheme.StatusPill("0 nodes", StudioTheme.StatusInfo);
        toolbar.AddChild(_statusPill);
        AddChild(toolbar);

        // 3-pane layout: Hierarchy Tree | GraphEdit | Property Inspector
        var outerSplit = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(220)],
        };

        _hierarchyTree = new Tree
        {
            HideRoot = true,
            Columns = 2,
            ColumnTitlesVisible = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(StudioTheme.Px(180), 0),
        };
        _hierarchyTree.SetColumnTitle(0, "Node");
        _hierarchyTree.SetColumnTitle(1, "Class");
        _hierarchyTree.SetColumnExpand(0, true);
        _hierarchyTree.SetColumnExpand(1, true);
        StudioTheme.StyleGrid(_hierarchyTree);
        _hierarchyTree.ItemSelected += OnHierarchySelected;
        outerSplit.AddChild(_hierarchyTree);

        var innerSplit = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(420)],
        };

        _graphEdit = new GraphEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ShowGrid = true,
            SnappingEnabled = true,
        };
        innerSplit.AddChild(_graphEdit);

        var inspectorBox = new VBoxContainer { CustomMinimumSize = new Vector2(StudioTheme.Px(220), 0) };
        inspectorBox.AddChild(StudioTheme.SectionTitle("Property Inspector", StudioCategory.World3D));

        _propertyTree = new Tree
        {
            HideRoot = true,
            Columns = 2,
            ColumnTitlesVisible = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _propertyTree.SetColumnTitle(0, "Property");
        _propertyTree.SetColumnTitle(1, "Value");
        _propertyTree.SetColumnExpand(0, true);
        _propertyTree.SetColumnExpand(1, true);
        StudioTheme.StyleGrid(_propertyTree);
        _propertyTree.ItemEdited += OnPropertyEdited;
        inspectorBox.AddChild(_propertyTree);

        innerSplit.AddChild(inspectorBox);
        outerSplit.AddChild(innerSplit);
        AddChild(outerSplit);

        RefreshAll();
    }

    public void LoadGraph(IEnumerable<BehaviorGraphNode> nodes)
    {
        _model.LoadFromNodes(nodes);
        _selectedNodeId = _model.GetRootNodes().FirstOrDefault()?.Id ?? _model.Nodes.FirstOrDefault()?.Id;
        RefreshAll();
    }

    public void RefreshAll()
    {
        RefreshHierarchy();
        RefreshGraph();
        RefreshInspector();
        UpdateStatus();
    }

    private void RefreshHierarchy()
    {
        _hierarchyTree.Clear();
        var root = _hierarchyTree.CreateItem();
        var filtered = _model.Filter(_filterEdit.Text);
        foreach (var node in filtered)
        {
            var item = _hierarchyTree.CreateItem(root);
            item.SetText(0, node.Name);
            item.SetText(1, node.ClassName);
            item.SetMetadata(0, node.Id);
            if (string.Equals(node.Id, _selectedNodeId, StringComparison.Ordinal))
            {
                item.Select(0);
            }
        }
    }

    private void RefreshGraph()
    {
        _graphEdit.ClearConnections();
        foreach (var child in _graphEdit.GetChildren())
        {
            if (child is GraphNode gn)
            {
                gn.QueueFree();
            }
        }

        // Deterministic grid placement based on BFS depth
        var depthById = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var root in _model.GetRootNodes())
        {
            if (depthById.TryAdd(root.Id, 0))
                queue.Enqueue(root.Id);
        }
        while (queue.Count > 0)
        {
            string id = queue.Dequeue();
            int nextDepth = depthById[id] + 1;
            foreach (var child in _model.GetChildren(id))
            {
                if (depthById.TryAdd(child.Id, nextDepth))
                    queue.Enqueue(child.Id);
            }
        }

        var rowCounts = new Dictionary<int, int>();
        foreach (var node in _model.Nodes)
        {
            int col = depthById.GetValueOrDefault(node.Id, 0);
            int row = rowCounts.GetValueOrDefault(col, 0);
            rowCounts[col] = row + 1;

            var gn = new GraphNode
            {
                Name = node.Id,
                Title = $"{node.Name} ({node.ClassName})",
                PositionOffset = new Vector2(col * StudioTheme.Px(220) + 40, row * StudioTheme.Px(110) + 40),
                CustomMinimumSize = new Vector2(StudioTheme.Px(180), 0),
            };
            var label = new Label { Text = node.Id };
            label.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
            label.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
            gn.AddChild(label);
            gn.SetSlot(0, true, 0, StudioTheme.CategoryAccent(StudioCategory.World3D), true, 0, StudioTheme.CategoryAccent(StudioCategory.World3D));
            _graphEdit.AddChild(gn);
        }

        foreach (var edge in _model.Edges)
        {
            if (_model.GetNode(edge.FromNodeId) is not null && _model.GetNode(edge.ToNodeId) is not null)
            {
                _graphEdit.ConnectNode(edge.FromNodeId, 0, edge.ToNodeId, 0);
            }
        }
    }

    private void RefreshInspector()
    {
        _propertyTree.Clear();
        if (_selectedNodeId is null)
            return;

        var node = _model.GetNode(_selectedNodeId);
        if (node is null)
            return;

        var root = _propertyTree.CreateItem();
        foreach (var key in node.Properties.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var item = _propertyTree.CreateItem(root);
            item.SetText(0, key);
            item.SetText(1, _model.GetEffectivePropertyValue(node.Id, key));
            item.SetEditable(1, true);
            item.SetMetadata(0, key);
        }
    }

    private void OnHierarchySelected()
    {
        var item = _hierarchyTree.GetSelected();
        if (item is null)
            return;
        _selectedNodeId = item.GetMetadata(0).AsString();
        RefreshInspector();
    }

    private void OnPropertyEdited()
    {
        if (_selectedNodeId is null)
            return;
        var item = _propertyTree.GetEdited();
        if (item is null)
            return;
        string propName = item.GetMetadata(0).AsString();
        string newValue = item.GetText(1);
        _model.StagePropertyEdit(_selectedNodeId, propName, newValue);
        UpdateStatus();
    }

    private void OnApplyEdits()
    {
        int count = _model.ApplyStagedEdits();
        RefreshInspector();
        UpdateStatus();
        EditsApplied?.Invoke(count);
    }

    private void OnRevertEdits()
    {
        _model.RevertStagedEdits();
        RefreshInspector();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        int staged = _model.StagedEdits.Count;
        _statusPill.Text = staged > 0
            ? $"{_model.Nodes.Count} nodes · {staged} staged"
            : $"{_model.Nodes.Count} nodes";
        _statusPill.AddThemeColorOverride("font_color", staged > 0 ? StudioTheme.StatusWarning : StudioTheme.StatusInfo);
    }
}
#endif
