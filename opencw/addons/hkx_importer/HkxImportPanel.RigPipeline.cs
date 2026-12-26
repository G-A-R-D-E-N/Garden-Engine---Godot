#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Core.Hkx;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.Addons.HkxImporter;

public partial class HkxImportPanel
{

    private void BuildRigTab(VBoxContainer p)
    {
        AddTitle(p, "Fallout 4 Character Rig Automated Pipeline");
        p.AddChild(new HSeparator());

        var desc = new Label
        {
            Text = "Builds character and creature rigs from the animation archive scanned on the BA2 Archive Importer tab, together with the mesh archives in the load order. Select which actor types you want to import below, then click Build.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        p.AddChild(desc);

        p.AddChild(new Label { Text = "Select Actor Types to Import:" });

        var selectBtns = new HBoxContainer();
        var allBtn = new Button { Text = "Select All" };
        var noneBtn = new Button { Text = "Select None" };
        selectBtns.AddChild(allBtn);
        selectBtns.AddChild(noneBtn);
        p.AddChild(selectBtns);

        _actorList = new ItemList
        {
            SelectMode = ItemList.SelectModeEnum.Multi,
            CustomMinimumSize = new Vector2(0, 180),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        _actorList.MultiSelected += OnActorListMultiSelected;
        p.AddChild(_actorList);

        allBtn.Pressed += OnSelectAllActorsPressed;
        noneBtn.Pressed += OnSelectNoneActorsPressed;

        p.AddChild(new HSeparator());

        _rigBuildBtn = new Button
        {
            Text = "Build & Package Selected Actor Scenes",
            CustomMinimumSize = new Vector2(300, 44),
        };
        _rigBuildBtn.Pressed += OnRigBuildPressed;
        p.AddChild(_rigBuildBtn);

        _rigLogConsole = new RichTextLabel
        {
            BbcodeEnabled = true,
            CustomMinimumSize = new Vector2(0, 160),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            Text = "[color=#888888]Scan an animation archive on the BA2 Archive Importer tab, then click 'Build' to run.[/color]\n"
        };
        p.AddChild(_rigLogConsole);
    }

    private void LogRig(string msg) => _rigLogConsole.AppendText(msg + "\n");

    private void OnSelectAllActorsPressed()
    {
        _updatingList = true;
        try
        {
            int count = _actorList.ItemCount;
            for (int i = 0; i < count; i++)
            {
                _actorList.Select(i, false);
                string actor = _actorList.GetItemText(i);
                _selectedActors.Add(actor);
            }
        }
        finally
        {
            _updatingList = false;
        }
    }

    private void OnSelectNoneActorsPressed()
    {
        _updatingList = true;
        try
        {
            _actorList.DeselectAll();
            _selectedActors.Clear();
        }
        finally
        {
            _updatingList = false;
        }
    }

    private void OnActorListMultiSelected(long index, bool selected)
    {
        if (_updatingList) return;
        string actor = _actorList.GetItemText((int)index);
        if (selected)
        {
            _selectedActors.Add(actor);
        }
        else
        {
            _selectedActors.Remove(actor);
        }
    }

    private void RefreshActorList()
    {
        var actors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _currentBa2Entries)
        {
            if (ActorEntryRouting.ActorOf(entry.RelativePath) is { } actorName
                && !string.IsNullOrEmpty(actorName)
                && !RigSceneAssembler.IsAssetsSubfolder(actorName))
                actors.Add(actorName);
        }
        _availableActors = actors.OrderBy(a => a).ToList();
        if (_actorList != null)
        {
            _actorList.Clear();
            _selectedActors.Clear();
            var defaultActor = ActorEntryRouting.DefaultActor(_availableActors, ActorEntryRouting.ActorOf(RigSceneAssembler.CharacterAssetsDir));
            foreach (var actor in _availableActors)
            {
                int idx = _actorList.AddItem(actor);
                if (defaultActor != null && actor.Equals(defaultActor, StringComparison.OrdinalIgnoreCase))
                {
                    _actorList.Select(idx);
                    _selectedActors.Add(actor);
                }
            }
        }
    }

    private void OnRigBuildPressed()
    {
        if (_selectedActors.Count == 0)
        {
            LogRig("[color=#ff7777]Error: Please select at least one actor type to import.[/color]");
            return;
        }

        var scanned = _scannedBa2;
        if (scanned == null || !scanned.Matches(_ba2PathEdit.Text.Trim()))
        {
            LogRig("[color=#ff7777]Error: The animation archive on the BA2 Archive Importer tab has not been scanned, or it changed since the scan. Scan it again, then rebuild.[/color]");
            return;
        }

        string dataDir = Path.GetDirectoryName(scanned.ArchivePath) ?? "";
        var meshBa2s = EditorArchiveResolver.MeshArchives(new[] { Path.GetFileName(scanned.ArchivePath) });
        if (meshBa2s.Count == 0)
        {
            LogRig($"[color=#ff7777]Error: No mesh archive in the load order could be found for {Path.GetFileName(scanned.ArchivePath)} in {dataDir}.[/color]");
            return;
        }

        if (!TryBeginBuild())
        {
            LogRig("[color=#ff7777]A build is already running; wait for it to finish.[/color]");
            return;
        }

        _rigLogConsole.Clear();
        LogRig("[color=#a8e6a3]Starting multi-actor Character Rig Pipeline build...[/color]");

        try
        {
            BuildMultiActorPipeline(dataDir, scanned, meshBa2s, new List<string>(_selectedActors), LogRigDeferred);
        }
        catch (Exception ex) when (EditorHkxPipeline.IsDegraded(ex))
        {
            LogRig("[color=#ff5555]======== BEHAVIOUR CONVERTER DEGRADED - IMPORT ABORTED ========[/color]");
            LogRig($"[color=#ff5555]{ex.Message}[/color]");
            LogRig("[color=#ff5555]No AnimationTree was written. Nothing was partially converted.[/color]");
            EndBuild();
        }
        catch (Exception ex)
        {
            LogRig($"[color=#ff7777]Rig Build failed: {ex.Message}[/color]\n{ex.StackTrace}");
            EndBuild();
        }
    }

    private void BuildMultiActorPipeline(string dataDir, Ba2ScanIdentity animIdentity, List<string> meshBa2s, List<string> selectedActors, Action<string> log)
    {
        int expectedScenes = selectedActors.Sum(a => RigSceneAssembler.IsHumanoidActorFolder(a) ? RigSceneAssembler.PlayerGenders.Length : 1);
        var report = new RigBuildReport(expectedScenes);

        System.Threading.Tasks.Task.Run(() =>
        {
            string? stagingDir = null;
            string? fatal = null;
            try
            {
                stagingDir = StagingDirectory.Create("FO4ActorBuild_");
                var request = new RigBuildRequest(stagingDir, dataDir, animIdentity, meshBa2s, selectedActors, new RigBuildSink(report, log, DeferredProgress()));
                RigBuildJobs.RunRigBuild(request);
            }
            catch (Exception ex)
            {
                fatal = ex.Message;
            }

            Callable.From(() => CompleteBuild(stagingDir, report, fatal, "Multi-actor character rig build", log)).CallDeferred();
        });
    }

    private void BuildTestTab(VBoxContainer p)
    {
        AddTitle(p, "Locomotion Rig One-Click Tester");
        p.AddChild(new HSeparator());

        var desc = new Label
        {
            Text = "Extracts the human skeleton, body, hands, behavior graph (humanbehavior.hkx), and locomotion animations (mt_idle, mt_walkforward, mt_runforward) from Fallout 4 installation, and packages them into a fully bound scene in the local asset cache.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        p.AddChild(desc);

        _testBuildBtn = new Button
        {
            Text = "Build & Link Complete Player Scene",
            CustomMinimumSize = new Vector2(280, 44),
        };
        _testBuildBtn.Pressed += OnTestBuildPressed;
        p.AddChild(_testBuildBtn);

        _testLogConsole = new RichTextLabel
        {
            BbcodeEnabled = true,
            CustomMinimumSize = new Vector2(0, 160),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            Text = "[color=#888888]Locating Fallout 4 and scanning archives... Click 'Build' to run.[/color]\n"
        };
        p.AddChild(_testLogConsole);
    }

    private void LogTest(string msg) => _testLogConsole.AppendText(msg + "\n");

    private void OnTestBuildPressed()
    {
        if (!TryBeginBuild())
        {
            LogTest("[color=#ff7777]A build is already running; wait for it to finish.[/color]");
            return;
        }
        _testLogConsole.Clear();
        LogTest("[color=#a8e6a3]Starting 1-Click Player Rig assembly...[/color]");

        try
        {
            string? fo4Root = EditorHkxPipeline.Fo4InstallRoot();
            if (string.IsNullOrEmpty(fo4Root) || !Directory.Exists(fo4Root))
            {
                LogTest("[color=#ff7777]Error: Fallout 4 installation directory not found.[/color]");
                EndBuild();
                return;
            }

            string dataDir = Path.Combine(fo4Root, "Data");
            var animArchives = EditorArchiveResolver.AnimationArchives();
            var meshArchives = EditorArchiveResolver.MeshArchives(animArchives.Select(Path.GetFileName).ToList());
            if (animArchives.Count == 0 || meshArchives.Count == 0)
            {
                LogTest($"[color=#ff7777]Error: Required archives not found in {dataDir}. Make sure animation and mesh archives exist in the load order.[/color]");
                EndBuild();
                return;
            }
            var animIdentity = Ba2ScanIdentity.Of(animArchives[0]);
            if (animIdentity == null)
            {
                LogTest($"[color=#ff7777]Error: Required archives not found in {dataDir}.[/color]");
                EndBuild();
                return;
            }
            BuildSharedPipeline(dataDir, animIdentity, meshArchives, LogTestDeferred);
        }
        catch (Exception ex) when (EditorHkxPipeline.IsDegraded(ex))
        {
            LogTest("[color=#ff5555]======== BEHAVIOUR CONVERTER DEGRADED - IMPORT ABORTED ========[/color]");
            LogTest($"[color=#ff5555]{ex.Message}[/color]");
            LogTest("[color=#ff5555]No AnimationTree was written. Nothing was partially converted.[/color]");
            EndBuild();
        }
        catch (Exception ex)
        {
            LogTest($"[color=#ff7777]Assembly failed: {ex.Message}[/color]\n{ex.StackTrace}");
            EndBuild();
        }
    }

    private void BuildSharedPipeline(string dataDir, Ba2ScanIdentity animIdentity, List<string> meshBa2s, Action<string> log)
    {
        var report = new RigBuildReport(RigSceneAssembler.PlayerGenders.Length);

        System.Threading.Tasks.Task.Run(() =>
        {
            string? stagingDir = null;
            string? fatal = null;
            try
            {
                stagingDir = StagingDirectory.Create("FO4TestPlayer_");
                RigBuildJobs.RunPlayerBuild(stagingDir, dataDir, animIdentity, meshBa2s, report, log, DeferredProgress());
            }
            catch (Exception ex)
            {
                fatal = ex.Message;
            }

            Callable.From(() => CompleteBuild(stagingDir, report, fatal, "One-click player build", log)).CallDeferred();
        });
    }
}
#endif
