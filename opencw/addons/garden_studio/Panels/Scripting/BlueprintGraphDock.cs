#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Editor.Scripting;

namespace OpenCommonwealth.Studio.Scripting;

/// <summary>
/// Visual Blueprint node graph dock using Godot GraphEdit with color-coded typed ports,
/// node palette, live Papyrus .psc preview, and native Radicle compile delegation.
/// </summary>
[Tool]
public partial class BlueprintGraphDock : VBoxContainer
{
    public const string PanelId = "garden_studio.blueprint_graph";

    private readonly BlueprintGraphModel _model = new();
    private readonly GraphEdit _graphEdit;
    private readonly CodeEdit _previewEdit;
    private readonly Label _statusPill;
    private int _nextNodeSeq = 1;

    public BlueprintGraphModel Model => _model;

    /// <summary>
    /// Optional callback invoked when the user clicks "Compile via Radicle".
    /// Receives (scriptName, generatedPapyrusSource).
    /// </summary>
    public event Action<string, string>? CompileRequested;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Blueprint Graph",
        IconName = "script",
        FallbackEditorIcon = "VisualShaderGraph",
        Category = StudioCategory.ScriptsUi,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces = [StudioWorkspaceId.Scripting],
        Order = 20,
        Factory = () => new BlueprintGraphDock(),
    };

    public BlueprintGraphDock()
    {
        Name = "BlueprintGraphDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        AddChild(StudioTheme.HelperBanner(
            "Blueprint Graph",
            "Wire visual event and logic nodes together to generate clean Papyrus (.psc) code automatically, then compile via Radicle.",
            StudioTheme.CatScripts));

        // Top toolbar & node palette
        var toolbar = new HBoxContainer();
        toolbar.AddThemeConstantOverride("separation", StudioTheme.Px(4));

        toolbar.AddChild(StudioTheme.SectionTitle("Add", StudioCategory.ScriptsUi));
        AddPaletteButton(toolbar, "Event", () => SpawnNode(BlueprintNode.CreateEvent(NextId("ev"), "OnInit", 60, 120)));
        AddPaletteButton(toolbar, "Branch", () => SpawnNode(BlueprintNode.CreateBranch(NextId("br"), 280, 120)));
        AddPaletteButton(toolbar, "Call", () => SpawnNode(BlueprintNode.CreateCallFunction(NextId("fn"), "Debug.Notification", x: 500, y: 120)));
        AddPaletteButton(toolbar, "SetProperty", () => SpawnNode(BlueprintNode.CreateSetProperty(NextId("sp"), "Counter", BlueprintPinType.Int, 500, 260)));
        AddPaletteButton(toolbar, "Literal", () => SpawnNode(BlueprintNode.CreateLiteral(NextId("lit"), BlueprintPinType.Bool, "true", 60, 260)));

        toolbar.AddChild(StudioTheme.VDivider());

        var previewBtn = StudioTheme.SecondaryButton("Preview .psc");
        previewBtn.Pressed += RefreshPreview;
        toolbar.AddChild(previewBtn);

        var compileBtn = StudioTheme.PrimaryButton("Compile via Radicle", StudioTheme.CategoryAccent(StudioCategory.ScriptsUi), 140);
        compileBtn.Pressed += OnCompileViaRadicle;
        toolbar.AddChild(compileBtn);

        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        toolbar.AddChild(spacer);

        _statusPill = StudioTheme.StatusPill("0 nodes", StudioTheme.StatusInfo);
        toolbar.AddChild(_statusPill);
        AddChild(toolbar);

        // Main split: GraphEdit | Live .psc Preview
        var split = new VSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SplitOffsets = [StudioTheme.Px(340)],
        };

        _graphEdit = new GraphEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ShowGrid = true,
            SnappingEnabled = true,
            SnappingDistance = 20,
            RightDisconnects = true,
        };
        _graphEdit.ConnectionRequest += OnConnectionRequest;
        _graphEdit.DisconnectionRequest += OnDisconnectionRequest;
        split.AddChild(_graphEdit);

        var previewBox = new VBoxContainer { CustomMinimumSize = new Vector2(0, StudioTheme.Px(120)) };
        previewBox.AddChild(StudioTheme.SectionTitle("Generated Papyrus (.psc) Preview", StudioCategory.ScriptsUi));
        _previewEdit = new CodeEdit
        {
            Editable = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            GuttersDrawLineNumbers = true,
            SyntaxHighlighter = PapyrusStudioDock.CreatePapyrusHighlighter(),
        };
        _previewEdit.AddThemeFontOverride("font", StudioTheme.MonoFont());
        _previewEdit.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        previewBox.AddChild(_previewEdit);
        split.AddChild(previewBox);

        AddChild(split);

        // Seed starter graph
        var ev = _model.AddNode(BlueprintNode.CreateEvent(NextId("ev"), "OnInit", 40, 80));
        var br = _model.AddNode(BlueprintNode.CreateBranch(NextId("br"), 260, 80));
        _model.TryConnect(ev.Id, "exec_out", br.Id, "exec_in", out _, out _);
        RebuildGraphVisuals();
        RefreshPreview();
    }

    public static Color PinColor(BlueprintPinType pinType)
    {
        if (pinType == BlueprintPinType.Exec) return Colors.White;
        if (pinType == BlueprintPinType.Object) return Color.FromHtml("3B9EFF");
        if (pinType == BlueprintPinType.Int) return Color.FromHtml("2ECC8F");
        if (pinType == BlueprintPinType.Float) return Color.FromHtml("7EE787");
        if (pinType == BlueprintPinType.Bool) return Color.FromHtml("F25F5C");
        if (pinType == BlueprintPinType.String) return Color.FromHtml("E59F3C");
        if (pinType == BlueprintPinType.Form) return Color.FromHtml("9B7BFF");
        return StudioTheme.TextMeta;
    }

    public void RebuildGraphVisuals()
    {
        _graphEdit.ClearConnections();
        foreach (var child in _graphEdit.GetChildren())
        {
            if (child is GraphNode gn)
            {
                gn.QueueFree();
            }
        }

        foreach (var node in _model.Nodes)
        {
            _graphEdit.AddChild(CreateGraphNodeControl(node));
        }

        foreach (var edge in _model.Edges)
        {
            var fromNode = _model.GetNode(edge.FromNodeId);
            var toNode = _model.GetNode(edge.ToNodeId);
            if (fromNode is null || toNode is null)
                continue;
            int fromPort = GetOutputPortIndex(fromNode, edge.FromPinId);
            int toPort = GetInputPortIndex(toNode, edge.ToPinId);
            if (fromPort >= 0 && toPort >= 0)
            {
                _graphEdit.ConnectNode(edge.FromNodeId, fromPort, edge.ToNodeId, toPort);
            }
        }

        _statusPill.Text = $"{_model.Nodes.Count} nodes · {_model.Edges.Count} edges";
    }

    private GraphNode CreateGraphNodeControl(BlueprintNode node)
    {
        var gn = new GraphNode
        {
            Name = node.Id,
            Title = node.Title,
            PositionOffset = new Vector2(node.X, node.Y),
            Resizable = false,
            CustomMinimumSize = new Vector2(StudioTheme.Px(170), 0),
        };
        gn.PositionOffsetChanged += () =>
        {
            node.X = (float)gn.PositionOffset.X;
            node.Y = (float)gn.PositionOffset.Y;
        };

        var inputs = node.Pins.Where(p => p.Direction == BlueprintPinDirection.Input).ToList();
        var outputs = node.Pins.Where(p => p.Direction == BlueprintPinDirection.Output).ToList();
        int rowCount = Math.Max(inputs.Count, outputs.Count);

        for (int i = 0; i < rowCount; i++)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", StudioTheme.Px(8));

            bool hasIn = i < inputs.Count;
            bool hasOut = i < outputs.Count;

            if (hasIn)
            {
                var inLabel = new Label { Text = inputs[i].Name };
                inLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
                row.AddChild(inLabel);
            }

            row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

            if (hasOut)
            {
                var outLabel = new Label { Text = outputs[i].Name, HorizontalAlignment = HorizontalAlignment.Right };
                outLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
                row.AddChild(outLabel);
            }

            gn.AddChild(row);
            gn.SetSlot(
                slotIndex: i,
                enableLeftPort: hasIn,
                typeLeft: hasIn ? (int)inputs[i].Type : 0,
                colorLeft: hasIn ? PinColor(inputs[i].Type) : Colors.Transparent,
                enableRightPort: hasOut,
                typeRight: hasOut ? (int)outputs[i].Type : 0,
                colorRight: hasOut ? PinColor(outputs[i].Type) : Colors.Transparent);
        }

        return gn;
    }

    private void OnConnectionRequest(StringName fromNode, long fromPort, StringName toNode, long toPort)
    {
        var src = _model.GetNode(fromNode.ToString());
        var dst = _model.GetNode(toNode.ToString());
        if (src is null || dst is null)
            return;

        var outPins = src.Pins.Where(p => p.Direction == BlueprintPinDirection.Output).ToList();
        var inPins = dst.Pins.Where(p => p.Direction == BlueprintPinDirection.Input).ToList();
        if (fromPort < 0 || fromPort >= outPins.Count || toPort < 0 || toPort >= inPins.Count)
            return;

        if (_model.TryConnect(src.Id, outPins[(int)fromPort].Id, dst.Id, inPins[(int)toPort].Id, out _, out var error))
        {
            _graphEdit.ConnectNode(fromNode, (int)fromPort, toNode, (int)toPort);
            RefreshPreview();
            _statusPill.Text = $"{_model.Nodes.Count} nodes · {_model.Edges.Count} edges";
            _statusPill.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
        }
        else
        {
            _statusPill.Text = error ?? "Invalid connection";
            _statusPill.AddThemeColorOverride("font_color", StudioTheme.StatusError);
        }
    }

    private void OnDisconnectionRequest(StringName fromNode, long fromPort, StringName toNode, long toPort)
    {
        var src = _model.GetNode(fromNode.ToString());
        var dst = _model.GetNode(toNode.ToString());
        if (src is null || dst is null)
            return;

        var outPins = src.Pins.Where(p => p.Direction == BlueprintPinDirection.Output).ToList();
        var inPins = dst.Pins.Where(p => p.Direction == BlueprintPinDirection.Input).ToList();
        if (fromPort < 0 || fromPort >= outPins.Count || toPort < 0 || toPort >= inPins.Count)
            return;

        var match = _model.Edges.FirstOrDefault(e =>
            e.FromNodeId == src.Id &&
            e.FromPinId == outPins[(int)fromPort].Id &&
            e.ToNodeId == dst.Id &&
            e.ToPinId == inPins[(int)toPort].Id);
        if (match is not null)
        {
            _model.Disconnect(match.Id);
            _graphEdit.DisconnectNode(fromNode, (int)fromPort, toNode, (int)toPort);
            RefreshPreview();
            _statusPill.Text = $"{_model.Nodes.Count} nodes · {_model.Edges.Count} edges";
        }
    }

    private void SpawnNode(BlueprintNode node)
    {
        _model.AddNode(node);
        _graphEdit.AddChild(CreateGraphNodeControl(node));
        _statusPill.Text = $"{_model.Nodes.Count} nodes · {_model.Edges.Count} edges";
    }

    private void RefreshPreview()
    {
        _previewEdit.Text = _model.GeneratePapyrusSource("GeneratedBlueprint", "ScriptObject");
    }

    private void OnCompileViaRadicle()
    {
        string source = _model.GeneratePapyrusSource("GeneratedBlueprint", "ScriptObject");
        _previewEdit.Text = source;
        CompileRequested?.Invoke("GeneratedBlueprint", source);
        _statusPill.Text = "Sent to Radicle compiler";
        _statusPill.AddThemeColorOverride("font_color", StudioTheme.StatusInfo);
    }

    private void AddPaletteButton(HBoxContainer parent, string label, Action onPressed)
    {
        var btn = StudioTheme.SecondaryButton(label);
        btn.Pressed += onPressed;
        parent.AddChild(btn);
    }

    private string NextId(string prefix) => $"{prefix}_{_nextNodeSeq++}";

    private static int GetOutputPortIndex(BlueprintNode node, string pinId) =>
        node.Pins.Where(p => p.Direction == BlueprintPinDirection.Output).ToList().FindIndex(p => p.Id == pinId);

    private static int GetInputPortIndex(BlueprintNode node, string pinId) =>
        node.Pins.Where(p => p.Direction == BlueprintPinDirection.Input).ToList().FindIndex(p => p.Id == pinId);
}
#endif
