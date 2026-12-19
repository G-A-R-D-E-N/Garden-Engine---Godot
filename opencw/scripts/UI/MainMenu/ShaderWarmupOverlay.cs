using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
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

    private sealed class WorkerSlot
    {
        public int SlotId;
        public int[] BatchIndices = Array.Empty<int>();
        public readonly ConcurrentQueue<string> Lines = new();
        public Process? Process;
        public Task<Process?>? LaunchTask;
        public int CompletedInBatch;
        public string ActiveShaderName = "";
        public bool DoneReceived;
        public double DoneWaitSeconds;
    }

    private readonly List<ShaderWarmupEntry> _entries = new();
    private int[] _entryToAllIndex = Array.Empty<int>();
    private readonly Queue<int[]> _pendingBatches = new();
    private readonly List<WorkerSlot> _activeSlots = new();
    private Control _root = null!;
    private Label _statusLabel = null!;
    private Label _timerLabel = null!;
    private Label _noticeLabel = null!;
    private ProgressBar _progress = null!;
    private Button _skipButton = null!;
    private PanelContainer _card = null!;
    private int _launchGeneration;
    private int _nextSlotId;
    private static readonly string[] SpinnerFrames = { "|", "/", "-", "\\" };
    private const double CompletionBannerSeconds = 3.0;

    private const double DoneExitTimeoutSeconds = 2.0;
    private const int MaxConcurrentSlots = 2;
    private string _currentStamp = "";
    private string _gpuName = "";
    private string? _activeShaderName;
    private int _completedCount;
    private bool _workerFirstLineReceived;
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
        StopAllWorkers();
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

        var allExisting = ShaderWarmupPlan.FilterExisting(path => ResourceLoader.Exists(path));
        int tier = (int)Math.Round(GameSettings.Get(GameSettings.LightingTierSetting));
        var filtered = ShaderWarmupPlan.FilterForLightingTier(allExisting, tier);
        if (filtered.Count == 0)
        {
            QueueFree();
            return;
        }

        var indexByPath = new Dictionary<string, int>(allExisting.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < allExisting.Count; i++)
            indexByPath.TryAdd(allExisting[i].ResourcePath, i);

        _entryToAllIndex = new int[filtered.Count];
        for (int i = 0; i < filtered.Count; i++)
        {
            _entries.Add(filtered[i]);
            _entryToAllIndex[i] = indexByPath.TryGetValue(filtered[i].ResourcePath, out int allIdx) ? allIdx : i;
        }

        var versionInfo = Engine.GetVersionInfo();
        string engineVersion = versionInfo.TryGetValue("string", out var verVar) ? verVar.AsString() : "";
        _gpuName = RenderingServer.GetVideoAdapterName();
        string method = RenderingServer.GetCurrentRenderingMethod();
        string sourcesHash = ShaderWarmupPlan.ComputeShaderSourcesHash(ProjectSettings.GlobalizePath("res://shaders"));
        _currentStamp = ShaderWarmupPlan.ComputeStamp(engineVersion, _gpuName, method, tier, _entries.Count, sourcesHash);

        if (!ShaderWarmupPlan.NeedsWarmup(LoadSavedStamp(), _currentStamp, force: false))
        {
            QueueFree();
            return;
        }

        var batches = ShaderWarmupPlan.BuildInterleavedBatches(_entries, MaxConcurrentSlots);
        if (batches.Count == 0)
        {
            QueueFree();
            return;
        }
        foreach (var batch in batches)
            _pendingBatches.Enqueue(batch);

        BuildCard();
        _active = true;
        _watch = Stopwatch.StartNew();
        _activeShaderName = System.IO.Path.GetFileNameWithoutExtension(_entries[batches[0][0]].ResourcePath);
        UpdateCardText(0, _activeShaderName);

        if (!FillWorkerSlots())
            CancelAndClose("failed to start background shader warmup worker");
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
            TickDoneBanner(delta);
            return;
        }
        if (!_active || _finished)
            return;

        _animTime += delta;
        _currentShaderSeconds += delta;
        PollWorkerLaunches();
        DrainWorkerLines();
        UpdateProgressVisual();
        CheckWorkerExits(delta);
    }

    private bool FillWorkerSlots()
    {
        while (_activeSlots.Count < MaxConcurrentSlots && _pendingBatches.Count > 0)
        {
            var batch = _pendingBatches.Dequeue();
            if (!StartWorkerForBatch(batch))
                return false;
        }
        return _activeSlots.Count > 0 || _completedCount >= _entries.Count;
    }

    private void PollWorkerLaunches()
    {
        for (int i = 0; i < _activeSlots.Count; i++)
        {
            var slot = _activeSlots[i];
            if (slot.LaunchTask is not { IsCompleted: true } task)
                continue;
            slot.LaunchTask = null;
            Process? proc = task.IsCompletedSuccessfully ? task.Result : null;
            if (proc is null)
            {
                CancelAndClose("failed to launch background shader warmup worker");
                return;
            }
            slot.Process = proc;
            GD.Print($"[ShaderWarmup] Started worker #{slot.SlotId} (pid={proc.Id}, batch={slot.BatchIndices.Length}, total={_entries.Count}, parallel={MaxConcurrentSlots}).");
        }
    }

    private void TickDoneBanner(double delta)
    {
        _doneBannerRemaining -= delta;
        if (_doneBannerRemaining > 0.0)
            return;
        _showingDoneBanner = false;
        if (IsInsideTree())
            QueueFree();
    }

    private void DrainWorkerLines()
    {
        for (int i = 0; i < _activeSlots.Count; i++)
        {
            var slot = _activeSlots[i];
            while (slot.Lines.TryDequeue(out string? line))
                HandleWorkerLine(slot, line);
        }
    }

    private void HandleWorkerLine(WorkerSlot slot, string line)
    {
        if (ShaderWarmupPlan.TryParseWorkerProgress(line, out int doneInBatch, out _, out long elapsedMs, out string finishedName))
        {
            _workerFirstLineReceived = true;
            int prev = slot.CompletedInBatch;
            int clamped = Math.Clamp(doneInBatch, 0, slot.BatchIndices.Length);
            if (clamped > prev)
            {
                int deltaDone = clamped - prev;
                slot.CompletedInBatch = clamped;
                _completedCount = Math.Min(_completedCount + deltaDone, _entries.Count);
                _currentShaderSeconds = 0.0;
                GD.Print($"[ShaderWarmup] ({_completedCount}/{_entries.Count}) {finishedName} ({elapsedMs} ms)");
                slot.ActiveShaderName = clamped < slot.BatchIndices.Length
                    ? System.IO.Path.GetFileNameWithoutExtension(_entries[slot.BatchIndices[clamped]].ResourcePath)
                    : "";
                RefreshActiveShaderLabel();
            }
            return;
        }
        if (ShaderWarmupPlan.TryParseWorkerDone(line, out _, out _))
        {
            _workerFirstLineReceived = true;
            slot.DoneReceived = true;
        }
    }

    private void RefreshActiveShaderLabel()
    {
        for (int i = 0; i < _activeSlots.Count; i++)
        {
            if (!string.IsNullOrEmpty(_activeSlots[i].ActiveShaderName))
            {
                _activeShaderName = _activeSlots[i].ActiveShaderName;
                return;
            }
        }
        _activeShaderName = null;
    }

    private void UpdateProgressVisual()
    {
        UpdateCardText(_completedCount, _activeShaderName);
        if (_progress is null || !IsInstanceValid(_progress))
            return;
        float pulse = 0.78f + 0.22f * (float)Math.Sin(_animTime * 4.5);
        _progress.Modulate = new Color(1f, 1f, 1f, pulse);
    }

    private void CheckWorkerExits(double delta)
    {
        bool slotFinished = false;
        for (int i = _activeSlots.Count - 1; i >= 0; i--)
        {
            var slot = _activeSlots[i];
            if (slot.Process is null)
                continue;

            if (!slot.Process.HasExited)
            {
                if (!slot.DoneReceived)
                    continue;
                slot.DoneWaitSeconds += delta;
                if (slot.DoneWaitSeconds < DoneExitTimeoutSeconds)
                    continue;
                GD.PushWarning($"[ShaderWarmup] Worker #{slot.SlotId} did not exit within {DoneExitTimeoutSeconds:0}s after completion; stopping worker.");
                if (slot.CompletedInBatch >= slot.BatchIndices.Length)
                {
                    DisposeSlot(slot);
                    _activeSlots.RemoveAt(i);
                    slotFinished = true;
                }
                else
                {
                    CancelAndClose($"background shader warmup worker hung after completion ({slot.CompletedInBatch}/{slot.BatchIndices.Length})");
                    return;
                }
                continue;
            }

            slot.Process.WaitForExit();
            while (slot.Lines.TryDequeue(out string? line))
                HandleWorkerLine(slot, line);
            int exitCode = slot.Process.ExitCode;
            bool batchReached = slot.CompletedInBatch >= slot.BatchIndices.Length;
            DisposeSlot(slot);
            _activeSlots.RemoveAt(i);
            if ((slot.DoneReceived || exitCode == 0) && batchReached)
            {
                slotFinished = true;
            }
            else
            {
                CancelAndClose($"background shader warmup worker #{slot.SlotId} exited early (code {exitCode}, {slot.CompletedInBatch}/{slot.BatchIndices.Length})");
                return;
            }
        }

        if (!slotFinished)
            return;

        if (_pendingBatches.Count == 0 && _activeSlots.Count == 0)
        {
            CompleteWarmup();
            return;
        }

        if (!FillWorkerSlots())
            CancelAndClose("failed to launch next shader warmup batch");
        else
            RefreshActiveShaderLabel();
    }

    public void Skip() => CancelAndClose();

    public void CancelAndClose(string? reason = null)
    {
        if (_finished)
            return;
        bool wasActive = _active;
        _active = false;
        _finished = true;
        StopAllWorkers();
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

    private bool StartWorkerForBatch(int[] batchIndices)
    {
        try
        {
            string exe = OS.GetExecutablePath();
            string projectDir = ProjectSettings.GlobalizePath("res://").TrimEnd('/', '\\');
            if (string.IsNullOrWhiteSpace(exe) || string.IsNullOrWhiteSpace(projectDir))
                return false;

            int slotId = ++_nextSlotId;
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
            string workerLog = ProjectSettings.GlobalizePath($"user://logs/shader_warmup_worker_{slotId}.log");
            string? logDir = !string.IsNullOrWhiteSpace(workerLog) ? System.IO.Path.GetDirectoryName(workerLog) : null;
            if (!string.IsNullOrWhiteSpace(workerLog))
            {
                psi.ArgumentList.Add("--log-file");
                psi.ArgumentList.Add(workerLog);
            }
            psi.ArgumentList.Add(WorkerScenePath);
            var workerIndices = new int[batchIndices.Length];
            for (int i = 0; i < batchIndices.Length; i++)
                workerIndices[i] = _entryToAllIndex[batchIndices[i]];

            psi.Environment["GARDEN_DIAG"] = "0";
            psi.Environment[GpakCacheMounts.SkipMountsEnvVar] = "1";
            psi.Environment[ShaderWarmupPlan.WorkerEnvVar] = "1";
            psi.Environment[ShaderWarmupPlan.WorkerIndicesEnvVar] = ShaderWarmupPlan.FormatIndices(workerIndices);
            psi.Environment.Remove("GARDEN_PLAYTEST_PORT");
            psi.Environment.Remove("ENABLE_VULKAN_RENDERDOC_CAPTURE");
            if (psi.Environment.TryGetValue("VK_INSTANCE_LAYERS", out string? vkLayers))
            {
                string cleaned = ShaderWarmupPlan.StripRenderDocLayer(vkLayers, OperatingSystem.IsWindows() ? ';' : ':');
                if (string.IsNullOrEmpty(cleaned))
                    psi.Environment.Remove("VK_INSTANCE_LAYERS");
                else
                    psi.Environment["VK_INSTANCE_LAYERS"] = cleaned;
            }

            var slot = new WorkerSlot
            {
                SlotId = slotId,
                BatchIndices = batchIndices,
                ActiveShaderName = System.IO.Path.GetFileNameWithoutExtension(_entries[batchIndices[0]].ResourcePath),
            };
            int gen = Volatile.Read(ref _launchGeneration);
            slot.LaunchTask = Task.Run(() => LaunchWorkerProcess(psi, logDir, gen, slot));
            _activeSlots.Add(slot);
            return true;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[ShaderWarmup] Failed to launch worker: {ex.Message}");
            return false;
        }
    }

    private Process? LaunchWorkerProcess(ProcessStartInfo psi, string? logDir, int generation, WorkerSlot slot)
    {
        try
        {
            if (!string.IsNullOrEmpty(logDir))
                System.IO.Directory.CreateDirectory(logDir);
            if (Volatile.Read(ref _launchGeneration) != generation)
                return null;
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = false };
            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                    slot.Lines.Enqueue(e.Data);
            };
            proc.ErrorDataReceived += (_, _) => { };
            if (!proc.Start())
            {
                proc.Dispose();
                return null;
            }
            if (Volatile.Read(ref _launchGeneration) != generation)
            {
                KillAndDisposeProcess(proc);
                return null;
            }
            TryLowerWorkerPriority(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            return proc;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[ShaderWarmup] Failed to launch worker: {ex.Message}");
            return null;
        }
    }

    private static void TryLowerWorkerPriority(Process proc)
    {
        try
        {
            proc.PriorityClass = ProcessPriorityClass.BelowNormal;
            if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            {
                ulong allowed = unchecked((ulong)(nint)proc.ProcessorAffinity);
                int allowedCount = System.Numerics.BitOperations.PopCount(allowed);
                if (allowedCount >= 4)
                {
                    int reserved = Math.Clamp(allowedCount / 4, 2, 4);
                    ulong mask = allowed;
                    for (int i = 0; i < reserved; i++)
                        mask &= mask - 1;
                    if (mask != 0 && mask != allowed)
                        proc.ProcessorAffinity = unchecked((nint)mask);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[ShaderWarmup] Could not throttle worker scheduling: {ex.Message}");
        }
    }

    private void StopAllWorkers()
    {
        Interlocked.Increment(ref _launchGeneration);
        _pendingBatches.Clear();
        for (int i = 0; i < _activeSlots.Count; i++)
            DisposeSlot(_activeSlots[i]);
        _activeSlots.Clear();
    }

    private static void DisposeSlot(WorkerSlot slot)
    {
        var pending = slot.LaunchTask;
        slot.LaunchTask = null;
        if (pending is not null)
        {
            _ = pending.ContinueWith(static t =>
            {
                if (t.IsFaulted)
                    _ = t.Exception;
                else if (t.IsCompletedSuccessfully && t.Result is { } launched)
                    KillAndDisposeProcess(launched);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        var proc = slot.Process;
        slot.Process = null;
        if (proc is not null)
            KillAndDisposeProcess(proc);
    }

    private static void KillAndDisposeProcess(Process proc)
    {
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
            GrowHorizontal = Control.GrowDirection.Begin,
            GrowVertical = Control.GrowDirection.Begin,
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
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        if (uiFont is not null)
            _statusLabel.AddThemeFontOverride("font", uiFont);
        _statusLabel.AddThemeFontSizeOverride("font_size", 14);
        _statusLabel.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        topRow.AddChild(_statusLabel);

        _timerLabel = new Label
        {
            Text = "0:00",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (uiFont is not null)
            _timerLabel.AddThemeFontOverride("font", uiFont);
        _timerLabel.AddThemeFontSizeOverride("font_size", 13);
        _timerLabel.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        topRow.AddChild(_timerLabel);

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
                _statusLabel.Text = $"[{spin}] STARTING SHADER COMPILER  0 / {_entries.Count}";
            }
            else if (!string.IsNullOrEmpty(shaderName))
            {
                _statusLabel.Text = $"[{spin}] COMPILING SHADERS  {completed} / {_entries.Count}  ({shaderName})";
            }
            else
            {
                _statusLabel.Text = $"[{spin}] COMPILING SHADERS  {completed} / {_entries.Count}";
            }
        }
        if (_timerLabel is not null && IsInstanceValid(_timerLabel))
            _timerLabel.Text = elapsedText;
        if (_noticeLabel is not null && IsInstanceValid(_noticeLabel))
        {
            if (!_workerFirstLineReceived)
            {
                int workerCount = Math.Max(1, _activeSlots.Count);
                _noticeLabel.Text = workerCount > 1
                    ? $"Launching {workerCount} background Vulkan shader workers... Click SKIP or press ESC anytime."
                    : "Launching background Vulkan shader worker... Click SKIP or press ESC anytime.";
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
        StopAllWorkers();
        SaveStamp(_currentStamp);
        GD.Print($"[ShaderWarmup] Warmed {_entries.Count} shaders in {seconds:0.0}s (cached for GPU {_gpuName})");
        Finished?.Invoke();
        if (_statusLabel is not null && IsInstanceValid(_statusLabel))
            _statusLabel.Text = $"SHADERS READY  {_entries.Count} / {_entries.Count}";
        if (_timerLabel is not null && IsInstanceValid(_timerLabel))
            _timerLabel.Text = $"{seconds:0.0}s";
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
