#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth;

[Tool]
public partial class CellAutoCompile : Node
{
    private static string OutDirRes => EditorAssetCache.Resolve("cells");

    private enum Phase { Idle, Paint, Environment, Compiling, Finishing }

    private Window _window = null!;
    private Label _headline = null!;
    private Label _detail = null!;
    private ProgressBar _bar = null!;
    private Button _cancel = null!;

    private readonly List<EditorCellPipeline.StaleCell> _stale = new();
    private readonly List<string> _recompiled = new();
    private Phase _phase = Phase.Idle;
    private int _index;
    private RadicleEnvironment? _env;
    private System.Threading.Tasks.Task<(RadicleEnvironment env, List<string> plugins)>? _envLoad;
    private EditorCellPipeline.CompileSession? _compiler;
    private Stopwatch _clock = new();

    public event Action? Finished;

    public override void _Ready()
    {
        SetProcess(false);
        BuildWindow();
        GetTree().CreateTimer(1.5).Timeout += Begin;
    }

    private void BuildWindow()
    {
        _window = new Window
        {
            Title = "OpenCommonwealth",
            Visible = false,
            Unresizable = true,
            AlwaysOnTop = true,
            Size = new Vector2I(EditorUx.Px(520), EditorUx.Px(190)),
        };
        _window.CloseRequested += OnCancel;
        AddChild(_window);

        var panel = new PanelContainer { AnchorRight = 1, AnchorBottom = 1 };
        panel.AddThemeStyleboxOverride("panel", EditorUx.Padded(EditorUx.Base, EditorUx.Border, 1, 4, 18));
        _window.AddChild(panel);

        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", EditorUx.Px(10));
        panel.AddChild(column);

        _headline = new Label { Text = "Please stand by - rebuilding cells" };
        _headline.AddThemeColorOverride("font_color", EditorUx.TextTitle);
        _headline.AddThemeFontOverride("font", EditorUx.BoldFont());
        _headline.AddThemeFontSizeOverride("font_size", EditorUx.Px(15));
        column.AddChild(_headline);

        _detail = new Label
        {
            Text = "",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(460), 0),
        };
        _detail.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        _detail.AddThemeFontSizeOverride("font_size", EditorUx.Px(12));
        column.AddChild(_detail);

        _bar = new ProgressBar { CustomMinimumSize = new Vector2(0, EditorUx.Px(18)), ShowPercentage = false };
        _bar.AddThemeStyleboxOverride("background", EditorUx.Fill(EditorUx.CardPressed, EditorUx.Border, 1, 3));
        _bar.AddThemeStyleboxOverride("fill", EditorUx.Fill(EditorUx.Accent, EditorUx.Accent, 0, 3));
        column.AddChild(_bar);

        var buttonRow = new HBoxContainer();
        buttonRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        _cancel = EditorUx.SecondaryButton("Skip for now");
        _cancel.Pressed += OnCancel;
        buttonRow.AddChild(_cancel);
        column.AddChild(buttonRow);
    }

    private void Begin()
    {
        CellViewerSettings.Load();
        if (!CellViewerSettings.AutoCompileOnStartup) return;

        var dirAbs = ProjectSettings.GlobalizePath(OutDirRes);
        if (!Directory.Exists(dirAbs)) return;

        _stale.AddRange(EditorCellPipeline.FindStaleCells(dirAbs, message => GD.PrintErr(message)));
        if (_stale.Count == 0) return;

        _bar.MaxValue = _stale.Count + 1;
        _bar.Value = 0;
        _detail.Text = $"{_stale.Count} compiled cell(s) were built by an older version and are being rebuilt.";
        _window.PopupCentered();
        _phase = Phase.Paint;
        _clock.Restart();
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        switch (_phase)
        {
            case Phase.Paint:
                _phase = Phase.Environment;
                return;

            case Phase.Environment:
                _detail.Text = "Loading Fallout 4 data...";
                _phase = Phase.Compiling;
                return;

            case Phase.Compiling:
                StepCompile();
                return;

            case Phase.Finishing:
                Finish();
                return;
        }
    }

    private bool EnsureEnvironment()
    {
        if (_env != null) return true;
        try
        {
            _envLoad ??= CellEnvironment.LoadFromSettingsAsync();
            if (!_envLoad.IsCompleted) return false;
            var outDirAbs = ProjectSettings.GlobalizePath(OutDirRes);
            Directory.CreateDirectory(outDirAbs);
            _env = _envLoad.GetAwaiter().GetResult().env;
            _compiler = new EditorCellPipeline.CompileSession(_env, OutDirRes, outDirAbs, OpenCommonwealth.Visibility.RoomLeakBaker.TryStamp);
            _bar.Value = 1;
            return true;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[AutoCompile] {ex}");
            _headline.Text = "Could not rebuild cells";
            _detail.Text = $"{ex.Message}\n\nOpen the Cell Viewer, load an environment, and compile from there.";
            _bar.Visible = false;
            _cancel.Text = "Close";
            _phase = Phase.Idle;
            SetProcess(false);
            return false;
        }
    }

    private void StepCompile()
    {
        if (!EnsureEnvironment()) return;
        if (_index >= _stale.Count) { _phase = Phase.Finishing; return; }
        if (!EditorRecordSession.IsCurrent(_env))
        {
            GD.PrintErr("[AutoCompile] another environment load replaced this one; leaving the remaining cells as they are.");
            _index = _stale.Count;
            _phase = Phase.Finishing;
            return;
        }

        var cell = _stale[_index++];
        var name = Path.GetFileNameWithoutExtension(cell.Path);
        _detail.Text = $"Rebuilding {name}  ({_index} of {_stale.Count})";
        _bar.Value = _index + 1;

        try
        {
            var outDirAbs = ProjectSettings.GlobalizePath(OutDirRes);
            var saved = _compiler!.Compile(cell.FormKey, OutDirRes, outDirAbs, _ => { });
            if (saved != null) _recompiled.Add(saved);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[AutoCompile] {name}: {ex.Message}");
        }
    }

    private void Finish()
    {
        SetProcess(false);
        _phase = Phase.Idle;
        _window.Hide();

        var fs = EditorInterface.Singleton.GetResourceFilesystem();
        fs.Scan();

        var rebuilt = _recompiled
            .Select(EditorAssetCache.Localize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var open in EditorInterface.Singleton.GetOpenScenes())
            if (rebuilt.Contains(open))
                EditorInterface.Singleton.ReloadSceneFromPath(open);

        GD.Print($"[AutoCompile] rebuilt {_recompiled.Count} of {_stale.Count} stale cell(s) in {_clock.Elapsed.TotalSeconds:0.0}s.");
        Finished?.Invoke();
    }

    private void OnCancel()
    {
        if (_phase == Phase.Idle) { _window.Hide(); return; }
        _detail.Text = "Stopping after the current cell...";
        _index = _stale.Count;
        _phase = Phase.Finishing;
    }
}
#endif
