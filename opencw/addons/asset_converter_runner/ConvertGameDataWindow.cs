#if TOOLS
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Addons.HkxImporter;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth;

[Tool]
public partial class ConvertGameDataWindow : AcceptDialog
{
    private TabContainer _tabs = null!;
    private HkxImportPanel _hkx = null!;
    private OptionButton _sourceMode = null!;
    private Control _fo4Rows = null!, _mo2Rows = null!, _advancedBody = null!;
    private Button _advancedToggle = null!;
    private LineEdit _mo2 = null!, _profile = null!, _data = null!, _out = null!, _cellIds = null!, _worldspace = null!, _ba2 = null!, _ba2Filter = null!;
    private SpinBox _threads = null!, _ceiling = null!, _limit = null!, _centerX = null!, _centerY = null!, _radius = null!;
    private CheckBox _skipComplete = null!, _enforceDeps = null!, _force = null!;
    private readonly Dictionary<ConvertStage, (CheckBox Box, Label State)> _rows = new();
    private Button _everything = null!, _selected = null!, _cancel = null!;
    private ProgressBar _bar = null!;
    private Label _status = null!;
    private RichTextLabel _log = null!;
    private double _tickAccum;

    private CancellationTokenSource? _cts;
    private volatile ConvertRunner? _runner;
    private volatile ConvertProgress? _latest;
    private volatile ConvertResult? _result;
    private volatile string? _failures;
    private volatile IReadOnlyDictionary<ConvertStage, StageState>? _states;
    private readonly ConcurrentQueue<string> _logLines = new();
    private IReadOnlyList<string>? _nifListOverride;
    private Action? _onFinished;
    private readonly EventHandler _killOnExit;

    public ConvertGameDataWindow() => _killOnExit = (_, _) => _runner?.KillNow();

    public override void _Ready()
    {
        Title = "Convert & Compile Game Data";
        OkButtonText = "Close";
        Size = new Vector2I(940, 760);

        var margin = new MarginContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        foreach (var side in new[] { "margin_left", "margin_top", "margin_right", "margin_bottom" })
            margin.AddThemeConstantOverride(side, EditorUx.Px(10));
        AddChild(margin);

        _tabs = new TabContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        margin.AddChild(_tabs);

        var mainTab = BuildMainTab();
        mainTab.Name = "Convert Game Data";
        _tabs.AddChild(mainTab);

        _hkx = new HkxImportPanel();
        AddChild(_hkx);
        _hkx.AddTabsTo(_tabs);

        AppDomain.CurrentDomain.ProcessExit += _killOnExit;
        RefreshStates();
    }

    public override void _Process(double delta)
    {
        _tickAccum += delta;
        if (_tickAccum < 0.5) return;
        _tickAccum = 0;
        Tick();
    }

    public override void _ExitTree()
    {
        _cts?.Cancel();
        _runner?.KillNow();
        AppDomain.CurrentDomain.ProcessExit -= _killOnExit;
    }

    public void SelectMeshTab() => _tabs.CurrentTab = 0;

    public void SetOnFinished(Action? onFinished) => _onFinished = onFinished;

    public void RunMissingLodNifs(string mo2, string profile, string dataFolder, string nifListAbs)
    {
        if (_cts != null) { _status.Text = "A conversion is already running."; return; }
        bool useMo2 = !string.IsNullOrWhiteSpace(mo2);
        _sourceMode.Selected = useMo2 ? 1 : 0;
        ApplySourceMode(refresh: false);
        _mo2.Text = mo2;
        _profile.Text = profile;
        _data.Text = dataFolder;
        _nifListOverride = [nifListAbs];
        Start([ConvertStage.LodNifs], skipComplete: false);
    }

    private Control BuildMainTab()
    {
        var outer = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        outer.AddThemeConstantOverride("separation", EditorUx.Px(10));

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        outer.AddChild(scroll);

        var content = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", EditorUx.Px(10));
        scroll.AddChild(content);

        content.AddChild(BuildSourceCard());
        content.AddChild(BuildStagesCard());
        content.AddChild(BuildAdvancedCard());

        outer.AddChild(BuildFooterCard());
        return outer;
    }

    private Control BuildSourceCard()
    {
        var card = EditorUx.CardPanel(12);
        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", EditorUx.Px(8));
        card.AddChild(col);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", EditorUx.Px(10));
        col.AddChild(header);
        header.AddChild(EditorUx.SectionTitle("Game Data Source"));
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        _sourceMode = new OptionButton { CustomMinimumSize = new Vector2(EditorUx.Px(220), 0) };
        _sourceMode.AddItem("Fallout 4 Game Data (Default)", 0);
        _sourceMode.AddItem("Mod Organizer 2 (MO2)", 1);
        _sourceMode.Selected = 0;
        _sourceMode.ItemSelected += _ => ApplySourceMode();
        header.AddChild(_sourceMode);

        var fo4Grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        fo4Grid.AddThemeConstantOverride("h_separation", EditorUx.Px(10));
        fo4Grid.AddThemeConstantOverride("v_separation", EditorUx.Px(6));
        _data = AddPathRow(fo4Grid, "Fallout 4 Data folder", DefaultFo4DataFolder());
        _data.PlaceholderText = "Auto-detected game Data folder (leave blank for default)";
        _fo4Rows = fo4Grid;
        col.AddChild(_fo4Rows);

        var mo2Grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        mo2Grid.AddThemeConstantOverride("h_separation", EditorUx.Px(10));
        mo2Grid.AddThemeConstantOverride("v_separation", EditorUx.Px(6));
        _mo2 = AddPathRow(mo2Grid, "MO2 instance path", "");
        _mo2.PlaceholderText = "Folder containing ModOrganizer.ini";
        _profile = AddTextRow(mo2Grid, "MO2 profile", "");
        _profile.PlaceholderText = "Leave blank for active MO2 profile";
        _mo2Rows = mo2Grid;
        col.AddChild(_mo2Rows);

        var outGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        outGrid.AddThemeConstantOverride("h_separation", EditorUx.Px(10));
        _out = AddTextRow(outGrid, "Output cache", AssetCachePaths.Root);
        col.AddChild(outGrid);

        ApplySourceMode(refresh: false);
        return card;
    }

    private void ApplySourceMode(bool refresh = true)
    {
        bool useMo2 = _sourceMode.Selected == 1;
        _fo4Rows.Visible = !useMo2;
        _mo2Rows.Visible = useMo2;
        if (!refresh) return;
        foreach (var row in _rows.Values)
            row.State.Text = "Checking cache...";
        RefreshStates();
    }

    private static string DefaultFo4DataFolder()
    {
        foreach (var raw in new[]
                 {
                     System.Environment.GetEnvironmentVariable("FO4_DATA_DIR"),
                     System.Environment.GetEnvironmentVariable("GE_FO4_DATA"),
                 })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var path = raw.Trim().TrimEnd('/', '\\');
            if (!Directory.Exists(path)) continue;
            if (!string.Equals(Path.GetFileName(path), "Data", StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(Path.Combine(path, "Fallout4.esm"))) continue;
            return path;
        }
        return ToolPaths.Fallout4Root() is { } root ? Path.Combine(root, "Data") : "";
    }

    private Control BuildStagesCard()
    {
        var card = EditorUx.CardPanel(12);
        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", EditorUx.Px(8));
        card.AddChild(col);

        var header = new HBoxContainer();
        col.AddChild(header);
        header.AddChild(EditorUx.SectionTitle("Stages & Cache Coverage"));
        header.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var refresh = EditorUx.SecondaryButton("Refresh cache");
        refresh.CustomMinimumSize = new Vector2(EditorUx.Px(120), EditorUx.Px(26));
        refresh.Pressed += RefreshStates;
        header.AddChild(refresh);

        var stageGrid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        stageGrid.AddThemeConstantOverride("h_separation", EditorUx.Px(20));
        stageGrid.AddThemeConstantOverride("v_separation", EditorUx.Px(4));
        col.AddChild(stageGrid);
        foreach (var spec in ConvertPlanner.Specs)
        {
            var available = spec.UnavailableReason == null;
            var on = available && !spec.Optional && spec.Stage is not (ConvertStage.Worldspace or ConvertStage.LodNifs);
            var box = new CheckBox
            {
                Text = spec.Title,
                ButtonPressed = on,
                Disabled = !available,
                TooltipText = spec.UnavailableReason ?? "",
            };
            var state = new Label
            {
                Text = "Checking cache...",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(EditorUx.Px(340), 0),
            };
            state.AddThemeColorOverride("font_color", EditorUx.TextMeta);
            stageGrid.AddChild(box);
            stageGrid.AddChild(state);
            _rows[spec.Stage] = (box, state);
        }

        var opts = new HBoxContainer();
        opts.AddThemeConstantOverride("separation", EditorUx.Px(16));
        _skipComplete = new CheckBox { Text = "Skip up-to-date stages", ButtonPressed = true };
        _enforceDeps = new CheckBox { Text = "Enforce stage dependencies", ButtonPressed = true };
        _force = new CheckBox { Text = "Force full reconvert" };
        foreach (var c in new Control[] { _skipComplete, _enforceDeps, _force }) opts.AddChild(c);
        col.AddChild(opts);

        return card;
    }

    private Control BuildAdvancedCard()
    {
        var card = EditorUx.CardPanel(10);
        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", EditorUx.Px(8));
        card.AddChild(col);

        _advancedToggle = new Button
        {
            Text = "▸ Advanced options (cells, worldspace bounds, BA2 filter, threads & memory)",
            Flat = true,
            Alignment = HorizontalAlignment.Left,
        };
        _advancedToggle.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        _advancedToggle.Pressed += ToggleAdvanced;
        col.AddChild(_advancedToggle);

        var body = new VBoxContainer { Visible = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", EditorUx.Px(8));
        _advancedBody = body;
        col.AddChild(body);

        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        grid.AddThemeConstantOverride("h_separation", EditorUx.Px(10));
        grid.AddThemeConstantOverride("v_separation", EditorUx.Px(6));
        _cellIds = AddTextRow(grid, "Cells (blank = all interiors)", "");
        _worldspace = AddTextRow(grid, "Worldspace", "Commonwealth");
        _ba2 = AddTextRow(grid, "BA2 file (blank = game archives)", "");
        _ba2Filter = AddTextRow(grid, "Animation path filter", "");
        body.AddChild(grid);

        var world = new HBoxContainer();
        world.AddThemeConstantOverride("separation", EditorUx.Px(8));
        _centerX = Spin(world, "Centre X", -2000, 2000, 0);
        _centerY = Spin(world, "Y", -2000, 2000, 0);
        _radius = Spin(world, "Radius (0 = whole)", 0, 2000, 0);
        body.AddChild(world);

        var nums = new HBoxContainer();
        nums.AddThemeConstantOverride("separation", EditorUx.Px(8));
        _threads = Spin(nums, "Threads", 1, 128, ConvertSettings.DefaultThreads);
        _ceiling = Spin(nums, "Memory MB", 1024, 131072, ConvertSettings.DefaultMemoryCeilingMb);
        _limit = Spin(nums, "Limit (0 = none)", 0, 1000000, 0);
        body.AddChild(nums);

        return card;
    }

    private void ToggleAdvanced()
    {
        bool open = !_advancedBody.Visible;
        _advancedBody.Visible = open;
        _advancedToggle.Text = (open ? "▾ " : "▸ ") + "Advanced options (cells, worldspace bounds, BA2 filter, threads & memory)";
    }

    private Control BuildFooterCard()
    {
        var card = EditorUx.CardPanel(10);
        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", EditorUx.Px(6));
        card.AddChild(col);

        _bar = new ProgressBar { MinValue = 0, MaxValue = 100, CustomMinimumSize = new Vector2(0, EditorUx.Px(18)) };
        col.AddChild(_bar);

        _status = new Label
        {
            Text = "Ready (using Fallout 4 Game Data by default).",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(EditorUx.Px(520), 0),
        };
        _status.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        col.AddChild(_status);

        _log = new RichTextLabel
        {
            CustomMinimumSize = new Vector2(0, EditorUx.Px(76)),
            ScrollFollowing = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        col.AddChild(_log);

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        buttons.AddThemeConstantOverride("separation", EditorUx.Px(8));
        _cancel = EditorUx.SecondaryButton("Cancel");
        _cancel.Disabled = true;
        _cancel.CustomMinimumSize = new Vector2(EditorUx.Px(90), EditorUx.Px(32));
        _cancel.Pressed += () => { _cts?.Cancel(); _status.Text = "Cancelling: stopping the running stage..."; };

        _selected = EditorUx.SecondaryButton("Convert Selected");
        _selected.CustomMinimumSize = new Vector2(EditorUx.Px(140), EditorUx.Px(32));
        _selected.Pressed += () => Start(Selected(false), _skipComplete.ButtonPressed);

        _everything = EditorUx.PrimaryButton("Convert Everything");
        _everything.CustomMinimumSize = new Vector2(EditorUx.Px(170), EditorUx.Px(32));
        _everything.Pressed += () => Start(Selected(true), _skipComplete.ButtonPressed);

        foreach (var b in new Control[] { _cancel, _selected, _everything }) buttons.AddChild(b);
        col.AddChild(buttons);
        return card;
    }

    private static SpinBox Spin(HBoxContainer row, string label, double min, double max, double value)
    {
        var l = new Label { Text = label };
        l.AddThemeColorOverride("font_color", EditorUx.TextMeta);
        row.AddChild(l);
        var s = new SpinBox { MinValue = min, MaxValue = max, Value = value };
        row.AddChild(s);
        return s;
    }

    private HashSet<ConvertStage> Selected(bool everything) =>
        ConvertPlanner.Specs.Where(s => s.UnavailableReason == null && (everything || _rows[s.Stage].Box.ButtonPressed)).Select(s => s.Stage).ToHashSet();

    private string OutDir => string.IsNullOrWhiteSpace(_out.Text) ? AssetCachePaths.Root : _out.Text.Trim();

    private void RefreshStates()
    {
        var ctx = ConvertHost.Context(OutDir);
        var settings = Settings();
        Task.Run(() =>
        {
            try { _states = ConvertHost.Probe(ctx, settings); }
            catch (Exception ex) { _logLines.Enqueue($"Cache probe failed: {ex.Message}"); }
        });
    }

    private void ShowStates(IReadOnlyDictionary<ConvertStage, StageState> states)
    {
        foreach (var spec in ConvertPlanner.Specs)
            _rows[spec.Stage].State.Text = spec.UnavailableReason != null ? $"not automated: {spec.UnavailableReason}" : states[spec.Stage].Label + (states[spec.Stage].Complete ? "  [up to date]" : "");
    }

    private ConvertSettings Settings()
    {
        bool useMo2 = _sourceMode.Selected == 1;
        bool bounded = _radius.Value > 0;
        string dataFolder = string.IsNullOrWhiteSpace(_data.Text) ? "" : _data.Text.Trim();
        return new ConvertSettings(
            useMo2 ? _mo2.Text : "",
            useMo2 ? _profile.Text : "",
            dataFolder,
            OutDir,
            (int)_threads.Value,
            (int)_ceiling.Value)
        {
            Limit = _limit.Value > 0 ? (int)_limit.Value : -1,
            ParentPid = OS.GetProcessId(),
            CellIds = _cellIds.Text,
            Worldspace = _worldspace.Text,
            CenterX = bounded ? (int)_centerX.Value : null,
            CenterY = bounded ? (int)_centerY.Value : null,
            Radius = bounded ? (int)_radius.Value : -1,
            Force = _force.ButtonPressed,
            Ba2Path = _ba2.Text,
            Ba2Filter = _ba2Filter.Text,
            StartWorldspace = OpenCommonwealth.Services.Papyrus.Quest.NewGameConfig.Current.Worldspace,
        };
    }

    private void Start(HashSet<ConvertStage> selected, bool skipComplete)
    {
        if (_cts != null) return;
        var ctx = ConvertHost.Context(OutDir);
        var settings = Settings();
        bool deps = _enforceDeps.ButtonPressed;
        var lists = _nifListOverride;
        _nifListOverride = null;
        _log.Clear();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _latest = null; _result = null; _failures = null; _bar.Value = 0;
        SetBusy(true);
        _status.Text = "Starting (loading game data takes a while before the first progress)...";
        Task.Run(() => _result = RunPlan(ctx, settings, selected, skipComplete, deps, lists, token));
    }

    private ConvertResult RunPlan(ConvertHostContext ctx, ConvertSettings settings, HashSet<ConvertStage> selected, bool skipComplete, bool deps,
        IReadOnlyList<string>? lists, CancellationToken token)
    {
        try
        {
            var plan = ConvertPlanner.Plan(settings with { NifLists = lists ?? ConvertCacheProbe.FindMissingNifLists(ctx.OutputDirAbs) },
                selected, ConvertHost.Probe(ctx, settings, selected.Contains(ConvertStage.Cells) && skipComplete && !settings.Force), skipComplete, deps);
            foreach (var s in plan.Stages) _logLines.Enqueue($"{s.Spec.Title}: {s.Action} ({s.Reason})");
            if (!plan.ToRun.Any()) return new ConvertResult(ConvertOutcome.Completed, "Nothing to run: every selected stage is up to date, blocked or not automated.", null, 0);
            ConvertHost.ClearStaleProgress(ctx, plan.ToRun.Select(s => s.Spec.Stage));
            long requestedMb = settings.MemoryCeilingMb != ConvertSettings.DefaultMemoryCeilingMb ? settings.MemoryCeilingMb : 0;
            var runner = _runner = ConvertHost.Runner(ctx, new ConvertRunnerOptions { TotalMemoryBudgetMb = ConvertRunner.TotalMemoryBudgetMb(null, requestedMb) });
            var result = runner.Run(plan, p =>
            {
                _latest = p;
                if (p.Line.StartsWith("WARNING:", StringComparison.Ordinal))
                    _logLines.Enqueue(p.Line);
            }, token);
            if (result.Outcome == ConvertOutcome.Completed && StageProgress.FailureSummary(ctx.OutputDirAbs, plan.ToRun.Select(s => s.Spec.Key)) is { } failures)
                _failures = (settings.Force ? "retry with Force full reconvert enabled: " : "they will be retried on the next run: ") + failures;
            return result;
        }
        catch (Exception ex)
        {
            return new ConvertResult(ConvertOutcome.Failed, ex.Message, null, 0);
        }
        finally { _runner = null; }
    }

    private void SetBusy(bool busy)
    {
        _everything.Disabled = _selected.Disabled = busy;
        _cancel.Disabled = !busy;
    }

    private void Tick()
    {
        while (_logLines.TryDequeue(out var line)) _log.AddText(line + "\n");
        if (_states is { } states) { _states = null; ShowStates(states); }
        if (_cts == null) return;
        if (_result is { } result)
        {
            _cts.Dispose(); _cts = null;
            SetBusy(false);
            RefreshStates();
            _status.Text = result.Outcome switch
            {
                ConvertOutcome.Completed when _failures is { } failures => "Finished, some outputs failed; " + failures,
                ConvertOutcome.Completed => "Done: " + result.Message,
                ConvertOutcome.Cancelled => "Cancelled: " + result.Message,
                _ => "STOPPED, a stage failed: " + result.Message,
            };
            if (result.Outcome == ConvertOutcome.Completed) { if (_failures == null) _bar.Value = 100; if (result.StagesRun > 0) _onFinished?.Invoke(); }
            _log.AddText(_status.Text + "\n");
            return;
        }
        if (_latest is { } p)
        {
            _bar.Value = p.Overall * 100;
            _status.Text = $"Stage {p.StageIndex + 1}/{p.StageCount}: {p.Command}" + (p.StageFraction is { } f ? $" {f * 100:0}%" : "") + $"   {p.MemoryMb:N0} MB / {_ceiling.Value:N0} MB\n{p.Line}";
        }
    }

    private static LineEdit AddPathRow(GridContainer grid, string label, string initialValue)
    {
        grid.AddChild(new Label { Text = label });

        var row = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var field = new LineEdit { Text = initialValue, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddChild(field);

        var browseButton = new Button { Text = "...", CustomMinimumSize = new Vector2(28, 0), TooltipText = "Browse..." };
        browseButton.Pressed += () =>
        {
            var fileDialog = new EditorFileDialog
            {
                FileMode = EditorFileDialog.FileModeEnum.OpenDir,
                Access = EditorFileDialog.AccessEnum.Filesystem,
                CurrentDir = string.IsNullOrWhiteSpace(field.Text) ? "" : field.Text,
            };
            fileDialog.DirSelected += dir => { field.Text = dir; fileDialog.QueueFree(); };
            fileDialog.Canceled += fileDialog.QueueFree;
            EditorInterface.Singleton.GetBaseControl().AddChild(fileDialog);
            fileDialog.PopupCentered(new Vector2I(800, 600));
        };
        row.AddChild(browseButton);

        grid.AddChild(row);
        return field;
    }

    private static LineEdit AddTextRow(GridContainer grid, string label, string initialValue)
    {
        grid.AddChild(new Label { Text = label });
        var field = new LineEdit { Text = initialValue, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        grid.AddChild(field);
        return field;
    }
}
#endif
