using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace OpenCommonwealth.Editor.NativeMods;

public enum NativeModAssetKind
{
    Scene,
    Material,
    Shader,
    CSharpScript,
    DataPatch,
    PapyrusScript,
    Plugin,
    Other,
}

public sealed record NativeModAssetEntry(
    string RelativePath,
    string FullPath,
    NativeModAssetKind Kind,
    long SizeBytes);

public enum NativeModExportFindingSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record NativeModExportFinding(
    NativeModExportFindingSeverity Severity,
    string Code,
    string Message);

public sealed record GardenModExportPlan(
    string ModId,
    string Version,
    string OutputZipPath,
    IReadOnlyList<NativeModAssetEntry> IncludedFiles,
    IReadOnlyList<NativeModExportFinding> Findings,
    bool IsReady);

public static class GodotLiveModBridgeModel
{
    public static NativeModAssetKind ClassifyAssetKind(string path)
    {
        string ext = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        if (ext is ".tscn" or ".scn") return NativeModAssetKind.Scene;
        if (ext is ".tres" or ".res") return NativeModAssetKind.Material;
        if (ext is ".gdshader" or ".shader") return NativeModAssetKind.Shader;
        if (ext is ".cs" or ".csproj") return NativeModAssetKind.CSharpScript;
        if (ext == ".json") return NativeModAssetKind.DataPatch;
        if (ext is ".psc" or ".pex") return NativeModAssetKind.PapyrusScript;
        if (ext is ".esp" or ".esl" or ".esm") return NativeModAssetKind.Plugin;
        return NativeModAssetKind.Other;
    }

    public static GardenModExportPlan BuildExportPlan(GardenModProjectModel project, string outputDir)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);

        var findings = new List<NativeModExportFinding>();
        var manifestErrors = project.Manifest.Validate();
        foreach (string err in manifestErrors)
        {
            findings.Add(new NativeModExportFinding(
                NativeModExportFindingSeverity.Error,
                "MOD_MANIFEST_INVALID",
                err));
        }

        if (!File.Exists(project.ManifestPath))
        {
            findings.Add(new NativeModExportFinding(
                NativeModExportFindingSeverity.Error,
                "MOD_MANIFEST_MISSING",
                $"Manifest file '{GardenModManifestDto.DefaultFileName}' does not exist on disk."));
        }

        var files = project.Files.Count > 0 ? project.Files : GardenModProjectModel.ScanFiles(project.RootDirectory);
        var included = files
            .Where(f => File.Exists(f.FullPath))
            .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool hasManifestEntry = included.Any(f =>
            f.RelativePath.Equals(GardenModManifestDto.DefaultFileName, StringComparison.OrdinalIgnoreCase));

        if (!hasManifestEntry)
        {
            findings.Add(new NativeModExportFinding(
                NativeModExportFindingSeverity.Error,
                "MOD_MANIFEST_EXCLUDED",
                $"Package is missing '{GardenModManifestDto.DefaultFileName}' at the archive root."));
        }

        if (included.Count <= 1)
        {
            findings.Add(new NativeModExportFinding(
                NativeModExportFindingSeverity.Warning,
                "MOD_EMPTY_CONTENT",
                "Package only contains the manifest; add scenes, materials, scripts, or patches before publishing."));
        }

        string safeId = string.IsNullOrWhiteSpace(project.Manifest.Id) ? "garden-mod" : project.Manifest.Id.Trim();
        string safeVersion = string.IsNullOrWhiteSpace(project.Manifest.Version) ? "0.1.0" : project.Manifest.Version.Trim();
        string zipName = SanitizeFileName($"{safeId}-{safeVersion}.zip");
        string fullOutDir = Path.GetFullPath(outputDir);
        string outputZipPath = Path.GetFullPath(Path.Combine(fullOutDir, zipName));
        GardenModProjectModel.EnsurePathWithinRoot(fullOutDir, outputZipPath);

        bool isReady = findings.All(f => f.Severity != NativeModExportFindingSeverity.Error);

        return new GardenModExportPlan(
            ModId: safeId,
            Version: safeVersion,
            OutputZipPath: outputZipPath,
            IncludedFiles: included,
            Findings: findings,
            IsReady: isReady);
    }

    public static string ExportToZip(GardenModExportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.IsReady)
        {
            string reasons = string.Join(" ", plan.Findings
                .Where(f => f.Severity == NativeModExportFindingSeverity.Error)
                .Select(f => f.Message));
            throw new InvalidOperationException($"Export plan is not ready: {reasons}");
        }

        bool hasManifest = plan.IncludedFiles.Any(f =>
            f.RelativePath.Equals(GardenModManifestDto.DefaultFileName, StringComparison.OrdinalIgnoreCase));
        if (!hasManifest)
        {
            throw new InvalidOperationException($"Export plan must include '{GardenModManifestDto.DefaultFileName}'.");
        }

        string outDir = Path.GetDirectoryName(plan.OutputZipPath)
                        ?? throw new InvalidOperationException($"Invalid output zip path '{plan.OutputZipPath}'.");
        Directory.CreateDirectory(outDir);

        string tempZip = Path.Combine(outDir, $".{Path.GetFileName(plan.OutputZipPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var entry in plan.IncludedFiles)
                {
                    if (!File.Exists(entry.FullPath))
                        continue;

                    string entryName = entry.RelativePath.Replace('\\', '/').TrimStart('/');
                    archive.CreateEntryFromFile(entry.FullPath, entryName, CompressionLevel.Optimal);
                }
            }

            File.Move(tempZip, plan.OutputZipPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempZip))
            {
                try { File.Delete(tempZip); } catch { /* best-effort cleanup */ }
            }
        }

        return plan.OutputZipPath;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }
}

public static class LiveNodeActionSummary
{
    public static string FormatAddNode(string nodeTypeName, string nodeName) =>
        $"Add {SafeLabel(nodeTypeName, "Node")} '{SafeLabel(nodeName, "Unnamed")}' to scene";

    public static string FormatTransform(string actionName, string nodeName) =>
        $"{SafeLabel(actionName, "Transform")} '{SafeLabel(nodeName, "Node")}'";

    public static string FormatMaterialTweak(string nodeName, string propertySummary) =>
        $"Update material on '{SafeLabel(nodeName, "Mesh")}' ({SafeLabel(propertySummary, "surface properties")})";

    public static string FormatExportBranch(string nodeName, string relativeScenePath) =>
        $"Export '{SafeLabel(nodeName, "Branch")}' to '{SafeLabel(relativeScenePath, "scenes/branch.tscn")}'";

    private static string SafeLabel(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
