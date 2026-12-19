using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Worldspace.Seamless;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCommonwealth;

internal sealed class SeamlessInteriorPrestreamer
{
    private readonly SeamlessPrestreamPolicy _policy;
    private readonly SeamlessInteriorHost _host = new();
    private readonly Dictionary<string, PackedScene> _readyScenes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _inflightKeys = new();
    private readonly List<PrestreamDecision> _decisions = new();
    private SeamlessInteriorRegistry? _registry;
    private InteriorSceneMap? _compiledMap;
    private string _cellsPrefixRes = "";

    public SeamlessInteriorPrestreamer(PrestreamBudget? budget = null)
    {
        _policy = new SeamlessPrestreamPolicy(budget);
    }

    public SeamlessInteriorRegistry? Registry => _registry;
    public SeamlessInteriorHost Host => _host;
    public PrestreamTelemetry Telemetry => _policy.Snapshot();

    public bool TryInterceptDoorActivation(Node3D exteriorDoor, string? cellKey) =>
        _host.TryInterceptDoorActivation(_registry, this, exteriorDoor, cellKey);

    public void ConfigureForWorldspace(Node3D hostRoot, string manifestPath, string worldspaceKey)
    {
        Clear();
        _host.AttachHost(hostRoot, worldspaceKey);
        if (string.IsNullOrWhiteSpace(manifestPath) || string.IsNullOrWhiteSpace(worldspaceKey)) return;

        string? registryResPath = ResolveRegistryPath(manifestPath.GetBaseDir().TrimEnd('/'));
        if (registryResPath == null) return;

        string json = Godot.FileAccess.GetFileAsString(registryResPath);
        if (string.IsNullOrWhiteSpace(json)) return;

        var problems = new List<string>();
        var parsed = SeamlessInteriorRegistry.Parse(json, worldspaceKey, problems);
        for (int i = 0; i < problems.Count; i++)
            GD.PushWarning($"[Seamless] {problems[i]}");
        if (parsed == null || parsed.Entries.Count == 0) return;

        var interiors = CompiledInteriors.Current();
        _compiledMap = CompiledInteriors.Map(interiors);
        _cellsPrefixRes = CellsPrefix(interiors);
        _registry = parsed;
        GD.Print($"[Seamless] Loaded {_registry.Entries.Count} seamless interior entries for {worldspaceKey} from {registryResPath} (packed={interiors.Packed}).");
    }

    private static string? ResolveRegistryPath(string worldspaceDir)
    {
        string folder = worldspaceDir.GetFile();
        string baked = AssetCachePaths.Resolve(SeamlessInteriorRegistry.CacheRelative(folder));
        return Godot.FileAccess.FileExists(baked) ? baked : null;
    }

    public static SeamlessBakeCounts BakeCacheRegistries(SeamlessCensusResult census, string cacheRoot, List<string> written)
    {
        var map = CompiledInteriors.Map(CompiledInteriors.At(cacheRoot));
        var total = default(SeamlessBakeCounts);
        foreach (var (name, registry) in census.Registries)
        {
            total = total.Add(SeamlessRegistryBake.Rebuild(registry, entry => map.TryGet(entry.CellFormKey, out string scene) ? SceneLines(scene) : null,
                CompiledCellFormat.SceneFormat));
            string target = Path.Combine(cacheRoot, CachePathCase.Spell(SeamlessInteriorRegistry.CacheRelative(name)));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target + ".tmp", registry.Serialize() + "\n");
            File.Move(target + ".tmp", target, true);
            written.Add(target);
        }
        SeamlessRegistryBake.DeleteStale(Path.Combine(cacheRoot, CachePathCase.Spell(SeamlessInteriorRegistry.CacheFolder)), written);
        return total;
    }

    private static string[]? SceneLines(string path) =>
        Godot.FileAccess.FileExists(path) ? Godot.FileAccess.GetFileAsString(path).Split('\n') : null;

    private static string CellsPrefix(CompiledInteriors.Source interiors) =>
        interiors.Packed ? interiors.PrefixRes + CellPackLayout.Folder : interiors.FolderRes;

    private static string ScenePathFor(SeamlessInteriorEntry entry, InteriorSceneMap? map, string cellsPrefixRes) =>
        map != null && map.TryGet(entry.CellFormKey, out string? mapped) && !string.IsNullOrEmpty(mapped)
            ? mapped
            : entry.ResolveSceneResPath(cellsPrefixRes);

    public void Tick(Vector3 focusWorldPos, bool haveFocus)
    {
        if (_registry == null || !haveFocus) return;
        PollInflightLoads();

        var focus = new NumVec3((float)focusWorldPos.X, (float)focusWorldPos.Y, (float)focusWorldPos.Z);
        _policy.Evaluate(focus, _registry.Entries, _decisions);
        ApplyDecisions();
        EvictOutOfRangeMounts(focus);
    }

    public string ResolveScenePathForCell(string cellFormKey)
    {
        var entry = _registry?.FindByCell(cellFormKey);
        return entry != null ? ResolveScenePath(entry) : "";
    }

    private void EvictOutOfRangeMounts(NumVec3 focus)
    {
        string? activeInterior = _host.Crossing.ActiveLogicalInteriorKey;
        var toUnmount = _host.Book.OutOfRange(focus, _policy.Budget.EvictRadiusMeters,
            key => _host.IsPlayerInside(key) || string.Equals(key, activeInterior, StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < toUnmount.Count; i++)
            _host.Unmount(toUnmount[i], this);
    }

    public bool TryGetReadyScene(string cellFormKey, out PackedScene? scene)
    {
        if (_readyScenes.TryGetValue(cellFormKey, out var cached) && GodotObject.IsInstanceValid(cached))
        {
            scene = cached;
            return true;
        }
        scene = null;
        return false;
    }

    public void MarkMounted(string cellFormKey) => _policy.MarkMounted(cellFormKey);

    public void MarkUnmounted(string cellFormKey) => _policy.MarkUnmounted(cellFormKey);

    public void Clear()
    {
        _host.Clear();
        _readyScenes.Clear();
        _inflightKeys.Clear();
        _decisions.Clear();
        _policy.Clear();
        _registry = null;
        _compiledMap = null;
        _cellsPrefixRes = "";
    }

    private void PollInflightLoads()
    {
        for (int i = _inflightKeys.Count - 1; i >= 0; i--)
        {
            string key = _inflightKeys[i];
            if (!_policy.TryGetSlot(key, out var slot) || slot == null)
            {
                _inflightKeys.RemoveAt(i);
                continue;
            }
            var status = ResourceLoader.LoadThreadedGetStatus(slot.SceneResPath);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;

            _inflightKeys.RemoveAt(i);
            CompleteInflightLoad(key, slot, status);
        }
    }

    private void CompleteInflightLoad(string key, PrestreamSlot slot, ResourceLoader.ThreadLoadStatus status)
    {
        if (status != ResourceLoader.ThreadLoadStatus.Loaded)
        {
            string reason = $"threaded load status {status}";
            GD.PushWarning($"[Seamless] Preload failed for {key} ({slot.SceneResPath}): {reason}");
            _policy.MarkFailed(key, slot.SceneResPath, reason);
            return;
        }
        if (ResourceLoader.LoadThreadedGet(slot.SceneResPath) is PackedScene packed && GodotObject.IsInstanceValid(packed))
        {
            _readyScenes[key] = packed;
            _policy.MarkReady(key);
            return;
        }
        GD.PushWarning($"[Seamless] Preload failed for {key} ({slot.SceneResPath}): loaded resource is not a valid PackedScene");
        _policy.MarkFailed(key, slot.SceneResPath, "loaded resource is not a valid PackedScene");
    }

    private void ApplyDecisions()
    {
        for (int i = 0; i < _decisions.Count; i++)
        {
            var decision = _decisions[i];
            if (decision.Kind == PrestreamDecisionKind.Evict)
            {
                _readyScenes.Remove(decision.CellFormKey);
                _policy.MarkEvicted(decision.CellFormKey);
            }
            else if (decision.Kind == PrestreamDecisionKind.BeginPreload)
            {
                BeginPreload(decision.CellFormKey);
            }
        }
    }

    private void BeginPreload(string cellFormKey)
    {
        var entry = _registry?.FindByCell(cellFormKey);
        if (entry == null) return;

        string resPath = ResolveScenePath(entry);
        if (string.IsNullOrEmpty(resPath) || !ResourceLoader.Exists(resPath))
        {
            GD.PushWarning($"[Seamless] Preload skipped for {cellFormKey}: scene not found ({resPath})");
            _policy.MarkFailed(cellFormKey, resPath, "scene not found in cells.gpak or cache");
            return;
        }

        var err = ResourceLoader.LoadThreadedRequest(resPath, "PackedScene");
        if (err != Error.Ok)
        {
            GD.PushWarning($"[Seamless] LoadThreadedRequest failed for {cellFormKey} ({resPath}): {err}");
            _policy.MarkFailed(cellFormKey, resPath, $"LoadThreadedRequest failed ({err})");
            return;
        }
        _policy.MarkPreloading(cellFormKey, resPath);
        _inflightKeys.Add(cellFormKey);
    }

    private string ResolveScenePath(SeamlessInteriorEntry entry) => ScenePathFor(entry, _compiledMap, _cellsPrefixRes);
}
