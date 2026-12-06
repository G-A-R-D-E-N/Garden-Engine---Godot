#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services.Hkx;

namespace OpenCommonwealth;

public partial class BehaviorGraphWindow : Window
{
    private const string SettingsPath = "user://behavior_graph_tool.cfg";
    private const int MaxTreeRows = 20000;

    private static BehaviorGraphWindow? _instance;

    private LineEdit _pathField = null!;
    private Label _summary = null!;
    private Label _status = null!;
    private Tree _tree = null!;
    private VBoxContainer _props = null!;
    private BehaviorGraphCanvas _canvas = null!;
    private Button _saveButton = null!;

    private string _hkxPath = "";
    private string _xmlPath = "";
    private string _xmlText = "";
    private bool _editable;
    private List<string> _objectIds = new();
    private readonly Dictionary<int, int> _offsetToIndex = new();
    private string _selectedId = "";
    private bool _dirty;
    private LineEdit _filter = null!;
    private HkxBehaviorParser.BehaviorNode? _root;
    private List<HkxBehaviorParser.BehaviorNode> _objects = new();

    public static void ShowWindow()
    {
        if (_instance == null || !GodotObject.IsInstanceValid(_instance))
        {
            _instance = new BehaviorGraphWindow();
            EditorInterface.Singleton.GetBaseControl().AddChild(_instance);
        }

        _instance.Visible = true;
        _instance.MoveToCenter();
        _instance.GrabFocus();
    }

    public override void _Ready()
    {
        Visible = false;
        Title = "Behaviour Graph Viewer";
        Size = new Vector2I(EditorUx.Px(1180), EditorUx.Px(680));
        MinSize = new Vector2I(EditorUx.Px(720), EditorUx.Px(400));
        CloseRequested += () => Visible = false;

        var root = new PanelContainer { AnchorRight = 1, AnchorBottom = 1 };
        root.AddThemeStyleboxOverride("panel", EditorUx.Fill(EditorUx.Base, EditorUx.Border, 0, 0));
        AddChild(root);

        var pad = new MarginContainer();
        foreach (var side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
            pad.AddThemeConstantOverride(side, EditorUx.Px(14));
        root.AddChild(pad);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", EditorUx.Px(10));
        pad.AddChild(column);

        column.AddChild(EditorUx.SectionTitle("Havok behaviour file"));

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", EditorUx.Px(8));
        column.AddChild(row);

        _pathField = EditorUx.Field("Absolute path to a .hkx behaviour, character or project file");
        _pathField.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _pathField.Text = LoadSetting("last_path");
        _pathField.TextSubmitted += _ => Load();
        row.AddChild(_pathField);

        var openButton = EditorUx.PrimaryButton("Open");
        openButton.Pressed += Load;
        row.AddChild(openButton);

        _summary = EditorUx.StatusPill("No file loaded.");
        column.AddChild(_summary);

        var toolRow = new HBoxContainer();
        toolRow.AddThemeConstantOverride("separation", EditorUx.Px(8));
        column.AddChild(toolRow);

        _filter = EditorUx.Field("Filter objects by name, class or animation");
        _filter.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _filter.TextChanged += _ => RebuildTree();
        toolRow.AddChild(_filter);

        var expandAll = EditorUx.SecondaryButton("Expand all");
        expandAll.Pressed += () => SetAllCollapsed(false);
        toolRow.AddChild(expandAll);

        var collapseAll = EditorUx.SecondaryButton("Collapse all");
        collapseAll.Pressed += () => SetAllCollapsed(true);
        toolRow.AddChild(collapseAll);

        var tabs = new TabContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        column.AddChild(tabs);

        var split = new HSplitContainer { Name = "Tree", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        split.SplitOffsets = new[] { EditorUx.Px(620) };
        tabs.AddChild(split);

        _tree = new Tree
        {
            Columns = 4,
            ColumnTitlesVisible = true,
            HideRoot = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        _tree.SetColumnTitle(0, "Node");
        _tree.SetColumnTitle(1, "Havok class");
        _tree.SetColumnTitle(2, "Animation");
        _tree.SetColumnTitle(3, "Offset");
        _tree.SetColumnExpandRatio(0, 4);
        _tree.SetColumnExpandRatio(1, 3);
        _tree.SetColumnExpandRatio(2, 4);
        _tree.SetColumnExpandRatio(3, 1);
        EditorUx.StyleGrid(_tree);
        _tree.ItemSelected += OnItemSelected;
        split.AddChild(_tree);

        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        right.CustomMinimumSize = new Vector2(EditorUx.Px(340), 0);
        right.AddThemeConstantOverride("separation", EditorUx.Px(8));
        split.AddChild(right);

        right.AddChild(EditorUx.SectionTitle("Properties"));

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
        };
        right.AddChild(scroll);

        _props = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _props.AddThemeConstantOverride("separation", EditorUx.Px(6));
        scroll.AddChild(_props);

        _canvas = new BehaviorGraphCanvas { Name = "Graph" };
        _canvas.ObjectSelected += SelectObjectId;
        tabs.AddChild(_canvas);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", EditorUx.Px(8));
        column.AddChild(footer);

        _status = EditorUx.StatusPill("");
        _status.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        footer.AddChild(_status);

        _saveButton = EditorUx.PrimaryButton("Save to .hkx");
        _saveButton.Disabled = true;
        _saveButton.Pressed += Save;
        footer.AddChild(_saveButton);
    }

    public void OpenFile(string path)
    {
        _pathField.Text = path;
        Load();
    }

    private void Load()
    {
        _tree.Clear();
        ClearProps();
        _offsetToIndex.Clear();
        _objectIds.Clear();
        _xmlText = "";
        _editable = false;
        _xmlPath = "";
        _selectedId = "";
        SetDirty(false);

        string path = _pathField.Text.Trim().Trim('"');
        if (string.IsNullOrEmpty(path)) { SetSummary("Enter the path to a .hkx file.", EditorUx.TextMuted); return; }
        if (!File.Exists(path)) { SetSummary($"Not found: {path}", EditorUx.TextMuted); return; }
        if (!HkxBehaviorParser.IsFo4Hkx(path)) { SetSummary("Not a Fallout 4 hk_2014.1.0-r1 packfile.", EditorUx.TextMuted); return; }

        var root = HkxBehaviorParser.ParseBehavior(path);
        if (root == null) { SetSummary("Parsed as FO4 hkx, but no root object was resolved.", EditorUx.TextMuted); return; }

        _hkxPath = path;

        var objects = HkxBehaviorParser.LastObjects;
        for (int i = 0; i < objects.Count; i++)
            _offsetToIndex[objects[i].Offset] = i;

        _root = root;
        _objects = new List<HkxBehaviorParser.BehaviorNode>(objects);

        var classes = new HashSet<string>();
        int clips = 0;
        foreach (var o in _objects)
        {
            classes.Add(o.ClassName);
            if (!string.IsNullOrEmpty(o.AnimationName)) clips++;
        }

        SetSummary(
            $"{Path.GetFileName(path)}   root {root.ClassName}   " +
            $"{_objects.Count} objects   {classes.Count} classes   {clips} clip references",
            EditorUx.TextTitle);

        RebuildTree();
        SaveSetting("last_path", path);
        PrepareEditing();
    }

    private void RebuildTree()
    {
        _tree.Clear();
        ClearProps();
        if (_root == null) return;

        string needle = _filter.Text.Trim();
        if (needle.Length == 0)
        {
            var seen = new HashSet<int>();
            int rows = 0, clips = 0;
            var classes = new HashSet<string>();
            AddNode(_root, null, seen, classes, ref rows, ref clips);
            return;
        }

        var listRoot = _tree.CreateItem(null);
        listRoot.SetText(0, $"matches for \"{needle}\"");
        listRoot.SetCustomColor(0, EditorUx.TextTitle);

        int hits = 0;
        foreach (var o in _objects)
        {
            if (!Matches(o, needle)) continue;
            var item = _tree.CreateItem(listRoot);
            item.SetText(0, string.IsNullOrEmpty(o.NodeName) ? o.ClassName : o.NodeName);
            item.SetText(1, o.ClassName);
            item.SetText(2, o.AnimationName);
            item.SetText(3, "0x" + o.Offset.ToString("X"));
            item.SetMetadata(0, o.Offset);
            item.SetCustomColor(1, EditorUx.TextMeta);
            item.SetCustomColor(2, EditorUx.TextCode);
            item.SetCustomColor(3, EditorUx.TextDisabled);
            hits++;
            if (hits >= 2000) break;
        }
        listRoot.SetText(1, $"{hits} objects");
    }

    private static bool Matches(HkxBehaviorParser.BehaviorNode o, string needle)
    {
        return o.ClassName.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || o.NodeName.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || o.AnimationName.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    private void SetAllCollapsed(bool collapsed)
    {
        var root = _tree.GetRoot();
        if (root == null) return;
        var stack = new Stack<TreeItem>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            if (item != root) item.Collapsed = collapsed;
            var child = item.GetFirstChild();
            while (child != null) { stack.Push(child); child = child.GetNext(); }
        }
    }

    private void PrepareEditing()
    {
        string projectRoot = ProjectSettings.GlobalizePath("res://");
        string? java = HkxTextEdit.FindJava(LoadSetting("java"));
        string? jar = HkxTextEdit.FindHkxPack(LoadSetting("hkxpack"), projectRoot);

        if (java == null || jar == null)
        {
            SetStatus("Read-only: need a Java runtime and hkxpack-cli.jar to edit.", EditorUx.TextMuted);
            _canvas.ShowMessage("Graph needs a Java runtime and hkxpack-cli.jar to read this file's links.");
            return;
        }

        try
        {
            string work = Path.Combine(Path.GetTempPath(), "oc_behaviour_edit",
                                       Path.GetFileNameWithoutExtension(_hkxPath));
            if (Directory.Exists(work)) Directory.Delete(work, true);

            _xmlPath = HkxTextEdit.Unpack(java, jar, _hkxPath, work);
            _xmlText = File.ReadAllText(_xmlPath);
            _objectIds = HkxTextEdit.ObjectIds(_xmlText);

            _canvas.Build(BehaviourGraphModel.Parse(_xmlText));

            if (_objectIds.Count != HkxBehaviorParser.LastObjects.Count)
            {
                SetStatus($"Read-only: object counts disagree " +
                          $"({HkxBehaviorParser.LastObjects.Count} binary vs {_objectIds.Count} xml).",
                          EditorUx.TextMuted);
                return;
            }

            _editable = true;
            SetStatus($"Editable. {_objectIds.Count} objects mapped.", EditorUx.TextMeta);
        }
        catch (Exception ex)
        {
            _xmlText = "";
            _editable = false;
            SetStatus("Read-only: " + ex.Message.Split('\n')[0], EditorUx.TextMuted);
            _canvas.ShowMessage("Graph needs the text form of the file: " + ex.Message.Split('\n')[0]);
        }
    }

    private void OnItemSelected()
    {
        ClearProps();
        _selectedId = "";

        var item = _tree.GetSelected();
        if (item == null || !_editable) return;

        var meta = item.GetMetadata(0);
        if (meta.VariantType != Variant.Type.Int) return;

        if (!_offsetToIndex.TryGetValue((int)meta, out int index)) return;
        if (index < 0 || index >= _objectIds.Count) return;

        ShowProps(_objectIds[index], item.GetText(1));
    }

    private void SelectObjectId(string objectId)
    {
        ClearProps();
        _selectedId = "";
        if (!_editable) return;
        ShowProps(objectId, "");
    }

    private void ShowProps(string objectId, string className)
    {
        _selectedId = objectId;
        var parameters = HkxTextEdit.ReadParams(_xmlText, _selectedId);

        var header = EditorUx.FieldLabel($"#{_selectedId}   {className}   {parameters.Count} editable fields");
        _props.AddChild(header);

        foreach (var p in parameters)
        {
            var box = new HBoxContainer();
            box.AddThemeConstantOverride("separation", EditorUx.Px(6));
            _props.AddChild(box);

            var label = EditorUx.FieldLabel(p.Name);
            label.CustomMinimumSize = new Vector2(EditorUx.Px(150), 0);
            box.AddChild(label);

            var field = EditorUx.Field();
            field.CustomMinimumSize = new Vector2(EditorUx.Px(150), 0);
            field.Text = p.Value;
            field.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;

            string paramName = p.Name;
            string original = p.Value;
            string owner = _selectedId;
            field.TextSubmitted += _ => Apply(owner, paramName, field, original);
            field.FocusExited += () => Apply(owner, paramName, field, original);
            box.AddChild(field);
        }
    }

    private void Apply(string objectId, string paramName, LineEdit field, string original)
    {
        if (field.Text == original || !_editable) return;

        try
        {
            _xmlText = HkxTextEdit.SetParam(_xmlText, objectId, paramName, field.Text);
            SetDirty(true);
            SetStatus($"#{objectId}.{paramName} = {field.Text}   (unsaved)", EditorUx.TextCode);
        }
        catch (Exception ex)
        {
            field.Text = original;
            SetStatus(ex.Message, EditorUx.TextMuted);
        }
    }

    private void Save()
    {
        if (!_dirty || !_editable) return;

        string projectRoot = ProjectSettings.GlobalizePath("res://");
        string? java = HkxTextEdit.FindJava(LoadSetting("java"));
        string? jar = HkxTextEdit.FindHkxPack(LoadSetting("hkxpack"), projectRoot);
        if (java == null || jar == null) { SetStatus("Cannot save: java or hkxpack missing.", EditorUx.TextMuted); return; }

        try
        {
            File.WriteAllText(_xmlPath, _xmlText);
            string packed = HkxTextEdit.Repack(java, jar, _xmlPath);

            string backup = _hkxPath + ".bak";
            if (!File.Exists(backup)) File.Copy(_hkxPath, backup);
            File.Copy(packed, _hkxPath, true);

            SetDirty(false);
            SetStatus($"Saved. Original kept as {Path.GetFileName(backup)}.", EditorUx.TextMeta);
            Load();
        }
        catch (Exception ex)
        {
            SetStatus("Save failed: " + ex.Message.Split('\n')[0], EditorUx.TextMuted);
        }
    }

    private void AddNode(HkxBehaviorParser.BehaviorNode node, TreeItem? parent,
                         HashSet<int> seen, HashSet<string> classes, ref int rows, ref int clips)
    {
        if (rows >= MaxTreeRows) return;

        bool repeat = !seen.Add(node.Offset);
        var item = _tree.CreateItem(parent);
        rows++;
        classes.Add(node.ClassName);
        if (!string.IsNullOrEmpty(node.AnimationName)) clips++;

        string label = string.IsNullOrEmpty(node.NodeName) ? node.ClassName : node.NodeName;
        item.SetText(0, repeat ? label + "  (shown above)" : label);
        item.SetText(1, node.ClassName);
        item.SetText(2, node.AnimationName);
        item.SetText(3, "0x" + node.Offset.ToString("X"));
        item.SetMetadata(0, node.Offset);

        item.SetCustomColor(1, EditorUx.TextMeta);
        item.SetCustomColor(2, EditorUx.TextCode);
        item.SetCustomColor(3, EditorUx.TextDisabled);
        if (repeat) item.SetCustomColor(0, EditorUx.TextDisabled);
        if (parent == null) item.SetCustomColor(0, EditorUx.TextTitle);
        item.Collapsed = parent != null && parent.GetParent() != null;

        if (repeat) return;

        foreach (var child in node.Children)
            AddNode(child, item, seen, classes, ref rows, ref clips);
    }

    private void ClearProps()
    {
        // QueueFree alone is deferred, so successive selections would stack their rows.
        foreach (var child in _props.GetChildren())
        {
            _props.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        if (_saveButton != null) _saveButton.Disabled = !dirty;
    }

    private void SetSummary(string text, Color color)
    {
        _summary.Text = text;
        _summary.AddThemeColorOverride("font_color", color);
    }

    private void SetStatus(string text, Color color)
    {
        _status.Text = text;
        _status.AddThemeColorOverride("font_color", color);
    }

    private static string LoadSetting(string key)
    {
        var cfg = new ConfigFile();
        return cfg.Load(SettingsPath) == Error.Ok ? (string)cfg.GetValue("behaviour", key, "") : "";
    }

    private static void SaveSetting(string key, string value)
    {
        var cfg = new ConfigFile();
        cfg.Load(SettingsPath);
        cfg.SetValue("behaviour", key, value);
        cfg.Save(SettingsPath);
    }
}
#endif
