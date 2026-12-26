#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core.Ba2;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.Addons.HkxImporter;

public partial class HkxImportPanel
{
    private void BuildBa2Tab(VBoxContainer p)
    {
        AddTitle(p, "Extract & Import Animations From Fallout 4 BA2 Archives");
        p.AddChild(new HSeparator());

        _ba2PathEdit = CreateFileRow(p, "BA2 Archive:", "PickBa2File", "Select an animation archive from the load order");
        _ba2PathEdit.Text = FindDefaultBa2Path();
        _ba2PathEdit.TextChanged += OnBa2PathChanged;

        var scanRow = new HBoxContainer();
        _loadBa2Btn = new Button { Text = "Scan BA2 for HKX Entries", CustomMinimumSize = new Vector2(180, 30) };
        _loadBa2Btn.Pressed += OnLoadBa2Pressed;
        scanRow.AddChild(_loadBa2Btn);
        p.AddChild(scanRow);

        p.AddChild(new HSeparator());

        var filterRow = new HBoxContainer();
        filterRow.AddChild(new Label { Text = "Filter:", CustomMinimumSize = new Vector2(50, 0) });
        _searchFilterEdit = new LineEdit
        {
            PlaceholderText      = "Type to filter entries (e.g. walk, idle, human)...",
            SizeFlagsHorizontal  = Control.SizeFlags.ExpandFill,
        };
        _searchFilterEdit.TextChanged += _ => PopulateBa2List();
        filterRow.AddChild(_searchFilterEdit);

        var selectAllBtn = new Button { Text = "Select All" };
        selectAllBtn.Pressed += OnSelectAllPressed;
        filterRow.AddChild(selectAllBtn);

        var deselectAllBtn = new Button { Text = "Deselect All" };
        deselectAllBtn.Pressed += OnDeselectAllPressed;
        filterRow.AddChild(deselectAllBtn);

        p.AddChild(filterRow);

        _ba2HkxList = new ItemList
        {
            SelectMode        = ItemList.SelectModeEnum.Multi,
            CustomMinimumSize = new Vector2(0, 150),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        _ba2HkxList.MultiSelected += OnBa2HkxListMultiSelected;
        p.AddChild(_ba2HkxList);

        var ba2Opts = new HBoxContainer();
        _autoSkeletonBox    = MakeCheckBox("Save matching skeleton scene", true);
        _autoSkeletonBox.TooltipText = "The matching skeleton.hkx is always read to convert the animation; this only controls whether its scene is saved.";
        _ba2PreserveDirsBox = MakeCheckBox("Preserve FO4 dirs", true);
        _ba2ExportAnimLibBox= MakeCheckBox("Export AnimLib (.res)", true);
        ba2Opts.AddChild(_autoSkeletonBox);
        ba2Opts.AddChild(_ba2PreserveDirsBox);
        ba2Opts.AddChild(_ba2ExportAnimLibBox);
        p.AddChild(ba2Opts);

        _ba2TargetResDir = CreateFileRow(p, "Output Res Dir:", "PickBa2OutDir", "Godot target (e.g. res://)");
        _ba2TargetResDir.Text = EditorAssetCache.Root;

        _importBa2AnimBtn = new Button
        {
            Text = "Extract & Import Selected Animation(s)",
            CustomMinimumSize = new Vector2(240, 36),
        };
        _importBa2AnimBtn.Pressed += OnImportBa2Pressed;
        p.AddChild(_importBa2AnimBtn);

        _ba2LogConsole = new RichTextLabel
        {
            BbcodeEnabled     = true,
            CustomMinimumSize = new Vector2(0, 100),
            Text              = "[color=#888888]Select a .ba2 archive then click 'Scan BA2 for HKX Entries'.[/color]\n",
        };
        p.AddChild(_ba2LogConsole);
    }

    private void OnLoadBa2Pressed()
    {
        ScanBa2(_ba2PathEdit.Text.Trim(), true);
    }

    private void ScanBa2(string path, bool announce)
    {
        ClearScan();
        if (string.IsNullOrWhiteSpace(path))
        {
            if (announce) LogBa2("[color=#ff7777]BA2 file not found.[/color]");
            return;
        }

        int generation = _scanGeneration;
        if (announce) LogBa2($"Scanning [color=#e6c8a3]{Path.GetFileName(path)}[/color]...");
        System.Threading.Tasks.Task.Run(() =>
        {
            var identity = Ba2ScanIdentity.Of(path);
            var scan = identity == null ? null : EditorBa2Pipeline.ScanHkx(identity.ArchivePath);
            Callable.From(() => ApplyScan(generation, announce, identity, scan)).CallDeferred();
        });
    }

    private void ApplyScan(int generation, bool announce, Ba2ScanIdentity? identity, EditorBa2Scan<EditorHkxEntry>? scan)
    {
        if (!GodotObject.IsInstanceValid(this) || !Ba2ScanApplyGate.ShouldApply(generation, _scanGeneration)) return;
        if (identity == null || scan == null)
        {
            if (announce) LogBa2("[color=#ff7777]BA2 file not found.[/color]");
            return;
        }
        if (!scan.Succeeded)
        {
            LogBa2($"[color=#ff7777]Scan failed: {scan.Error}[/color]");
            return;
        }

        _scannedBa2 = identity;
        _selectedEntries.Clear();
        _currentBa2Entries = scan.Entries;
        if (announce)
        {
            LogBa2($"Found [color=#a8e6a3]{_currentBa2Entries.Count}[/color] HKX entries " +
                   $"({_currentBa2Entries.Count(e => !e.IsSkeleton)} animations, " +
                   $"{_currentBa2Entries.Count(e => e.IsSkeleton)} skeletons).");
        }
        PopulateBa2List();
        RefreshActorList();
    }

    private void ClearScan()
    {
        _scanGeneration++;
        _scannedBa2 = null;
        _selectedEntries.Clear();
        _currentBa2Entries = new List<EditorHkxEntry>();
        PopulateBa2List();
        RefreshActorList();
    }

    private void OnBa2PathChanged(string text)
    {
        if (_scannedBa2 != null && !_scannedBa2.Matches(text.Trim()))
        {
            ClearScan();
        }
        else
        {
            _scanGeneration++;
        }
    }

    private void PopulateBa2List()
    {
        _updatingList = true;
        try
        {
            _ba2HkxList.Clear();
            string f = _searchFilterEdit.Text.Trim().ToLowerInvariant();
            int itemIndex = 0;
            foreach (var e in _currentBa2Entries)
            {
                if (e.IsSkeleton) continue;
                if (!string.IsNullOrEmpty(f) && !e.RelativePath.ToLowerInvariant().Contains(f)) continue;
                _ba2HkxList.AddItem(e.RelativePath);
                if (_selectedEntries.Contains(e.RelativePath))
                {
                    _ba2HkxList.Select(itemIndex, false);
                }
                itemIndex++;
            }
        }
        finally
        {
            _updatingList = false;
        }
    }

    private void OnImportBa2Pressed()
    {
        string ba2Text = _ba2PathEdit.Text.Trim();
        var scanned = _scannedBa2;
        if (scanned == null || !scanned.Matches(ba2Text))
        {
            LogBa2("[color=#ff7777]The archive has not been scanned, or it changed since the scan. Click 'Scan BA2 for HKX Entries' first.[/color]");
            return;
        }
        string ba2 = scanned.ArchivePath;

        if (_selectedEntries.Count == 0) { LogBa2("[color=#ff7777]Select at least one animation from the list.[/color]"); return; }

        string targetRes = OrDefault(_ba2TargetResDir.Text, EditorAssetCache.Root);
        var job = new Ba2ImportJob(
            ba2,
            new List<string>(_selectedEntries),
            new List<EditorHkxEntry>(_currentBa2Entries),
            targetRes,
            ProjectSettings.GlobalizePath(targetRes),
            _autoSkeletonBox.ButtonPressed,
            _ba2PreserveDirsBox.ButtonPressed,
            _ba2ExportAnimLibBox.ButtonPressed);

        _importBa2AnimBtn.Disabled = true;
        LogBa2($"Importing [color=#a8e6a3]{job.Entries.Count}[/color] animation(s) via " +
               "[color=#e6c8a3]Radicle[/color]...");

        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                Ba2AnimationImport.Run(job, LogBa2Deferred);
            }
            finally
            {
                Callable.From(FinishBa2Import).CallDeferred();
            }
        });
    }

    private void FinishBa2Import()
    {
        if (!GodotObject.IsInstanceValid(this)) return;
        EditorInterface.Singleton.GetResourceFilesystem().Scan();
        _importBa2AnimBtn.Disabled = false;
    }

    private void OnSelectAllPressed()
    {
        _updatingList = true;
        try
        {
            int count = _ba2HkxList.ItemCount;
            for (int i = 0; i < count; i++)
            {
                _ba2HkxList.Select(i, false);
                string path = _ba2HkxList.GetItemText(i);
                _selectedEntries.Add(path);
            }
        }
        finally
        {
            _updatingList = false;
        }
    }

    private void OnDeselectAllPressed()
    {
        _updatingList = true;
        try
        {
            int count = _ba2HkxList.ItemCount;
            for (int i = 0; i < count; i++)
            {
                string path = _ba2HkxList.GetItemText(i);
                _selectedEntries.Remove(path);
            }
            _ba2HkxList.DeselectAll();
        }
        finally
        {
            _updatingList = false;
        }
    }

    private void OnBa2HkxListMultiSelected(long index, bool selected)
    {
        if (_updatingList) return;
        string path = _ba2HkxList.GetItemText((int)index);
        if (selected)
        {
            _selectedEntries.Add(path);
        }
        else
        {
            _selectedEntries.Remove(path);
        }
    }
}
#endif
