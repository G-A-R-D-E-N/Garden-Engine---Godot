using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Ui.Looks;
using DdsImage = OpenCommonwealth.Services.DdsImage;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static partial class PlayerAppearanceApplier
{
    private const string HostNodeName = "AppearanceHost";
    private const string DynamicSlotMeta = "chargen_part_slot";
    private const string SourceMeta = "fo4_haze_retro_source";

    private static readonly string[] FacialHairTokens = ["Beard", "Mustache", "Moustache", "FacialHair", "Goatee", "Sideburn", "Stubble"];

    private static readonly string[] HairExclusionTokens = [.. FacialHairTokens, "Brow", "Lash", "Eye"];

    private static readonly OpenCommonwealth.Core.BoundedResourceCache<string, Image?> RawImageCache =
        new(OpenCommonwealth.Core.CellResourceCacheLimits.MaxRawAppearanceImages, StringComparer.OrdinalIgnoreCase,
            OpenCommonwealth.Core.CellResourceCacheLimits.MaxRawAppearanceImageBytes, static img => img?.GetDataSize() ?? 0);
    private static int _imageCacheSession = -1;
    private static CharGenCatalog? _cachedCatalog;
    private static int _catalogSession = -1;

    public static void Apply(Node3D model, CharGenAppearanceState state)
    {
        if (!GodotObject.IsInstanceValid(model)) return;
        var host = EnsureHost(model);
        var catalog = ResolveCatalog();
        host.Apply(model, state, catalog);
    }

    private static ModelAppearanceHost EnsureHost(Node3D model)
    {
        if (model.GetNodeOrNull<ModelAppearanceHost>(HostNodeName) is { } existing)
            return existing;
        var host = new ModelAppearanceHost { Name = HostNodeName, ProcessPriority = 100 };
        model.AddChild(host);
        return host;
    }

    private static CharGenCatalog ResolveCatalog()
    {
        if (!GameLoader.HasLoadOrder) return CharGenCatalog.Empty;
        var session = GameLoader.SessionId;
        if (_cachedCatalog is not null && _catalogSession == session)
            return _cachedCatalog;
        _catalogSession = session;
        return _cachedCatalog = PlayRecordAccess.LoadCharGenCatalog();
    }

    private static void EnsureImageSession()
    {
        // Bake threads load concurrently: a second drain would dispose an image already in use.
        lock (RawImageCache)
        {
            var session = GameLoader.SessionId;
            if (session == _imageCacheSession) return;
            foreach (var img in RawImageCache.DrainAndClear())
                img?.Dispose();
            _imageCacheSession = session;
        }
    }

    internal static Image? LoadDdsImage(string relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        EnsureImageSession();
        var normalized = NormalizeTextureRel(relPath);
        if (RawImageCache.TryGet(normalized, out var cached)
            && (cached is null || GodotObject.IsInstanceValid(cached)))
            return cached;

        Image? loaded = null;
        var dataRoot = ToolPaths.Fallout4Root() is { } fo4 ? System.IO.Path.Combine(fo4, "Data") : string.Empty;
        if (!string.IsNullOrEmpty(dataRoot))
            GameLoader.EnsureAssetRoots(dataRoot);

        var dds = TextureService.ResolveDdsPath(string.Empty, relPath, dataRoot);
        if (dds is not null)
            loaded = DdsImage.LoadDecompressed(dds);

        if (loaded is null && GameLoader.HasLoadOrder)
        {
            if (PlayRecordAccess.TryReadRecords(
                    records => records.ReadArchive(normalized),
                    out var archived,
                    ex => GD.PushWarning($"[Appearance] could not read texture {normalized}: {ex.Message}"))
                && archived is { } bytes)
                loaded = DdsImage.LoadDecompressed(bytes, normalized);
        }

        if (loaded is not null)
            RawImageCache.Set(normalized, loaded);
        return loaded;
    }

    private static string NormalizeTextureRel(string path)
    {
        var rel = path.Replace('\\', '/').Trim().TrimStart('/');
        return rel.StartsWith("textures/", StringComparison.OrdinalIgnoreCase)
            ? rel.ToLowerInvariant()
            : "textures/" + rel.ToLowerInvariant();
    }

    internal static float[]? ResolveSkinTint(CharGenAppearanceState state, CharGenCatalog catalog, bool hasFaceLayers)
    {
        if (!string.IsNullOrWhiteSpace(state.SkinToneFormKey))
        {
            if (FindSwatch(catalog.SkinTones, state.SkinToneFormKey) is { } skinSwatch)
                return [skinSwatch.R, skinSwatch.G, skinSwatch.B, skinSwatch.A];
            if (FindSwatch(catalog.TintColors, state.SkinToneFormKey) is { } tintSwatch)
                return [tintSwatch.R, tintSwatch.G, tintSwatch.B, tintSwatch.A];
            if (TryReadColorForm(state.SkinToneFormKey) is { } cf)
                return cf;
        }
        if (!hasFaceLayers) return null;
        var preset = catalog.PresetsFor(state.Sex)
            .FirstOrDefault(p => string.Equals(p.Id, state.PresetId, StringComparison.OrdinalIgnoreCase));
        return preset?.Appearance?.SkinTintRgba is { Length: >= 3 } presetTint ? presetTint : null;
    }

    private static float[]? ResolveHairTint(CharGenAppearanceState state, CharGenCatalog catalog)
    {
        if (string.IsNullOrWhiteSpace(state.HairColorFormKey))
            return null;
        if (FindSwatch(catalog.HairColors, state.HairColorFormKey) is { } hairSwatch)
            return [hairSwatch.R, hairSwatch.G, hairSwatch.B, 1f];
        if (FindSwatch(catalog.TintColors, state.HairColorFormKey) is { } tintSwatch)
            return [tintSwatch.R, tintSwatch.G, tintSwatch.B, 1f];
        return TryReadColorForm(state.HairColorFormKey);
    }

    private static float? ResolveHairPaletteRow(CharGenAppearanceState state, CharGenCatalog catalog) =>
        (FindSwatch(catalog.HairColors, state.HairColorFormKey) ?? FindSwatch(catalog.TintColors, state.HairColorFormKey))?.PaletteRow;

    internal static List<FaceTintLayer> ResolveFaceLayers(CharGenAppearanceState state, CharGenCatalog catalog, Image? hairPalette = null)
    {
        var layers = new List<FaceTintLayer>();
        bool hasBrowLayer = false;
        foreach (var extra in state.Extras)
        {
            if (extra.Opacity <= 0f) continue;
            var option = catalog.Extras.FirstOrDefault(e => string.Equals(e.Id, extra.Id, StringComparison.OrdinalIgnoreCase));
            if (option is null || option.Slot == SkinTintBake.SlotSkinTone || string.IsNullOrWhiteSpace(option.MaskTexture)) continue;
            var swatch = FindSwatch(catalog.TintColors, extra.ColorFormKey)
                ?? FindSwatch(catalog.SkinTones, extra.ColorFormKey)
                ?? FindSwatch(catalog.HairColors, extra.ColorFormKey);
            float[]? fallback = swatch is null && !string.IsNullOrWhiteSpace(extra.ColorFormKey)
                ? TryReadColorForm(extra.ColorFormKey)
                : null;
            bool alphaMask = option.Slot is SkinTintBake.SlotBrows or SkinTintBake.SlotBeards;
            if (option.Slot == SkinTintBake.SlotBrows) hasBrowLayer = true;
            float opacity = Math.Clamp(extra.Opacity, 0f, 1f);
            if (!alphaMask && swatch is null && fallback is not { Length: >= 3 })
            {
                if (!SkinTintBake.IsLipMask(option.MaskTexture))
                    layers.Add(new FaceTintLayer(option.MaskTexture, 1f, 1f, 1f, opacity, option.BlendOp, UseTextureColor: true));
                continue;
            }
            float r = swatch?.R ?? fallback?[0] ?? 0.18f;
            float g = swatch?.G ?? fallback?[1] ?? 0.12f;
            float b = swatch?.B ?? fallback?[2] ?? 0.10f;
            if (!alphaMask && SkinTintBake.IsPureWhiteNonPaintTint(option.MaskTexture, option.Name, r, g, b, option.BlendOp)) continue;
            layers.Add(new FaceTintLayer(
                option.MaskTexture,
                r,
                g,
                b,
                opacity,
                option.BlendOp,
                AlphaMask: alphaMask));
        }
        if (!state.EyebrowsCleared && !hasBrowLayer && TryResolveBrowTintLayer(state, catalog, hairPalette) is { } browLayer)
            layers.Add(browLayer);
        return layers;
    }

    private static FaceTintLayer? TryResolveBrowTintLayer(CharGenAppearanceState state, CharGenCatalog catalog, Image? hairPalette)
    {
        var presets = catalog.PresetsFor(state.Sex);
        var preset = presets.FirstOrDefault(p => string.Equals(p.Id, state.PresetId, StringComparison.OrdinalIgnoreCase))
            ?? (string.Equals(state.PresetId, CharGenDefaults.DefaultPresetId, StringComparison.OrdinalIgnoreCase) && presets.Count > 0 ? presets[0] : null);
        var browKey = !string.IsNullOrWhiteSpace(state.EyebrowFormKey)
            ? state.EyebrowFormKey
            : preset?.Appearance?.EyebrowFormKey;
        if (string.IsNullOrWhiteSpace(browKey)) return null;
        var browOption = catalog.EyebrowsFor(state.Sex).FirstOrDefault(o => string.Equals(o.FormKey, browKey, StringComparison.OrdinalIgnoreCase))
            ?? catalog.Eyebrows.FirstOrDefault(o => string.Equals(o.FormKey, browKey, StringComparison.OrdinalIgnoreCase));
        if (browOption is null || string.IsNullOrWhiteSpace(browOption.MaskTexture)) return null;
        var tint = (hairPalette is not null && ResolveHairPaletteRow(state, catalog) is { } browRow
                ? SkinTintBake.HairPaletteColour(hairPalette, browRow, HairColorRamp.MidGrey) : null)
            ?? ResolveHairTint(state, catalog)
            ?? ResolveSwatchColor(catalog, preset?.Appearance?.HairColorFormKey)
            ?? [0.22f, 0.16f, 0.12f, 1f];
        return new FaceTintLayer(
            browOption.MaskTexture,
            Math.Clamp(tint[0], 0f, 1f),
            Math.Clamp(tint[1], 0f, 1f),
            Math.Clamp(tint[2], 0f, 1f),
            1f,
            browOption.BlendOp,
            AlphaMask: true);
    }

    private static float[]? ResolveSwatchColor(CharGenCatalog catalog, string? formKey)
    {
        if (string.IsNullOrWhiteSpace(formKey)) return null;
        var swatch = FindSwatch(catalog.HairColors, formKey) ?? FindSwatch(catalog.TintColors, formKey);
        return swatch is null ? null : [swatch.R, swatch.G, swatch.B, 1f];
    }

    private static CharGenColorSwatch? FindSwatch(IReadOnlyList<CharGenColorSwatch> swatches, string? formKey)
    {
        if (string.IsNullOrWhiteSpace(formKey)) return null;
        for (int i = 0; i < swatches.Count; i++)
        {
            if (string.Equals(swatches[i].FormKey, formKey, StringComparison.OrdinalIgnoreCase))
                return swatches[i];
        }
        return null;
    }

    private static float[]? TryReadColorForm(string formKeyText)
    {
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(formKeyText, out var key))
            return null;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            if (records.Winner(key) is not { } rec) return null;
            var flagsText = records.GetField(rec, "CLFM\\Flags");
            uint flags = uint.TryParse(flagsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var f) ? f : 0u;
            var colorText = records.GetField(rec, "CLFM\\ColorIndex");
            if (!uint.TryParse(colorText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw))
                return null;
            if ((flags & 0x02u) != 0)
            {
                var idx = BitConverter.Int32BitsToSingle(unchecked((int)raw));
                return float.IsFinite(idx) ? HairColorRamp.Reader(records)(idx) : null;
            }
            return [(raw & 0xff) / 255f, ((raw >> 8) & 0xff) / 255f, ((raw >> 16) & 0xff) / 255f, 1f];
        }, out var rgba) ? rgba : null;
    }

    private static List<string> ResolveHeadPartMeshEntries(string formKeyText, CharGenHeadPartOption option)
    {
        var entries = new List<string>();
        if (!string.IsNullOrWhiteSpace(option.MeshEntry))
            entries.Add(NpcHeadParts.NormalizeMeshEntry(option.MeshEntry));

        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(formKeyText, out var key))
            return entries;

        if (PlayRecordAccess.TryReadRecords(records =>
        {
            if (records.Winner(key) is not { } hdpt) return Array.Empty<string>();
            var extraEntries = new List<string>();
            foreach (var extraKey in records.FormLinks(hdpt, "HNAM"))
            {
                if (records.Winner(extraKey) is not { } extraRec) continue;
                var model = records.GetField(extraRec, "HDPT\\Model");
                if (!string.IsNullOrWhiteSpace(model))
                    extraEntries.Add(NpcHeadParts.NormalizeMeshEntry(model));
            }
            return extraEntries.ToArray();
        }, out var extras) && extras.Length > 0)
        {
            foreach (var e in extras)
            {
                if (!entries.Contains(e, StringComparer.OrdinalIgnoreCase))
                    entries.Add(e);
            }
        }
        return entries;
    }

    private static string? SourceAlbedoPath(ShaderMaterial mat) => ReadSourceDictString(mat, "albedo");

    private static string? SourceMaterialPath(ShaderMaterial mat) => ReadSourceDictString(mat, "material");

    private static string? SourcePalettePath(ShaderMaterial mat) => ReadSourceDictString(mat, "palette") is { Length: > 0 } palette ? palette : null;

    private static bool SourceMaterialHas(ShaderMaterial? mat, string token) =>
        mat is not null && SourceMaterialPath(mat)?.Contains(token, StringComparison.OrdinalIgnoreCase) == true;

    private static string? ReadSourceDictString(ShaderMaterial mat, string key)
    {
        if (!mat.HasMeta(SourceMeta)) return null;
        using var meta = mat.GetMeta(SourceMeta);
        using var dict = meta.AsGodotDictionary();
        if (!dict.ContainsKey(key)) return null;
        using var value = dict[key];
        return value.AsString();
    }

    private static bool IsDynamicPart(MeshInstance3D mesh) => mesh.HasMeta(DynamicSlotMeta);

    internal static ShaderMaterial? FirstShaderMaterial(MeshInstance3D mesh)
    {
        if (mesh.MaterialOverride is ShaderMaterial ov) return ov;
        int count = mesh.Mesh?.GetSurfaceCount() ?? 0;
        for (int i = 0; i < count; i++)
        {
            if (mesh.GetActiveMaterial(i) is ShaderMaterial sm)
                return sm;
        }
        return null;
    }

    internal static bool IsFaceHeadMesh(MeshInstance3D mesh, ShaderMaterial? mat)
    {
        if (IsDynamicPart(mesh)) return false;
        var name = mesh.Name.ToString();
        if (name.Contains("HeadRear", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Contains("Head", StringComparison.OrdinalIgnoreCase)) return true;
        return mat is not null && SourceAlbedoPath(mat)?.Contains("head_d", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool IsBodySkinMesh(MeshInstance3D mesh, ShaderMaterial? mat)
    {
        if (IsDynamicPart(mesh) || IsFaceHeadMesh(mesh, mat)) return false;
        var name = mesh.Name.ToString();
        if (name.Contains("Outfit", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Ring", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Mouth", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Eye", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Lash", StringComparison.OrdinalIgnoreCase)
            || IsFacialHairMesh(mesh, mat)
            || IsHeadHairMesh(mesh, mat)
            || IsEyebrowMesh(mesh, mat))
            return false;
        if (name.Contains("Body", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Hands", StringComparison.OrdinalIgnoreCase)
            || name.Contains("HeadRear", StringComparison.OrdinalIgnoreCase))
            return true;
        return SourceMaterialHas(mat, "BaseHuman");
    }

    private static bool IsFacialHairMesh(MeshInstance3D mesh, ShaderMaterial? mat)
    {
        var name = mesh.Name.ToString();
        return FacialHairTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)) || SourceMaterialHas(mat, "FacialHair");
    }

    private static bool IsEyebrowMesh(MeshInstance3D mesh, ShaderMaterial? mat) =>
        mesh.Name.ToString().Contains("Brow", StringComparison.OrdinalIgnoreCase) || SourceMaterialHas(mat, "Brows");

    private static bool IsHeadHairMesh(MeshInstance3D mesh, ShaderMaterial? mat)
    {
        var name = mesh.Name.ToString();
        if (HairExclusionTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase))) return false;
        return name.Contains("Hair", StringComparison.OrdinalIgnoreCase) || SourceMaterialHas(mat, "HumanHair");
    }

    private sealed record MaterialBaseline(ShaderMaterial OwnedMaterial, Texture2D? BaseTexture, Texture2D? SubsurfaceTexture, Color BaseTint, Color SubsurfaceTint);

    private sealed partial class ModelAppearanceHost : Node
    {
        private readonly Dictionary<(ulong MeshId, int Surface), MaterialBaseline> _baselines = new();
        private readonly Dictionary<string, List<(ulong MeshId, MeshInstance3D Mesh)>> _dynamicParts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _bakedVisibility = new(StringComparer.Ordinal);
        private Skeleton3D? _skeleton;
        private IReadOnlyList<BodyBoneScale> _boneScales = Array.Empty<BodyBoneScale>();
        private (int BoneIdx, Godot.Vector3 Scale)[] _resolvedBoneScales = Array.Empty<(int, Godot.Vector3)>();
        private string? _lastSkinExtrasKey;
        private string? _lastHeadPartsKey;
        private string? _lastHairColorKey;
        private string? _hairPalettePath;
        private BodyWeights? _lastBodyWeights;

        public override void _EnterTree()
        {
            base._EnterTree();
            SetProcess(_resolvedBoneScales.Length > 0 && _skeleton is not null && GodotObject.IsInstanceValid(_skeleton));
        }

        public override void _ExitTree()
        {
            SetProcess(false);
            base._ExitTree();
        }

        public override void _Notification(int what)
        {
            if (what == NotificationPredelete)
            {
                _baselines.Clear();
                _dynamicParts.Clear();
                _bakedVisibility.Clear();
                _skeleton = null;
                _boneScales = Array.Empty<BodyBoneScale>();
                _resolvedBoneScales = Array.Empty<(int, Godot.Vector3)>();
            }
            base._Notification(what);
        }

        public override void _Process(double delta)
        {
            if (_skeleton is null || !GodotObject.IsInstanceValid(_skeleton) || _resolvedBoneScales.Length == 0)
            {
                SetProcess(false);
                return;
            }
            for (int i = 0; i < _resolvedBoneScales.Length; i++)
            {
                var (boneIdx, scale) = _resolvedBoneScales[i];
                _skeleton.SetBonePoseScale(boneIdx, scale);
            }
        }

        private readonly PlayerFaceMorphApplier _faceMorphs = new();

        public void Apply(Node3D model, CharGenAppearanceState state, CharGenCatalog catalog)
        {
            _skeleton = model.GetNodeOrNull<Skeleton3D>("Skeleton3D");

            ApplyHeadParts(model, state, catalog);
            ApplyHairColor(model, state, catalog);
            ApplySkinAndExtras(model, state, catalog);
            ApplyBodyWeights(state.BodyWeights);
            _faceMorphs.ApplyFaceMorphs(model, FaceMorphWeights.Resolve(state, catalog), EnumerateMeshes);
        }

        private void ApplyHeadParts(Node3D model, CharGenAppearanceState state, CharGenCatalog catalog)
        {
            var key = string.Create(
                CultureInfo.InvariantCulture,
                $"{state.Sex}|{state.HairFormKey ?? ""}|{state.HairCleared}|{state.EyebrowFormKey ?? ""}|{state.EyebrowsCleared}|{state.FacialHairFormKey ?? ""}|{state.FacialHairCleared}");
            if (string.Equals(_lastHeadPartsKey, key, StringComparison.Ordinal))
                return;
            _lastHeadPartsKey = key;

            var hairTint = ResolveHairTint(state, catalog);
            ApplyPartSlot(model, "hair", state.HairFormKey, state.HairCleared, catalog.HairstylesFor(state.Sex), hairTint,
                static (m, mat) => IsHeadHairMesh(m, mat));
            ApplyPartSlot(model, "brow", state.EyebrowFormKey, state.EyebrowsCleared, catalog.EyebrowsFor(state.Sex), hairTint,
                static (m, mat) => IsEyebrowMesh(m, mat));
            ApplyPartSlot(model, "beard",
                string.Equals(state.Sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) ? null : state.FacialHairFormKey,
                string.Equals(state.Sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase) || state.FacialHairCleared,
                catalog.FacialHairFor(state.Sex),
                hairTint,
                static (m, mat) => IsFacialHairMesh(m, mat));
        }

        private void ApplyPartSlot(Node3D model, string slot, string? selectedFormKey, bool explicitlyCleared,
            IReadOnlyList<CharGenHeadPartOption> options, float[]? hairTint, Func<MeshInstance3D, ShaderMaterial?, bool> isBakedSlotMesh)
        {
            ClearDynamicSlot(slot);
            if (_skeleton is null || !GodotObject.IsInstanceValid(_skeleton)) return;

            var bakedMeshes = CollectBakedSlotMeshes(model, isBakedSlotMesh);
            if (string.IsNullOrWhiteSpace(selectedFormKey))
            {
                RestoreBakedVisibility(bakedMeshes, explicitlyCleared);
                return;
            }

            var option = options.FirstOrDefault(o => string.Equals(o.FormKey, selectedFormKey, StringComparison.OrdinalIgnoreCase));
            if (option is null || string.IsNullOrWhiteSpace(option.MeshEntry))
            {
                RestoreBakedVisibility(bakedMeshes, false);
                return;
            }

            var spawned = SpawnDynamicPartMeshes(slot, ResolveHeadPartMeshEntries(selectedFormKey, option), hairTint);
            if (spawned.Count == 0)
            {
                RestoreBakedVisibility(bakedMeshes, false);
                return;
            }

            ActorRigAssembly.AddMissingSkinBones(_skeleton);
            _dynamicParts[slot] = spawned;
            foreach (var baked in bakedMeshes) baked.Visible = false;
            NifSkinConverter.HideHairStripsUnderPathTracing(model);
            _lastHairColorKey = null;
        }

        private List<MeshInstance3D> CollectBakedSlotMeshes(Node3D model, Func<MeshInstance3D, ShaderMaterial?, bool> isBakedSlotMesh)
        {
            var bakedMeshes = EnumerateMeshes(model)
                .Where(m => !IsDynamicPart(m) && isBakedSlotMesh(m, FirstShaderMaterial(m)))
                .ToList();
            foreach (var baked in bakedMeshes)
            {
                string id = baked.GetInstanceId().ToString(CultureInfo.InvariantCulture);
                if (!_bakedVisibility.ContainsKey(id)) _bakedVisibility[id] = baked.Visible;
            }
            return bakedMeshes;
        }

        private void RestoreBakedVisibility(List<MeshInstance3D> bakedMeshes, bool cleared)
        {
            foreach (var baked in bakedMeshes)
            {
                string id = baked.GetInstanceId().ToString(CultureInfo.InvariantCulture);
                bool defaultVis = !_bakedVisibility.TryGetValue(id, out var vis) || vis;
                baked.Visible = !cleared && defaultVis;
            }
            _lastHairColorKey = null;
        }

        private List<(ulong MeshId, MeshInstance3D Mesh)> SpawnDynamicPartMeshes(string slot, IReadOnlyList<string> entries, float[]? hairTint)
        {
            var spawned = new List<(ulong MeshId, MeshInstance3D Mesh)>();
            var dataRoot = ToolPaths.Fallout4Root() is { } fo4 ? System.IO.Path.Combine(fo4, "Data") : string.Empty;
            var outRes = AssetCachePaths.Resolve("meshes/actors/character/characterassets");
            var outAbs = ProjectSettings.GlobalizePath(outRes);

            foreach (var entry in entries)
            {
                if (TextureService.FindNifData(entry) is null && TextureService.ResolveNif(entry) is null) continue;
                var converted = NifSkinConverter.ConvertNif(entry, outRes, outAbs, withSkin: true, dataRoot: dataRoot, hairTint: hairTint, meshEntry: entry);
                foreach (var mesh in converted)
                {
                    mesh.SetMeta(DynamicSlotMeta, slot);
                    _skeleton!.AddChild(mesh);
                    if (mesh.Skin is not null) mesh.Skeleton = new NodePath("..");
                    spawned.Add((mesh.GetInstanceId(), mesh));
                }
            }
            return spawned;
        }

        private void ClearDynamicSlot(string slot)
        {
            if (!_dynamicParts.TryGetValue(slot, out var existing))
                return;
            foreach (var (meshId, mesh) in existing)
            {
                PruneBaselines(meshId);
                if (!GodotObject.IsInstanceValid(mesh)) continue;
                mesh.GetParent()?.RemoveChild(mesh);
                mesh.QueueFree();
            }
            _dynamicParts.Remove(slot);
        }

        private void PruneBaselines(ulong meshId)
        {
            if (_baselines.Count == 0) return;
            List<(ulong MeshId, int Surface)>? stale = null;
            foreach (var key in _baselines.Keys)
            {
                if (key.MeshId != meshId) continue;
                stale ??= new List<(ulong, int)>();
                stale.Add(key);
            }
            if (stale is null) return;
            for (int i = 0; i < stale.Count; i++)
                _baselines.Remove(stale[i]);
        }

        private void ApplyHairColor(Node3D model, CharGenAppearanceState state, CharGenCatalog catalog)
        {
            var key = state.HairColorFormKey ?? string.Empty;
            if (string.Equals(_lastHairColorKey, key, StringComparison.Ordinal))
                return;
            _lastHairColorKey = key;
            _hairPalettePath = null;

            var tint = ResolveHairTint(state, catalog);
            var paletteRow = ResolveHairPaletteRow(state, catalog);
            foreach (var mesh in EnumerateMeshes(model))
            {
                if (!mesh.Visible) continue;
                var firstMat = FirstShaderMaterial(mesh);
                if (!IsHeadHairMesh(mesh, firstMat) && !IsFacialHairMesh(mesh, firstMat) && !IsEyebrowMesh(mesh, firstMat))
                    continue;

                foreach (var baseline in EnsureBaselines(mesh))
                {
                    if (tint is null)
                    {
                        RestoreBaseline(baseline);
                        continue;
                    }
                    var albedo = SourceAlbedoPath(baseline.OwnedMaterial);
                    var raw = albedo is null ? null : LoadDdsImage(albedo);
                    var palettePath = SourcePalettePath(baseline.OwnedMaterial);
                    if (palettePath is not null) _hairPalettePath = palettePath;
                    var palette = paletteRow is null || palettePath is null ? null : LoadDdsImage(palettePath);
                    if (raw is not null)
                    {
                        using var tinted = palette is not null
                            ? SkinTintBake.ApplyHairPalette(raw, palette, paletteRow!.Value)
                            : SkinTintBake.ApplyHairTint(raw, tint);
                        var tex = ImageTexture.CreateFromImage(tinted);
                        baseline.OwnedMaterial.SetShaderParameter("base_color_opacity_texture", tex);
                        baseline.OwnedMaterial.SetShaderParameter("base_color_texture_tint", Colors.White);
                    }
                    else
                    {
                        if (baseline.BaseTexture is not null)
                            baseline.OwnedMaterial.SetShaderParameter("base_color_opacity_texture", baseline.BaseTexture);
                        baseline.OwnedMaterial.SetShaderParameter("base_color_texture_tint",
                            new Color(tint[0], tint[1], tint[2], 1f));
                    }
                }
            }
        }

        private void ApplySkinAndExtras(Node3D model, CharGenAppearanceState state, CharGenCatalog catalog)
        {
            var faceLayers = ResolveFaceLayers(state, catalog, _hairPalettePath is { } hairPalette ? LoadDdsImage(hairPalette) : null);
            var skinTint = ResolveSkinTint(state, catalog, faceLayers.Count > 0);
            var extrasKey = string.Join("|", state.Extras.OrderBy(e => e.Category).Select(e => $"{e.Id}:{e.ColorFormKey}:{e.Opacity:F3}"));
            var skinKey = skinTint is null ? "default" : SkinTintBake.Key(skinTint);
            var fullKey = $"{state.Sex}|{state.PresetId}|{state.EyebrowFormKey ?? ""}|{state.EyebrowsCleared}|{state.HairColorFormKey ?? ""}|{_hairPalettePath ?? ""}|{skinKey}|{extrasKey}";
            if (string.Equals(_lastSkinExtrasKey, fullKey, StringComparison.Ordinal))
                return;
            _lastSkinExtrasKey = fullKey;

            foreach (var mesh in EnumerateMeshes(model))
            {
                var firstMat = FirstShaderMaterial(mesh);
                bool isHead = IsFaceHeadMesh(mesh, firstMat);
                bool isBody = !isHead && IsBodySkinMesh(mesh, firstMat);
                if (!isHead && !isBody) continue;

                foreach (var baseline in EnsureBaselines(mesh))
                {
                    if (skinTint is null && (!isHead || faceLayers.Count == 0))
                    {
                        RestoreBaseline(baseline);
                        continue;
                    }

                    var albedo = SourceAlbedoPath(baseline.OwnedMaterial);
                    var raw = albedo is null ? null : LoadDdsImage(albedo);
                    if (raw is not null)
                    {
                        using var baked = isHead
                            ? SkinTintBake.ApplyFaceLayers(raw, skinTint, faceLayers, LoadDdsImage)
                            : SkinTintBake.Apply(raw, skinTint!, multiply: false);
                        var tex = ImageTexture.CreateFromImage(baked);
                        baseline.OwnedMaterial.SetShaderParameter("base_color_opacity_texture", tex);
                        baseline.OwnedMaterial.SetShaderParameter("base_color_texture_tint", Colors.White);
                        ApplySubsurfaceAlbedo(baseline.OwnedMaterial, baked, baseline.SubsurfaceTexture);
                    }
                    else if (skinTint is not null)
                    {
                        var tintColor = new Color(skinTint[0], skinTint[1], skinTint[2], 1f);
                        baseline.OwnedMaterial.SetShaderParameter("base_color_texture_tint", tintColor);
                        if (baseline.SubsurfaceTexture is not null)
                            baseline.OwnedMaterial.SetShaderParameter("subsurface_color_texture_tint", tintColor);
                    }
                }
            }
        }

        private static void ApplySubsurfaceAlbedo(ShaderMaterial material, Image baked, Texture2D? sssTexture)
        {
            if (sssTexture is null) return;
            if (sssTexture.GetImage() is { } sssSource)
            {
                using (sssSource)
                using (var sssUpdated = SkinSubsurfaceTint.ApplyAlbedoToSubsurface(baked, sssSource))
                    material.SetShaderParameter("subsurface_color_weight_texture", ImageTexture.CreateFromImage(sssUpdated));
            }
            material.SetShaderParameter("subsurface_color_texture_tint", Colors.White);
        }

        private void ApplyBodyWeights(BodyWeights weights)
        {
            var normalized = BodyTriangleMath.Normalize(weights.Thin, weights.Muscular, weights.Large);
            if (_lastBodyWeights is { } prev && prev == normalized)
            {
                SetProcess(_resolvedBoneScales.Length > 0 && _skeleton is not null && GodotObject.IsInstanceValid(_skeleton));
                return;
            }
            _lastBodyWeights = normalized;

            if (_skeleton is null || !GodotObject.IsInstanceValid(_skeleton))
            {
                _resolvedBoneScales = Array.Empty<(int, Vector3)>();
                SetProcess(false);
                return;
            }

            if (BodyScaleCalculator.IsBalanced(normalized))
            {
                foreach (var (boneIdx, _) in _resolvedBoneScales)
                    _skeleton.SetBonePoseScale(boneIdx, Vector3.One);
                _resolvedBoneScales = Array.Empty<(int, Vector3)>();
                SetProcess(false);
                return;
            }

            _boneScales = BodyScaleCalculator.ComputeBoneScales(normalized);
            var resolved = new List<(int, Vector3)>(_boneScales.Count);
            foreach (var entry in _boneScales)
            {
                int idx = _skeleton.FindBone(entry.BoneName);
                if (idx < 0) continue;
                var scale = new Vector3(entry.X, entry.Y, entry.Z);
                resolved.Add((idx, scale));
                _skeleton.SetBonePoseScale(idx, scale);
            }
            _resolvedBoneScales = resolved.ToArray();
            SetProcess(_resolvedBoneScales.Length > 0);
        }

        private static List<MeshInstance3D> EnumerateMeshes(Node root)
        {
            var meshes = new List<MeshInstance3D>();
            CollectMeshes(root, meshes);
            return meshes;
        }

        private static void CollectMeshes(Node root, List<MeshInstance3D> meshes)
        {
            int count = root.GetChildCount();
            for (int i = 0; i < count; i++)
            {
                var child = root.GetChild(i);
                if (!GodotObject.IsInstanceValid(child)) continue;
                if (child is MeshInstance3D { Mesh: not null } mesh)
                    meshes.Add(mesh);
                CollectMeshes(child, meshes);
            }
        }

        private List<MaterialBaseline> EnsureBaselines(MeshInstance3D mesh)
        {
            var list = new List<MaterialBaseline>();
            ulong meshId = mesh.GetInstanceId();
            if (mesh.MaterialOverride is ShaderMaterial ov)
            {
                if (!_baselines.TryGetValue((meshId, -1), out var baseline))
                {
                    var owned = (ShaderMaterial)ov.Duplicate();
                    mesh.MaterialOverride = owned;
                    baseline = CaptureBaseline(owned);
                    _baselines[(meshId, -1)] = baseline;
                }
                list.Add(baseline);
                return list;
            }

            int surfaces = mesh.Mesh?.GetSurfaceCount() ?? 0;
            for (int i = 0; i < surfaces; i++)
            {
                if (!_baselines.TryGetValue((meshId, i), out var baseline))
                {
                    if (mesh.GetActiveMaterial(i) is not ShaderMaterial sm) continue;
                    var owned = (ShaderMaterial)sm.Duplicate();
                    mesh.SetSurfaceOverrideMaterial(i, owned);
                    baseline = CaptureBaseline(owned);
                    _baselines[(meshId, i)] = baseline;
                }
                list.Add(baseline);
            }
            return list;
        }

        private static MaterialBaseline CaptureBaseline(ShaderMaterial owned)
        {
            var baseTexVar = owned.GetShaderParameter("base_color_opacity_texture");
            var sssTexVar = owned.GetShaderParameter("subsurface_color_weight_texture");
            var baseTintVar = owned.GetShaderParameter("base_color_texture_tint");
            var sssTintVar = owned.GetShaderParameter("subsurface_color_texture_tint");
            try
            {
                return new MaterialBaseline(
                    owned,
                    baseTexVar.AsGodotObject() as Texture2D,
                    sssTexVar.AsGodotObject() as Texture2D,
                    baseTintVar.VariantType == Variant.Type.Color ? baseTintVar.AsColor() : Colors.White,
                    sssTintVar.VariantType == Variant.Type.Color ? sssTintVar.AsColor() : Colors.White);
            }
            finally
            {
                sssTintVar.Dispose();
                baseTintVar.Dispose();
                sssTexVar.Dispose();
                baseTexVar.Dispose();
            }
        }

        private static void RestoreBaseline(MaterialBaseline baseline)
        {
            if (baseline.BaseTexture is not null)
                baseline.OwnedMaterial.SetShaderParameter("base_color_opacity_texture", baseline.BaseTexture);
            baseline.OwnedMaterial.SetShaderParameter("base_color_texture_tint", baseline.BaseTint);
            if (baseline.SubsurfaceTexture is not null)
            {
                baseline.OwnedMaterial.SetShaderParameter("subsurface_color_weight_texture", baseline.SubsurfaceTexture);
                baseline.OwnedMaterial.SetShaderParameter("subsurface_color_texture_tint", baseline.SubsurfaceTint);
            }
        }
    }
}
