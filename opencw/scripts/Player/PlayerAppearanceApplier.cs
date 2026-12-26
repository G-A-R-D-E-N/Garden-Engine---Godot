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
using HairMeshClassifier = OpenCommonwealth.Services.GameDataConversion.HairMeshClassifier;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static partial class PlayerAppearanceApplier
{
    private const string HostNodeName = "AppearanceHost";
    internal const string DynamicSlotMeta = "chargen_part_slot";
    private const string SourceMeta = "fo4_haze_retro_source";

    private static readonly string[] FacialHairTokens = ["Beard", "Mustache", "Moustache", "FacialHair", "Goatee", "Sideburn", "Stubble"];

    private static readonly string[] HairExclusionTokens = [.. FacialHairTokens, "Lash", "Eye"];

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

    public static bool TryChangeHeadPart(Node3D model, string sex, string headPartKey, bool remove,
        CharGenAppearanceState? currentState, out CharGenAppearanceState? updatedState,
        out string? replacedHeadPartKey, bool removeExtraParts = false)
    {
        updatedState = currentState;
        replacedHeadPartKey = null;
        if (!GodotObject.IsInstanceValid(model) || string.IsNullOrWhiteSpace(headPartKey)) return false;
        var catalog = ResolveCatalog();
        var state = currentState ?? CharGenAppearanceState.Default(sex);
        if (remove && removeExtraParts)
        {
            if (!HasHeadPart(catalog.HairstylesFor(sex), headPartKey)
                && !HasHeadPart(catalog.EyebrowsFor(sex), headPartKey)
                && !HasHeadPart(catalog.FacialHairFor(sex), headPartKey)
                && !HasHeadPart(catalog.EyesFor(sex), headPartKey))
                return false;
            var cleared = state with
            {
                HairFormKey = null,
                HairCleared = true,
                EyebrowFormKey = null,
                EyebrowsCleared = true,
                FacialHairFormKey = null,
                FacialHairCleared = true,
                EyeFormKey = null,
                EyesCleared = true,
            };
            EnsureHost(model).Apply(model, cleared, catalog);
            updatedState = cleared;
            return true;
        }
        CharGenAppearanceState candidate;
        if (HasHeadPart(catalog.HairstylesFor(sex), headPartKey))
        {
            if (remove && !string.Equals(state.HairFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) return true;
            if (!remove && !string.Equals(state.HairFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) replacedHeadPartKey = state.HairFormKey;
            candidate = state with { HairFormKey = remove ? null : headPartKey, HairCleared = remove };
        }
        else if (HasHeadPart(catalog.EyebrowsFor(sex), headPartKey))
        {
            if (remove && !string.Equals(state.EyebrowFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) return true;
            if (!remove && !string.Equals(state.EyebrowFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) replacedHeadPartKey = state.EyebrowFormKey;
            candidate = state with { EyebrowFormKey = remove ? null : headPartKey, EyebrowsCleared = remove };
        }
        else if (HasHeadPart(catalog.FacialHairFor(sex), headPartKey))
        {
            if (remove && !string.Equals(state.FacialHairFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) return true;
            if (!remove && !string.Equals(state.FacialHairFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) replacedHeadPartKey = state.FacialHairFormKey;
            candidate = state with { FacialHairFormKey = remove ? null : headPartKey, FacialHairCleared = remove };
        }
        else if (HasHeadPart(catalog.EyesFor(sex), headPartKey))
        {
            if (remove && !string.Equals(state.EyeFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) return true;
            if (!remove && !string.Equals(state.EyeFormKey, headPartKey, StringComparison.OrdinalIgnoreCase)) replacedHeadPartKey = state.EyeFormKey;
            candidate = state with { EyeFormKey = remove ? null : headPartKey, EyesCleared = remove };
        }
        else
            return false;
        if (!EnsureHost(model).Apply(model, candidate, catalog))
        {
            replacedHeadPartKey = null;
            return false;
        }
        updatedState = candidate;
        return true;
    }

    public static bool TryChangeHeadPart(Node3D model, string sex, string headPartKey, bool remove,
        CharGenAppearanceState? currentState, out CharGenAppearanceState? updatedState) =>
        TryChangeHeadPart(model, sex, headPartKey, remove, currentState, out updatedState, out _, removeExtraParts: false);

    public static bool TryApplyBodyPreset(Node3D model, string presetJson,
        CharGenAppearanceState? currentState, out CharGenAppearanceState? updatedState)
    {
        updatedState = currentState;
        if (!GodotObject.IsInstanceValid(model) || string.IsNullOrWhiteSpace(presetJson)) return false;
        System.Text.Json.JsonDocument doc;
        try { doc = System.Text.Json.JsonDocument.Parse(presetJson); }
        catch (System.Text.Json.JsonException) { return false; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            var root = doc.RootElement;
            var state = currentState ?? CharGenAppearanceState.Default();
            var weights = state.BodyWeights;
            float thin = weights.Thin;
            float muscular = weights.Muscular;
            float large = weights.Large;
            bool changed = false;
            if (TryReadFloat(root, "thin", out var t)) { thin = t; changed = true; }
            if (TryReadFloat(root, "muscular", out var m)) { muscular = m; changed = true; }
            if (TryReadFloat(root, "large", out var l)) { large = l; changed = true; }
            if (TryReadString(root, "sex", out var sex)) { state = state with { Sex = sex }; changed = true; }
            if (TryReadString(root, "skinToneFormKey", out var skin)) { state = state with { SkinToneFormKey = skin }; changed = true; }
            if (TryReadString(root, "hairColorFormKey", out var hairColor)) { state = state with { HairColorFormKey = hairColor }; changed = true; }
            if (TryReadString(root, "hairFormKey", out var hair)) { state = state with { HairFormKey = hair, HairCleared = false }; changed = true; }
            if (TryReadString(root, "eyebrowFormKey", out var brow)) { state = state with { EyebrowFormKey = brow, EyebrowsCleared = false }; changed = true; }
            if (TryReadString(root, "facialHairFormKey", out var beard)) { state = state with { FacialHairFormKey = beard, FacialHairCleared = false }; changed = true; }
            if (TryReadString(root, "eyeFormKey", out var eyes)) { state = state with { EyeFormKey = eyes, EyesCleared = false }; changed = true; }
            if (!changed) return false;
            var candidate = state with { BodyWeights = new BodyWeights(thin, muscular, large) };
            if (!EnsureHost(model).Apply(model, candidate, ResolveCatalog()))
                return false;
            updatedState = candidate;
            return true;
        }
    }

    private static bool HasHeadPart(IReadOnlyList<CharGenHeadPartOption> options, string key) =>
        options.Any(o => string.Equals(o.FormKey, key, StringComparison.OrdinalIgnoreCase));

    private static bool TryReadFloat(System.Text.Json.JsonElement obj, string name, out float value)
    {
        value = 0f;
        foreach (var prop in obj.EnumerateObject())
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind == System.Text.Json.JsonValueKind.Number
                && prop.Value.TryGetSingle(out var parsed)
                && float.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }
        return false;
    }

    private static bool TryReadString(System.Text.Json.JsonElement obj, string name, out string value)
    {
        value = string.Empty;
        foreach (var prop in obj.EnumerateObject())
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                value = prop.Value.GetString() ?? string.Empty;
                return !string.IsNullOrWhiteSpace(value);
            }
        return false;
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

        if (GameLoader.HasLoadOrder)
        {
            if (PlayRecordAccess.TryReadRecords(
                    records => records.ReadArchive(normalized),
                    out var archived,
                    ex => GD.PushWarning($"[Appearance] could not read texture {normalized}: {ex.Message}"))
                && archived is { } bytes)
                loaded = DdsImage.LoadDecompressed(bytes, normalized);
        }

        if (loaded is null)
        {
            var dds = TextureService.ResolveDdsPath(string.Empty, relPath, dataRoot);
            if (dds is not null)
                loaded = DdsImage.LoadDecompressed(dds);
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
            if (PlayerAppearanceRecords.TryReadColorForm(state.SkinToneFormKey) is { } cf)
                return cf;
        }
        if (!hasFaceLayers) return null;
        return catalog.PresetOf(state)?.Appearance?.SkinTintRgba is { Length: >= 3 } presetTint ? presetTint : null;
    }

    private static float[]? ResolveHairTint(CharGenAppearanceState state, CharGenCatalog catalog, string? keyOverride = null)
    {
        var key = keyOverride ?? state.HairColorFormKey;
        if (string.IsNullOrWhiteSpace(key))
            return null;
        if (FindSwatch(catalog.HairColors, key) is { } hairSwatch)
            return [hairSwatch.R, hairSwatch.G, hairSwatch.B, 1f];
        if (FindSwatch(catalog.TintColors, key) is { } tintSwatch)
            return [tintSwatch.R, tintSwatch.G, tintSwatch.B, 1f];
        return PlayerAppearanceRecords.TryReadColorForm(key);
    }

    private static float? ResolveHairPaletteRow(CharGenAppearanceState state, CharGenCatalog catalog, string? keyOverride = null)
    {
        var key = keyOverride ?? state.HairColorFormKey;
        return (FindSwatch(catalog.HairColors, key) ?? FindSwatch(catalog.TintColors, key))?.PaletteRow;
    }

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
                ? PlayerAppearanceRecords.TryReadColorForm(extra.ColorFormKey)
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
            uint blendOp = swatch is { BlendOp: > 0 } ? swatch.BlendOp : option.BlendOp;
            if (!alphaMask && SkinTintBake.IsPureWhiteNonPaintTint(option.MaskTexture, option.Name, r, g, b, blendOp)) continue;
            layers.Add(new FaceTintLayer(
                option.MaskTexture,
                r,
                g,
                b,
                opacity,
                blendOp,
                AlphaMask: alphaMask));
        }
        if (!state.EyebrowsCleared && !hasBrowLayer && TryResolveBrowTintLayer(state, catalog, hairPalette) is { } browLayer)
            layers.Add(browLayer);
        return layers;
    }

    private static FaceTintLayer? TryResolveBrowTintLayer(CharGenAppearanceState state, CharGenCatalog catalog, Image? hairPalette)
    {
        var preset = catalog.PresetOf(state);
        var browKey = !string.IsNullOrWhiteSpace(state.EyebrowFormKey)
            ? state.EyebrowFormKey
            : preset?.Appearance?.EyebrowFormKey;
        if (string.IsNullOrWhiteSpace(browKey)) return null;
        var browOption = catalog.EyebrowsFor(state.Sex).FirstOrDefault(o => string.Equals(o.FormKey, browKey, StringComparison.OrdinalIgnoreCase))
            ?? catalog.Eyebrows.FirstOrDefault(o => string.Equals(o.FormKey, browKey, StringComparison.OrdinalIgnoreCase));
        if (browOption is null || string.IsNullOrWhiteSpace(browOption.MaskTexture)) return null;
        var facialKey = state.FacialHairColorFormKey ?? state.HairColorFormKey;
        var tint = (hairPalette is not null && ResolveHairPaletteRow(state, catalog, facialKey) is { } browRow
                ? SkinTintBake.HairPaletteColour(hairPalette, browRow, HairColorRamp.MidGrey) : null)
            ?? ResolveHairTint(state, catalog, facialKey)
            ?? ResolveSwatchColor(catalog, preset?.Appearance?.FacialHairColorFormKey ?? preset?.Appearance?.HairColorFormKey)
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

    internal static bool IsBodySkinMesh(MeshInstance3D mesh, ShaderMaterial? mat)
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
        HairMeshClassifier.IsBrow(mesh.Name.ToString()) || SourceMaterialHas(mat, "Brows");

    private static bool IsHeadHairMesh(MeshInstance3D mesh, ShaderMaterial? mat)
    {
        var name = mesh.Name.ToString();
        if (HairMeshClassifier.IsBrow(name) || HairExclusionTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase))) return false;
        return name.Contains("Hair", StringComparison.OrdinalIgnoreCase) || SourceMaterialHas(mat, "HumanHair");
    }

    internal static bool IsEyeMesh(MeshInstance3D mesh, ShaderMaterial? mat)
    {
        var name = mesh.Name.ToString();
        if (name.Contains("Brow", StringComparison.OrdinalIgnoreCase))
            return false;
        if (name.Contains("Eye", StringComparison.OrdinalIgnoreCase)
            || OverlayDraw.EyeShape(name, "EyeLashes")
            || name.Contains("Lashes", StringComparison.OrdinalIgnoreCase))
            return true;
        return mat?.Shader?.ResourcePath is { } path
            && OpenCommonwealth.Services.Materials.OpenPbr.OpenPbrShaderVariant.IsEyePath(path);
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

        public bool Apply(Node3D model, CharGenAppearanceState state, CharGenCatalog catalog)
        {
            _skeleton = model.GetNodeOrNull<Skeleton3D>("Skeleton3D");

            bool headPartsOk = ApplyHeadParts(model, state, catalog);
            ApplyHairColor(model, state, catalog);
            ApplySkinAndExtras(model, state, catalog);
            ApplyBodyWeights(state.BodyWeights);
            _faceMorphs.ApplyFaceMorphs(model, FaceMorphWeights.Resolve(state, catalog), EnumerateMeshes);
            return headPartsOk;
        }

        private bool ApplyHeadParts(Node3D model, CharGenAppearanceState state, CharGenCatalog catalog)
        {
            var key = string.Create(
                CultureInfo.InvariantCulture,
                $"{state.Sex}|{state.HairFormKey ?? ""}|{state.HairCleared}|{state.EyebrowFormKey ?? ""}|{state.EyebrowsCleared}|{state.FacialHairFormKey ?? ""}|{state.FacialHairCleared}|{state.EyeFormKey ?? ""}|{state.EyesCleared}");
            if (string.Equals(_lastHeadPartsKey, key, StringComparison.Ordinal))
                return true;

            var hairTint = ResolveHairTint(state, catalog);
            var beardTint = ResolveHairTint(state, catalog, state.FacialHairColorFormKey ?? state.HairColorFormKey);
            bool female = string.Equals(state.Sex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase);
            bool prewar = model.GetParent()?.GetParent() is not PlayerController pc || pc.IsPrewarBody;
            bool ok = true;
            ok &= ApplyPartSlot(model, new("hair", state.HairFormKey, state.HairCleared, catalog.HairstylesFor(state.Sex), hairTint, static (m, mat) => IsHeadHairMesh(m, mat)), female, prewar).Installed;
            ok &= ApplyPartSlot(model, new("brow", state.EyebrowFormKey, state.EyebrowsCleared, catalog.EyebrowsFor(state.Sex), beardTint, static (m, mat) => IsEyebrowMesh(m, mat)), female, prewar).Installed;
            ok &= ApplyPartSlot(model, new("beard", female ? null : state.FacialHairFormKey, female || state.FacialHairCleared, catalog.FacialHairFor(state.Sex), beardTint, static (m, mat) => IsFacialHairMesh(m, mat)), female, prewar).Installed;
            var (eyesChanged, eyesInstalled) = ApplyPartSlot(model, new("eyes", state.EyeFormKey, state.EyesCleared, catalog.EyesFor(state.Sex), null, static (m, mat) => IsEyeMesh(m, mat)), female, prewar);
            ok &= eyesInstalled;
            if (eyesChanged)
                model.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController))?.RefreshRig();
            if (ok)
                _lastHeadPartsKey = key;
            return ok;
        }

        private readonly record struct PartSlotSpec(string Slot, string? FormKey, bool Cleared, IReadOnlyList<CharGenHeadPartOption> Options, float[]? Tint, Func<MeshInstance3D, ShaderMaterial?, bool> Match);

        private (bool Changed, bool Installed) ApplyPartSlot(Node3D model, PartSlotSpec spec, bool female, bool prewar)
        {
            bool hadDynamic = _dynamicParts.ContainsKey(spec.Slot);
            if (_skeleton is null || !GodotObject.IsInstanceValid(_skeleton))
                return (false, string.IsNullOrWhiteSpace(spec.FormKey));

            var bakedMeshes = CollectBakedSlotMeshes(model, spec.Match);
            if (string.IsNullOrWhiteSpace(spec.FormKey))
            {
                ClearDynamicSlot(spec.Slot);
                RestoreBakedVisibility(bakedMeshes, spec.Cleared);
                return (hadDynamic || spec.Cleared, true);
            }

            var option = spec.Options.FirstOrDefault(o => string.Equals(o.FormKey, spec.FormKey, StringComparison.OrdinalIgnoreCase));
            if (option is null || string.IsNullOrWhiteSpace(option.MeshEntry))
                return (false, false);

            var (entries, partFaceGen) = PlayerAppearanceRecords.ResolveHeadPartAssets(spec.FormKey, option, female, prewar);
            var spawned = SpawnDynamicPartMeshes(spec.Slot, entries, spec.Tint, partFaceGen);
            if (spawned.Count == 0)
                return (false, false);

            ClearDynamicSlot(spec.Slot);
            ActorRigAssembly.AddMissingSkinBones(_skeleton);
            _dynamicParts[spec.Slot] = spawned;
            foreach (var baked in bakedMeshes)
            {
                baked.Visible = false;
                baked.SetMeta(NifSkinSegments.AppearanceHiddenMeta, true);
            }
            NifSkinConverter.HideHairStripsUnderPathTracing(model);
            _lastHairColorKey = null;
            return (true, true);
        }

        private List<MeshInstance3D> CollectBakedSlotMeshes(Node3D model, Func<MeshInstance3D, ShaderMaterial?, bool> isBakedSlotMesh)
        {
            var bakedMeshes = EnumerateMeshes(model)
                .Where(m => !IsDynamicPart(m) && isBakedSlotMesh(m, FirstShaderMaterial(m)))
                .ToList();
            foreach (var baked in bakedMeshes)
            {
                string id = baked.GetInstanceId().ToString(CultureInfo.InvariantCulture);
                if (!_bakedVisibility.ContainsKey(id))
                    _bakedVisibility[id] = baked.HasMeta(NifSkinSegments.EquipmentCulledMeta) || baked.Visible;
            }
            return bakedMeshes;
        }

        private void RestoreBakedVisibility(List<MeshInstance3D> bakedMeshes, bool cleared)
        {
            foreach (var baked in bakedMeshes)
            {
                string id = baked.GetInstanceId().ToString(CultureInfo.InvariantCulture);
                bool defaultVis = !_bakedVisibility.TryGetValue(id, out var vis) || vis;
                if (cleared)
                {
                    baked.Visible = false;
                    baked.SetMeta(NifSkinSegments.AppearanceHiddenMeta, true);
                }
                else
                {
                    if (baked.HasMeta(NifSkinSegments.AppearanceHiddenMeta))
                        baked.RemoveMeta(NifSkinSegments.AppearanceHiddenMeta);
                    baked.Visible = defaultVis && !baked.HasMeta(NifSkinSegments.EquipmentCulledMeta);
                }
            }
            _lastHairColorKey = null;
        }

        private List<(ulong MeshId, MeshInstance3D Mesh)> SpawnDynamicPartMeshes(string slot, IReadOnlyList<string> entries, float[]? hairTint, ActorFaceGenData? partFaceGen = null)
        {
            var spawned = new List<(ulong MeshId, MeshInstance3D Mesh)>();
            var dataRoot = ToolPaths.Fallout4Root() is { } fo4 ? System.IO.Path.Combine(fo4, "Data") : string.Empty;
            var outRes = AssetCachePaths.Resolve("meshes/actors/character/characterassets");
            var outAbs = ProjectSettings.GlobalizePath(outRes);

            foreach (var entry in entries)
            {
                if (TextureService.FindNifData(entry) is null && TextureService.ResolveNif(entry) is null) continue;
                var converted = NifSkinConverter.ConvertNif(entry, outRes, outAbs, withSkin: true, dataRoot: dataRoot, hairTint: hairTint, faceGen: partFaceGen, meshEntry: entry);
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
            var facialKey = state.FacialHairColorFormKey ?? state.HairColorFormKey;
            var key = $"{state.HairColorFormKey ?? ""}|{facialKey ?? ""}";
            if (string.Equals(_lastHairColorKey, key, StringComparison.Ordinal))
                return;
            _lastHairColorKey = key;
            _hairPalettePath = null;

            var hairTint = ResolveHairTint(state, catalog);
            var hairRow = ResolveHairPaletteRow(state, catalog);
            var facialTint = ResolveHairTint(state, catalog, facialKey);
            var facialRow = ResolveHairPaletteRow(state, catalog, facialKey);
            foreach (var mesh in EnumerateMeshes(model))
            {
                if (!mesh.Visible) continue;
                var firstMat = FirstShaderMaterial(mesh);
                bool isFacial = IsFacialHairMesh(mesh, firstMat) || IsEyebrowMesh(mesh, firstMat);
                if (!isFacial && !IsHeadHairMesh(mesh, firstMat))
                    continue;
                var tint = isFacial ? facialTint : hairTint;
                var paletteRow = isFacial ? facialRow : hairRow;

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
            var fullKey = $"{state.Sex}|{state.PresetId}|{state.EyebrowFormKey ?? ""}|{state.EyebrowsCleared}|{state.HairColorFormKey ?? ""}|{state.FacialHairColorFormKey ?? ""}|{_hairPalettePath ?? ""}|{skinKey}|{extrasKey}";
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
