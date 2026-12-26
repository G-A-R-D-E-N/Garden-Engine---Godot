#if TOOLS
using System;
using System.IO;
using System.Text;
using Godot;
using OpenCommonwealth.Editor.ImportPipeline;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.ImportPipeline;

/// <summary>
/// Beginner-friendly Blender and 3D asset import dock (.glb, .gltf, .fbx, .obj, .dae, .blend)
/// targeting the active Garden Mod with prefab scene, socket Marker3D nodes, OpenPBR material,
/// and sidecar garden_asset.json generation.
/// </summary>
[Tool]
public partial class BlenderImportDock : VBoxContainer
{
    public const string PanelId = "garden_studio.blender_import";

    private static readonly AssetImportCategory[] AllCategories =
    [
        AssetImportCategory.Character,
        AssetImportCategory.Npc,
        AssetImportCategory.Weapon,
        AssetImportCategory.Armor,
        AssetImportCategory.Prop,
        AssetImportCategory.Architecture,
    ];

    private readonly OptionButton _categoryOption;
    private readonly Label _categoryDescLabel;
    private readonly LineEdit _sourcePathEdit;
    private readonly Label _formatBadge;
    private readonly LineEdit _assetNameEdit;
    private readonly Label _activeModBadge;
    private readonly SpinBox _scaleSpin;
    private readonly CheckBox _zUpCheck;
    private readonly CheckBox _collisionCheck;
    private readonly CheckBox _lodsCheck;
    private readonly CheckBox _openPbrCheck;
    private readonly OptionButton _skeletonOption;
    private readonly Tree _socketsTree;
    private readonly Button _importButton;
    private readonly Button _openSceneButton;
    private readonly Label _statusPill;
    private readonly Label _findingsLabel;
    private readonly FileDialog _fileDialog;

    private string _activeModDirectory = string.Empty;
    private string _lastGeneratedScenePath = string.Empty;
    private ImportPipelinePlan? _currentPlan;

    public string ActiveModDirectory => _activeModDirectory;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Blender Import",
        IconName = "assets",
        FallbackEditorIcon = "MeshInstance3D",
        Category = StudioCategory.AssetsAudio,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces =
        [
            StudioWorkspaceId.GardenMods,
            StudioWorkspaceId.AssetsAndPackaging,
        ],
        Order = 18,
        Factory = () => new BlenderImportDock(),
    };

    public BlenderImportDock()
    {
        Name = "BlenderImportDock";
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
            "Blender & 3D Asset Import",
            "Import .glb, .gltf, .fbx, .obj, .dae, or .blend models into your active Garden Mod with ready-to-use Godot prefabs, sockets, and OpenPBR materials.",
            StudioTheme.CatAssets));

        // 1. Asset Type
        var catCard = StudioTheme.CardPanel(8);
        var catBox = new VBoxContainer();
        catBox.AddThemeConstantOverride("separation", StudioTheme.Px(5));
        catCard.AddChild(catBox);

        var catHeaderRow = new HBoxContainer();
        catHeaderRow.AddChild(StudioTheme.SectionTitle("1. Asset Type", StudioCategory.AssetsAudio));
        var spacer = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        catHeaderRow.AddChild(spacer);
        _activeModBadge = StudioTheme.BadgeTag("No Mod", StudioTheme.TextMuted);
        catHeaderRow.AddChild(_activeModBadge);
        catBox.AddChild(catHeaderRow);

        _categoryOption = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, (float)StudioTheme.Px(26)),
        };
        foreach (var cat in AllCategories)
        {
            _categoryOption.AddItem(cat.DisplayName());
        }
        _categoryOption.ItemSelected += _ => RefreshPlanAndPreview();
        catBox.AddChild(_categoryOption);

        _categoryDescLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _categoryDescLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
        _categoryDescLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        catBox.AddChild(_categoryDescLabel);
        body.AddChild(catCard);

        // 2. Source Model
        var srcCard = StudioTheme.CardPanel(8);
        var srcBox = new VBoxContainer();
        srcBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        srcCard.AddChild(srcBox);

        var srcHeaderRow = new HBoxContainer();
        srcHeaderRow.AddChild(StudioTheme.SectionTitle("2. Source Model", StudioCategory.AssetsAudio));
        srcHeaderRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _formatBadge = StudioTheme.BadgeTag("NO FILE", StudioTheme.TextMuted);
        srcHeaderRow.AddChild(_formatBadge);
        srcBox.AddChild(srcHeaderRow);

        var pathRow = new HBoxContainer();
        pathRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _sourcePathEdit = StudioTheme.Field("Select .glb, .gltf, .fbx, .obj, .dae, or .blend...");
        _sourcePathEdit.TextChanged += OnSourcePathChanged;
        pathRow.AddChild(_sourcePathEdit);

        var browseBtn = StudioTheme.SecondaryButton("Browse...", 76);
        browseBtn.Pressed += OpenBrowseDialog;
        pathRow.AddChild(browseBtn);
        srcBox.AddChild(pathRow);

        var nameRow = new HBoxContainer();
        nameRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        nameRow.AddChild(StudioTheme.FieldLabel("Asset Name", 86));
        _assetNameEdit = StudioTheme.Field("e.g. ranger_rifle");
        _assetNameEdit.TextChanged += _ => RefreshPlanAndPreview();
        nameRow.AddChild(_assetNameEdit);
        srcBox.AddChild(nameRow);
        body.AddChild(srcCard);

        // 3. Blender & Engine Options
        var optCard = StudioTheme.CardPanel(8);
        var optBox = new VBoxContainer();
        optBox.AddThemeConstantOverride("separation", StudioTheme.Px(5));
        optCard.AddChild(optBox);
        optBox.AddChild(StudioTheme.SectionTitle("3. Blender & Engine Options", StudioCategory.AssetsAudio));

        var scaleRow = new HBoxContainer();
        scaleRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        scaleRow.AddChild(StudioTheme.FieldLabel("Scale", 86));
        _scaleSpin = new SpinBox
        {
            MinValue = 0.01,
            MaxValue = 100.0,
            Step = 0.05,
            Value = 1.0,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _scaleSpin.ValueChanged += _ => RefreshPlanAndPreview();
        scaleRow.AddChild(_scaleSpin);
        optBox.AddChild(scaleRow);

        var skelRow = new HBoxContainer();
        skelRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        skelRow.AddChild(StudioTheme.FieldLabel("Skeleton Preset", 86));
        _skeletonOption = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, (float)StudioTheme.Px(26)),
        };
        foreach (string preset in BlenderImportPipelineModel.SkeletonPresets)
        {
            _skeletonOption.AddItem(preset);
        }
        _skeletonOption.ItemSelected += _ => RefreshPlanAndPreview();
        skelRow.AddChild(_skeletonOption);
        optBox.AddChild(skelRow);

        _zUpCheck = new CheckBox { Text = "Convert Z-Up -> Y-Up", ButtonPressed = true };
        _zUpCheck.Toggled += _ => RefreshPlanAndPreview();
        optBox.AddChild(_zUpCheck);

        _collisionCheck = new CheckBox { Text = "Generate Collision", ButtonPressed = true };
        _collisionCheck.Toggled += _ => RefreshPlanAndPreview();
        optBox.AddChild(_collisionCheck);

        _lodsCheck = new CheckBox { Text = "Generate LODs", ButtonPressed = true };
        _lodsCheck.Toggled += _ => RefreshPlanAndPreview();
        optBox.AddChild(_lodsCheck);

        _openPbrCheck = new CheckBox { Text = "Create OpenPBR Material (.tres)", ButtonPressed = true };
        _openPbrCheck.Toggled += _ => RefreshPlanAndPreview();
        optBox.AddChild(_openPbrCheck);
        body.AddChild(optCard);

        // 4. Sockets & Rig Preview
        var sockCard = StudioTheme.CardPanel(8);
        var sockBox = new VBoxContainer();
        sockBox.AddThemeConstantOverride("separation", StudioTheme.Px(5));
        sockCard.AddChild(sockBox);
        sockBox.AddChild(StudioTheme.SectionTitle("4. Sockets & Rig Preview", StudioCategory.AssetsAudio));

        _socketsTree = new Tree
        {
            Columns = 3,
            ColumnTitlesVisible = true,
            HideRoot = true,
            CustomMinimumSize = new Vector2(0, (float)StudioTheme.Px(148)),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _socketsTree.SetColumnTitle(0, "Socket");
        _socketsTree.SetColumnTitle(1, "Req");
        _socketsTree.SetColumnTitle(2, "Purpose");
        _socketsTree.SetColumnExpand(0, false);
        _socketsTree.SetColumnCustomMinimumWidth(0, StudioTheme.Px(110));
        _socketsTree.SetColumnExpand(1, false);
        _socketsTree.SetColumnCustomMinimumWidth(1, StudioTheme.Px(40));
        _socketsTree.SetColumnExpand(2, true);
        StudioTheme.StyleGrid(_socketsTree);
        sockBox.AddChild(_socketsTree);
        body.AddChild(sockCard);

        // 5. Actions
        var actionCard = StudioTheme.CardPanel(8);
        var actionBox = new VBoxContainer();
        actionBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        actionCard.AddChild(actionBox);
        actionBox.AddChild(StudioTheme.SectionTitle("5. Actions", StudioCategory.AssetsAudio));

        var btnRow = new HBoxContainer();
        btnRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _importButton = StudioTheme.PrimaryButton("Import to Garden Engine", StudioTheme.CatAssets, 160);
        _importButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _importButton.Pressed += OnImportPressed;
        btnRow.AddChild(_importButton);

        _openSceneButton = StudioTheme.SecondaryButton("Open Generated .tscn", 140);
        _openSceneButton.Disabled = true;
        _openSceneButton.Pressed += OnOpenGeneratedScenePressed;
        btnRow.AddChild(_openSceneButton);
        actionBox.AddChild(btnRow);

        _statusPill = StudioTheme.StatusPill("Ready — choose a source file and mod.", StudioTheme.StatusInfo);
        actionBox.AddChild(_statusPill);

        _findingsLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _findingsLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
        _findingsLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        actionBox.AddChild(_findingsLabel);
        body.AddChild(actionCard);

        _fileDialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Title = "Select 3D Model Source File",
        };
        _fileDialog.Filters =
        [
            "*.glb,*.gltf,*.fbx,*.obj,*.dae,*.blend ; 3D Models & Blender Files",
            "*.glb,*.gltf ; glTF 2.0",
            "*.fbx ; Autodesk FBX",
            "*.obj ; Wavefront OBJ",
            "*.dae ; Collada DAE",
            "*.blend ; Blender Scene",
        ];
        _fileDialog.FileSelected += OnSourceFileSelected;
        AddChild(_fileDialog);

        RefreshPlanAndPreview();
    }

    public void SetActiveModDirectory(string? modRootDirectory)
    {
        _activeModDirectory = modRootDirectory?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(_activeModDirectory))
        {
            _activeModBadge.Text = "NO MOD";
            _activeModBadge.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
        }
        else
        {
            string modName = Path.GetFileName(_activeModDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            _activeModBadge.Text = string.IsNullOrEmpty(modName) ? "ACTIVE MOD" : modName.ToUpperInvariant();
            _activeModBadge.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
        }

        RefreshPlanAndPreview();
    }

    private AssetImportCategory SelectedCategory()
    {
        int idx = _categoryOption.Selected;
        if (idx >= 0 && idx < AllCategories.Length)
            return AllCategories[idx];
        return AssetImportCategory.Prop;
    }

    private string SelectedSkeletonPreset()
    {
        int idx = _skeletonOption.Selected;
        if (idx >= 0 && idx < BlenderImportPipelineModel.SkeletonPresets.Length)
            return BlenderImportPipelineModel.SkeletonPresets[idx];
        return "Humanoid";
    }

    private void OpenBrowseDialog()
    {
        _fileDialog.PopupCenteredRatio(0.65f);
    }

    private void OnSourceFileSelected(string path)
    {
        _sourcePathEdit.Text = path;
        AutoFillAssetNameFromPath(path);
        RefreshPlanAndPreview();
    }

    private void OnSourcePathChanged(string path)
    {
        if (string.IsNullOrWhiteSpace(_assetNameEdit.Text))
        {
            AutoFillAssetNameFromPath(path);
        }
        RefreshPlanAndPreview();
    }

    private void AutoFillAssetNameFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        string stem = Path.GetFileNameWithoutExtension(path.Trim());
        string slug = BlenderImportPipelineModel.SanitizeSlug(stem);
        if (!string.IsNullOrEmpty(slug))
        {
            _assetNameEdit.Text = slug;
        }
    }

    private void RefreshPlanAndPreview()
    {
        AssetImportCategory category = SelectedCategory();
        _categoryDescLabel.Text = category.Description();

        string sourcePath = _sourcePathEdit.Text?.Trim() ?? string.Empty;
        SourceMeshFormat format = BlenderImportPipelineModel.DetectFormat(sourcePath);
        UpdateFormatBadge(format, sourcePath);

        var settings = new BlenderImportSettings(
            SourceFilePath: sourcePath,
            AssetName: _assetNameEdit.Text?.Trim() ?? string.Empty,
            Category: category,
            TargetModDirectory: _activeModDirectory,
            ScaleMultiplier: (float)_scaleSpin.Value,
            ConvertZUpToYUp: _zUpCheck.ButtonPressed,
            GenerateCollision: _collisionCheck.ButtonPressed,
            GenerateLods: _lodsCheck.ButtonPressed,
            BindOpenPbrMaterial: _openPbrCheck.ButtonPressed,
            SkeletonPreset: SelectedSkeletonPreset());

        _currentPlan = BlenderImportPipelineModel.BuildPlan(settings);
        PopulateSocketsTree(_currentPlan);
        UpdateFindingsDisplay(_currentPlan);
        _importButton.Disabled = !_currentPlan.IsReady;
    }

    private void UpdateFormatBadge(SourceMeshFormat format, string sourcePath)
    {
        if (string.IsNullOrEmpty(sourcePath))
        {
            _formatBadge.Text = "NO FILE";
            _formatBadge.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
            return;
        }

        if (format == SourceMeshFormat.Unknown)
        {
            _formatBadge.Text = "UNSUPPORTED";
            _formatBadge.AddThemeColorOverride("font_color", StudioTheme.StatusError);
            return;
        }

        if (format == SourceMeshFormat.Blend)
        {
            _formatBadge.Text = "BLEND (CONVERT)";
            _formatBadge.AddThemeColorOverride("font_color", StudioTheme.StatusWarning);
            return;
        }

        _formatBadge.Text = $"{format.ToString().ToUpperInvariant()} (NATIVE)";
        _formatBadge.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
    }

    private void PopulateSocketsTree(ImportPipelinePlan plan)
    {
        _socketsTree.Clear();
        TreeItem root = _socketsTree.CreateItem();

        foreach (var socket in plan.Sockets)
        {
            TreeItem item = _socketsTree.CreateItem(root);
            item.SetText(0, socket.Name);
            item.SetText(1, socket.Required ? "Yes" : "Opt");
            item.SetText(2, socket.Purpose);
            item.SetTooltipText(
                0,
                $"Marker3D at ({socket.PosX:0.##}, {socket.PosY:0.##}, {socket.PosZ:0.##})");
        }
    }

    private void UpdateFindingsDisplay(ImportPipelinePlan plan)
    {
        if (plan.Findings.Count == 0)
        {
            _findingsLabel.Text = $"Target: {plan.OutputAssetDir}";
            SetStatusPill("Ready to import.", StudioTheme.StatusOk);
            return;
        }

        var sb = new StringBuilder();
        bool hasError = false;
        bool hasWarning = false;

        foreach (var finding in plan.Findings)
        {
            string tag = "[INFO]";
            if (finding.Severity == ImportFindingSeverity.Error) tag = "[ERROR]";
            else if (finding.Severity == ImportFindingSeverity.Warning) tag = "[WARN]";
            if (finding.Severity == ImportFindingSeverity.Error) hasError = true;
            if (finding.Severity == ImportFindingSeverity.Warning) hasWarning = true;
            if (sb.Length > 0) sb.AppendLine();
            sb.Append($"{tag} {finding.Message}");
        }

        _findingsLabel.Text = sb.ToString();

        if (hasError)
            SetStatusPill("Fix errors before importing.", StudioTheme.StatusError);
        else if (hasWarning)
            SetStatusPill("Ready with warnings.", StudioTheme.StatusWarning);
        else
            SetStatusPill("Ready to import.", StudioTheme.StatusOk);
    }

    private void OnImportPressed()
    {
        if (_currentPlan == null || !_currentPlan.IsReady)
            return;

        try
        {
            ImportExecutionResult result = BlenderImportPipelineModel.ExecuteImport(_currentPlan);
            if (result.Success)
            {
                _lastGeneratedScenePath = result.ScenePath;
                _openSceneButton.Disabled = string.IsNullOrEmpty(_lastGeneratedScenePath) || !File.Exists(_lastGeneratedScenePath);
                SetStatusPill(result.BlenderConversionRequired ? "Scaffolded (.blend CLI ready)" : "Import complete!", StudioTheme.StatusOk);
                _findingsLabel.Text = result.Message;
                EditorInterface.Singleton.GetResourceFilesystem()?.Scan();
            }
            else
            {
                SetStatusPill("Import failed.", StudioTheme.StatusError);
                _findingsLabel.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            SetStatusPill("Import failed.", StudioTheme.StatusError);
            _findingsLabel.Text = ex.Message;
        }
    }

    private void OnOpenGeneratedScenePressed()
    {
        if (string.IsNullOrEmpty(_lastGeneratedScenePath) || !File.Exists(_lastGeneratedScenePath))
            return;

        string resPath = ProjectSettings.LocalizePath(_lastGeneratedScenePath);
        EditorInterface.Singleton.OpenSceneFromPath(resPath);
    }

    private void SetStatusPill(string text, Color accent)
    {
        _statusPill.Text = text;
        _statusPill.AddThemeColorOverride("font_color", accent);
        _statusPill.AddThemeStyleboxOverride(
            "normal",
            StudioTheme.Padded(accent.Darkened(0.72f), accent.Darkened(0.35f), 1, 10, 8, 2));
    }
}
#endif
