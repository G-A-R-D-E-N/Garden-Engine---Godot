using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Graphics;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;

namespace OpenCommonwealth.UI.MainMenu;

public partial class ShaderWarmupOverlay : CanvasLayer
{
    private const string StampPath = "user://vulkan/warmup_stamp.cfg";
    private const string StampSection = "warmup";
    private const string StampKey = "stamp";
    private const string WorkerScenePath = "res://scenes/pipeline/shader_warmup_worker.tscn";

    private readonly List<ShaderWarmupEntry> _entries = new();
    private readonly ConcurrentQueue<string> _workerLines = new();
    private Control _root = null!;
    private Label _statusLabel = null!;
    private Label _noticeLabel = null!;
    private ProgressBar _progress = null!;
    private Button _skipButton = null!;
    private PanelContainer _card = null!;
    private Process? _worker;
    private static readonly string[] SpinnerFrames = { "|", "/", "-", "\\" };
    private const double CompletionBannerSeconds = 3.0;

    private string _currentStamp = "";
    private string _gpuName = "";
    private string? _activeShaderName;
    private int _completedCount;
    private bool _workerFirstLineReceived;
    private bool _workerDoneReceived;
    private bool _active;
    private bool _finished;
    private bool _showingDoneBanner;
    private double _doneBannerRemaining;
    private double _animTime;
    private double _currentShaderSeconds;
    private Stopwatch? _watch;

    public bool IsWarming => _active && !_finished;

    public event Action? Finished;

    public override void _EnterTree() => GardenMenuTheme.ThemeChanged += OnThemeChanged;

    public override void _ExitTree()
    {
        GardenMenuTheme.ThemeChanged -= OnThemeChanged;
        StopWorker();
    }

    public override void _Ready()
    {
        Layer = 20;
        ProcessMode = ProcessModeEnum.Always;

        if (DisplayServer.GetName() == "headless" || RenderingServer.GetRenderingDevice() == null)
        {
            QueueFree();
            return;
        }

        _entries.AddRange(ShaderWarmupPlan.FilterExisting(path => ResourceLoader.Exists(path)));
        if (_entries.Count == 0)
        {
            QueueFree();
            return;
        }

        var versionInfo = Engine.GetVersionInfo();
        string engineVersion = versionInfo.TryGetValue("string", out var verVar) ? verVar.AsString() : "";
        _gpuName = RenderingServer.GetVideoAdapterName();
        string method = RenderingServer.GetCurrentRenderingMethod();
        int tier = (int)Math.Round(GameSettings.Get(GameSettings.LightingTierSetting));
        _currentStamp = ShaderWarmupPlan.ComputeStamp(engineVersion, _gpuName, method, tier, _entries.Count);

        if (!ShaderWarmupPlan.NeedsWarmup(LoadSavedStamp(), _currentStamp, force: false))
        {
            QueueFree();
            return;
        }

        BuildCard();
        _active = true;
        _watch = Stopwatch.StartNew();
        _activeShaderName = System.IO.Path.GetFileNameWithoutExtension(_entries[0].ResourcePath);
        UpdateCardText(0, _activeShaderName);

        if (!StartWorker())
        {
            CancelAndClose("failed to start background shader warmup worker");
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (!_active || _finished)
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            MenuSounds.Play(_card, MainMenuArt.CancelSound);
            CancelAndClose();
        }
    }

    public override void _Process(double delta)
    {
        if (_showingDoneBanner)
        {
            _doneBannerRemaining -= delta;
            if (_doneBannerRemaining <= 0.0)
            {
                _showingDoneBanner = false;
                if (IsInsideTree())
                    QueueFree();
            }
            return;
        }

        if (!_active || _finished)
            return;

        _animTime += delta;
        _currentShaderSeconds += delta;

        while (_workerLines.TryDequeue(out string? line))
        {
            if (ShaderWarmupPlan.TryParseWorkerProgress(line, out int done, out int total, out long elapsedMs, out string shaderName))
            {
                _workerFirstLineReceived = true;
                _completedCount = Math.Clamp(done, 0, _entries.Count);
                _currentShaderSeconds = 0.0;
                if (done > 0 && done <= _entries.Count)
                {
                    string finishedName = System.IO.Path.GetFileNameWithoutExtension(_entries[done - 1].ResourcePath);
                    GD.Print($"[ShaderWarmup] ({done}/{total}) {finishedName} ({elapsedMs} ms)");
                }
                _activeShaderName = done < _entries.Count ? shaderName : null;
            }
            else if (ShaderWarmupPlan.TryParseWorkerDone(line, out _, out _))
            {
                _workerFirstLineReceived = true;
                _workerDoneReceived = true;
            }
        }

        UpdateCardText(_completedCount, _activeShaderName);
        if (_progress is not null && IsInstanceValid(_progress))
        {
            float pulse = 0.78f + 0.22f * (float)Math.Sin(_animTime * 4.5);
            _progress.Modulate = new Color(1f, 1f, 1f, pulse);
        }

        if (_workerDoneReceived)
        {
            CompleteWarmup();
            return;
        }

        if (_worker is not null && _worker.HasExited)
        {
            _worker.WaitForExit();
            while (_workerLines.TryDequeue(out string? tail))
            {
                if (ShaderWarmupPlan.TryParseWorkerProgress(tail, out int done, out int total, out long elapsedMs, out string shaderName))
                {
                    _workerFirstLineReceived = true;
                    _completedCount = Math.Clamp(done, 0, _entries.Count);
                    if (done > 0 && done <= _entries.Count)
                    {
                        string finishedName = System.IO.Path.GetFileNameWithoutExtension(_entries[done - 1].ResourcePath);
                        GD.Print($"[ShaderWarmup] ({done}/{total}) {finishedName} ({elapsedMs} ms)");
                    }
                    _activeShaderName = done < _entries.Count ? shaderName : null;
                }
                else if (ShaderWarmupPlan.TryParseWorkerDone(tail, out _, out _))
                {
                    _workerFirstLineReceived = true;
                    _workerDoneReceived = true;
                }
            }
            int exitCode = _worker.ExitCode;
            if (_workerDoneReceived || (exitCode == 0 && _completedCount >= _entries.Count))
            {
                CompleteWarmup();
            }
            else
            {
                CancelAndClose($"background shader warmup worker exited early (code {exitCode})");
            }
        }
    }

    public void Skip() => CancelAndClose();

    public void CancelAndClose(string? reason = null)
    {
        if (_finished)
            return;
        bool wasActive = _active;
        _active = false;
        _finished = true;
        StopWorker();
        if (wasActive)
        {
            if (string.IsNullOrEmpty(reason))
                GD.Print($"[ShaderWarmup] Skipped at {_completedCount}/{_entries.Count}.");
            else
                GD.PushWarning($"[ShaderWarmup] Stopped at {_completedCount}/{_entries.Count}: {reason}.");
        }
        Finished?.Invoke();
        if (IsInsideTree())
            QueueFree();
    }

    private bool StartWorker()
    {
        try
        {
            string exe = OS.GetExecutablePath();
            string projectDir = ProjectSettings.GlobalizePath("res://").TrimEnd('/', '\\');
            if (string.IsNullOrWhiteSpace(exe) || string.IsNullOrWhiteSpace(projectDir))
                return false;

            string workingDir = System.IO.Path.GetDirectoryName(exe) ?? projectDir;
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("--path");
            psi.ArgumentList.Add(projectDir);
            psi.ArgumentList.Add("--windowed");
            psi.ArgumentList.Add("--resolution");
            psi.ArgumentList.Add("64x64");
            psi.ArgumentList.Add("--position");
            psi.ArgumentList.Add("-32000,-32000");
            psi.ArgumentList.Add("--audio-driver");
            psi.ArgumentList.Add("Dummy");
            psi.ArgumentList.Add("--disable-crash-handler");
            string workerLog = ProjectSettings.GlobalizePath("user://logs/shader_warmup_worker.log");
            if (!string.IsNullOrWhiteSpace(workerLog))
            {
                string? logDir = System.IO.Path.GetDirectoryName(workerLog);
                if (!string.IsNullOrEmpty(logDir))
                    System.IO.Directory.CreateDirectory(logDir);
                psi.ArgumentList.Add("--log-file");
                psi.ArgumentList.Add(workerLog);
            }
            psi.ArgumentList.Add(WorkerScenePath);
            psi.Environment["GARDEN_DIAG"] = "0";

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = false };
            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                    _workerLines.Enqueue(e.Data);
            };
            proc.ErrorDataReceived += (_, _) => { };
            if (!proc.Start())
            {
                proc.Dispose();
                return false;
            }
            TryLowerWorkerPriority(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _worker = proc;
            GD.Print($"[ShaderWarmup] Started off-process shader warmup worker (pid={proc.Id}, shaders={_entries.Count}).");
            return true;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[ShaderWarmup] Failed to launch worker: {ex.Message}");
            return false;
        }
    }

    private static void TryLowerWorkerPriority(Process proc)
    {
        try
        {
            proc.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[ShaderWarmup] Could not set worker priority: {ex.Message}");
        }
    }

    private void StopWorker()
    {
        var proc = _worker;
        _worker = null;
        if (proc is null)
            return;
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[ShaderWarmup] Failed to stop worker: {ex.Message}");
        }
        finally
        {
            proc.Dispose();
        }
    }

    private void BuildCard()
    {
        _root = new Control
        {
            Name = "ShaderWarmupRoot",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        _card = new PanelContainer
        {
            Name = "ShaderWarmupCard",
            MouseFilter = Control.MouseFilterEnum.Stop,
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -476f,
            OffsetTop = -152f,
            OffsetRight = -28f,
            OffsetBottom = -28f,
        };
        StyleCard();
        _root.AddChild(_card);

        var uiFont = SwfStageView.FontFor("$MAIN_Font", true);
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", 8);
        _card.AddChild(stack);

        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 12);
        stack.AddChild(topRow);

        _statusLabel = new Label
        {
            Text = "PREPARING SHADERS",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (uiFont is not null)
            _statusLabel.AddThemeFontOverride("font", uiFont);
        _statusLabel.AddThemeFontSizeOverride("font_size", 14);
        _statusLabel.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        topRow.AddChild(_statusLabel);

        _skipButton = new Button
        {
            Text = "SKIP",
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(72f, 28f),
        };
        if (uiFont is not null)
            _skipButton.AddThemeFontOverride("font", uiFont);
        _skipButton.AddThemeFontSizeOverride("font_size", 13);
        GardenMenuTheme.StyleActionButton(_skipButton, emphasized: false);
        _skipButton.Pressed += () =>
        {
            MenuSounds.Play(_card, MainMenuArt.CancelSound);
            CancelAndClose();
        };
        topRow.AddChild(_skipButton);

        _progress = new ProgressBar
        {
            MinValue = 0,
            MaxValue = _entries.Count,
            Value = 0,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(0f, 8f),
        };
        StyleProgressBar();
        stack.AddChild(_progress);

        _noticeLabel = new Label
        {
            Text = "Compiling shaders in background. Click SKIP or press ESC anytime.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        if (uiFont is not null)
            _noticeLabel.AddThemeFontOverride("font", uiFont);
        _noticeLabel.AddThemeFontSizeOverride("font_size", 12);
        _noticeLabel.AddThemeColorOverride("font_color", GardenMenuTheme.WarningGold);
        stack.AddChild(_noticeLabel);
    }

    private void OnThemeChanged()
    {
        if (!IsInstanceValid(this) || _card is null || !IsInstanceValid(_card))
            return;
        StyleCard();
        if (_skipButton is not null && IsInstanceValid(_skipButton))
            GardenMenuTheme.StyleActionButton(_skipButton, emphasized: false);
        if (_progress is not null && IsInstanceValid(_progress))
            StyleProgressBar();
    }

    private void StyleCard()
    {
        _card.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakePanelStyle(
            GardenMenuTheme.SurfaceBase,
            GardenMenuTheme.Accent,
            borderSize: 1,
            topAccentWidth: 2,
            marginH: 16,
            marginV: 12));
    }

    private void StyleProgressBar()
    {
        var bg = new StyleBoxFlat
        {
            BgColor = GardenMenuTheme.SurfaceRow,
            CornerRadiusTopLeft = 2,
            CornerRadiusTopRight = 2,
            CornerRadiusBottomLeft = 2,
            CornerRadiusBottomRight = 2,
        };
        var fill = new StyleBoxFlat
        {
            BgColor = GardenMenuTheme.Accent,
            CornerRadiusTopLeft = 2,
            CornerRadiusTopRight = 2,
            CornerRadiusBottomLeft = 2,
            CornerRadiusBottomRight = 2,
        };
        _progress.AddThemeStyleboxOverride("background", bg);
        _progress.AddThemeStyleboxOverride("fill", fill);
    }

    private void UpdateCardText(int completed, string? shaderName = null)
    {
        string spin = SpinnerFrames[(int)(_animTime * 6.0) % SpinnerFrames.Length];
        int totalSec = (int)(_watch?.Elapsed.TotalSeconds ?? 0.0);
        string elapsedText = $"{totalSec / 60}:{totalSec % 60:D2}";
        if (_statusLabel is not null && IsInstanceValid(_statusLabel))
        {
            if (!_workerFirstLineReceived)
            {
                _statusLabel.Text = $"[{spin}] STARTING SHADER COMPILER  0 / {_entries.Count}  ({elapsedText})";
            }
            else if (!string.IsNullOrEmpty(shaderName))
            {
                _statusLabel.Text = $"[{spin}] COMPILING SHADERS  {completed} / {_entries.Count}  ({shaderName})  {elapsedText}";
            }
            else
            {
                _statusLabel.Text = $"[{spin}] COMPILING SHADERS  {completed} / {_entries.Count}  {elapsedText}";
            }
        }
        if (_noticeLabel is not null && IsInstanceValid(_noticeLabel))
        {
            if (!_workerFirstLineReceived)
            {
                _noticeLabel.Text = "Launching background Vulkan shader worker... Click SKIP or press ESC anytime.";
            }
            else
            {
                int curSec = (int)_currentShaderSeconds;
                _noticeLabel.Text = $"Running in background (current shader: {curSec}s). Click SKIP or press ESC anytime.";
            }
        }
        if (_progress is not null && IsInstanceValid(_progress))
            _progress.Value = completed;
    }

    private void CompleteWarmup()
    {
        _active = false;
        _finished = true;
        _watch?.Stop();
        double seconds = _watch?.Elapsed.TotalSeconds ?? 0.0;
        StopWorker();
        SaveStamp(_currentStamp);
        GD.Print($"[ShaderWarmup] Warmed {_entries.Count} shaders in {seconds:0.0}s (cached for GPU {_gpuName})");
        Finished?.Invoke();
        if (_statusLabel is not null && IsInstanceValid(_statusLabel))
            _statusLabel.Text = $"SHADERS READY  {_entries.Count} / {_entries.Count}  ({seconds:0.0}s)";
        if (_noticeLabel is not null && IsInstanceValid(_noticeLabel))
        {
            _noticeLabel.Text = $"Cached for {_gpuName}. Future launches will skip shader compilation.";
            _noticeLabel.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        }
        if (_progress is not null && IsInstanceValid(_progress))
        {
            _progress.Value = _entries.Count;
            _progress.Modulate = Colors.White;
        }
        if (_skipButton is not null && IsInstanceValid(_skipButton))
            _skipButton.Visible = false;
        _showingDoneBanner = true;
        _doneBannerRemaining = CompletionBannerSeconds;
    }

    private static string? LoadSavedStamp()
    {
        var cfg = new ConfigFile();
        if (cfg.Load(StampPath) != Error.Ok || !cfg.HasSectionKey(StampSection, StampKey))
            return null;
        return cfg.GetValue(StampSection, StampKey).AsString();
    }

    private static void SaveStamp(string stamp)
    {
        var absDir = ProjectSettings.GlobalizePath("user://vulkan");
        if (!string.IsNullOrEmpty(absDir))
            System.IO.Directory.CreateDirectory(absDir);
        var cfg = new ConfigFile();
        cfg.SetValue(StampSection, StampKey, stamp);
        cfg.Save(StampPath);
    }
}
