#if TOOLS
using System;
using System.IO;
using Godot;
using OpenCommonwealth.Editor.NativeMods;
using OpenCommonwealth.Services.Physics;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.NativeMods;

/// <summary>
/// Live Godot 4.8 editor authoring dock: add real 3D nodes into the edited scene,
/// snap/drop/duplicate selected Node3D items, tweak OpenPBR StandardMaterial3D values live,
/// and export selected branches or materials straight into the active Garden Mod.
/// </summary>
[Tool]
public partial class GodotLiveToolsDock : VBoxContainer
{
    public const string PanelId = "garden_studio.godot_live_tools";

    private readonly Label _selectionNameLabel;
    private readonly Label _selectionTypeLabel;
    private readonly Label _activeModLabel;
    private readonly Label _statusPill;

    private readonly ColorPickerButton _albedoPicker;
    private readonly HSlider _roughnessSlider;
    private readonly Label _roughnessValue;
    private readonly HSlider _metallicSlider;
    private readonly Label _metallicValue;
    private readonly HSlider _emissionSlider;
    private readonly Label _emissionValue;
    private readonly LineEdit _materialNameEdit;
    private readonly LineEdit _branchSceneNameEdit;

    private EditorSelection? _editorSelection;
    private string _activeModDirectory = string.Empty;

    public string ActiveModDirectory => _activeModDirectory;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Godot Live Tools",
        IconName = "world",
        FallbackEditorIcon = "Node3D",
        Category = StudioCategory.World3D,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces =
        [
            StudioWorkspaceId.GardenMods,
            StudioWorkspaceId.LevelDesign,
            StudioWorkspaceId.Worldbuilding,
        ],
        Order = 15,
        Factory = () => new GodotLiveToolsDock(),
    };

    public GodotLiveToolsDock()
    {
        Name = "GodotLiveToolsDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        AddChild(scroll);

        var body = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        body.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        scroll.AddChild(body);

        body.AddChild(StudioTheme.HelperBanner(
            "Live Godot 3D Authoring",
            "Works directly on the open Godot scene. Select any node in the 3D viewport or Scene tree to tweak transforms, OpenPBR materials, or save it into your mod.",
            StudioTheme.CatWorld));

        // Selection Header Card
        var selCard = StudioTheme.CardPanel(8);
        var selRow = new HBoxContainer();
        selRow.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        selCard.AddChild(selRow);

        var selInfo = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        selInfo.AddThemeConstantOverride("separation", StudioTheme.Px(2));
        selInfo.AddChild(StudioTheme.SectionTitle("Live Selection", StudioCategory.World3D));

        _selectionNameLabel = new Label { Text = "Nothing selected" };
        _selectionNameLabel.AddThemeFontOverride("font", StudioTheme.BoldFont());
        _selectionNameLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(12));
        _selectionNameLabel.AddThemeColorOverride("font_color", StudioTheme.TextTitle);
        selInfo.AddChild(_selectionNameLabel);

        _selectionTypeLabel = new Label { Text = "Pick a node in the Scene tree or 3D viewport." };
        _selectionTypeLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
        _selectionTypeLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        selInfo.AddChild(_selectionTypeLabel);
        selRow.AddChild(selInfo);

        _activeModLabel = StudioTheme.BadgeTag("No Mod", StudioTheme.TextMuted);
        selRow.AddChild(_activeModLabel);
        body.AddChild(selCard);

        // Quick Add to Scene Card
        var addCard = StudioTheme.CardPanel(8);
        var addBox = new VBoxContainer();
        addBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        addCard.AddChild(addBox);
        addBox.AddChild(StudioTheme.SectionTitle("Quick Add to Scene", StudioCategory.World3D));

        var addGrid = new GridContainer { Columns = 2 };
        addGrid.AddThemeConstantOverride("h_separation", StudioTheme.Px(6));
        addGrid.AddThemeConstantOverride("v_separation", StudioTheme.Px(6));
        addBox.AddChild(addGrid);

        AddQuickButton(addGrid, "3D Mesh (Box)", "MeshInstance3D", () => AddQuickNode("BoxMesh", () =>
            new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One } }));
        AddQuickButton(addGrid, "Point Light", "OmniLight3D", () => AddQuickNode("PointLight", () =>
            new OmniLight3D { OmniRange = 8.0f, LightEnergy = 2.0f }));
        AddQuickButton(addGrid, "Spot Light", "SpotLight3D", () => AddQuickNode("SpotLight", () =>
            new SpotLight3D { SpotRange = 12.0f, LightEnergy = 3.0f }));
        AddQuickButton(addGrid, "3D Audio", "AudioStreamPlayer3D", () => AddQuickNode("Audio3D", () =>
            new AudioStreamPlayer3D()));
        AddQuickButton(addGrid, "Trigger Area", "Area3D", () => AddQuickNode("TriggerArea", CreateTriggerArea));
        AddQuickButton(addGrid, "Spawn Marker", "Marker3D", () => AddQuickNode("SpawnMarker", () =>
            new Marker3D()));
        body.AddChild(addCard);

        // Transform Helpers Card
        var xformCard = StudioTheme.CardPanel(8);
        var xformBox = new VBoxContainer();
        xformBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        xformCard.AddChild(xformBox);
        xformBox.AddChild(StudioTheme.SectionTitle("Transform Helpers", StudioCategory.World3D));

        var xformGrid = new GridContainer { Columns = 2 };
        xformGrid.AddThemeConstantOverride("h_separation", StudioTheme.Px(6));
        xformGrid.AddThemeConstantOverride("v_separation", StudioTheme.Px(6));
        xformBox.AddChild(xformGrid);

        AddQuickButton(xformGrid, "Snap to Grid", "Grid", SnapSelectedToGrid);
        AddQuickButton(xformGrid, "Drop to Floor (Y=0)", "ArrowDown", DropSelectedToFloor);
        AddQuickButton(xformGrid, "Reset Rotation", "Reload", ResetSelectedRotation);
        AddQuickButton(xformGrid, "Duplicate Selected", "Duplicate", DuplicateSelectedNode);
        body.AddChild(xformCard);

        // Live OpenPBR Material Quick-Tweak Card
        var matCard = StudioTheme.CardPanel(8);
        var matBox = new VBoxContainer();
        matBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        matCard.AddChild(matBox);
        matBox.AddChild(StudioTheme.SectionTitle("Live OpenPBR Material Quick-Tweak", StudioCategory.AssetsAudio));

        var albedoRow = new HBoxContainer();
        albedoRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        albedoRow.AddChild(StudioTheme.FieldLabel("Albedo", 86));
        _albedoPicker = new ColorPickerButton
        {
            Color = new Color(0.82f, 0.84f, 0.88f, 1.0f),
            CustomMinimumSize = new Vector2(StudioTheme.Px(80), StudioTheme.Px(24)),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        albedoRow.AddChild(_albedoPicker);
        matBox.AddChild(albedoRow);

        (_roughnessSlider, _roughnessValue) = AddSliderRow(matBox, "Roughness", 0.0, 1.0, 0.55);
        (_metallicSlider, _metallicValue) = AddSliderRow(matBox, "Metallic", 0.0, 1.0, 0.0);
        (_emissionSlider, _emissionValue) = AddSliderRow(matBox, "Emission", 0.0, 5.0, 0.0);

        _materialNameEdit = StudioTheme.Field("custom_material");
        _materialNameEdit.Text = "custom_material";
        var matNameRow = new HBoxContainer();
        matNameRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        matNameRow.AddChild(StudioTheme.FieldLabel("File Name", 86));
        matNameRow.AddChild(_materialNameEdit);
        matBox.AddChild(matNameRow);

        var matActions = new HBoxContainer();
        matActions.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var applyMatBtn = StudioTheme.PrimaryButton("Apply to Selected Mesh", StudioTheme.CatWorld, 140);
        applyMatBtn.Pressed += ApplyMaterialToSelectedMesh;
        matActions.AddChild(applyMatBtn);

        var saveMatBtn = StudioTheme.SecondaryButton("Save Material (.tres) to Mod");
        saveMatBtn.Pressed += SaveMaterialToActiveMod;
        matActions.AddChild(saveMatBtn);
        matBox.AddChild(matActions);
        body.AddChild(matCard);

        // Save Selected Branch as Mod .tscn Card
        var branchCard = StudioTheme.CardPanel(8);
        var branchBox = new VBoxContainer();
        branchBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        branchCard.AddChild(branchBox);
        branchBox.AddChild(StudioTheme.SectionTitle("Save Selected Branch as Mod .tscn", StudioCategory.AssetsAudio));

        _branchSceneNameEdit = StudioTheme.Field("my_prop_prefab");
        _branchSceneNameEdit.Text = "my_prop_prefab";
        var branchRow = new HBoxContainer();
        branchRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        branchRow.AddChild(StudioTheme.FieldLabel("Scene Name", 86));
        branchRow.AddChild(_branchSceneNameEdit);
        branchBox.AddChild(branchRow);

        var exportBranchBtn = StudioTheme.SecondaryButton("Save Branch as .tscn");
        exportBranchBtn.TooltipText = "Pack the currently selected node subtree into a .tscn file inside the active Garden Mod's scenes/ folder.";
        exportBranchBtn.Pressed += SaveSelectedBranchToActiveMod;
        branchBox.AddChild(exportBranchBtn);
        body.AddChild(branchCard);

        // Footer status pill
        _statusPill = StudioTheme.StatusPill("Ready for live Godot authoring", StudioTheme.TextMeta);
        body.AddChild(_statusPill);
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        _editorSelection = EditorInterface.Singleton.GetSelection();
        if (_editorSelection != null)
        {
            _editorSelection.SelectionChanged += OnSelectionChanged;
            OnSelectionChanged();
        }
    }

    public override void _ExitTree()
    {
        if (_editorSelection != null && IsInstanceValid(_editorSelection))
        {
            _editorSelection.SelectionChanged -= OnSelectionChanged;
        }
        _editorSelection = null;
        base._ExitTree();
    }

    /// <summary>
    /// Points material (.tres) and branch (.tscn) exports at the given active Garden Mod folder.
    /// </summary>
    public void SetActiveModDirectory(string? modRootDirectory)
    {
        _activeModDirectory = modRootDirectory?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(_activeModDirectory))
        {
            _activeModLabel.Text = "NO MOD";
            _activeModLabel.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
        }
        else
        {
            string modFolderName = Path.GetFileName(_activeModDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            _activeModLabel.Text = modFolderName.ToUpperInvariant();
            _activeModLabel.AddThemeColorOverride("font_color", StudioTheme.CatAssets.Lightened(0.25f));
        }
    }

    private void OnSelectionChanged()
    {
        var node = GetPrimarySelectedNode();
        if (node == null)
        {
            _selectionNameLabel.Text = "Nothing selected";
            _selectionTypeLabel.Text = "Pick a node in the Scene tree or 3D viewport.";
            return;
        }

        _selectionNameLabel.Text = node.Name;
        _selectionTypeLabel.Text = node.GetClass();
    }

    private void AddQuickNode(string baseName, Func<Node> factory)
    {
        var sceneRoot = EditorInterface.Singleton.GetEditedSceneRoot();
        if (sceneRoot == null)
        {
            SetStatus("Open a 3D scene in Godot first.", StudioTheme.StatusWarning);
            return;
        }

        var parent = GetPrimarySelectedNode() ?? sceneRoot;
        var node = factory();
        node.Name = MakeUniqueChildName(parent, baseName);
        parent.AddChild(node);
        SetOwnerRecursive(node, sceneRoot);

        SelectSingleNode(node);
        SetStatus(LiveNodeActionSummary.FormatAddNode(node.GetClass(), node.Name), StudioTheme.StatusOk);
    }

    private static Area3D CreateTriggerArea()
    {
        var area = new Area3D
        {
            Monitoring = true,
            Monitorable = false,
            CollisionLayer = 0,
            CollisionMask = PhysicsLayers.TriggerActorMask,
        };
        var shape = new CollisionShape3D
        {
            Name = "CollisionShape3D",
            Shape = new BoxShape3D { Size = new Vector3(2.0f, 2.0f, 2.0f) },
        };
        area.AddChild(shape);
        return area;
    }

    private void SnapSelectedToGrid()
    {
        var node3D = GetSelectedNode3D();
        if (node3D == null)
        {
            SetStatus("Select a Node3D first.", StudioTheme.StatusWarning);
            return;
        }

        const float gridStep = 0.5f;
        var pos = node3D.Position;
        float x = (float)(Math.Round(pos.X / gridStep) * gridStep);
        float y = (float)(Math.Round(pos.Y / gridStep) * gridStep);
        float z = (float)(Math.Round(pos.Z / gridStep) * gridStep);
        node3D.Position = new Vector3(x, y, z);

        SetStatus(LiveNodeActionSummary.FormatTransform("Snap to grid", node3D.Name), StudioTheme.StatusOk);
    }

    private void DropSelectedToFloor()
    {
        var node3D = GetSelectedNode3D();
        if (node3D == null)
        {
            SetStatus("Select a Node3D first.", StudioTheme.StatusWarning);
            return;
        }

        var pos = node3D.Position;
        node3D.Position = new Vector3((float)pos.X, 0.0f, (float)pos.Z);
        SetStatus(LiveNodeActionSummary.FormatTransform("Drop to floor", node3D.Name), StudioTheme.StatusOk);
    }

    private void ResetSelectedRotation()
    {
        var node3D = GetSelectedNode3D();
        if (node3D == null)
        {
            SetStatus("Select a Node3D first.", StudioTheme.StatusWarning);
            return;
        }

        node3D.Rotation = Vector3.Zero;
        SetStatus(LiveNodeActionSummary.FormatTransform("Reset rotation", node3D.Name), StudioTheme.StatusOk);
    }

    private void DuplicateSelectedNode()
    {
        var sceneRoot = EditorInterface.Singleton.GetEditedSceneRoot();
        var selected = GetPrimarySelectedNode();
        if (sceneRoot == null || selected == null)
        {
            SetStatus("Select a node in an open scene to duplicate.", StudioTheme.StatusWarning);
            return;
        }

        if (selected == sceneRoot)
        {
            SetStatus("Cannot duplicate the scene root.", StudioTheme.StatusWarning);
            return;
        }

        var parent = selected.GetParent();
        if (parent == null)
        {
            SetStatus("Selected node has no parent.", StudioTheme.StatusWarning);
            return;
        }

        var clone = selected.Duplicate();
        if (clone == null)
        {
            SetStatus("Godot could not duplicate the selected node.", StudioTheme.StatusError);
            return;
        }

        clone.Name = MakeUniqueChildName(parent, selected.Name);
        if (clone is Node3D clone3D)
        {
            var pos = clone3D.Position;
            clone3D.Position = new Vector3((float)(pos.X + 0.5), (float)pos.Y, (float)pos.Z);
        }

        parent.AddChild(clone);
        SetOwnerRecursive(clone, sceneRoot);
        SelectSingleNode(clone);
        SetStatus(LiveNodeActionSummary.FormatTransform("Duplicate", clone.Name), StudioTheme.StatusOk);
    }

    private StandardMaterial3D BuildCurrentMaterial()
    {
        float roughness = (float)_roughnessSlider.Value;
        float metallic = (float)_metallicSlider.Value;
        float emission = (float)_emissionSlider.Value;
        var albedo = _albedoPicker.Color;

        return new StandardMaterial3D
        {
            AlbedoColor = albedo,
            Roughness = roughness,
            Metallic = metallic,
            EmissionEnabled = emission > 0.001f,
            Emission = albedo,
            EmissionEnergyMultiplier = emission,
        };
    }

    private void ApplyMaterialToSelectedMesh()
    {
        var node = GetPrimarySelectedNode();
        if (node is not MeshInstance3D mesh)
        {
            SetStatus("Select a MeshInstance3D to apply a material.", StudioTheme.StatusWarning);
            return;
        }

        var mat = BuildCurrentMaterial();
        mesh.MaterialOverride = mat;
        SetStatus(
            LiveNodeActionSummary.FormatMaterialTweak(
                mesh.Name,
                $"R={mat.Roughness:0.00} M={mat.Metallic:0.00} E={mat.EmissionEnergyMultiplier:0.0}"),
            StudioTheme.StatusOk);
    }

    private void SaveMaterialToActiveMod()
    {
        if (string.IsNullOrWhiteSpace(_activeModDirectory) || !Directory.Exists(_activeModDirectory))
        {
            SetStatus("Select an active Garden Mod in the Mod Manager first.", StudioTheme.StatusWarning);
            return;
        }

        string safeName = SanitizeFileStem(_materialNameEdit.Text, "custom_material");
        string materialsDir = Path.Combine(_activeModDirectory, "materials");
        Directory.CreateDirectory(materialsDir);
        string fullPath = Path.Combine(materialsDir, $"{safeName}.tres");

        var mat = BuildCurrentMaterial();
        var err = ResourceSaver.Save(mat, fullPath);
        if (err == Error.Ok)
            SetStatus($"Saved materials/{safeName}.tres", StudioTheme.StatusOk);
        else
            SetStatus($"Save material failed: {err}", StudioTheme.StatusError);
    }

    private void SaveSelectedBranchToActiveMod()
    {
        if (string.IsNullOrWhiteSpace(_activeModDirectory) || !Directory.Exists(_activeModDirectory))
        {
            SetStatus("Select an active Garden Mod in the Mod Manager first.", StudioTheme.StatusWarning);
            return;
        }

        var selected = GetPrimarySelectedNode();
        if (selected == null)
        {
            SetStatus("Select a node branch in the scene first.", StudioTheme.StatusWarning);
            return;
        }

        string safeName = SanitizeFileStem(_branchSceneNameEdit.Text, selected.Name);
        string scenesDir = Path.Combine(_activeModDirectory, "scenes");
        Directory.CreateDirectory(scenesDir);
        string fullPath = Path.Combine(scenesDir, $"{safeName}.tscn");

        // Pack a duplicate so we never mutate owners in the user's open scene.
        var packedClone = selected.Duplicate();
        if (packedClone == null)
        {
            SetStatus("Could not clone selected branch for packing.", StudioTheme.StatusError);
            return;
        }

        try
        {
            packedClone.Name = safeName;
            SetOwnerRecursive(packedClone, packedClone);

            var packed = new PackedScene();
            var packErr = packed.Pack(packedClone);
            if (packErr != Error.Ok)
            {
                SetStatus($"Pack failed: {packErr}", StudioTheme.StatusError);
                return;
            }

            var saveErr = ResourceSaver.Save(packed, fullPath);
            if (saveErr == Error.Ok)
                SetStatus(LiveNodeActionSummary.FormatExportBranch(selected.Name, $"scenes/{safeName}.tscn"), StudioTheme.StatusOk);
            else
                SetStatus($"Save scene failed: {saveErr}", StudioTheme.StatusError);
        }
        finally
        {
            packedClone.Free();
        }
    }

    private static Node? GetPrimarySelectedNode()
    {
        var selection = EditorInterface.Singleton.GetSelection();
        if (selection == null) return null;
        var nodes = selection.GetSelectedNodes();
        return nodes.Count > 0 ? nodes[0] : null;
    }

    private static Node3D? GetSelectedNode3D() => GetPrimarySelectedNode() as Node3D;

    private static void SelectSingleNode(Node node)
    {
        var selection = EditorInterface.Singleton.GetSelection();
        if (selection == null) return;
        selection.Clear();
        selection.AddNode(node);
    }

    private static void SetOwnerRecursive(Node node, Node owner)
    {
        if (node != owner)
            node.Owner = owner;

        foreach (Node child in node.GetChildren())
        {
            SetOwnerRecursive(child, owner);
        }
    }

    private static string MakeUniqueChildName(Node parent, string baseName)
    {
        string candidate = baseName;
        int index = 2;
        while (parent.HasNode(candidate))
        {
            candidate = $"{baseName}_{index}";
            index++;
        }
        return candidate;
    }

    private static string SanitizeFileStem(string raw, string fallback)
    {
        string input = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        foreach (char bad in Path.GetInvalidFileNameChars())
            input = input.Replace(bad, '_');
        return input.Replace(' ', '_').Trim('.', '_');
    }

    private static void AddQuickButton(GridContainer grid, string text, string editorIcon, Action onClick)
    {
        var btn = StudioTheme.SecondaryButton(text);
        btn.Icon = StudioTheme.EditorIcon(editorIcon);
        btn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        btn.Pressed += onClick;
        grid.AddChild(btn);
    }

    private static (HSlider Slider, Label ValueLabel) AddSliderRow(
        VBoxContainer container,
        string label,
        double min,
        double max,
        double initial)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        row.AddChild(StudioTheme.FieldLabel(label, 86));

        var slider = new HSlider
        {
            MinValue = min,
            MaxValue = max,
            Step = 0.01,
            Value = initial,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        row.AddChild(slider);

        var valueLabel = new Label
        {
            Text = $"{initial:0.00}",
            CustomMinimumSize = new Vector2(StudioTheme.Px(36), 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        valueLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        valueLabel.AddThemeColorOverride("font_color", StudioTheme.TextBody);
        row.AddChild(valueLabel);

        slider.ValueChanged += val => valueLabel.Text = $"{val:0.00}";
        container.AddChild(row);
        return (slider, valueLabel);
    }

    private void SetStatus(string text, Color color)
    {
        _statusPill.Text = text;
        _statusPill.AddThemeColorOverride("font_color", color);
        _statusPill.AddThemeStyleboxOverride(
            "normal",
            StudioTheme.Padded(color.Darkened(0.75f), color.Darkened(0.35f), 1, 10, 8, 2));
    }
}
#endif
