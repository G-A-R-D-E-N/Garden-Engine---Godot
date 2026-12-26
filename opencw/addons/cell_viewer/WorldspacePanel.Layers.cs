#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OpenCommonwealth;

public partial class WorldspacePanel
{
    public static Action<string, string, string, string>? RunMissingLodNifs;
    private CheckBox _hlodCheck = null!, _hlodNoToneCheck = null!, _terrainLodCheck = null!, _waterCheck = null!, _layersOnlyCheck = null!;
    private SpinBox _standInMinSpin = null!;

    private bool BuildsLayers => _hlodCheck.ButtonPressed || _terrainLodCheck.ButtonPressed || _waterCheck.ButtonPressed;

    private PanelContainer LayerCard()
    {
        var card = EditorUx.CardPanel();
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", EditorUx.Px(8));
        card.AddChild(column);
        column.AddChild(EditorUx.SectionTitle("Distant layers"));

        var hlodRow = new HBoxContainer();
        column.AddChild(hlodRow);
        _hlodCheck = Check(hlodRow, "Object HLOD", "--hlod: rebuild the object HLOD store for the whole worldspace (minutes).");
        _hlodNoToneCheck = Check(hlodRow, "No tone matching", "--hlod-no-tone: every tint 1.");
        hlodRow.AddChild(new Label { Text = "  Stand-in radius (m)" });
        _standInMinSpin = new SpinBox
        {
            MinValue = 0, MaxValue = 100, Step = 0.5, Value = EditorWorldspacePipeline.DefaultStandInRadius,
            TooltipText = "--hlod-standin-min: references without LOD from this radius up get stand-ins (0 = none); cells compiled in the same run follow it.",
        };
        hlodRow.AddChild(_standInMinSpin);

        var otherRow = new HBoxContainer();
        column.AddChild(otherRow);
        _terrainLodCheck = Check(otherRow, "Terrain LOD", "--terrain-lod: bake the terrain LOD pages for the whole worldspace.");
        _waterCheck = Check(otherRow, "Water", "--water: build the water layer for the whole worldspace.");
        _layersOnlyCheck = Check(otherRow, "Layers only", "--manifest-only: build the ticked layers without compiling the area's cells.");

        var hint = new Label
        {
            Text = "A ticked layer runs the compile as a headless process whatever the radius. Build the HLOD before compiling " +
                   "cells: cells compiled in the same run use the previous store. Convert the LOD NIFs the last HLOD build " +
                   "could not find, then rebuild the HLOD.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(560), 0),
        };
        hint.AddThemeColorOverride("font_color", EditorUx.TextMuted);
        hint.AddThemeFontSizeOverride("font_size", EditorUx.Px(11));
        column.AddChild(hint);

        var buttonRow = new HBoxContainer();
        column.AddChild(buttonRow);
        buttonRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var convert = EditorUx.SecondaryButton("Convert missing LOD NIFs");
        convert.CustomMinimumSize = new Vector2(EditorUx.Px(200), EditorUx.Px(28));
        convert.Pressed += OnConvertMissingLodPressed;
        buttonRow.AddChild(convert);

        _hlodCheck.Toggled += _ => UpdateLayerState();
        UpdateLayerState();
        return card;
    }

    private static CheckBox Check(HBoxContainer row, string text, string tooltip)
    {
        var check = new CheckBox { Text = text, TooltipText = tooltip };
        row.AddChild(check);
        return check;
    }

    private void UpdateLayerState()
    {
        _hlodNoToneCheck.Disabled = !_hlodCheck.ButtonPressed;
        _standInMinSpin.Editable = _hlodCheck.ButtonPressed;
    }

    private void AddEnvironmentArgs(List<string> args)
    {
        if (!string.IsNullOrWhiteSpace(_mo2Field.Text)) { args.Add("--mo2"); args.Add(_mo2Field.Text); }
        if (!string.IsNullOrWhiteSpace(_profileField.Text)) { args.Add("--profile"); args.Add(_profileField.Text); }
        if (!string.IsNullOrWhiteSpace(_dataFolderField.Text)) { args.Add("--data-folder"); args.Add(_dataFolderField.Text); }
    }

    private void AddLayerArgs(List<string> args)
    {
        if (_hlodCheck.ButtonPressed)
        {
            args.Add("--hlod");
            if (_hlodNoToneCheck.ButtonPressed) args.Add("--hlod-no-tone");
            if (_standInMinSpin.Value != EditorWorldspacePipeline.DefaultStandInRadius)
                args.Add(string.Create(CultureInfo.InvariantCulture, $"--hlod-standin-min={_standInMinSpin.Value}"));
        }
        if (_terrainLodCheck.ButtonPressed) args.Add("--terrain-lod");
        if (_waterCheck.ButtonPressed) args.Add("--water");
        if (BuildsLayers && _layersOnlyCheck.ButtonPressed) args.Add("--manifest-only");
    }

    private void OnConvertMissingLodPressed()
    {
        var sel = SelectedWorldspace();
        if (_env == null || sel == null) { _statusLabel.Text = "Load an environment and pick a worldspace first."; return; }
        var listRes = EditorWorldspacePipeline.MissingModelsPath(HeadlessWorldspaceDirName(sel.Value.FormKey));
        if (!File.Exists(ProjectSettings.GlobalizePath(listRes)))
        {
            _statusLabel.Text = $"No {EditorWorldspacePipeline.MissingModelsFile} for this worldspace: the last HLOD build found every LOD NIF, or none was built.";
            return;
        }
        if (RunMissingLodNifs == null)
        {
            _statusLabel.Text = "Enable the Asset Converter Runner plugin to convert missing LOD NIFs.";
            return;
        }
        RunMissingLodNifs(_mo2Field.Text, _profileField.Text, _dataFolderField.Text, ProjectSettings.GlobalizePath(listRes));
        _statusLabel.Text = "Converting the missing LOD NIFs; rebuild the HLOD when it finishes.";
    }
}
#endif
