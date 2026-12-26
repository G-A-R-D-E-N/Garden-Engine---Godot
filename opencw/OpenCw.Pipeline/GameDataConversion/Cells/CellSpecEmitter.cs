using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Lighting.InteriorLight;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Placement;

namespace OpenCommonwealth.Services.GameDataConversion.Cells;

internal sealed class CellSpecEmitter
{
    private readonly PlacedCell _cell;
    private readonly string _formKey;
    private readonly string _fileName;
    private readonly CellBuildOptions _options;
    private readonly CellLightWriter _lights;
    private readonly RoomProbePlanner _roomProbes = new();
    private readonly JObject? _interiorBake;
    private readonly HashSet<string> _outsideAir;
    private readonly Dictionary<string, string> _extIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CellExtResourceSpec> _extSpecs = [];
    private readonly List<string> _subLines = [];
    private readonly Dictionary<string, string> _triggerShapeIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _layerPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _layerLines = new();
    private readonly Dictionary<string, string> _containers = new(StringComparer.Ordinal);
    private readonly StringBuilder _nodeLines = new();
    private int _nextId = 1;

    internal SortedSet<string> MissingModels { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal SortedSet<string> UnresolvedBases { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal int RoomCount { get; private set; }

    internal CellSpecEmitter(PlacedCell cell, string formKey, string fileName, CellBuildOptions options)
    {
        _cell = cell;
        _formKey = formKey;
        _fileName = fileName;
        _options = options;
        _interiorBake = cell.Interior ? options.FindInteriorBake?.Invoke(formKey) : null;
        _outsideAir = InteriorPortals.OutsideAir(_interiorBake);
        _lights = new CellLightWriter(cell.References.ToList(), options.LampKelvin);
        if (options.FixtureShells != null)
            _lights.Shells = options.FixtureShells($"cells/{fileName}");
    }

    internal void EmitAll(CellHoles holes)
    {
        BuildLayers();
        var refs = _cell.References;
        for (int i = 0; i < refs.Count; i++)
            EmitRef(refs[i], holes);
        _lights.AppendTo(_nodeLines, AddExtResource);
        if (_lights.Fixture.Faults.Count > 0) _options.OnProgress?.Invoke($"{_fileName}: {_lights.Fixture}");
    }

    internal CellBatchItemSpec BuildSpec(string displayName, CellHoles holes)
    {
        var interiorMeta = new StringBuilder();
        if (_cell.Interior)
            CellBatchPayloadBuilder.AppendEnvironment(_nodeLines, _subLines, _cell.Lighting);
        if (_interiorBake is { } bake)
            InteriorPortals.Append(interiorMeta, _nodeLines, _subLines, bake);
        if (_cell.Interior && _options.RoomProbes)
            _roomProbes.AppendTo(_nodeLines, _cell.References);
        AppendWaterIfPresent(interiorMeta);
        CellLightWriter.CloseCell(_nodeLines, AddExtResource, _lights.Emitted);
        if (!_options.Outdoor)
        {
            _nodeLines.Append("[node name=\"LightmapGI\" type=\"LightmapGI\" parent=\".\"]\n");
            _nodeLines.Append($"quality = 1\ninterior = {(_cell.Interior ? "true" : "false")}\nuse_texture_for_bounces = true\n\n");
        }

        string rootMeta = BuildRootMetadata(holes, interiorMeta);
        var sections = BuildSections();
        var subSpecs = _subLines.Select(s => new CellSubResourceSpec { RawBlock = s }).ToArray();
        return new CellBatchItemSpec
        {
            Stem = _fileName, RootName = SeamlessDoorDoorway.SanitizeNodeName(displayName), RootType = "Node3D",
            RootRawLines = rootMeta, ExtResources = _extSpecs.ToArray(), SubResources = subSpecs, ExtraSections = sections.ToArray(),
        };
    }

    private string BuildRootMetadata(CellHoles holes, StringBuilder interiorMeta)
    {
        var root = new StringBuilder();
        if (_formKey.Length > 0)
            root.Append($"metadata/{CompiledCellFormat.CellFormKeyMetadata} = \"{CellBatchPayloadBuilder.EscapeString(_formKey)}\"\n");
        root.Append($"metadata/{CompiledCellFormat.FormatMetadata} = {CompiledCellFormat.SceneFormat}\n");
        root.Append(holes.MetadataLine);
        root.Append(interiorMeta);
        if (!_cell.Interior && _cell.WorldspaceFormKey is { Length: > 0 } wsKey)
        {
            string dir = SeamlessDoorDoorway.WorldspaceDirName(_cell.WorldspaceEditorId, wsKey);
            root.Append($"metadata/{CompiledCellFormat.WorldspaceFormKeyMetadata} = \"{CellBatchPayloadBuilder.EscapeString(wsKey)}\"\n");
            root.Append($"metadata/{CompiledCellFormat.ClimateMetadata} = \"{CellBatchPayloadBuilder.EscapeString($"{CellBatchPayloadBuilder.ClimateFolder}/{dir}.tres")}\"\n");
        }
        AppendImageSpaceMetadata(root);
        return root.ToString();
    }

    private void AppendImageSpaceMetadata(StringBuilder root)
    {
        if (_cell.Lighting?.ImageSpaceGrade is { Length: > 0 } grade)
        {
            string vals = string.Join(", ", grade.Select(v =>
                float.IsFinite(v) ? v.ToString("R", CultureInfo.InvariantCulture) : "nan"));
            root.Append($"metadata/{CompiledCellFormat.ImageSpaceGradeMetadata} = PackedFloat32Array({vals})\n");
        }
        if (_cell.Lighting?.ImageSpaceLut is { Length: > 0 } lut)
        {
            string clean = CellBatchPayloadBuilder.EscapeString(lut.Replace('\\', '/').Replace("\"", "", StringComparison.Ordinal));
            root.Append($"metadata/{CompiledCellFormat.ImageSpaceLutMetadata} = \"{clean}\"\n");
        }
    }

    private List<string> BuildSections()
    {
        var sections = new List<string>(3);
        if (_layerLines.Length > 0) sections.Add(_layerLines.ToString());
        var containers = new StringBuilder();
        foreach (string cat in CellBatchPayloadBuilder.BucketOrder)
        {
            if (!_containers.TryGetValue(cat, out string? name)) continue;
            containers.Append($"[node name=\"{name}\" type=\"Node3D\" parent=\".\"]\n");
            if (CellBatchPayloadBuilder.HiddenBuckets.Contains(cat)) containers.Append("visible = false\n");
            containers.Append($"metadata/{CellBatchPayloadBuilder.BucketMetadata} = \"{cat}\"\n\n");
        }
        if (containers.Length > 0) sections.Add(containers.ToString());
        if (_nodeLines.Length > 0) sections.Add(_nodeLines.ToString());
        return sections;
    }

    private void AppendWaterIfPresent(StringBuilder interiorMeta)
    {
        if (!_cell.Interior || !_options.Water || !_cell.References.Any(r => r.WaterType != null))
            return;
        string? store = _options.BuildInteriorWaterStore?.Invoke(_formKey, _fileName);
        if (string.IsNullOrEmpty(store)) return;
        if (string.IsNullOrEmpty(_options.WaterInteriorScript))
            throw new InvalidOperationException("WaterInterior script path is not configured.");
        interiorMeta.Append($"metadata/{CellBatchPayloadBuilder.WaterStoreMetadata} = \"{CellBatchPayloadBuilder.EscapeString(store)}\"\n");
        string scriptId = AddExtResource(_options.WaterInteriorScript, "Script");
        _nodeLines.Append($"[node name=\"{CellBatchPayloadBuilder.WaterInteriorNodeName}\" type=\"Node3D\" parent=\".\"]\n");
        _nodeLines.Append($"script = ExtResource(\"{scriptId}\")\n\n");
    }

    private void BuildLayers()
    {
        var info = new Dictionary<string, (string? EditorId, string? Parent)>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in _cell.Layers)
        {
            if (!string.IsNullOrEmpty(layer.FormKey))
                info[layer.FormKey] = (layer.EditorId, layer.Parent);
        }
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in info.Keys)
            EmitLayer(key, info, visiting);
    }

    private void EmitLayer(string key, Dictionary<string, (string? EditorId, string? Parent)> info, HashSet<string> visiting)
    {
        if (_layerPath.ContainsKey(key)) return;
        if (!info.TryGetValue(key, out var entry) || !visiting.Add(key))
        {
            _layerPath[key] = ".";
            return;
        }
        string parent = ".";
        if (!string.IsNullOrEmpty(entry.Parent) && info.ContainsKey(entry.Parent))
        {
            EmitLayer(entry.Parent, info, visiting);
            parent = _layerPath[entry.Parent];
        }
        string label = string.IsNullOrEmpty(entry.EditorId) ? key.Replace(':', '_') : entry.EditorId;
        string nodeName = UniqueName("Layer_" + label, _usedNames);
        _layerPath[key] = parent == "." ? nodeName : $"{parent}/{nodeName}";
        _layerLines.Append($"[node name=\"{nodeName}\" type=\"Node3D\" parent=\"{parent}\"]\n");
        _layerLines.Append($"metadata/{CompiledCellFormat.LayerFormKeyMetadata} = \"{CellBatchPayloadBuilder.EscapeString(key)}\"\n\n");
    }

    private void EmitRef(PlacedRef r, CellHoles holes)
    {
        string parent = r.Layer != null && _layerPath.TryGetValue(r.Layer, out string? lp) ? lp : ".";
        bool inLayer = parent != ".";
        string? modelPath = r.ModelPath;
        if (string.IsNullOrEmpty(r.BaseType) && !string.IsNullOrEmpty(r.BaseFormKey))
            UnresolvedBases.Add(r.BaseFormKey);
        string label = CellBatchPayloadBuilder.RefLabel(r, r.EditorMarker ? null : modelPath);
        string name = UniqueName(string.IsNullOrEmpty(r.FormKey) ? label : $"{label}_{r.FormKey.Replace(':', '_')}", _usedNames);
        string? tscnPath = !string.IsNullOrWhiteSpace(modelPath)
            ? CellBatchPayloadBuilder.SwappedScenePath(
                PlacedModels.BakedTscnPath(modelPath, _options.MeshesDirRes),
                PlacedRefSwap.ForReference(r), _options, holes)
            : null;
        bool hasModel = tscnPath != null && _options.SceneExists(tscnPath);
        if (r.EditorMarker && !hasModel) modelPath = null;
        var enableLookup = _options.Outdoor || _cell.Interior || r.Light != null ? _options.EnableLinks : null;
        var plan = CellBatchPayloadBuilder.PlanPlaced(r, modelPath, hasModel, enableLookup) with { InLayer = inLayer || _options.Outdoor };
        string? outsideAir = _outsideAir.Remove(r.FormKey) ? InteriorPortals.OutsideAirGroup : null;
        var groups = CellBatchPayloadBuilder.PlacedGroups(r, plan, outsideAir);
        if (r.EditorMarker && hasModel) groups.Add(CompiledCellFormat.EditorMarkerGroup);
        if (_options.Outdoor && groups.Contains(CellBatchPayloadBuilder.CocMarkerGroup)) plan = plan with { Bucket = "Markers" };
        if (!inLayer && !_options.Outdoor) parent = Bucket(plan.Bucket);
        if (plan.FxRow && !_options.Outdoor) Bucket("Fx");
        string nodePath = parent == "." ? name : $"{parent}/{name}";
        var (rows, ox, oy, oz) = PlacedRefTransform.ForReference(r);
        var state = new RefEmitData
        {
            Ref = r, Name = name, Parent = parent, NodePath = nodePath,
            Transform = Fo4Rotation.FormatTransform(rows, ox, oy, oz),
            Rows = rows, Origin = [ox, oy, oz], ModelPath = modelPath,
            TscnPath = tscnPath, HasModel = hasModel, Plan = plan, Groups = groups,
        };
        DispatchRef(state, holes);
        string fixturePath = plan.EffectChild ? $"{nodePath}/{CellLightWriter.EffectChild}" : nodePath;
        _lights.Place(r, nodePath, fixturePath, state.Origin);
    }

    private void DispatchRef(RefEmitData d, CellHoles holes)
    {
        if (d.Plan.FxHolder)
        {
            AppendHolder(d, d.Plan.EnableHide);
            if (!d.Plan.EffectChild) WaitForModel(d.ModelPath, d.TscnPath, holes);
            if (!d.Plan.EffectChild || d.TscnPath == null) return;
            string id = AddExtResource(d.TscnPath, "PackedScene");
            _nodeLines.Append($"[node name=\"{CellLightWriter.EffectChild}\" parent=\"{d.NodePath}\" instance=ExtResource(\"{id}\") groups=[\"fx\"]]\n");
            _nodeLines.Append($"visible = false\ntransform = {CellBatchPayloadBuilder.IdentityTransform}\n\n");
            return;
        }
        if (d.Ref.MapMarker != null) AppendNode(d, "Marker3D", CellBatchPayloadBuilder.GroupsAttr(d.Groups, "map_markers"), d.Plan.EnableHide);
        else if (d.HasModel && d.TscnPath != null) EmitModelRef(d);
        else if (d.Ref.ScolParts is { Count: > 0 }) EmitScolParts(d, holes);
        else if (!string.IsNullOrWhiteSpace(d.Ref.DecalDiffuse)) EmitDecal(d, holes);
        else if (d.Ref.Light != null)
        {
            WaitForModel(d.ModelPath, d.TscnPath, holes);
            AppendHolder(d, d.Plan.EnableHide);
        }
        else if (d.Ref.Spline != null) EmitSpline(d, holes);
        else if (d.Ref.Primitive is { } prim) EmitPrimitive(d, prim, holes);
        else if (!string.IsNullOrWhiteSpace(d.ModelPath)) EmitMissingModel(d, holes);
        else EmitMarker(d, holes);
    }

    private void EmitModelRef(RefEmitData d)
    {
        string id = AddExtResource(d.TscnPath!, "PackedScene");
        var waterBodies = d.Ref.WaterType != null ? _options.WaterBodies?.Invoke(d.TscnPath!) : null;
        _nodeLines.Append($"[node name=\"{d.Name}\" parent=\"{d.Parent}\" instance=ExtResource(\"{id}\"){CellBatchPayloadBuilder.GroupsAttr(d.Groups)}]\n");
        _nodeLines.Append(d.Plan.Hide);
        _nodeLines.Append($"transform = {d.Transform}\n");
        AppendWaterLayers(waterBodies, ".");
        AppendShellLayer(d.NodePath, d.ModelPath!);
        CellBatchPayloadBuilder.AppendRefMetadata(_nodeLines, d.Ref, _options);
        _nodeLines.Append('\n');
        AppendWaterChildLayers(waterBodies, d.NodePath);
    }

    private void EmitScolParts(RefEmitData d, CellHoles holes)
    {
        AppendHolder(d, d.Plan.Hide);
        var localNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts = d.Ref.ScolParts!;
        for (int pi = 0; pi < parts.Count; pi++)
            EmitScolPart(d, parts[pi], pi, (localNames, holes));
    }

    private void EmitScolPart(RefEmitData d, ScolPart part, int partIndex, (HashSet<string> LocalNames, CellHoles Holes) ctx)
    {
        if (string.IsNullOrWhiteSpace(part.ModelPath)) return;
        string basePath = PlacedModels.BakedTscnPath(part.ModelPath, _options.MeshesDirRes);
        string tscnPath = CellBatchPayloadBuilder.SwappedScenePath(basePath, PlacedRefSwap.ForScolPart(d.Ref, part), _options, ctx.Holes);
        bool baked = _options.SceneExists(tscnPath);
        if (!baked) MissingModels.Add(MissingName(part.ModelPath, tscnPath));
        string? resId = baked ? AddExtResource(tscnPath, "PackedScene") : EnsureMissingMeshId();
        string stem = Path.GetFileNameWithoutExtension(part.ModelPath.Replace('\\', '/'));
        for (int q = 0; q < part.Placements.Count; q++)
        {
            var p = part.Placements[q];
            var (rows, x, y, z) = PlacedRefTransform.Member(p.Position, p.Rotation, p.Scale);
            string memberName = UniqueName(stem, ctx.LocalNames);
            string xform = Fo4Rotation.FormatTransform(rows, x, y, z);
            if (!baked)
            {
                EmitMissingInstance(memberName, d.NodePath, xform, (resId, tscnPath, basePath, ctx.Holes));
                continue;
            }
            _nodeLines.Append($"[node name=\"{memberName}\" parent=\"{d.NodePath}\" instance=ExtResource(\"{resId}\")]\n");
            _nodeLines.Append($"transform = {xform}\n\n");
            _lights.PlaceMember(d.Ref.FormKey, partIndex, q, d.NodePath, memberName);
        }
    }

    private void EmitDecal(RefEmitData d, CellHoles holes)
    {
        WaitForModel(d.ModelPath, d.TscnPath, holes);
        string? plane = _options.UnitPlaneMeshPath?.Invoke();
        if (string.IsNullOrEmpty(plane))
            throw new InvalidOperationException($"Decal {d.Ref.FormKey} needs UnitPlaneMeshPath, which is not configured.");
        string? mat = _options.DecalMaterialPath?.Invoke(d.Ref.DecalDiffuse!);
        if (string.IsNullOrEmpty(mat))
        {
            AppendHolder(d, d.Plan.EnableHide);
            return;
        }
        string planeId = AddExtResource(plane, "PlaneMesh");
        float w = MathF.Max(1f, d.Ref.DecalWidth ?? 64f) * WorldScale.Fo4ToGodot;
        float h = MathF.Max(1f, d.Ref.DecalHeight ?? 64f) * WorldScale.Fo4ToGodot;
        var basis = (double[])d.Rows.Clone();
        basis[0] *= w; basis[3] *= w; basis[6] *= w;
        basis[2] *= h; basis[5] *= h; basis[8] *= h;
        _nodeLines.Append($"[node name=\"{d.Name}\" type=\"MeshInstance3D\" parent=\"{d.Parent}\"{CellBatchPayloadBuilder.GroupsAttr(d.Groups)}]\n");
        _nodeLines.Append(d.Plan.EnableHide);
        _nodeLines.Append($"transform = {Fo4Rotation.FormatTransform(basis, d.Origin[0], d.Origin[1], d.Origin[2])}\n");
        CellBatchPayloadBuilder.AppendRefMetadata(_nodeLines, d.Ref, _options);
        _nodeLines.Append($"mesh = ExtResource(\"{planeId}\")\n");
        _nodeLines.Append($"surface_material_override/0 = ExtResource(\"{AddExtResource(mat, "StandardMaterial3D")}\")\n");
        _nodeLines.Append('\n');
    }

    private void EmitSpline(RefEmitData d, CellHoles holes)
    {
        WaitForModel(d.ModelPath, d.TscnPath, holes);
        string? wire = _options.WireMeshPath?.Invoke(d.Ref);
        if (string.IsNullOrEmpty(wire))
            throw new InvalidOperationException($"Wire {d.Ref.FormKey} needs WireMeshPath, which is not configured.");
        string wireId = AddExtResource(wire, "ArrayMesh");
        _nodeLines.Append($"[node name=\"{d.Name}\" type=\"MeshInstance3D\" parent=\"{d.Parent}\"{CellBatchPayloadBuilder.GroupsAttr(d.Groups, "wires")}]\n");
        _nodeLines.Append(d.Plan.EnableHide);
        _nodeLines.Append($"transform = {d.Transform}\n");
        CellBatchPayloadBuilder.AppendRefMetadata(_nodeLines, d.Ref, _options);
        _nodeLines.Append($"mesh = ExtResource(\"{wireId}\")\n\n");
    }

    private void EmitPrimitive(RefEmitData d, PrimitiveInfo prim, CellHoles holes)
    {
        WaitForModel(d.ModelPath, d.TscnPath, holes);
        bool isRoom = string.Equals(d.Ref.BaseEditorId, CellBatchPayloadBuilder.RoomMarkerEditorId, StringComparison.OrdinalIgnoreCase);
        double sx = prim.Bounds.X * WorldScale.Fo4ToGodot;
        double sy = prim.Bounds.Z * WorldScale.Fo4ToGodot;
        double sz = prim.Bounds.Y * WorldScale.Fo4ToGodot;
        string shapeId = AddTriggerShape(isRoom ? null : prim.Type, sx, sy, sz);
        bool pickable = !isRoom && d.Groups.Contains("activators", StringComparer.Ordinal);
        string areaProps = pickable
            ? $"monitoring = false\ncollision_mask = 0\ncollision_layer = {OpenCommonwealth.Services.Physics.PhysicsLayers.Bit(OpenCommonwealth.Services.Physics.PhysicsLayers.PickOnly)}\n"
            : "monitoring = false\nmonitorable = false\ncollision_layer = 0\ncollision_mask = 0\n";
        AppendNode(d, "Area3D", CellBatchPayloadBuilder.GroupsAttr(d.Groups, isRoom ? "room_markers" : "trigger_volumes"), d.Plan.Hide, areaProps);
        _nodeLines.Append($"[node name=\"Shape\" type=\"CollisionShape3D\" parent=\"{d.NodePath}\"]\n");
        _nodeLines.Append($"shape = SubResource(\"{shapeId}\")\n\n");
        if (!isRoom) return;
        _roomProbes.AddRoom(d.Ref.FormKey, d.Origin, d.Rows, [sx, sy, sz]);
        RoomCount++;
    }

    private void EmitMissingModel(RefEmitData d, CellHoles holes)
    {
        string? meshId = EnsureMissingMeshId();
        string baseScene = PlacedModels.BakedTscnPath(d.ModelPath!, _options.MeshesDirRes);
        _nodeLines.Append($"[node name=\"{d.Name}\" type=\"MeshInstance3D\" parent=\"{d.Parent}\"{CellBatchPayloadBuilder.GroupsAttr(d.Groups)}]\n");
        _nodeLines.Append(d.Plan.Hide);
        _nodeLines.Append($"transform = {d.Transform}\n");
        if (meshId != null) _nodeLines.Append($"mesh = ExtResource(\"{meshId}\")\n");
        holes.Missing(d.TscnPath!, baseScene);
        CellBatchPayloadBuilder.AppendRefMetadata(_nodeLines, d.Ref, _options);
        _nodeLines.Append('\n');
        MissingModels.Add(MissingName(d.ModelPath!, d.TscnPath!));
    }

    private void EmitMarker(RefEmitData d, CellHoles holes)
    {
        AppendNode(d, "Marker3D", CellBatchPayloadBuilder.GroupsAttr(d.Groups, CellBatchPayloadBuilder.MarkerGroup(d.Ref)), d.Plan.Hide);
        if (string.IsNullOrWhiteSpace(d.Ref.ModelPath)) holes.NoModel(d.Ref.BaseType);
    }

    private void EmitMissingInstance(string name, string parent, string xform, (string? Id, string TscnPath, string BasePath, CellHoles Holes) missing)
    {
        _nodeLines.Append($"[node name=\"{name}\" type=\"MeshInstance3D\" parent=\"{parent}\"]\n");
        _nodeLines.Append($"transform = {xform}\n");
        if (missing.Id != null) _nodeLines.Append($"mesh = ExtResource(\"{missing.Id}\")\n");
        missing.Holes.Missing(missing.TscnPath, missing.BasePath);
        _nodeLines.Append('\n');
    }

    private void AppendNode(RefEmitData d, string type, string groupsAttr, string hide, string extraProps = "")
    {
        _nodeLines.Append($"[node name=\"{d.Name}\" type=\"{type}\" parent=\"{d.Parent}\"{groupsAttr}]\n");
        _nodeLines.Append(hide);
        if (extraProps.Length > 0) _nodeLines.Append(extraProps);
        _nodeLines.Append($"transform = {d.Transform}\n");
        CellBatchPayloadBuilder.AppendRefMetadata(_nodeLines, d.Ref, _options);
        _nodeLines.Append('\n');
    }

    private void AppendHolder(RefEmitData d, string hide) =>
        AppendNode(d, "Node3D", CellBatchPayloadBuilder.GroupsAttr(d.Groups), hide);

    private void AppendShellLayer(string nodePath, string modelPath)
    {
        if (_lights.ShellAt(nodePath) is not { } hit) return;
        int surfaces = _options.ShellSurfaceCount?.Invoke(modelPath) ?? -1;
        bool ok = surfaces >= 0 && hit.Shell.Surfaces.All(s => s < surfaces);
        _lights.ShellEmitted(hit.Shell, nodePath, ok);
        if (ok && hit.Row.Class == "b") _nodeLines.Append(CellBatchPayloadBuilder.ShellLayer);
    }

    private void AppendWaterLayers(IReadOnlyList<(string Path, uint Layer)>? bodies, string target)
    {
        if (bodies == null) return;
        for (int i = 0; i < bodies.Count; i++)
        {
            if (bodies[i].Path == target)
                _nodeLines.Append($"collision_layer = {bodies[i].Layer.ToString(CultureInfo.InvariantCulture)}\n");
        }
    }

    private void AppendWaterChildLayers(IReadOnlyList<(string Path, uint Layer)>? bodies, string nodePath)
    {
        if (bodies == null) return;
        for (int i = 0; i < bodies.Count; i++)
        {
            string path = bodies[i].Path;
            if (path == ".") continue;
            int slash = path.LastIndexOf('/');
            string parent = slash < 0 ? nodePath : $"{nodePath}/{path[..slash]}";
            _nodeLines.Append($"[node name=\"{CellBatchPayloadBuilder.EscapeString(path[(slash + 1)..])}\" parent=\"{CellBatchPayloadBuilder.EscapeString(parent)}\"]\n");
            _nodeLines.Append($"collision_layer = {bodies[i].Layer.ToString(CultureInfo.InvariantCulture)}\n\n");
        }
    }

    private void WaitForModel(string? modelPath, string? tscnPath, CellHoles holes)
    {
        if (string.IsNullOrWhiteSpace(modelPath) || string.IsNullOrEmpty(tscnPath)) return;
        holes.Waiting(tscnPath, PlacedModels.BakedTscnPath(modelPath, _options.MeshesDirRes));
    }

    private string? EnsureMissingMeshId()
    {
        string? path = _options.MissingMeshPath?.Invoke();
        return string.IsNullOrEmpty(path) ? null : AddExtResource(path, "SphereMesh");
    }

    private string AddExtResource(string resPath, string type)
    {
        if (_extIds.TryGetValue(resPath, out string? existing)) return existing;
        string id = _nextId++.ToString(CultureInfo.InvariantCulture);
        _extIds[resPath] = id;
        _extSpecs.Add(new CellExtResourceSpec { Type = type, Path = resPath, Id = id });
        return id;
    }

    private string AddTriggerShape(string? primitiveType, double x, double y, double z)
    {
        var (type, body) = CellTriggerShapes.TriggerShape(primitiveType, x, y, z);
        string key = type + "\n" + body;
        if (_triggerShapeIds.TryGetValue(key, out string? existing)) return existing;
        string id = $"{type}_{_triggerShapeIds.Count}";
        _triggerShapeIds[key] = id;
        _subLines.Add($"[sub_resource type=\"{type}\" id=\"{id}\"]\n{body}");
        return id;
    }

    private string Bucket(string category)
    {
        if (_containers.TryGetValue(category, out string? existing)) return existing;
        string name = UniqueName(category, _usedNames);
        _containers[category] = name;
        return name;
    }

    private static string UniqueName(string wanted, HashSet<string> used)
    {
        string name = SeamlessDoorDoorway.SanitizeNodeName(wanted);
        if (used.Add(name)) return name;
        int suffix = 2;
        while (!used.Add($"{name}_{suffix}")) suffix++;
        return $"{name}_{suffix}";
    }

    private static string MissingName(string modelPath, string scenePath) =>
        scenePath.Contains(".swap-", StringComparison.Ordinal)
            ? $"{modelPath} ({Path.GetFileName(scenePath)})"
            : modelPath;

    private sealed class RefEmitData
    {
        public required PlacedRef Ref { get; init; }
        public required string Name { get; init; }
        public required string Parent { get; init; }
        public required string NodePath { get; init; }
        public required string Transform { get; init; }
        public required double[] Rows { get; init; }
        public required double[] Origin { get; init; }
        public string? ModelPath { get; init; }
        public string? TscnPath { get; init; }
        public bool HasModel { get; init; }
        public required CellRefPlan Plan { get; init; }
        public required List<string> Groups { get; init; }
    }
}
