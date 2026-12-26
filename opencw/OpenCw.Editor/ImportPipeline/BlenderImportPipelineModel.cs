using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpenCommonwealth.Editor.ImportPipeline;

public enum AssetImportCategory
{
    Character,
    Npc,
    Weapon,
    Armor,
    Prop,
    Architecture,
}

public enum SourceMeshFormat
{
    Glb,
    Gltf,
    Fbx,
    Obj,
    Dae,
    Blend,
    Unknown,
}

public enum ImportFindingSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record SocketAnchorSpec(
    string Name,
    string Purpose,
    bool Required,
    float PosX,
    float PosY,
    float PosZ);

public sealed record ImportValidationFinding(
    ImportFindingSeverity Severity,
    string Code,
    string Message);

public sealed record BlenderImportSettings(
    string SourceFilePath,
    string AssetName,
    AssetImportCategory Category,
    string TargetModDirectory,
    float ScaleMultiplier = 1.0f,
    bool ConvertZUpToYUp = true,
    bool GenerateCollision = true,
    bool GenerateLods = true,
    bool BindOpenPbrMaterial = true,
    string SkeletonPreset = "Humanoid",
    string Author = "");

public sealed record ImportPipelinePlan(
    string AssetName,
    AssetImportCategory Category,
    SourceMeshFormat SourceFormat,
    string SourceFilePath,
    string OutputAssetDir,
    string CopiedMeshPath,
    string ScenePath,
    string MaterialPath,
    string MetadataPath,
    IReadOnlyList<SocketAnchorSpec> Sockets,
    IReadOnlyList<ImportValidationFinding> Findings,
    bool IsReady,
    string? BlenderConvertArgs = null,
    float ScaleMultiplier = 1.0f,
    bool ConvertZUpToYUp = true,
    bool GenerateCollision = true,
    bool GenerateLods = true,
    bool BindOpenPbrMaterial = true,
    string SkeletonPreset = "Humanoid",
    string Author = "");

public sealed record ImportExecutionResult(
    bool Success,
    string Message,
    string OutputAssetDir,
    string ScenePath,
    string MaterialPath,
    string MetadataPath,
    string CopiedMeshPath,
    bool MeshCopied,
    bool BlenderConversionRequired);

public static class AssetImportCategoryExtensions
{
    public static string DisplayName(this AssetImportCategory category)
    {
        if (category == AssetImportCategory.Character) return "Character";
        if (category == AssetImportCategory.Npc) return "NPC";
        if (category == AssetImportCategory.Weapon) return "Weapon";
        if (category == AssetImportCategory.Armor) return "Armor";
        if (category == AssetImportCategory.Prop) return "Prop";
        if (category == AssetImportCategory.Architecture) return "Architecture";
        return category.ToString();
    }

    public static string Description(this AssetImportCategory category)
    {
        if (category == AssetImportCategory.Character)
            return "Playable character mesh with humanoid rig sockets, eye camera anchor, and CharacterBody3D prefab.";
        if (category == AssetImportCategory.Npc)
            return "Non-player character or companion with AI skeleton anchors, weapon grip sockets, and CharacterBody3D prefab.";
        if (category == AssetImportCategory.Weapon)
            return "First- or third-person weapon with muzzle, grip, optic, magazine, and shell-ejection sockets.";
        if (category == AssetImportCategory.Armor)
            return "Wearable armor piece or outfit attachment with bone mount and body-slot anchor points.";
        if (category == AssetImportCategory.Prop)
            return "Static or interactive world prop with snap pivot, interaction marker, and StaticBody3D prefab.";
        if (category == AssetImportCategory.Architecture)
            return "Modular building kit piece, wall, floor, or doorway with grid snap pivot and StaticBody3D collision.";
        return "3D asset prefab for Garden Engine.";
    }

    public static string DefaultSubfolder(this AssetImportCategory category)
    {
        if (category == AssetImportCategory.Character) return "characters";
        if (category == AssetImportCategory.Npc) return "npcs";
        if (category == AssetImportCategory.Weapon) return "weapons";
        if (category == AssetImportCategory.Armor) return "armor";
        if (category == AssetImportCategory.Prop) return "props";
        if (category == AssetImportCategory.Architecture) return "architecture";
        return "misc";
    }

    public static string RootNodeType(this AssetImportCategory category)
    {
        if (category is AssetImportCategory.Character or AssetImportCategory.Npc) return "CharacterBody3D";
        if (category is AssetImportCategory.Prop or AssetImportCategory.Architecture) return "StaticBody3D";
        if (category is AssetImportCategory.Weapon or AssetImportCategory.Armor) return "Node3D";
        return "Node3D";
    }

    public static IReadOnlyList<SocketAnchorSpec> DefaultSockets(this AssetImportCategory category)
    {
        if (category == AssetImportCategory.Weapon)
            return
            [
                new("Muzzle", "Projectile spawn and muzzle-flash FX origin", true, 0.0f, 0.08f, -0.55f),
                new("GripRight", "Primary hand IK / right-hand attach point", true, 0.0f, 0.0f, 0.0f),
                new("GripLeft", "Support hand IK / foregrip attach point", false, 0.0f, -0.01f, -0.26f),
                new("OpticMount", "Scope, reflex sight, or iron-sight rail anchor", false, 0.0f, 0.12f, -0.14f),
                new("MagSocket", "Detachable magazine reload socket", false, 0.0f, -0.08f, -0.12f),
                new("EjectPort", "Spent casing ejection and smoke origin", false, 0.04f, 0.07f, -0.08f),
            ];
        if (category is AssetImportCategory.Character or AssetImportCategory.Npc)
            return
            [
                new("Root", "Ground-plane root motion and nav pivot", true, 0.0f, 0.0f, 0.0f),
                new("Pelvis", "Center of mass and lower-body animation root", true, 0.0f, 0.96f, 0.0f),
                new("Spine", "Torso twist, backpack, and chest rig anchor", true, 0.0f, 1.24f, 0.0f),
                new("Head", "Look-at target, helmet, and dialogue focus", true, 0.0f, 1.62f, 0.0f),
                new("WeaponRight", "Right-hand equipped weapon socket", true, 0.28f, 0.92f, -0.12f),
                new("WeaponLeft", "Left-hand shield, torch, or support grip", false, -0.28f, 0.92f, -0.12f),
                new("CameraEye", "First-person camera and line-of-sight origin", true, 0.0f, 1.68f, -0.10f),
            ];
        if (category == AssetImportCategory.Armor)
            return
            [
                new("AttachBone", "Target skeleton bone for rigid or skinned mounting", true, 0.0f, 1.24f, 0.0f),
                new("BodySlotAnchor", "Equipment slot origin and clipping offset pivot", true, 0.0f, 0.0f, 0.0f),
            ];
        if (category is AssetImportCategory.Prop or AssetImportCategory.Architecture)
            return
            [
                new("Origin", "World placement origin at mesh base", true, 0.0f, 0.0f, 0.0f),
                new("SnapPivot", "Modular grid or surface alignment pivot", true, 0.0f, 0.0f, 0.0f),
                new("InteractionMarker", "Player prompt, sit/use, or activation anchor", false, 0.0f, 1.0f, -0.45f),
            ];
        return
        [
            new("Origin", "Default placement origin", true, 0.0f, 0.0f, 0.0f),
        ];
    }
}

public static class BlenderImportPipelineModel
{
    public static readonly string[] SkeletonPresets = ["Humanoid", "PowerArmor", "Creature", "None"];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static SourceMeshFormat DetectFormat(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return SourceMeshFormat.Unknown;

        string ext = Path.GetExtension(path.Trim()).ToLowerInvariant();
        if (ext == ".glb") return SourceMeshFormat.Glb;
        if (ext == ".gltf") return SourceMeshFormat.Gltf;
        if (ext == ".fbx") return SourceMeshFormat.Fbx;
        if (ext == ".obj") return SourceMeshFormat.Obj;
        if (ext == ".dae") return SourceMeshFormat.Dae;
        if (ext == ".blend") return SourceMeshFormat.Blend;
        return SourceMeshFormat.Unknown;
    }

    public static bool IsGodotNativeFormat(SourceMeshFormat format) =>
        format is SourceMeshFormat.Glb or SourceMeshFormat.Gltf or SourceMeshFormat.Fbx or SourceMeshFormat.Obj or SourceMeshFormat.Dae;

    public static bool IsSafeAssetName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return false;

        string trimmed = rawName.Trim();
        if (trimmed is "." or "..")
            return false;

        if (trimmed.Contains("..", StringComparison.Ordinal))
            return false;

        if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains(':'))
            return false;

        if (Path.IsPathRooted(trimmed))
            return false;

        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (char ch in trimmed)
        {
            if (Array.IndexOf(invalid, ch) >= 0)
                return false;
        }

        return true;
    }

    public static string SanitizeSlug(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.Empty;

        var sb = new StringBuilder(rawName.Length);
        bool lastWasUnderscore = false;

        foreach (char ch in rawName.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastWasUnderscore = false;
            }
            else if (ch is ' ' or '-' or '_' or '.')
            {
                if (sb.Length > 0 && !lastWasUnderscore)
                {
                    sb.Append('_');
                    lastWasUnderscore = true;
                }
            }
        }

        return sb.ToString().Trim('_');
    }

    public static ImportPipelinePlan BuildPlan(BlenderImportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var findings = new List<ImportValidationFinding>();
        string sourcePath = settings.SourceFilePath?.Trim() ?? string.Empty;
        string rawName = settings.AssetName?.Trim() ?? string.Empty;
        string modDir = settings.TargetModDirectory?.Trim() ?? string.Empty;
        SourceMeshFormat format = DetectFormat(sourcePath);

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            findings.Add(new(
                ImportFindingSeverity.Error,
                "source.missing",
                "Select a source 3D model file (.glb, .gltf, .fbx, .obj, .dae, or .blend)."));
        }
        else if (format == SourceMeshFormat.Unknown)
        {
            findings.Add(new(
                ImportFindingSeverity.Error,
                "source.unsupported_format",
                $"Unsupported file format '{Path.GetExtension(sourcePath)}'. Use .glb, .gltf, .fbx, .obj, .dae, or .blend."));
        }
        else if (!File.Exists(sourcePath))
        {
            findings.Add(new(
                ImportFindingSeverity.Warning,
                "source.not_found",
                $"Source file does not exist on disk yet: {sourcePath}"));
        }

        if (!IsSafeAssetName(rawName))
        {
            findings.Add(new(
                ImportFindingSeverity.Error,
                "asset_name.invalid",
                "Asset name must be a single safe name without path separators, colons, or '..'."));
        }

        string slug = IsSafeAssetName(rawName) ? SanitizeSlug(rawName) : string.Empty;
        if (IsSafeAssetName(rawName) && string.IsNullOrEmpty(slug))
        {
            findings.Add(new(
                ImportFindingSeverity.Error,
                "asset_name.empty_slug",
                "Asset name must contain at least one letter or number."));
        }

        if (string.IsNullOrWhiteSpace(modDir))
        {
            findings.Add(new(
                ImportFindingSeverity.Error,
                "target_mod.missing",
                "Choose or activate a target Garden Mod directory before importing."));
        }
        else if (modDir.Contains("..", StringComparison.Ordinal))
        {
            findings.Add(new(
                ImportFindingSeverity.Error,
                "target_mod.unsafe",
                "Target mod directory must not contain '..' path traversal segments."));
        }

        if (!float.IsFinite(settings.ScaleMultiplier) || settings.ScaleMultiplier <= 0.0f)
        {
            findings.Add(new(
                ImportFindingSeverity.Error,
                "scale.invalid",
                "Scale multiplier must be a finite positive number."));
        }
        else if (Math.Abs(settings.ScaleMultiplier - 1.0f) > 0.001f)
        {
            findings.Add(new(
                ImportFindingSeverity.Info,
                "scale.custom",
                $"Custom scale {settings.ScaleMultiplier.ToString("0.###", CultureInfo.InvariantCulture)}x will be applied to the prefab root."));
        }

        string categoryFolder = settings.Category.DefaultSubfolder();
        string outputAssetDir = string.IsNullOrWhiteSpace(modDir) || string.IsNullOrEmpty(slug)
            ? string.Empty
            : Path.Combine(modDir, "assets", categoryFolder, slug);

        string meshFileName = format == SourceMeshFormat.Blend
            ? $"{slug}.glb"
            : !string.IsNullOrEmpty(slug) && format != SourceMeshFormat.Unknown
                ? $"{slug}{Path.GetExtension(sourcePath).ToLowerInvariant()}"
                : $"{slug}.glb";

        string copiedMeshPath = string.IsNullOrEmpty(outputAssetDir)
            ? string.Empty
            : Path.Combine(outputAssetDir, meshFileName);
        string scenePath = string.IsNullOrEmpty(outputAssetDir)
            ? string.Empty
            : Path.Combine(outputAssetDir, $"{slug}.tscn");
        string materialPath = string.IsNullOrEmpty(outputAssetDir)
            ? string.Empty
            : Path.Combine(outputAssetDir, $"{slug}_mat.tres");
        string metadataPath = string.IsNullOrEmpty(outputAssetDir)
            ? string.Empty
            : Path.Combine(outputAssetDir, "garden_asset.json");

        string? blenderConvertArgs = null;
        if (format == SourceMeshFormat.Blend)
        {
            string yUpFlag = settings.ConvertZUpToYUp ? "True" : "False";
            string expr =
                $"import bpy; bpy.ops.export_scene.gltf(filepath=r'{copiedMeshPath}', export_format='GLB', export_yup={yUpFlag}, export_apply=True)";
            blenderConvertArgs = $"--background \"{sourcePath}\" --python-expr \"{expr}\"";

            findings.Add(new(
                ImportFindingSeverity.Warning,
                "source.blend_conversion",
                ".blend files require headless Blender export to .glb before Godot loads the mesh."));
        }
        else if (IsGodotNativeFormat(format))
        {
            findings.Add(new(
                ImportFindingSeverity.Info,
                "source.native_format",
                $"{format.ToString().ToUpperInvariant()} is natively supported by Godot 4.8."));
        }

        if (settings.Category is AssetImportCategory.Character or AssetImportCategory.Npc
            && string.Equals(settings.SkeletonPreset, "None", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new(
                ImportFindingSeverity.Warning,
                "skeleton.none",
                "Skeleton preset is 'None' for a character/NPC asset; animation retargeting will be disabled."));
        }

        bool hasErrors = false;
        foreach (var f in findings)
        {
            if (f.Severity == ImportFindingSeverity.Error)
            {
                hasErrors = true;
                break;
            }
        }

        string normalizedName = string.IsNullOrEmpty(slug) ? rawName : slug;
        IReadOnlyList<SocketAnchorSpec> sockets = settings.Category.DefaultSockets();

        return new ImportPipelinePlan(
            AssetName: normalizedName,
            Category: settings.Category,
            SourceFormat: format,
            SourceFilePath: sourcePath,
            OutputAssetDir: outputAssetDir,
            CopiedMeshPath: copiedMeshPath,
            ScenePath: scenePath,
            MaterialPath: materialPath,
            MetadataPath: metadataPath,
            Sockets: sockets,
            Findings: findings,
            IsReady: !hasErrors,
            BlenderConvertArgs: blenderConvertArgs,
            ScaleMultiplier: settings.ScaleMultiplier,
            ConvertZUpToYUp: settings.ConvertZUpToYUp,
            GenerateCollision: settings.GenerateCollision,
            GenerateLods: settings.GenerateLods,
            BindOpenPbrMaterial: settings.BindOpenPbrMaterial,
            SkeletonPreset: string.IsNullOrWhiteSpace(settings.SkeletonPreset) ? "Humanoid" : settings.SkeletonPreset.Trim(),
            Author: settings.Author?.Trim() ?? string.Empty);
    }

    public static ImportExecutionResult ExecuteImport(ImportPipelinePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.IsReady)
        {
            string firstError = "Import plan has validation errors.";
            foreach (var f in plan.Findings)
            {
                if (f.Severity == ImportFindingSeverity.Error)
                {
                    firstError = f.Message;
                    break;
                }
            }

            return new ImportExecutionResult(
                Success: false,
                Message: firstError,
                OutputAssetDir: plan.OutputAssetDir,
                ScenePath: plan.ScenePath,
                MaterialPath: plan.MaterialPath,
                MetadataPath: plan.MetadataPath,
                CopiedMeshPath: plan.CopiedMeshPath,
                MeshCopied: false,
                BlenderConversionRequired: plan.SourceFormat == SourceMeshFormat.Blend);
        }

        Directory.CreateDirectory(plan.OutputAssetDir);

        bool meshCopied = false;
        bool blenderNeeded = plan.SourceFormat == SourceMeshFormat.Blend;

        if (!blenderNeeded
            && !string.IsNullOrWhiteSpace(plan.SourceFilePath)
            && File.Exists(plan.SourceFilePath))
        {
            string srcFull = Path.GetFullPath(plan.SourceFilePath);
            string dstFull = Path.GetFullPath(plan.CopiedMeshPath);
            if (!string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(srcFull, dstFull, overwrite: true);
            }
            meshCopied = true;
        }

        if (plan.BindOpenPbrMaterial)
        {
            string materialText = BuildStarterMaterialTres(plan);
            File.WriteAllText(plan.MaterialPath, materialText, new UTF8Encoding(false));
        }

        string sceneText = BuildPrefabSceneTscn(plan);
        File.WriteAllText(plan.ScenePath, sceneText, new UTF8Encoding(false));

        string metadataJson = BuildSidecarJson(plan, meshCopied);
        File.WriteAllText(plan.MetadataPath, metadataJson, new UTF8Encoding(false));

        string summary = blenderNeeded
            ? $"Scaffolded prefab & sockets for '{plan.AssetName}'. Run Blender CLI with generated args to produce '{Path.GetFileName(plan.CopiedMeshPath)}'."
            : meshCopied
                ? $"Imported '{plan.AssetName}' ({plan.Category.DisplayName()}) with {plan.Sockets.Count} sockets."
                : $"Scaffolded prefab for '{plan.AssetName}' (source mesh was not present on disk to copy).";

        return new ImportExecutionResult(
            Success: true,
            Message: summary,
            OutputAssetDir: plan.OutputAssetDir,
            ScenePath: plan.ScenePath,
            MaterialPath: plan.BindOpenPbrMaterial ? plan.MaterialPath : string.Empty,
            MetadataPath: plan.MetadataPath,
            CopiedMeshPath: plan.CopiedMeshPath,
            MeshCopied: meshCopied,
            BlenderConversionRequired: blenderNeeded);
    }

    public static string BuildStarterMaterialTres(ImportPipelinePlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[gd_resource type=\"StandardMaterial3D\" format=3]");
        sb.AppendLine();
        sb.AppendLine("[resource]");
        sb.AppendLine($"resource_name = \"{EscapeTscnString(plan.AssetName)}_OpenPBR\"");
        sb.AppendLine("albedo_color = Color(0.78, 0.78, 0.78, 1)");
        sb.AppendLine("metallic = 0.0");
        sb.AppendLine("roughness = 0.55");
        sb.AppendLine("specular_mode = 0");
        return sb.ToString();
    }

    public static string BuildPrefabSceneTscn(ImportPipelinePlan plan)
    {
        string rootType = plan.Category.RootNodeType();
        bool addCollision = plan.GenerateCollision && rootType is "CharacterBody3D" or "StaticBody3D";
        int loadSteps = 1 + (addCollision ? 1 : 0);

        var sb = new StringBuilder();
        sb.AppendLine($"[gd_scene load_steps={loadSteps} format=3]");
        sb.AppendLine();

        if (addCollision)
        {
            if (rootType == "CharacterBody3D")
            {
                sb.AppendLine("[sub_resource type=\"CapsuleShape3D\" id=\"CollisionShape_1\"]");
                sb.AppendLine("radius = 0.35");
                sb.AppendLine("height = 1.8");
            }
            else
            {
                sb.AppendLine("[sub_resource type=\"BoxShape3D\" id=\"CollisionShape_1\"]");
                sb.AppendLine("size = Vector3(1, 1, 1)");
            }
            sb.AppendLine();
        }

        sb.AppendLine($"[node name=\"{EscapeTscnString(plan.AssetName)}\" type=\"{rootType}\"]");
        if (Math.Abs(plan.ScaleMultiplier - 1.0f) > 0.0001f)
        {
            string s = FormatFloat(plan.ScaleMultiplier);
            sb.AppendLine($"transform = Transform3D({s}, 0, 0, 0, {s}, 0, 0, 0, {s}, 0, 0, 0)");
        }
        sb.AppendLine();

        if (addCollision)
        {
            sb.AppendLine("[node name=\"CollisionShape3D\" type=\"CollisionShape3D\" parent=\".\"]");
            if (rootType == "CharacterBody3D")
            {
                sb.AppendLine("transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0.9, 0)");
            }
            sb.AppendLine("shape = SubResource(\"CollisionShape_1\")");
            sb.AppendLine();
        }

        sb.AppendLine("[node name=\"MeshRoot\" type=\"Node3D\" parent=\".\"]");
        sb.AppendLine();

        sb.AppendLine("[node name=\"Sockets\" type=\"Node3D\" parent=\".\"]");
        sb.AppendLine();

        foreach (var socket in plan.Sockets)
        {
            sb.AppendLine($"[node name=\"{EscapeTscnString(socket.Name)}\" type=\"Marker3D\" parent=\"Sockets\"]");
            if (socket.PosX != 0.0f || socket.PosY != 0.0f || socket.PosZ != 0.0f)
            {
                sb.AppendLine(
                    $"transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, {FormatFloat(socket.PosX)}, {FormatFloat(socket.PosY)}, {FormatFloat(socket.PosZ)})");
            }
            sb.AppendLine($"editor_description = \"{EscapeTscnString(socket.Purpose)}\"");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string BuildSidecarJson(ImportPipelinePlan plan, bool meshCopied)
    {
        var payload = new
        {
            schema = "garden.asset.v1",
            assetName = plan.AssetName,
            category = plan.Category.ToString(),
            rootNodeType = plan.Category.RootNodeType(),
            sourceFormat = plan.SourceFormat.ToString(),
            sourceFileName = string.IsNullOrWhiteSpace(plan.SourceFilePath) ? "" : Path.GetFileName(plan.SourceFilePath),
            meshFile = Path.GetFileName(plan.CopiedMeshPath),
            meshCopied,
            sceneFile = Path.GetFileName(plan.ScenePath),
            materialFile = plan.BindOpenPbrMaterial ? Path.GetFileName(plan.MaterialPath) : "",
            scaleMultiplier = plan.ScaleMultiplier,
            convertZUpToYUp = plan.ConvertZUpToYUp,
            generateCollision = plan.GenerateCollision,
            generateLods = plan.GenerateLods,
            skeletonPreset = plan.SkeletonPreset,
            author = plan.Author,
            blenderConvertArgs = plan.BlenderConvertArgs,
            sockets = plan.Sockets.Select(s => new
            {
                name = s.Name,
                purpose = s.Purpose,
                required = s.Required,
                position = new[] { s.PosX, s.PosY, s.PosZ },
            }).ToArray(),
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static string FormatFloat(float value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string EscapeTscnString(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal)
             .Replace("\r", " ", StringComparison.Ordinal)
             .Replace("\n", " ", StringComparison.Ordinal);
}
