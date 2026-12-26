#if TOOLS
using System;
using System.IO;
using Godot;
using OpenCommonwealth.Editor.VanillaBackport;
using Tree = Godot.Tree;

namespace OpenCommonwealth.Studio.VanillaBackport;

/// <summary>
/// Beginner-friendly dock for preflighting and exporting Garden Studio mods and plugins
/// into ready-to-install vanilla Fallout 4 packages (.esp/.esl, .bgsm specs, scripts, and MO2/Vortex .zip).
/// </summary>
[Tool]
public partial class VanillaBackportDock : VBoxContainer
{
    public const string PanelId = "garden_studio.vanilla_backport";

    private readonly LineEdit _modNameEdit;
    private readonly LineEdit _pluginPathEdit;
    private readonly LineEdit _modDirEdit;
    private readonly LineEdit _outputDirEdit;
    private readonly OptionButton _targetOption;
    private readonly OptionButton _packageStyleOption;
    private readonly CheckBox _convertTresCheck;
    private readonly CheckBox _generateSeqCheck;
    private readonly CheckBox _flagGardenOnlyCheck;

    private readonly Button _preflightBtn;
    private readonly Tree _preflightTree;
    private readonly Tree _previewTree;
    private readonly Button _exportBtn;
    private readonly Label _statusPill;

    private VanillaBackportPlan? _currentPlan;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "Vanilla FO4 Backport",
        IconName = "assets",
        FallbackEditorIcon = "Save",
        Category = StudioCategory.Diagnostics,
        DefaultSlot = EditorDock.DockSlot.RightUl,
        Workspaces =
        [
            StudioWorkspaceId.GardenMods,
            StudioWorkspaceId.AssetsAndPackaging,
        ],
        Order = 22,
        Factory = () => new VanillaBackportDock(),
    };

    public VanillaBackportDock()
    {
        Name = "VanillaBackportDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        // Friendly top banner
        AddChild(StudioTheme.HelperBanner(
            "Export to Vanilla Fallout 4",
            "Turn your Garden Studio work into a ready-to-install vanilla Fallout 4 mod (.esp/.esl, .bgsm material specs, scripts, and MO2/Vortex .zip).",
            StudioTheme.CatDiagnostics));

        // Zero-scroll 2-column horizontal layout:
        // Left column = 1. Source & Target + 4. Export
        // Right column = 2. Compatibility Preflight + 3. Material & Socket Preview
        var columns = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        columns.AddThemeConstantOverride("separation", StudioTheme.Px(12));
        AddChild(columns);

        var leftCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 0.92f,
        };
        leftCol.AddThemeConstantOverride("separation", StudioTheme.Px(10));
        columns.AddChild(leftCol);

        var rightCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.15f,
        };
        rightCol.AddThemeConstantOverride("separation", StudioTheme.Px(10));
        columns.AddChild(rightCol);

        // 1. Source & Target
        var sourceCard = StudioTheme.CardPanel(10);
        sourceCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var sourceBox = new VBoxContainer();
        sourceBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        sourceCard.AddChild(sourceBox);
        sourceBox.AddChild(StudioTheme.SectionTitle("1. Source & Target", StudioCategory.Diagnostics));

        _modNameEdit = StudioTheme.Field("e.g. MyVanillaBackport");
        sourceBox.AddChild(BuildRow("Mod Name", _modNameEdit));

        _pluginPathEdit = StudioTheme.Field("Optional path to .esp / .esl");
        sourceBox.AddChild(BuildRow("Active Plugin", _pluginPathEdit));

        _modDirEdit = StudioTheme.Field("Optional path to Garden Mod folder");
        sourceBox.AddChild(BuildRow("Active Mod Folder", _modDirEdit));

        string defaultOutput = GetDefaultOutputDirectory();
        _outputDirEdit = StudioTheme.Field(defaultOutput);
        _outputDirEdit.Text = defaultOutput;
        sourceBox.AddChild(BuildRow("Output Folder", _outputDirEdit));

        _targetOption = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(26)),
        };
        _targetOption.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _targetOption.AddItem("Fallout 4 Next-Gen (1.10.984)", 0);
        _targetOption.AddItem("Fallout 4 OG (1.10.163)", 1);
        _targetOption.Selected = 0;
        sourceBox.AddChild(BuildRow("Vanilla Target", _targetOption));

        _packageStyleOption = new OptionButton
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, StudioTheme.Px(26)),
        };
        _packageStyleOption.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        _packageStyleOption.AddItem("Loose Data/ (MO2 & Vortex)", 0);
        _packageStyleOption.AddItem("BA2 Archive Split Plan", 1);
        _packageStyleOption.Selected = 0;
        sourceBox.AddChild(BuildRow("Package Style", _packageStyleOption));

        _convertTresCheck = new CheckBox
        {
            Text = "Convert OpenPBR .tres -> .bgsm",
            ButtonPressed = true,
        };
        _convertTresCheck.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        sourceBox.AddChild(_convertTresCheck);

        _generateSeqCheck = new CheckBox
        {
            Text = "Include .seq & Script Checklist",
            ButtonPressed = true,
        };
        _generateSeqCheck.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        sourceBox.AddChild(_generateSeqCheck);

        _flagGardenOnlyCheck = new CheckBox
        {
            Text = "Flag Garden-Only Features",
            ButtonPressed = true,
        };
        _flagGardenOnlyCheck.AddThemeFontSizeOverride("font_size", StudioTheme.Px(11));
        sourceBox.AddChild(_flagGardenOnlyCheck);

        leftCol.AddChild(sourceCard);

        // 4. Export (kept right below Source & Target so it's always visible without scrolling!)
        var exportCard = StudioTheme.CardPanel(10);
        exportCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var exportBox = new VBoxContainer();
        exportBox.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        exportCard.AddChild(exportBox);
        exportBox.AddChild(StudioTheme.SectionTitle("4. Export Package", StudioCategory.Diagnostics));

        _exportBtn = StudioTheme.PrimaryButton("Export Vanilla Fallout 4 Mod (.zip)", StudioTheme.StatusOk, 240);
        _exportBtn.CustomMinimumSize = new Vector2(0, StudioTheme.Px(38));
        _exportBtn.TooltipText = "Build and export a clean MO2/Vortex-ready .zip package for vanilla Fallout 4.";
        _exportBtn.Pressed += OnExportPressed;
        exportBox.AddChild(_exportBtn);

        _statusPill = StudioTheme.StatusPill("Ready — run preflight check", StudioTheme.TextMeta);
        _statusPill.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        exportBox.AddChild(_statusPill);

        leftCol.AddChild(exportCard);

        // 2. Compatibility Preflight
        var preflightCard = StudioTheme.CardPanel(10);
        preflightCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        preflightCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        var preflightBox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        preflightBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        preflightCard.AddChild(preflightBox);

        var preflightHeader = new HBoxContainer();
        preflightHeader.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        preflightHeader.AddChild(StudioTheme.SectionTitle("2. Compatibility Preflight", StudioCategory.Diagnostics));
        preflightHeader.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _preflightBtn = StudioTheme.SecondaryButton("Run Preflight Check", 140);
        _preflightBtn.Pressed += RunPreflight;
        preflightHeader.AddChild(_preflightBtn);
        preflightBox.AddChild(preflightHeader);

        _preflightTree = new Tree
        {
            Columns = 4,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _preflightTree.SetColumnTitle(0, "Status");
        _preflightTree.SetColumnTitle(1, "Area");
        _preflightTree.SetColumnTitle(2, "Check");
        _preflightTree.SetColumnTitle(3, "Fix Hint");
        _preflightTree.SetColumnExpand(0, false);
        _preflightTree.SetColumnCustomMinimumWidth(0, StudioTheme.Px(68));
        _preflightTree.SetColumnExpand(1, false);
        _preflightTree.SetColumnCustomMinimumWidth(1, StudioTheme.Px(84));
        _preflightTree.SetColumnExpand(2, true);
        _preflightTree.SetColumnExpandRatio(2, 2);
        _preflightTree.SetColumnExpand(3, true);
        _preflightTree.SetColumnExpandRatio(3, 2);
        StudioTheme.StyleGrid(_preflightTree);
        preflightBox.AddChild(_preflightTree);

        rightCol.AddChild(preflightCard);

        // 3. Material & Socket Preview
        var previewCard = StudioTheme.CardPanel(10);
        previewCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        previewCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        var previewBox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        previewBox.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        previewCard.AddChild(previewBox);
        previewBox.AddChild(StudioTheme.SectionTitle("3. Material & Socket Preview", StudioCategory.Diagnostics));

        _previewTree = new Tree
        {
            Columns = 3,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _previewTree.SetColumnTitle(0, "Type");
        _previewTree.SetColumnTitle(1, "Garden Source");
        _previewTree.SetColumnTitle(2, "Vanilla FO4 Target / Notes");
        _previewTree.SetColumnExpand(0, false);
        _previewTree.SetColumnCustomMinimumWidth(0, StudioTheme.Px(78));
        _previewTree.SetColumnExpand(1, true);
        _previewTree.SetColumnExpandRatio(1, 1);
        _previewTree.SetColumnExpand(2, true);
        _previewTree.SetColumnExpandRatio(2, 2);
        StudioTheme.StyleGrid(_previewTree);
        previewBox.AddChild(_previewTree);

        rightCol.AddChild(previewCard);

        // Seed socket preview immediately so users see the Garden -> NIF mapping right away.
        PopulatePreviewTree(null);
    }

    public void SetContext(string? activePluginPath, string? activeModDir)
    {
        string nextPlugin = activePluginPath?.Trim() ?? string.Empty;
        string nextModDir = activeModDir?.Trim() ?? string.Empty;

        _pluginPathEdit.Text = nextPlugin;
        _modDirEdit.Text = nextModDir;

        bool hasAny = false;
        if (!string.IsNullOrWhiteSpace(nextPlugin))
        {
            hasAny = true;
            if (string.IsNullOrWhiteSpace(_modNameEdit.Text))
            {
                _modNameEdit.Text = Path.GetFileNameWithoutExtension(nextPlugin);
            }
        }

        if (!string.IsNullOrWhiteSpace(nextModDir))
        {
            hasAny = true;
            if (string.IsNullOrWhiteSpace(_modNameEdit.Text))
            {
                string trimmed = nextModDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string dirName = Path.GetFileName(trimmed);
                if (!string.IsNullOrWhiteSpace(dirName))
                {
                    _modNameEdit.Text = dirName;
                }
            }
        }

        if (hasAny)
        {
            RunPreflight();
        }
        else
        {
            _currentPlan = null;
            _preflightTree.Clear();
            PopulatePreviewTree(null);
            SetStatus("Ready — select a plugin or mod folder and run preflight", StudioTheme.TextMeta);
        }
    }

    private void RunPreflight()
    {
        try
        {
            var settings = ReadSettings();
            var plan = VanillaBackportModel.BuildPlan(settings);
            _currentPlan = plan;

            PopulatePreflightTree(plan);
            PopulatePreviewTree(plan);

            if (plan.BlockerCount > 0)
            {
                SetStatus(
                    $"{plan.BlockerCount} blocker(s), {plan.WarningCount} warning(s) — fix blockers before exporting",
                    StudioTheme.StatusError);
            }
            else if (plan.WarningCount > 0)
            {
                SetStatus(
                    $"Ready with {plan.WarningCount} warning(s) -> {plan.OutputZipPath}",
                    StudioTheme.StatusWarning);
            }
            else
            {
                SetStatus(
                    $"All checks passed — ready to export -> {plan.OutputZipPath}",
                    StudioTheme.StatusOk);
            }
        }
        catch (Exception ex)
        {
            _currentPlan = null;
            SetStatus($"Preflight failed: {ex.Message}", StudioTheme.StatusError);
        }
    }

    private void OnExportPressed()
    {
        try
        {
            var plan = VanillaBackportModel.BuildPlan(ReadSettings());
            _currentPlan = plan;
            PopulatePreflightTree(plan);
            PopulatePreviewTree(plan);

            if (!plan.IsReady || plan.BlockerCount > 0)
            {
                SetStatus(
                    $"Export blocked: {plan.BlockerCount} blocker(s) found — check step 2",
                    StudioTheme.StatusError);
                return;
            }

            var result = VanillaBackportModel.ExecuteBackport(plan);
            if (result.Ok)
            {
                string dest = string.IsNullOrWhiteSpace(result.OutputZipPath)
                    ? plan.OutputZipPath
                    : result.OutputZipPath;
                SetStatus(
                    $"Exported {result.ExportedFileCount} file(s) -> {dest}",
                    StudioTheme.StatusOk);
            }
            else
            {
                SetStatus($"Export failed: {result.Message}", StudioTheme.StatusError);
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Export error: {ex.Message}", StudioTheme.StatusError);
        }
    }

    private VanillaBackportSettings ReadSettings()
    {
        string modName = string.IsNullOrWhiteSpace(_modNameEdit.Text)
            ? "GardenBackport"
            : _modNameEdit.Text.Trim();
        string? pluginPath = string.IsNullOrWhiteSpace(_pluginPathEdit.Text)
            ? null
            : _pluginPathEdit.Text.Trim();
        string? modDir = string.IsNullOrWhiteSpace(_modDirEdit.Text)
            ? null
            : _modDirEdit.Text.Trim();
        string outputDir = string.IsNullOrWhiteSpace(_outputDirEdit.Text)
            ? GetDefaultOutputDirectory()
            : _outputDirEdit.Text.Trim();

        VanillaGameTarget target = _targetOption.Selected == 1
            ? VanillaGameTarget.Fallout4Og110163
            : VanillaGameTarget.Fallout4NextGen110984;

        VanillaPackageStyle packageStyle = _packageStyleOption.Selected == 1
            ? VanillaPackageStyle.Ba2ArchiveSplit
            : VanillaPackageStyle.LooseDataFolder;

        return new VanillaBackportSettings(
            ModName: modName,
            ActivePluginPath: pluginPath,
            ModRootDirectory: modDir,
            OutputDirectory: outputDir,
            Target: target,
            PackageStyle: packageStyle,
            ConvertTresToBgsm: _convertTresCheck.ButtonPressed,
            GenerateSeq: _generateSeqCheck.ButtonPressed,
            FlagGardenOnlyFeatures: _flagGardenOnlyCheck.ButtonPressed);
    }

    private void PopulatePreflightTree(VanillaBackportPlan plan)
    {
        _preflightTree.Clear();
        var root = _preflightTree.CreateItem();

        foreach (var check in plan.Checks)
        {
            var item = _preflightTree.CreateItem(root);
            string badge = "PASS";
            Color color = StudioTheme.StatusOk;

            if (check.Severity == BackportCheckSeverity.Blocker)
            {
                badge = "BLOCKER";
                color = StudioTheme.StatusError;
            }
            else if (check.Severity == BackportCheckSeverity.Warning)
            {
                badge = "WARN";
                color = StudioTheme.StatusWarning;
            }

            item.SetText(0, badge);
            item.SetCustomColor(0, color);
            item.SetText(1, check.Category);
            item.SetText(2, string.IsNullOrWhiteSpace(check.Message) ? check.Title : $"{check.Title}: {check.Message}");
            item.SetText(3, check.FixHint);
            item.SetTooltipText(2, $"{check.Title}\n{check.Message}");
            item.SetTooltipText(3, check.FixHint);
        }
    }

    private void PopulatePreviewTree(VanillaBackportPlan? plan)
    {
        _previewTree.Clear();
        var root = _previewTree.CreateItem();

        if (plan != null && plan.ConvertedMaterials.Count > 0)
        {
            foreach (var mat in plan.ConvertedMaterials)
            {
                var item = _previewTree.CreateItem(root);
                item.SetText(0, "BGSM");
                item.SetCustomColor(0, StudioTheme.CatAssets);
                item.SetText(1, mat.MaterialName);
                string summary = $"smooth={mat.Smoothness:0.00} spec={mat.SpecularMult:0.00} -> {mat.DiffuseTexture}";
                if (mat.Warnings.Count > 0)
                {
                    summary = $"{summary} ({mat.Warnings.Count} warn)";
                    item.SetCustomColor(2, StudioTheme.StatusWarning);
                }
                item.SetText(2, summary);
                item.SetTooltipText(2, string.Join("\n", mat.Warnings));
            }
        }
        else
        {
            var emptyMat = _previewTree.CreateItem(root);
            emptyMat.SetText(0, "BGSM");
            emptyMat.SetCustomColor(0, StudioTheme.TextMuted);
            emptyMat.SetText(1, "No .tres materials staged yet");
            emptyMat.SetText(2, "Select a mod folder and run preflight to preview OpenPBR -> BGSM conversion");
        }

        foreach (var mapping in VanillaSocketMapper.AllMappings())
        {
            var item = _previewTree.CreateItem(root);
            item.SetText(0, "SOCKET");
            item.SetCustomColor(0, StudioTheme.CatWorld);
            item.SetText(1, mapping.GardenSocket);
            item.SetText(2, $"{mapping.VanillaNifNode} ({mapping.Category}) — {mapping.Notes}");
            item.SetTooltipText(2, mapping.Notes);
        }
    }

    private void SetStatus(string text, Color accent)
    {
        _statusPill.Text = text;
        _statusPill.AddThemeColorOverride("font_color", accent);
        _statusPill.AddThemeStyleboxOverride(
            "normal",
            StudioTheme.Padded(accent.Darkened(0.72f), accent.Darkened(0.35f), 1, 10, 8, 2));
    }

    private static HBoxContainer BuildRow(string labelText, Control control)
    {
        var row = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        row.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        row.AddChild(StudioTheme.FieldLabel(labelText, 118));
        row.AddChild(control);
        return row;
    }

    private static string GetDefaultOutputDirectory()
    {
        string docs = System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
        {
            return "Backports";
        }
        return Path.Combine(docs, "GardenStudio", "VanillaBackports");
    }
}
#endif