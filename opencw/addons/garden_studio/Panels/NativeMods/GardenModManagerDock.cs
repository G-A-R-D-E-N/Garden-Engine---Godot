#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using OpenCommonwealth.Editor.NativeMods;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.NativeMods;

/// <summary>
/// Beginner-friendly dock for scaffolding, browsing, validating, and exporting
/// Native Garden Mods (gardenmod.json + Godot scenes, materials, shaders, C# scripts).
/// </summary>
[Tool]
public partial class GardenModManagerDock : VBoxContainer
{
    public const string PanelId = "garden_studio.garden_mod_manager";

    private readonly LineEdit _nameEdit;
    private readonly LineEdit _idEdit;
    private readonly LineEdit _authorEdit;
    private readonly OptionButton _templateOption;
    private readonly Label _templateDescLabel;
    private readonly LineEdit _targetFolderEdit;
    private readonly Button _createBtn;

    private readonly Tree _modTree;
    private readonly Button _openFileBtn;
    private readonly Button _validateBtn;
    private readonly Button _exportBtn;
    private readonly Button _refreshBtn;
    private readonly Label _statusPill;

    private readonly List<GardenModTemplate> _templates =
    [
        GardenModTemplate.BlankMod,
        GardenModTemplate.GameplayCSharpMod,
        GardenModTemplate.GodotSceneAssetMod,
        GardenModTemplate.OpenPbrMaterialPack,
        GardenModTemplate.DataPatcherMod,
        GardenModTemplate.QuestAndScriptMod,
    ];

    private bool _idManuallyEdited;
    private GardenModProjectModel? _activeProject;
    private string _selectedFilePath = string.Empty;

    public string? ActiveModDirectory => _activeProject?.RootDirectory;
    public GardenModProjectModel? ActiveProject => _activeProject;

    /// <summary>
    /// Raised whenever the user creates or selects an active Garden Mod directory.
    /// </summary>
    public event Action<string>? ActiveModChanged;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Garden Mod Manager",
        IconName = "assets",
        FallbackEditorIcon = "PackedScene",
        Category = StudioCategory.AssetsAudio,
        DefaultSlot = EditorDock.DockSlot.LeftUl,
        Workspaces = [StudioWorkspaceId.GardenMods],
        Order = 10,
        Factory = () => new GardenModManagerDock(),
    };

    public GardenModManagerDock()
    {
        Name = "GardenModManagerDock";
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

        // Friendly top banner
        body.AddChild(StudioTheme.HelperBanner(
            "Native Garden Mods",
            "Create self-contained mods with gardenmod.json plus Godot scenes (.tscn), OpenPBR materials (.tres), shaders, data patches, and C# scripts.",
            StudioTheme.CatAssets));

        // New Garden Mod Wizard card
        var wizardCard = StudioTheme.CardPanel(10);
        var wizard = new VBoxContainer();
        wizard.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        wizardCard.AddChild(wizard);
        body.AddChild(wizardCard);

        wizard.AddChild(StudioTheme.SectionTitle("New Garden Mod Wizard", StudioCategory.AssetsAudio));

        _nameEdit = StudioTheme.Field("My Awesome Mod");
        _nameEdit.TextChanged += OnModNameChanged;
        wizard.AddChild(BuildRow("Mod Name", _nameEdit));

        _idEdit = StudioTheme.Field("my-awesome-mod");
        _idEdit.TextChanged += _ => _idManuallyEdited = !string.IsNullOrWhiteSpace(_idEdit.Text);
        wizard.AddChild(BuildRow("Mod ID", _idEdit));

        _authorEdit = StudioTheme.Field("Your handle");
        _authorEdit.Text = "Modder";
        wizard.AddChild(BuildRow("Author", _authorEdit));

        _templateOption = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(26)),
        };
        _templateOption.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        for (int i = 0; i < _templates.Count; i++)
        {
            _templateOption.AddItem(_templates[i].DisplayName(), i);
        }
        _templateOption.ItemSelected += _ => UpdateTemplateDescription();
        wizard.AddChild(BuildRow("Template", _templateOption));

        _templateDescLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _templateDescLabel.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
        _templateDescLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        wizard.AddChild(_templateDescLabel);

        string defaultModsDir = GetDefaultModsDirectory();
        var folderRow = new HBoxContainer();
        folderRow.AddThemeConstantOverride("separation", StudioTheme.Px(4));
        _targetFolderEdit = StudioTheme.Field(defaultModsDir);
        _targetFolderEdit.Text = defaultModsDir;
        folderRow.AddChild(_targetFolderEdit);

        _refreshBtn = StudioTheme.ToolbarIconButton("Rescan mods folder", StudioTheme.EditorIcon("Reload"));
        _refreshBtn.Pressed += RefreshDiscoveredMods;
        folderRow.AddChild(_refreshBtn);
        wizard.AddChild(BuildRow("Mods Folder", folderRow));

        _createBtn = StudioTheme.PrimaryButton("Create Native Mod", StudioTheme.CatAssets, 160);
        _createBtn.TooltipText = "Scaffold a new Garden Mod folder with gardenmod.json and starter files.";
        _createBtn.Pressed += OnCreateModPressed;
        wizard.AddChild(_createBtn);

        // Installed / Active Mod Explorer
        var explorerHeader = new HBoxContainer();
        explorerHeader.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        explorerHeader.AddChild(StudioTheme.SectionTitle("Installed / Active Mod Explorer", StudioCategory.AssetsAudio));
        explorerHeader.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _statusPill = StudioTheme.StatusPill("No mod selected", StudioTheme.TextMeta);
        explorerHeader.AddChild(_statusPill);
        body.AddChild(explorerHeader);

        _modTree = new Tree
        {
            Columns = 2,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(190)),
        };
        _modTree.SetColumnTitle(0, "Mod / File");
        _modTree.SetColumnTitle(1, "Info");
        _modTree.SetColumnExpandRatio(0, 3);
        _modTree.SetColumnExpandRatio(1, 1);
        StudioTheme.StyleGrid(_modTree);
        _modTree.ItemSelected += OnTreeItemSelected;
        _modTree.ItemActivated += OnOpenSelectedFile;
        body.AddChild(_modTree);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _openFileBtn = StudioTheme.SecondaryButton("Open Scene/File in Godot");
        _openFileBtn.TooltipText = "Open the selected .tscn scene, .tres resource, .gdshader, or .cs script inside Godot.";
        _openFileBtn.Pressed += OnOpenSelectedFile;
        actions.AddChild(_openFileBtn);

        _validateBtn = StudioTheme.SecondaryButton("Validate Manifest");
        _validateBtn.TooltipText = "Check gardenmod.json against schema v1 rules.";
        _validateBtn.Pressed += OnValidatePressed;
        actions.AddChild(_validateBtn);

        _exportBtn = StudioTheme.SecondaryButton("Export Mod (.zip)");
        _exportBtn.TooltipText = "Bundle the active Garden Mod into an installable .zip archive.";
        _exportBtn.Pressed += OnExportPressed;
        actions.AddChild(_exportBtn);

        body.AddChild(actions);

        UpdateTemplateDescription();
        RefreshDiscoveredMods();
    }

    public void RefreshDiscoveredMods()
    {
        _modTree.Clear();
        var root = _modTree.CreateItem();

        string modsRoot = GetModsRootPath();
        if (!Directory.Exists(modsRoot))
        {
            SetStatus($"Ready ({modsRoot} not created yet)", StudioTheme.TextMeta);
            UpdateActionButtons();
            return;
        }

        IReadOnlyList<GardenModSummary> mods;
        try
        {
            mods = GardenModProjectModel.DiscoverMods(modsRoot);
        }
        catch (Exception ex)
        {
            SetStatus($"Scan failed: {ex.Message}", StudioTheme.StatusError);
            UpdateActionButtons();
            return;
        }

        foreach (var summary in mods)
        {
            var modItem = _modTree.CreateItem(root);
            string displayName = string.IsNullOrWhiteSpace(summary.Name) ? summary.ModId : summary.Name;
            modItem.SetText(0, displayName);
            modItem.SetText(1, summary.IsValid ? $"v{summary.Version} · {summary.FileCount} files" : "INVALID");
            modItem.SetCustomColor(1, summary.IsValid ? StudioTheme.StatusOk : StudioTheme.StatusError);
            modItem.SetIcon(0, StudioTheme.EditorIcon("Folder"));
            modItem.SetMetadata(0, Variant.CreateFrom(summary.RootDirectory));
            modItem.SetMetadata(1, Variant.CreateFrom("mod"));

            bool isActive = _activeProject != null &&
                            string.Equals(_activeProject.RootDirectory, summary.RootDirectory, StringComparison.OrdinalIgnoreCase);
            modItem.Collapsed = !isActive;

            try
            {
                var files = GardenModProjectModel.ScanFiles(summary.RootDirectory);
                foreach (var file in files)
                {
                    var fileItem = _modTree.CreateItem(modItem);
                    fileItem.SetText(0, file.RelativePath);
                    fileItem.SetText(1, file.Kind.ToString());
                    fileItem.SetIcon(0, IconForAssetKind(file.Kind));
                    fileItem.SetMetadata(0, Variant.CreateFrom(file.FullPath));
                    fileItem.SetMetadata(1, Variant.CreateFrom("file"));
                }
            }
            catch
            {
                // Ignore transient file read errors while rendering tree.
            }
        }

        if (mods.Count == 0)
            SetStatus("0 mods found — create one above!", StudioTheme.TextMeta);
        else if (_activeProject == null)
            SetStatus($"{mods.Count} mod(s) discovered", StudioTheme.StatusOk);

        UpdateActionButtons();
    }

    private void OnCreateModPressed()
    {
        string rawName = _nameEdit.Text.Trim();
        string rawId = _idEdit.Text.Trim();
        string author = string.IsNullOrWhiteSpace(_authorEdit.Text) ? "Modder" : _authorEdit.Text.Trim();
        string parentDir = GetModsRootPath();

        if (string.IsNullOrWhiteSpace(rawName))
        {
            SetStatus("Enter a Mod Name first.", StudioTheme.StatusError);
            return;
        }

        if (string.IsNullOrWhiteSpace(rawId))
            rawId = SlugifyModId(rawName);

        if (!GardenModManifestDto.IsValidModId(rawId))
        {
            SetStatus("Mod ID may only use letters, digits, dots, underscores, and hyphens.", StudioTheme.StatusError);
            return;
        }

        int selectedIdx = Math.Clamp(_templateOption.Selected, 0, _templates.Count - 1);
        var template = _templates[selectedIdx];

        try
        {
            Directory.CreateDirectory(parentDir);
            var project = GardenModProjectModel.CreateFromTemplate(parentDir, rawId, rawName, author, template);
            _activeProject = project;
            _selectedFilePath = project.ManifestPath;
            RefreshDiscoveredMods();
            SetStatus($"Created '{rawId}' ({template.DisplayName()})", StudioTheme.StatusOk);
            ActiveModChanged?.Invoke(project.RootDirectory);
        }
        catch (Exception ex)
        {
            SetStatus($"Create failed: {ex.Message}", StudioTheme.StatusError);
        }
    }

    private void OnTreeItemSelected()
    {
        var item = _modTree.GetSelected();
        if (item == null) return;

        string path = item.GetMetadata(0).AsString();
        string kind = item.GetMetadata(1).AsString();

        if (kind == "mod")
        {
            TryActivateMod(path);
            _selectedFilePath = string.Empty;
        }
        else if (kind == "file")
        {
            _selectedFilePath = path;
            var parent = item.GetParent();
            if (parent != null && parent.GetMetadata(1).AsString() == "mod")
                TryActivateMod(parent.GetMetadata(0).AsString());
        }

        UpdateActionButtons();
    }

    private void TryActivateMod(string modRootDir)
    {
        if (string.IsNullOrWhiteSpace(modRootDir)) return;
        if (_activeProject != null &&
            string.Equals(_activeProject.RootDirectory, modRootDir, StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            _activeProject = GardenModProjectModel.LoadFromDirectory(modRootDir);
            var errors = _activeProject.Manifest.Validate();
            if (errors.Count == 0)
                SetStatus($"Active: {_activeProject.Manifest.Id} v{_activeProject.Manifest.Version}", StudioTheme.StatusOk);
            else
                SetStatus($"{_activeProject.Manifest.Id}: {errors.Count} issue(s)", StudioTheme.StatusError);
            ActiveModChanged?.Invoke(_activeProject.RootDirectory);
        }
        catch (Exception ex)
        {
            SetStatus($"Load failed: {ex.Message}", StudioTheme.StatusError);
        }
    }

    private void OnOpenSelectedFile()
    {
        if (string.IsNullOrWhiteSpace(_selectedFilePath) || !File.Exists(_selectedFilePath))
        {
            SetStatus("Select a file in the mod tree to open.", StudioTheme.StatusWarning);
            return;
        }

        string ext = Path.GetExtension(_selectedFilePath).ToLowerInvariant();
        string resPath = ProjectSettings.LocalizePath(_selectedFilePath);
        bool insideProject = resPath.StartsWith("res://", StringComparison.OrdinalIgnoreCase);

        try
        {
            if (insideProject && (ext == ".tscn" || ext == ".scn"))
            {
                EditorInterface.Singleton.OpenSceneFromPath(resPath);
                SetStatus($"Opened scene: {Path.GetFileName(_selectedFilePath)}", StudioTheme.StatusOk);
                return;
            }

            if (insideProject && (ext == ".tres" || ext == ".res" || ext == ".gdshader"))
            {
                var res = ResourceLoader.Load(resPath);
                if (res != null)
                {
                    EditorInterface.Singleton.EditResource(res);
                    SetStatus($"Opened resource: {Path.GetFileName(_selectedFilePath)}", StudioTheme.StatusOk);
                    return;
                }
            }

            if (insideProject && ext == ".cs")
            {
                var script = ResourceLoader.Load<Script>(resPath);
                if (script != null)
                {
                    EditorInterface.Singleton.EditScript(script);
                    SetStatus($"Opened script: {Path.GetFileName(_selectedFilePath)}", StudioTheme.StatusOk);
                    return;
                }
            }

            OS.ShellOpen(_selectedFilePath);
            SetStatus($"Opened externally: {Path.GetFileName(_selectedFilePath)}", StudioTheme.StatusInfo);
        }
        catch (Exception ex)
        {
            SetStatus($"Open failed: {ex.Message}", StudioTheme.StatusError);
        }
    }

    private void OnValidatePressed()
    {
        if (_activeProject == null)
        {
            SetStatus("Select a Garden Mod first.", StudioTheme.StatusWarning);
            return;
        }

        try
        {
            _activeProject = GardenModProjectModel.LoadFromDirectory(_activeProject.RootDirectory);
            var errors = _activeProject.Manifest.Validate();
            if (errors.Count == 0)
                SetStatus($"Valid manifest ({_activeProject.Manifest.Id} v{_activeProject.Manifest.Version})", StudioTheme.StatusOk);
            else
                SetStatus($"Invalid: {errors[0]}", StudioTheme.StatusError);
        }
        catch (Exception ex)
        {
            SetStatus($"Validation error: {ex.Message}", StudioTheme.StatusError);
        }
    }

    private void OnExportPressed()
    {
        if (_activeProject == null)
        {
            SetStatus("Select a Garden Mod to export.", StudioTheme.StatusWarning);
            return;
        }

        try
        {
            _activeProject.RefreshFiles();
            string exportDir = Path.Combine(GetModsRootPath(), "_exports");
            var plan = GodotLiveModBridgeModel.BuildExportPlan(_activeProject, exportDir);
            if (!plan.IsReady)
            {
                string firstErr = plan.Findings.FirstOrDefault(f => f.Severity == NativeModExportFindingSeverity.Error)?.Message
                                  ?? "Manifest validation failed.";
                SetStatus($"Export blocked: {firstErr}", StudioTheme.StatusError);
                return;
            }

            GodotLiveModBridgeModel.ExportToZip(plan);
            SetStatus($"Exported {Path.GetFileName(plan.OutputZipPath)} ({plan.IncludedFiles.Count} files)", StudioTheme.StatusOk);
        }
        catch (Exception ex)
        {
            SetStatus($"Export failed: {ex.Message}", StudioTheme.StatusError);
        }
    }

    private void OnModNameChanged(string newName)
    {
        if (_idManuallyEdited) return;
        _idEdit.Text = SlugifyModId(newName);
    }

    private void UpdateTemplateDescription()
    {
        int idx = Math.Clamp(_templateOption.Selected, 0, _templates.Count - 1);
        _templateDescLabel.Text = _templates[idx].Description();
    }

    private void UpdateActionButtons()
    {
        bool hasMod = _activeProject != null;
        bool hasFile = !string.IsNullOrWhiteSpace(_selectedFilePath) && File.Exists(_selectedFilePath);
        _openFileBtn.Disabled = !hasFile;
        _validateBtn.Disabled = !hasMod;
        _exportBtn.Disabled = !hasMod;
    }

    private void SetStatus(string text, Color color)
    {
        _statusPill.Text = text;
        _statusPill.AddThemeColorOverride("font_color", color);
        _statusPill.AddThemeStyleboxOverride(
            "normal",
            StudioTheme.Padded(color.Darkened(0.75f), color.Darkened(0.35f), 1, 10, 8, 2));
    }

    private string GetModsRootPath()
    {
        string raw = _targetFolderEdit.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return GetDefaultModsDirectory();
        return raw.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
            ? ProjectSettings.GlobalizePath(raw)
            : Path.GetFullPath(raw);
    }

    private static string GetDefaultModsDirectory()
    {
        string projRoot = ProjectSettings.GlobalizePath("res://");
        return Path.GetFullPath(Path.Combine(projRoot, "mods"));
    }

    private static string SlugifyModId(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var sb = new StringBuilder(name.Length);
        bool lastDash = false;
        foreach (char ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (ch is '.' or '_' or '-')
            {
                if (sb.Length > 0 && !lastDash)
                {
                    sb.Append(ch);
                    lastDash = ch == '-';
                }
            }
            else if (sb.Length > 0 && !lastDash)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        return sb.ToString().Trim('-', '.', '_');
    }

    private static HBoxContainer BuildRow(string labelText, Control control)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        row.AddChild(StudioTheme.FieldLabel(labelText, 90));
        control.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(control);
        return row;
    }

    private static Texture2D? IconForAssetKind(NativeModAssetKind kind)
    {
        if (kind == NativeModAssetKind.Scene) return StudioTheme.EditorIcon("PackedScene");
        if (kind == NativeModAssetKind.Material) return StudioTheme.EditorIcon("StandardMaterial3D");
        if (kind == NativeModAssetKind.Shader) return StudioTheme.EditorIcon("Shader");
        if (kind == NativeModAssetKind.CSharpScript) return StudioTheme.EditorIcon("CSharpScript");
        if (kind == NativeModAssetKind.DataPatch) return StudioTheme.EditorIcon("FileList");
        if (kind == NativeModAssetKind.PapyrusScript) return StudioTheme.EditorIcon("Script");
        if (kind == NativeModAssetKind.Plugin) return StudioTheme.EditorIcon("ResourcePreloader");
        return StudioTheme.EditorIcon("File");
    }
}
#endif
