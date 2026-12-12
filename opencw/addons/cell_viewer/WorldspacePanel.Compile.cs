#if TOOLS
using Godot;
using OpenCommonwealth.Editor;
using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth;
public partial class WorldspacePanel
{
    private sealed class CompileJob(EditorWorldspacePipeline.CompileSession session)
    {
        public EditorWorldspacePipeline.CompileSession Session { get; } = session;
        public int Index;
        public int Compiled, Empty, Failed;
        public int BucketIndex;
        public int Phase;
        public bool Cancelled;
        public ulong StartMs = Time.GetTicksMsec();
    }

    private sealed class HeadlessJob
    {
        public int Pid;
        public string CellsDirAbs = "";
        public string WsDirName = "";
        public int UpperBound;
        public ulong StartMs;
        public DateTime StartedUtc;
        public int Written;
    }

    private void OnCompileAreaPressed()
    {
        if (_job != null || _headless != null) { _statusLabel.Text = "A compile is already running."; return; }
        if (CellEnvironment.NotReady(_env) is { } notReady) { _statusLabel.Text = notReady; return; }
        var sel = SelectedWorldspace();
        if (sel == null) { _statusLabel.Text = "Select a worldspace first."; return; }

        int cx = (int)_centerXSpin.Value, cy = (int)_centerYSpin.Value, radius = (int)_radiusSpin.Value;

        if (radius <= 1 && !BuildsLayers)
        {
            StartCompileJob(sel.Value.FormKey, new Vector2I(cx, cy), radius);
        }
        else
        {
            LaunchHeadless(sel.Value.FormKey, cx, cy, radius);
        }
    }

    private (string Worldspace, Vector2I Center, int Radius)? _pending;

    private void OnCancelPressed()
    {
        if (_pending != null)
        {
            _pending = null;
            _statusLabel.Text = "Cancelled.";
            ShowProgress(false);
            SetProcess(false);
            UpdateActionState();
            return;
        }
        if (_job != null) { _job.Cancelled = true; _progressDetail.Text = "Cancelling after the current cell..."; return; }
        if (_headless != null)
        {
            OS.Kill(_headless.Pid);
            _statusLabel.Text = $"Headless compile cancelled (PID {_headless.Pid}).";
            _headless = null;
            ShowProgress(false);
            SetProcess(false);
            UpdateActionState();
        }
    }

    private void ShowProgress(bool visible, string detail = "", double percent = 0)
    {
        _progressCard.Visible = visible;
        _progressBar.Value = percent;
        _progressDetail.Text = detail;
    }

    private void StartCompileJob(string worldspaceId, Vector2I center, int radius)
    {
        _statusLabel.Text = $"Preparing {worldspaceId} around ({center.X},{center.Y}) r{radius}...";
        ShowProgress(true, "Scanning exterior cells...", 0);
        _pending = (worldspaceId, center, radius);
        UpdateActionState();
        SetProcess(true);
    }

    private void PrepareJob(string worldspaceId, Vector2I center, int radius)
    {
        if (CellEnvironment.NotReady(_env) is { } notReady) { FailJob(notReady); return; }
        try
        {
            var (session, error) = _worldspacePipeline.Prepare(_env!, worldspaceId, center, radius);
            if (session == null) { FailJob(error!); return; }

            _job = new CompileJob(session);
            _statusLabel.Text = $"Compiling {session.TargetCount} cell(s) in '{session.DirectoryName}'...";
            UpdateJobProgress(_job);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"Worldspace Panel: {ex}");
            FailJob($"FAILED: {ex.Message}");
        }
    }

    private void FailJob(string message)
    {
        _job = null;
        _pending = null;
        _statusLabel.Text = message;
        ShowProgress(false);
        SetProcess(false);
        UpdateActionState();
    }

    public override void _Process(double delta)
    {
        if (_pending != null)
        {
            var p = _pending.Value;
            _pending = null;
            PrepareJob(p.Worldspace, p.Center, p.Radius);
        }
        else if (_job != null) StepJob();
        else if (_headless != null) PollHeadless();
        else SetProcess(false);
    }

    private void StepJob()
    {
        var job = _job!;
        var deadline = Time.GetTicksMsec() + 90;

        if (!job.Cancelled && !job.Session.IsCurrent)
        {
            job.Cancelled = true;
            GD.PrintErr("Worldspace Panel: another environment load replaced the one this compile started with; stopping.");
        }

        if (job.Phase == 1 && !job.Cancelled)
        {
            try { job.Session.LoadPersistentBuckets(); }
            catch (Exception ex) { GD.PrintErr($"Persistent refs failed: {ex.Message}"); }
            job.Phase = 2;
        }

        while (Time.GetTicksMsec() < deadline)
        {
            if (job.Cancelled) { job.Phase = 3; break; }

            if (job.Phase == 0)
            {
                if (job.Index >= job.Session.TargetCount)
                {
                    job.Phase = 1;
                    _progressDetail.Text = "Reading persistent references...";
                    return;
                }
                var index = job.Index++;
                var grid = job.Session.CellGrid(index);
                try
                {
                    var r = job.Session.CompileCell(index);
                    if (r.Failed) { job.Failed++; GD.PrintErr($"FAILED cell ({grid.X},{grid.Y}): {r.Error}"); } else if (r.Compiled) job.Compiled++; else job.Empty++;
                }
                catch (Exception ex) { GD.PrintErr($"FAILED cell ({grid.X},{grid.Y}): {ex}"); job.Failed++; }
                PersistManifest(job);
            }
            else if (job.Phase == 2)
            {
                if (job.BucketIndex >= job.Session.BucketCount) { job.Phase = 3; break; }
                var index = job.BucketIndex++;
                var grid = job.Session.BucketGrid(index);
                try { job.Session.CompileBucket(index); }
                catch (Exception ex) { GD.PrintErr($"FAILED bucket ({grid.X},{grid.Y}): {ex.Message}"); }
                PersistManifest(job);
            }
            else break;
        }

        if (job.Phase == 3) { FinishJob(job); return; }
        UpdateJobProgress(job);
    }

    private static void PersistManifest(CompileJob job)
    {
        try { job.Session.PersistManifest(); }
        catch (Exception ex) { GD.PrintErr($"Interim manifest write failed: {ex.Message}"); }
    }

    private void UpdateJobProgress(CompileJob job)
    {
        int total = job.Session.TargetCount + job.Session.BucketCount;
        int done = job.Index + job.BucketIndex;
        double percent = total == 0 ? 0 : 100.0 * done / total;
        _progressBar.Value = percent;

        var elapsed = (Time.GetTicksMsec() - job.StartMs) / 1000.0;
        string eta = done > 0 && done < total ? $", ~{Mathf.RoundToInt(elapsed / done * (total - done))}s left" : "";
        string what = job.Phase == 0 && job.Index > 0 && job.Index <= job.Session.TargetCount
            ? $"cell ({job.Session.CellGrid(job.Index - 1).X},{job.Session.CellGrid(job.Index - 1).Y})"
            : job.Phase == 2 ? "persistent refs" : "finishing";

        _progressDetail.Text = $"{done}/{total}  {what}   compiled {job.Compiled}, empty {job.Empty}, failed {job.Failed}" +
                               $"   {elapsed:0}s elapsed{eta}";
    }

    private void FinishJob(CompileJob job)
    {
        _job = null;
        SetProcess(false);
        try
        {
            _progressBar.Value = 100;
            _progressDetail.Text = "Writing manifest and rescanning...";
            try { if (job.Session.RefreshGroundOcclusionPages() is { } groundAo) GD.Print(groundAo); }
            catch (Exception ex) { GD.PrintErr($"Terrain LOD ground AO failed: {ex.Message}"); }
            job.Session.WriteManifest();
            EditorInterface.Singleton.GetResourceFilesystem().Scan();
            var elapsed = (Time.GetTicksMsec() - job.StartMs) / 1000.0;
            var prefix = job.Cancelled ? "Cancelled -- " : "";
            _statusLabel.Text = $"{prefix}Compiled {job.Compiled}, empty {job.Empty}, failed {job.Failed} in {elapsed:0}s. " +
                                $"Manifest updated for '{job.Session.DirectoryName}'.";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"FAILED: {ex.Message}";
            GD.PrintErr($"Worldspace Panel: {ex}");
        }
        finally
        {
            ShowProgress(false);
            UpdateActionState();
        }
    }

    private void PollHeadless()
    {
        var job = _headless!;
        bool running = OS.IsProcessRunning(job.Pid);

        if (Directory.Exists(job.CellsDirAbs))
        {
            int written = 0;
            foreach (var f in Directory.EnumerateFiles(job.CellsDirAbs, "cell_*.tscn"))
                if (File.GetLastWriteTimeUtc(f) >= job.StartedUtc) written++;
            job.Written = written;
        }

        var elapsed = (Time.GetTicksMsec() - job.StartMs) / 1000.0;
        _progressBar.Value = running ? Math.Min(99.0, 100.0 * job.Written / Math.Max(1, job.UpperBound)) : 100.0;
        _progressDetail.Text = running
            ? $"PID {job.Pid}: {job.Written} cell(s) written (of at most {job.UpperBound})   {elapsed:0}s elapsed"
            : $"Finished: {job.Written} cell(s) written in {elapsed:0}s";

        if (running) return;

        _headless = null;
        SetProcess(false);
        EditorInterface.Singleton.GetResourceFilesystem().Scan();
        _statusLabel.Text = $"Headless compile of '{job.WsDirName}' finished: {job.Written} cell(s) in {elapsed:0}s. " +
                            "Use \"Open Worldspace\" to view it.";
        ShowProgress(false);
        UpdateActionState();
    }

    private void LaunchHeadless(string worldspaceId, int cx, int cy, int radius)
    {
        var userArgs = new List<string>();
        AddEnvironmentArgs(userArgs);
        userArgs.Add("--worldspace"); userArgs.Add(worldspaceId);
        userArgs.Add("--center"); userArgs.Add($"{cx},{cy}");
        userArgs.Add("--radius"); userArgs.Add(radius.ToString());
        AddLayerArgs(userArgs);

        int pid = EditorWorldspacePipeline.StartHeadless(userArgs);

        if (pid <= 0)
        {
            _statusLabel.Text = "Failed to start the headless compiler (see Output).";
            return;
        }

        var wsDirName = HeadlessWorldspaceDirName(worldspaceId);
        _headless = new HeadlessJob
        {
            Pid = pid,
            WsDirName = wsDirName,
            CellsDirAbs = EditorWorldspacePipeline.CellsDirectory(wsDirName),
            UpperBound = (2 * radius + 1) * (2 * radius + 1),
            StartMs = Time.GetTicksMsec(),
            StartedUtc = DateTime.UtcNow.AddSeconds(-2),
            Written = 0,
        };
        _statusLabel.Text = $"Headless compile of '{worldspaceId}' r{radius} running (PID {pid}).";
        ShowProgress(true, $"PID {pid}: starting...", 0);
        SetProcess(true);
        UpdateActionState();
    }

    private string HeadlessWorldspaceDirName(string worldspaceId)
    {
        try
        {
            if (EditorWorldspacePipeline.DirectoryName(worldspaceId) is { } directory) return directory;
        }
        catch (Exception ex) { GD.PrintErr($"Worldspace Panel: {ex.Message}"); }
        return worldspaceId;
    }
}
#endif
