#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth;

[Tool]
public partial class CellLayersPanel : VBoxContainer
{
    private const string LayerPrefix = "Layer_";
    private const string RefFormKeyMeta = "fo4_form_key";
    private const int RefPathColumn = 2;
    private const int ReferenceCap = 400;

    private static readonly Dictionary<string, string[]> BucketGroups = new(StringComparer.Ordinal)
    {
        ["RoomBounds"] = new[] { "room_markers" },
        ["Triggers"] = new[] { "trigger_volumes" },
        ["Markers"] = new[] { "markers", "npc_spawns", "sound_markers", "idle_markers", "location_markers", EditorCellPipeline.EditorMarkerGroup },
        ["MapMarkers"] = new[] { "map_markers" },
        ["Wires"] = new[] { "wires" },
        ["Fx"] = new[] { "fx" },
    };

    private static readonly Dictionary<string, string> BucketLabels = new(StringComparer.Ordinal)
    {
        ["Objects"] = "Objects",
        ["Decals"] = "Decals",
        ["Lights"] = "Lights",
        ["Wires"] = "Wires",
        ["Fx"] = "FX (mist, steam, dust)",
        ["MapMarkers"] = "Map markers",
        ["Markers"] = "Markers",
        ["Triggers"] = "Trigger volumes",
        ["RoomBounds"] = "Room bounds & portals",
    };

    private Tree _tree = null!;
    private LineEdit _filter = null!;
    private LineEdit _nameField = null!;
    private Label _status = null!;
    private bool _applying;
    private ulong _appliedToScene;

    private const string CollisionRowMeta = "@collision_shapes";

    public override void _Ready()
    {
        Name = "Cell Layers";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;

        var background = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        background.AddThemeStyleboxOverride("panel", EditorUx.Fill(EditorUx.Base, EditorUx.Base, 0, 0));
        AddChild(background);

        var margin = new MarginContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride($"margin_{side}", EditorUx.Px(8));
        background.AddChild(margin);

        var root = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", EditorUx.Px(6));
        margin.AddChild(root);

        _filter = EditorUx.Field("filter layers and categories", "Search");
        _filter.TextChanged += _ => Refresh();
        root.AddChild(_filter);

        _tree = new Tree
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HideRoot = true,
            Columns = 4,
            ColumnTitlesVisible = true,
            SelectMode = Tree.SelectModeEnum.Row,
        };
        _tree.SetColumnTitle(0, "Name");
        _tree.SetColumnTitle(1, "Items");
        _tree.SetColumnTitle(2, "FormKey");
        _tree.SetColumnTitle(3, "Flags");
        _tree.SetColumnExpand(0, true);
        _tree.SetColumnExpandRatio(0, 3);
        _tree.SetColumnExpand(1, false);
        _tree.SetColumnCustomMinimumWidth(1, EditorUx.Px(56));
        _tree.SetColumnExpand(2, true);
        _tree.SetColumnExpandRatio(2, 2);
        _tree.SetColumnCustomMinimumWidth(2, EditorUx.Px(80));
        _tree.SetColumnExpand(3, true);
        _tree.SetColumnExpandRatio(3, 2);
        _tree.SetColumnCustomMinimumWidth(3, EditorUx.Px(80));
        _tree.ItemEdited += OnItemEdited;
        _tree.ItemActivated += OnReferenceActivated;
        EditorUx.StyleGrid(_tree);
        root.AddChild(_tree);

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", EditorUx.Px(6));
        root.AddChild(actionRow);
        AddButton(actionRow, "Show All", () => SetAllVisible(true));
        AddButton(actionRow, "Hide All", () => SetAllVisible(false));
        AddButton(actionRow, "Select Objects", OnSelectObjects);

        root.AddChild(EditorUx.Divider());

        var nameRow = new HBoxContainer();
        nameRow.AddThemeConstantOverride("separation", EditorUx.Px(6));
        root.AddChild(nameRow);
        _nameField = EditorUx.Field("layer name");
        _nameField.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        nameRow.AddChild(_nameField);
        AddButton(nameRow, "New", OnNew);
        AddButton(nameRow, "Rename", OnRename);
        AddButton(nameRow, "Delete", OnDelete);

        _status = EditorUx.StatusPill("Open a compiled cell.");
        root.AddChild(_status);

        GetTree().NodeAdded += OnNodeAdded;
        Refresh();
    }

    public override void _ExitTree()
    {
        if (IsInstanceValid(GetTree())) GetTree().NodeAdded -= OnNodeAdded;
    }

    private void OnNodeAdded(Node node)
    {
        if (node is not (CollisionShape3D or CollisionPolygon3D)) return;
        if (CellViewerSettings.ShowCollisionShapes) return;
        if (SceneRoot is not { } root || !root.IsAncestorOf(node)) return;
        ((Node3D)node).Visible = false;
    }

    private void AddButton(Container parent, string text, Action action)
    {
        var button = EditorUx.SecondaryButton(text);
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.Pressed += action;
        parent.AddChild(button);
    }

    private Node? SceneRoot => EditorInterface.Singleton.GetEditedSceneRoot();

    private static bool IsLayer(Node n) =>
        n is Node3D && n.Name.ToString().StartsWith(LayerPrefix, StringComparison.Ordinal);

    private static bool IsBucket(Node n) => n is Node3D && n.HasMeta(EditorCellPipeline.BucketMetadata);

    private static string LayerName(Node n) => n.Name.ToString()[LayerPrefix.Length..];

    private static int CountContents(Node node)
    {
        int n = 0;
        foreach (var child in node.GetChildren())
            if (IsLayer(child) || IsBucket(child)) n += CountContents(child);
            else n++;
        return n;
    }

    public void Refresh()
    {
        if (_tree == null) return;
        _tree.Clear();
        var root = SceneRoot;
        if (root == null) { _status.Text = "No scene open."; return; }

        CellViewerSettings.Load();
        if (_appliedToScene != root.GetInstanceId())
        {
            _appliedToScene = root.GetInstanceId();
            ShowCollisionShapes(root, CellViewerSettings.ShowCollisionShapes);
        }

        var filter = _filter.Text.Trim();
        var treeRoot = _tree.CreateItem();
        int layers = 0, buckets = 0;

        bool Matches(string label) =>
            filter.Length == 0 || label.Contains(filter, StringComparison.OrdinalIgnoreCase);

        TreeItem Section(string title)
        {
            var item = _tree.CreateItem(treeRoot);
            item.SetText(0, title.ToUpperInvariant());
            item.SetCustomColor(0, EditorUx.TextMuted);
            item.SetSelectable(0, false);
            Unselectable(item);
            return item;
        }

        TreeItem Row(TreeItem parent, Node3D node, string label)
        {
            var item = _tree.CreateItem(parent);
            item.SetCellMode(0, TreeItem.TreeCellMode.Check);
            item.SetEditable(0, true);
            item.SetChecked(0, node.Visible);
            item.SetText(0, label);
            item.SetMetadata(0, root.GetPathTo(node).ToString());
            item.SetText(1, CountContents(node).ToString());
            item.SetTextAlignment(1, HorizontalAlignment.Right);
            item.SetCustomColor(1, EditorUx.TextMuted);
            Unselectable(item);
            return item;
        }

        var layerSection = Section("Layers");
        void WalkLayers(Node node, TreeItem parentItem)
        {
            foreach (var child in node.GetChildren())
            {
                if (!IsLayer(child)) continue;
                var label = LayerName(child);
                if (!Matches(label) && !HasMatchingLayer(child, Matches)) continue;
                var item = Row(parentItem, (Node3D)child, label);
                layers++;
                WalkLayers(child, item);
            }
        }
        WalkLayers(root, layerSection);
        if (layers == 0) Placeholder(layerSection, filter.Length > 0 ? "no match" : "this cell has no layers");

        var bucketSection = Section("Categories");
        var byCategory = root.GetChildren().Where(IsBucket)
            .ToDictionary(n => n.GetMeta(EditorCellPipeline.BucketMetadata).AsString(), n => (Node3D)n);
        foreach (var category in EditorCellPipeline.BucketOrder)
        {
            if (!byCategory.TryGetValue(category, out var node)) continue;
            var label = BucketLabels.TryGetValue(category, out var pretty) ? pretty : category;
            if (!Matches(label)) continue;
            Row(bucketSection, node, label);
            buckets++;
        }
        if (buckets == 0)
            Placeholder(bucketSection, filter.Length > 0 ? "no match" : "recompile this cell to get categories");

        const string collisionLabel = "Collision shapes";
        if (Matches(collisionLabel))
        {
            var item = _tree.CreateItem(bucketSection);
            item.SetCellMode(0, TreeItem.TreeCellMode.Check);
            item.SetEditable(0, true);
            item.SetChecked(0, CellViewerSettings.ShowCollisionShapes);
            item.SetText(0, collisionLabel);
            item.SetMetadata(0, CollisionRowMeta);
            item.SetTooltipText(0, "The blue wireframe boxes the editor draws over every collision body. "
                                 + "Hiding them changes nothing about the collision itself.");
            Unselectable(item);
        }

        var referenceSection = Section("References");
        int references = 0;
        bool capped = false;

        void WalkReferences(Node node)
        {
            foreach (var child in node.GetChildren())
            {
                if (capped) return;
                if (child is not Node3D reference || !reference.HasMeta(RefFormKeyMeta))
                {
                    WalkReferences(child);
                    continue;
                }

                var name = reference.Name.ToString();
                var formKey = reference.GetMeta(RefFormKeyMeta).AsString();
                if (!Matches(name) && !Matches(formKey)) continue;
                if (references >= ReferenceCap) { capped = true; return; }
                ReferenceRow(referenceSection, root, reference, name, formKey);
                references++;
            }
        }
        WalkReferences(root);
        if (references == 0) Placeholder(referenceSection, filter.Length > 0 ? "no match" : "this cell has no references");
        else if (capped) Placeholder(referenceSection, $"first {ReferenceCap} listed - filter to narrow it down");

        _status.Text = $"{layers} layer(s), {buckets} categor(ies), {references}{(capped ? "+" : "")} reference(s).";
    }

    private void ReferenceRow(TreeItem parent, Node root, Node3D reference, string name, string formKey)
    {
        var item = _tree.CreateItem(parent);
        item.SetText(0, name);
        item.SetText(1, "");
        item.SetText(2, formKey);
        item.SetText(3, ReferenceDetailRows.ListFlags(key => reference.HasMeta(key)));
        item.SetCustomColor(2, EditorUx.TextCode);
        item.SetCustomColor(3, EditorUx.TextMuted);
        item.SetMetadata(RefPathColumn, root.GetPathTo(reference).ToString());
    }

    private void OnReferenceActivated()
    {
        var meta = _tree.GetSelected()?.GetMetadata(RefPathColumn) ?? default;
        if (meta.VariantType != Variant.Type.String) return;
        if (SceneRoot?.GetNodeOrNull<Node3D>((string)meta) is not { } node) return;
        var selection = EditorInterface.Singleton.GetSelection();
        selection.Clear();
        selection.AddNode(node);
        _status.Text = $"Selected '{node.Name}'.";
    }

    private static void Unselectable(TreeItem item)
    {
        for (var column = 1; column < 4; column++) item.SetSelectable(column, false);
    }

    private void Placeholder(TreeItem parent, string text)
    {
        var item = _tree.CreateItem(parent);
        item.SetText(0, text);
        item.SetCustomColor(0, EditorUx.TextDisabled);
        item.SetSelectable(0, false);
        Unselectable(item);
    }

    private static bool HasMatchingLayer(Node node, Func<string, bool> matches)
    {
        foreach (var child in node.GetChildren())
            if (IsLayer(child) && (matches(LayerName(child)) || HasMatchingLayer(child, matches)))
                return true;
        return false;
    }

    private Node3D? NodeOf(TreeItem? item)
    {
        var root = SceneRoot;
        if (root == null || item == null) return null;
        var meta = item.GetMetadata(0);
        if (meta.VariantType != Variant.Type.String) return null;
        return root.GetNodeOrNull<Node3D>((string)meta);
    }

    private Node3D? SelectedNode() => NodeOf(_tree.GetSelected());

    private Node3D? SelectedLayer()
    {
        var node = SelectedNode();
        return node != null && IsLayer(node) ? node : null;
    }

    private static void MarkDirty() => EditorInterface.Singleton.MarkSceneAsUnsaved();

    private void OnItemEdited()
    {
        if (_applying) return;
        var item = _tree.GetEdited();
        if (item == null) return;

        if (item.GetMetadata(0).VariantType == Variant.Type.String
            && (string)item.GetMetadata(0) == CollisionRowMeta)
        {
            CellViewerSettings.ShowCollisionShapes = item.IsChecked(0);
            CellViewerSettings.Save();
            if (SceneRoot is { } sceneRoot) ShowCollisionShapes(sceneRoot, CellViewerSettings.ShowCollisionShapes);
            _status.Text = CellViewerSettings.ShowCollisionShapes ? "Collision shapes shown." : "Collision shapes hidden.";
            return;
        }

        var node = NodeOf(item);
        if (node == null) return;
        SetVisible(node, item.IsChecked(0));
        MarkDirty();
        _status.Text = $"{item.GetText(0)} {(item.IsChecked(0) ? "shown" : "hidden")}.";
    }

    private void SetVisible(Node3D node, bool visible)
    {
        node.Visible = visible;
        SetCollision(node, visible);
        if (!node.HasMeta(EditorCellPipeline.BucketMetadata)) return;
        if (!BucketGroups.TryGetValue(node.GetMeta(EditorCellPipeline.BucketMetadata).AsString(), out var groups)) return;
        var root = SceneRoot;
        if (root == null) return;

        void Walk(Node current)
        {
            foreach (var child in current.GetChildren())
                if (child is Node3D n3 && groups.Any(g => n3.IsInGroup(g)))
                {
                    n3.Visible = visible;
                    SetCollision(n3, visible);
                }
                else Walk(child);
        }
        Walk(root);
    }

    private static readonly StringName WasMonitoringMetaSn = new("cell_viewer_was_monitoring");
    private static readonly StringName WasMonitorableMetaSn = new("cell_viewer_was_monitorable");

    private static void SetCollision(Node node, bool enabled)
    {
        switch (node)
        {
            case CollisionShape3D shape: shape.Disabled = !enabled; break;
            case CollisionPolygon3D polygon: polygon.Disabled = !enabled; break;
            case Area3D area:
                if (!enabled)
                {
                    if (!area.HasMeta(WasMonitoringMetaSn)) area.SetMeta(WasMonitoringMetaSn, area.Monitoring);
                    if (!area.HasMeta(WasMonitorableMetaSn)) area.SetMeta(WasMonitorableMetaSn, area.Monitorable);
                    area.Monitoring = false;
                    area.Monitorable = false;
                }
                else
                {
                    if (area.HasMeta(WasMonitoringMetaSn))
                    {
                        area.Monitoring = area.GetMeta(WasMonitoringMetaSn).AsBool();
                        area.RemoveMeta(WasMonitoringMetaSn);
                    }
                    if (area.HasMeta(WasMonitorableMetaSn))
                    {
                        area.Monitorable = area.GetMeta(WasMonitorableMetaSn).AsBool();
                        area.RemoveMeta(WasMonitorableMetaSn);
                    }
                }
                break;
        }
        foreach (var child in node.GetChildren()) SetCollision(child, enabled);
    }

    private static void ShowCollisionShapes(Node node, bool shown)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is CollisionShape3D or CollisionPolygon3D) ((Node3D)child).Visible = shown;
            ShowCollisionShapes(child, shown);
        }
    }

    private void SetAllVisible(bool visible)
    {
        _applying = true;
        int n = 0;
        for (var section = _tree.GetRoot()?.GetFirstChild(); section != null; section = section.GetNext())
            for (var row = section.GetFirstChild(); row != null; row = row.GetNext())
            {
                if (NodeOf(row) is not { } node) continue;
                SetVisible(node, visible);
                row.SetChecked(0, visible);
                n++;
            }
        _applying = false;
        if (n > 0) MarkDirty();
        _status.Text = visible ? $"Showed {n} group(s)." : $"Hid {n} group(s).";
    }

    private void OnNew()
    {
        var root = SceneRoot;
        if (root == null) { _status.Text = "No scene open."; return; }
        var wanted = _nameField.Text.Trim();
        if (string.IsNullOrEmpty(wanted)) { _status.Text = "Enter a layer name first."; return; }
        Node parent = SelectedLayer() ?? root;
        var node = new Node3D { Name = LayerPrefix + wanted };
        parent.AddChild(node);
        node.Owner = root;
        MarkDirty();
        Refresh();
        _status.Text = $"Created '{wanted}'.";
    }

    private void OnRename()
    {
        var layer = SelectedLayer();
        var wanted = _nameField.Text.Trim();
        if (layer == null) { _status.Text = "Select a layer to rename."; return; }
        if (string.IsNullOrEmpty(wanted)) { _status.Text = "Enter the new name first."; return; }
        layer.Name = LayerPrefix + wanted;
        MarkDirty();
        Refresh();
        _status.Text = $"Renamed to '{wanted}'.";
    }

    private void OnDelete()
    {
        var root = SceneRoot;
        var layer = SelectedLayer();
        if (root == null || layer == null) { _status.Text = "Select a layer to delete."; return; }
        var parent = layer.GetParent();
        foreach (var child in layer.GetChildren())
        {
            layer.RemoveChild(child);
            parent.AddChild(child);
            child.Owner = root;
        }
        layer.Free();
        MarkDirty();
        Refresh();
        _status.Text = "Deleted layer; its objects moved up one level.";
    }

    private void OnSelectObjects()
    {
        var node = SelectedNode();
        if (node == null) { _status.Text = "Select a layer or category."; return; }
        var sel = EditorInterface.Singleton.GetSelection();
        sel.Clear();
        int n = 0;
        foreach (var child in node.GetChildren())
        {
            if (IsLayer(child) || IsBucket(child)) continue;
            sel.AddNode(child);
            n++;
        }
        _status.Text = $"Selected {n} object(s) in '{node.Name}'.";
    }
}
#endif
