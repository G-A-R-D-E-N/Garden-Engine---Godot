#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Editor.Assets;
using OpenCommonwealth.Editor.Forms;
using OpenCommonwealth.Editor.Studio;
using OpenCommonwealth.Editor.World3D;
using OpenCommonwealth.Editor.Worldbuilding;
using OpenCommonwealth.Studio.Assets;
using OpenCommonwealth.Studio.Forms;
using OpenCommonwealth.Studio.ImportPipeline;
using OpenCommonwealth.Studio.Narrative;
using OpenCommonwealth.Studio.NativeMods;
using OpenCommonwealth.Studio.Scripting;
using OpenCommonwealth.Studio.VanillaBackport;
using OpenCommonwealth.Studio.World;
using OpenCommonwealth.Studio.Worldbuilding;

namespace OpenCommonwealth.Studio;

/// <summary>
/// Registers all built-in Garden Studio docks, holds their live references,
/// and wires shared cross-panel callbacks (Undo/Redo journal, Save, Active Plugin,
/// and Active Mod Folder context syncing).
/// </summary>
internal sealed class GardenStudioPanelRegistrar
{
    public DataFilesPanel? DataFilesPanel { get; private set; }
    public ObjectWindowDock? ObjectWindowDock { get; private set; }
    public RecordStudioDock? RecordStudioDock { get; private set; }
    public MastersAndCleanDock? MastersDock { get; private set; }
    public LevelDesignDock? LevelDesignDock { get; private set; }
    public CellPropertiesDock? CellPropertiesDock { get; private set; }
    public TerrainAndNavmeshDock? TerrainAndNavmeshDock { get; private set; }
    public WeatherPrevisLodDock? WeatherPrevisLodDock { get; private set; }
    public AssetContentDrawerDock? AssetDrawerDock { get; private set; }
    public NifHkxSwfStudioDock? NifStudioDock { get; private set; }
    public GardenModManagerDock? GardenModManagerDock { get; private set; }
    public GodotLiveToolsDock? GodotLiveToolsDock { get; private set; }
    public StudioWelcomeDock? WelcomeDock { get; private set; }
    public BlenderImportDock? BlenderImportDock { get; private set; }
    public VanillaBackportDock? VanillaBackportDock { get; private set; }

    private EditJournal? _journal;
    private string? _lastActivePluginPath;
    private string? _lastActiveModDir;

    public void RegisterAll(
        Dictionary<string, StudioPanelDescriptor> target,
        Func<StudioSelectionBus?> getBus,
        Func<Radicle.Interop.RadicleEnvironment?> getEnvironment,
        Func<StudioWorkspaceId> getActiveWorkspace,
        Action<IReadOnlyList<SchemaFieldEdit>> onRecordSaveRequested,
        Action<RecordCopyPlan> onRecordCopyRequested,
        Action<CellWorldPropertiesModel> onCellSaveRequested,
        Action onValidateRequested,
        Action<string> onFocusPanel,
        Action<StudioWorkspaceId> onActivateWorkspace)
    {
        target[GardenStudioPlugin.DataFilesPanelId] = new StudioPanelDescriptor
        {
            Id = GardenStudioPlugin.DataFilesPanelId,
            Title = "Data Files",
            IconName = "records",
            FallbackEditorIcon = "FileList",
            Category = StudioCategory.RecordsData,
            DefaultSlot = EditorDock.DockSlot.RightUl,
            Workspaces =
            [
                StudioWorkspaceId.FormsAndData,
                StudioWorkspaceId.LevelDesign,
                StudioWorkspaceId.AssetsAndPackaging,
            ],
            Factory = () =>
            {
                DataFilesPanel = new DataFilesPanel();
                return DataFilesPanel;
            },
            Order = 10,
        };

        RegisterWrapped<ObjectWindowDock>(target, ObjectWindowDock.CreateDescriptor(), dock =>
        {
            ObjectWindowDock = dock;
            dock.RecordSelected += record => getBus()?.SelectForm(record.Key.ToString());
            dock.RecordActivated += record =>
            {
                getBus()?.SelectForm(record.Key.ToString());
                onFocusPanel(RecordStudioDock.PanelId);
            };
        });

        RegisterWrapped<RecordStudioDock>(target, RecordStudioDock.CreateDescriptor(), dock =>
        {
            RecordStudioDock = dock;
            dock.SetEditJournal(_journal);
            dock.SaveRequested += onRecordSaveRequested;
            dock.CopyRequested += onRecordCopyRequested;
        });

        RegisterWrapped<MastersAndCleanDock>(target, MastersAndCleanDock.CreateDescriptor(), dock =>
        {
            MastersDock = dock;
            dock.ValidateRequested += onValidateRequested;
        });

        // Phase 3: World / Level Design
        RegisterWrapped<LevelDesignDock>(target, LevelDesignDock.CreateDescriptor(), dock =>
        {
            LevelDesignDock = dock;
        });

        RegisterWrapped<CellPropertiesDock>(target, CellPropertiesDock.CreateDescriptor(), dock =>
        {
            CellPropertiesDock = dock;
            dock.SetEditJournal(_journal);
            dock.SaveRequested += onCellSaveRequested;
        });

        // Phase 4: Worldbuilding
        RegisterWrapped<TerrainAndNavmeshDock>(target, TerrainAndNavmeshDock.CreateDescriptor(), dock =>
        {
            TerrainAndNavmeshDock = dock;
            dock.SetEditJournal(_journal);
        });

        RegisterWrapped<WeatherPrevisLodDock>(target, WeatherPrevisLodDock.CreateDescriptor(), dock =>
        {
            WeatherPrevisLodDock = dock;
            dock.PrevisAuditRequested += () =>
            {
                var env = getEnvironment();
                if (env != null)
                    PopulatePrevisAuditFromEnvironment(env);
            };
        });

        // Phase 5A: Narrative
        RegisterDescriptor(target, QuestStudioDock.CreateDescriptor());
        RegisterDescriptor(target, DialogueStudioDock.CreateDescriptor());
        RegisterDescriptor(target, SceneTimelineDock.CreateDescriptor());

        // Phase 5B: Scripting
        RegisterDescriptor(target, PapyrusStudioDock.CreateDescriptor());
        RegisterDescriptor(target, BlueprintGraphDock.CreateDescriptor());
        RegisterDescriptor(target, BehaviorGraphStudioDock.CreateDescriptor());

        // Phase 6: Assets & Packaging
        RegisterWrapped<AssetContentDrawerDock>(target, AssetContentDrawerDock.CreateDescriptor(), dock =>
        {
            AssetDrawerDock = dock;
            dock.RefreshRequested += () =>
            {
                var env = getEnvironment();
                if (env != null)
                    PopulateAssetDrawerFromEnvironment(env);
            };
            dock.AssetSelected += entry =>
            {
                if (entry.Kind == AssetKind.Mesh)
                    NifStudioDock?.LoadRealNifPreview(entry.VirtualPath);
            };
            dock.AssetActivated += entry =>
            {
                if (entry.Kind == AssetKind.Mesh)
                {
                    NifStudioDock?.LoadRealNifPreview(entry.VirtualPath);
                    onFocusPanel(NifHkxSwfStudioDock.PanelId);
                }
            };
        });

        RegisterWrapped<NifHkxSwfStudioDock>(target, NifHkxSwfStudioDock.CreateDescriptor(), dock =>
        {
            NifStudioDock = dock;
        });
        RegisterDescriptor(target, ArchiveAudioPackageDock.CreateDescriptor());

        // Native Garden Mods & Live Godot Authoring
        RegisterWrapped<GardenModManagerDock>(target, GardenModManagerDock.CreateDescriptor(), dock =>
        {
            GardenModManagerDock = dock;
            dock.ActiveModChanged += dir =>
            {
                _lastActiveModDir = dir;
                GodotLiveToolsDock?.SetActiveModDirectory(dir);
                BlenderImportDock?.SetActiveModDirectory(dir);
                VanillaBackportDock?.SetContext(_lastActivePluginPath, dir);
            };
            if (!string.IsNullOrWhiteSpace(dock.ActiveModDirectory))
            {
                _lastActiveModDir = dock.ActiveModDirectory;
                GodotLiveToolsDock?.SetActiveModDirectory(dock.ActiveModDirectory);
                BlenderImportDock?.SetActiveModDirectory(dock.ActiveModDirectory);
                VanillaBackportDock?.SetContext(_lastActivePluginPath, dock.ActiveModDirectory);
            }
        });

        RegisterWrapped<GodotLiveToolsDock>(target, GodotLiveToolsDock.CreateDescriptor(), dock =>
        {
            GodotLiveToolsDock = dock;
            if (!string.IsNullOrWhiteSpace(GardenModManagerDock?.ActiveModDirectory))
                dock.SetActiveModDirectory(GardenModManagerDock.ActiveModDirectory);
        });

        RegisterWrapped<StudioWelcomeDock>(target, StudioWelcomeDock.CreateDescriptor(), dock =>
        {
            WelcomeDock = dock;
            dock.SetWorkspaceTip(getActiveWorkspace());
            dock.QuickActionTriggered += action =>
            {
                if (Enum.TryParse<StudioWorkspaceId>(action.TargetWorkspaceId, ignoreCase: true, out var targetWs))
                    onActivateWorkspace(targetWs);
                if (!string.IsNullOrWhiteSpace(action.TargetPanelId))
                    onFocusPanel(action.TargetPanelId);
            };
        });

        RegisterWrapped<BlenderImportDock>(target, BlenderImportDock.CreateDescriptor(), dock =>
        {
            BlenderImportDock = dock;
            if (!string.IsNullOrWhiteSpace(GardenModManagerDock?.ActiveModDirectory))
                dock.SetActiveModDirectory(GardenModManagerDock.ActiveModDirectory);
        });

        // Vanilla Fallout 4 Backport Studio
        RegisterWrapped<VanillaBackportDock>(target, VanillaBackportDock.CreateDescriptor(), dock =>
        {
            VanillaBackportDock = dock;
            if (!string.IsNullOrWhiteSpace(_lastActivePluginPath) || !string.IsNullOrWhiteSpace(_lastActiveModDir))
                dock.SetContext(_lastActivePluginPath, _lastActiveModDir);
        });
    }

    public void BindJournal(EditJournal? journal)
    {
        _journal = journal;
        RecordStudioDock?.SetEditJournal(journal);
        CellPropertiesDock?.SetEditJournal(journal);
        TerrainAndNavmeshDock?.SetEditJournal(journal);
    }

    public void SyncVanillaBackportContext(string? activePluginPath, string? activeModDir)
    {
        _lastActivePluginPath = activePluginPath;
        if (!string.IsNullOrWhiteSpace(activeModDir))
            _lastActiveModDir = activeModDir;
        VanillaBackportDock?.SetContext(_lastActivePluginPath, _lastActiveModDir);
    }

    public void Clear()
    {
        DataFilesPanel = null;
        ObjectWindowDock = null;
        RecordStudioDock = null;
        MastersDock = null;
        LevelDesignDock = null;
        CellPropertiesDock = null;
        TerrainAndNavmeshDock = null;
        WeatherPrevisLodDock = null;
        AssetDrawerDock = null;
        NifStudioDock = null;
        GardenModManagerDock = null;
        GodotLiveToolsDock = null;
        WelcomeDock = null;
        BlenderImportDock = null;
        VanillaBackportDock = null;
        _journal = null;
    }

    public void PopulateAssetDrawerFromEnvironment(Radicle.Interop.RadicleEnvironment env)
    {
        if (AssetDrawerDock == null) return;
        const int maxEntries = 1500;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<AssetEntry>();
        var modelSigs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "STAT", "WEAP", "ARMO" };

        for (int i = 0; i < env.Plugins.Count && entries.Count < maxEntries; i++)
        {
            string sourcePlugin = env.Plugins[i].Filename;
            foreach (var rec in env.PluginRecords(i))
            {
                if (entries.Count >= maxEntries) break;
                var info = env.Info(rec);
                if (info.Deleted || !modelSigs.Contains(info.Signature)) continue;

                string? modelPath = env.PrimaryModelPath(rec);
                if (string.IsNullOrWhiteSpace(modelPath)) continue;

                string normalized = modelPath.Replace('\\', '/').TrimStart('/');
                if (!normalized.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase))
                    normalized = "meshes/" + normalized;
                if (!seen.Add(normalized)) continue;

                var kind = AssetDrawerModel.ClassifyKind(normalized);
                entries.Add(new AssetEntry(
                    VirtualPath: normalized,
                    SourceArchive: sourcePlugin,
                    Kind: kind,
                    SizeBytes: 0UL,
                    Category: AssetDrawerModel.ClassifyCategory(kind)));
            }
        }

        AssetDrawerDock.SetAssets(entries);

        // Auto-load a real Fallout 4 3D model into NIF Studio so the preview viewport shows a live asset right away.
        if (NifStudioDock != null && NifStudioDock.NifModel.Nodes.Count == 0)
        {
            var preferredKeywords = new[] { "10mm", "pipboy", "nukacola", "laser", "weapon", "armor", "helmet", "chair" };
            var meshEntries = entries.Where(e => e.Kind == AssetKind.Mesh && e.VirtualPath.EndsWith(".nif", StringComparison.OrdinalIgnoreCase)).ToList();
            bool loaded = false;
            foreach (string kw in preferredKeywords)
            {
                var match = meshEntries.FirstOrDefault(e => e.VirtualPath.Contains(kw, StringComparison.OrdinalIgnoreCase));
                if (match != null && NifStudioDock.LoadRealNifPreview(match.VirtualPath))
                {
                    loaded = true;
                    break;
                }
            }
            if (!loaded)
            {
                foreach (var entry in meshEntries.Take(12))
                {
                    if (NifStudioDock.LoadRealNifPreview(entry.VirtualPath))
                        break;
                }
            }
        }
    }

    public void PopulatePrevisAuditFromEnvironment(Radicle.Interop.RadicleEnvironment env)
    {
        if (WeatherPrevisLodDock == null) return;
        const int maxCells = 500;
        var byKey = new Dictionary<Radicle.Interop.FormKey, (string EditorId, bool Overridden, string LastPlugin)>();

        for (int i = 0; i < env.Plugins.Count; i++)
        {
            string pluginName = env.Plugins[i].Filename;
            foreach (var rec in env.PluginRecords(i))
            {
                var info = env.Info(rec);
                if (info.Deleted || !string.Equals(info.Signature, "CELL", StringComparison.OrdinalIgnoreCase)) continue;
                bool exists = byKey.ContainsKey(info.FormKey);
                if (!exists && byKey.Count >= maxCells) continue;
                string edid = !string.IsNullOrWhiteSpace(info.EditorId)
                    ? info.EditorId
                    : (exists ? byKey[info.FormKey].EditorId : string.Empty);
                byKey[info.FormKey] = (edid, exists, pluginName);
            }
        }

        var rows = byKey.Select(kv =>
        {
            var status = PrevisLodStudioModel.ClassifyCell(
                hasPrecombine: true,
                hasPrevis: true,
                modifiedByLaterPlugin: kv.Value.Overridden,
                timestampMismatch: false);
            return new PrevisCellAuditRow(
                CellFormKey: kv.Key,
                CellEditorId: kv.Value.EditorId,
                Status: status,
                BreakingPlugin: kv.Value.Overridden ? kv.Value.LastPlugin : string.Empty,
                TimestampMismatch: false);
        }).ToList();

        WeatherPrevisLodDock.PrevisLodModel.SetAuditRows(rows);
    }

    public static readonly HashSet<string> PlacedOnlySignatures = new(StringComparer.OrdinalIgnoreCase)
    {
        "REFR", "ACHR", "LAND", "NAVM", "PGRE", "PHZD", "PMIS", "PBAR", "PBEA", "PCON", "PFLA",
    };

    public static ObjectWindowIndex BuildObjectWindowIndex(
        Radicle.Interop.RadicleEnvironment env,
        string? activeName)
    {
        var byKey = new Dictionary<Radicle.Interop.FormKey, ObjectWindowRecord>();
        for (int i = 0; i < env.Plugins.Count; i++)
        {
            string pluginName = env.Plugins[i].Filename;
            bool isActive = !string.IsNullOrEmpty(activeName)
                && string.Equals(pluginName, activeName, StringComparison.OrdinalIgnoreCase);

            foreach (var rec in env.PluginRecords(i))
            {
                var info = env.Info(rec);
                if (info.Deleted || PlacedOnlySignatures.Contains(info.Signature)) continue;
                bool isOverride = byKey.ContainsKey(info.FormKey);
                byKey[info.FormKey] = new ObjectWindowRecord(
                    Key: info.FormKey,
                    Signature: info.Signature,
                    EditorId: info.EditorId ?? string.Empty,
                    DisplayName: info.NameText ?? string.Empty,
                    PluginName: pluginName,
                    IsModified: isActive,
                    IsOverride: isOverride);
            }
        }

        var index = new ObjectWindowIndex();
        index.AddRange(byKey.Values);
        return index;
    }

    public static bool TryParseFormKey(string text, out Radicle.Interop.FormKey key)
    {
        key = default;
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon >= text.Length - 1) return false;
        if (!uint.TryParse(text[..colon], System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out uint localId))
            return false;
        key = new Radicle.Interop.FormKey(text[(colon + 1)..], localId);
        return true;
    }

    public void PopulateSelectedForm(
        Radicle.Interop.RadicleEnvironment? env,
        string? formKey,
        string? activePluginName)
    {
        var recordDock = RecordStudioDock;
        if (string.IsNullOrWhiteSpace(formKey) || recordDock == null) return;
        recordDock.SetActivePlugin(activePluginName ?? string.Empty);

        if (env == null || !TryParseFormKey(formKey, out var parsedKey)) return;

        var versions = env.Versions(parsedKey);
        if (versions.Count == 0) return;

        var winnerInfo = env.Info(versions[^1]);
        var schema = Radicle.Interop.RecordFieldSchemaEx.For(winnerInfo.Signature);
        var pluginVersions = new List<RecordPluginVersion>(versions.Count);
        var winnerFields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        for (int v = 0; v < versions.Count; v++)
        {
            var rec = versions[v];
            var info = env.Info(rec);
            string pluginName = info.PluginIndex >= 0 && info.PluginIndex < env.Plugins.Count
                ? env.Plugins[info.PluginIndex].Filename
                : info.FormKey.Plugin;
            var fieldMap = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["EditorID"] = info.EditorId ?? string.Empty,
                ["Name"] = info.NameText ?? string.Empty,
            };

            foreach (var entry in schema)
            {
                string? val = null;
                try { val = env.GetField(rec, entry.Path); }
                catch { /* Field not present on this version */ }
                fieldMap[entry.Path] = val;
            }

            bool isWinner = v == versions.Count - 1;
            if (isWinner) winnerFields = fieldMap;
            pluginVersions.Add(new RecordPluginVersion(
                PluginName: pluginName,
                LoadOrderIndex: info.PluginIndex,
                IsWinner: isWinner,
                Fields: fieldMap));
        }

        string winningPlugin = pluginVersions[^1].PluginName;
        var matrix = ConflictMatrixModel.Build(parsedKey, winnerInfo.Signature, pluginVersions);
        var form = SchemaFormModel.FromSchemaEntries(
            parsedKey, winnerInfo.Signature, winningPlugin, schema, winnerFields);
        recordDock.SetConflictMatrix(matrix);
        recordDock.SetFormModel(form);
    }

    public void SyncMastersDock(
        Radicle.Interop.RadicleEnvironment? env,
        ActivePluginSession? session)
    {
        if (MastersDock == null) return;
        string? activeName = session?.ActivePluginName;
        bool isLight = session?.IsActiveLight ?? false;
        bool isReadOnly = activeName == null || ActivePluginSession.IsProtectedPlugin(activeName);

        IReadOnlyList<MasterRowInfo> masters = [];
        if (env != null && activeName != null)
        {
            var present = new HashSet<string>(env.Plugins.Select(p => p.Filename), StringComparer.OrdinalIgnoreCase);
            var activeInfo = env.Plugins.FirstOrDefault(p => string.Equals(p.Filename, activeName, StringComparison.OrdinalIgnoreCase));
            if (activeInfo != null)
            {
                masters = activeInfo.Masters
                    .Select(m => new MasterRowInfo(
                        Filename: m,
                        IsLight: m.EndsWith(".esl", StringComparison.OrdinalIgnoreCase),
                        IsPresent: present.Contains(m)))
                    .ToList();
            }
        }

        MastersDock.SetPluginState(activeName, isLight, isReadOnly, masters);
    }

    private static void RegisterDescriptor(
        Dictionary<string, StudioPanelDescriptor> target,
        StudioPanelDescriptor descriptor)
    {
        target[descriptor.Id] = descriptor;
    }

    private static void RegisterWrapped<TDock>(
        Dictionary<string, StudioPanelDescriptor> target,
        StudioPanelDescriptor desc,
        Action<TDock> configure)
        where TDock : Control
    {
        var innerFactory = desc.Factory;
        target[desc.Id] = new StudioPanelDescriptor
        {
            Id = desc.Id,
            Title = desc.Title,
            IconName = desc.IconName,
            FallbackEditorIcon = desc.FallbackEditorIcon,
            Category = desc.Category,
            DefaultSlot = desc.DefaultSlot,
            Workspaces = desc.Workspaces,
            ShowInAllWorkspaces = desc.ShowInAllWorkspaces,
            Order = desc.Order,
            Factory = () =>
            {
                var dock = (TDock)innerFactory();
                configure(dock);
                return dock;
            },
        };
    }
}
#endif