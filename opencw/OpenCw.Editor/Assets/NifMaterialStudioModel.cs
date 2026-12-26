using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.Assets;

public enum NifAuditSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record NifAuditIssue(
    NifAuditSeverity Severity,
    string Code,
    string NodeName,
    string Message,
    bool AutoFixable);

public sealed record NifNodeSummary(
    int BlockIndex,
    string Name,
    string Type,
    int ParentIndex,
    int VertexCount,
    int TriangleCount,
    bool IsSkinned,
    string MaterialPath);

public sealed record NifCollisionSummary(
    int BlockIndex,
    string Type,
    int OwnerBlock,
    uint BodyId,
    int ByteSize,
    string TargetNodeName);

public sealed class MaterialParameterSet
{
    public string MaterialPath { get; set; } = string.Empty;
    public MaterialFormat Format { get; set; } = MaterialFormat.Bgsm;
    public string DiffusePath { get; set; } = string.Empty;
    public string NormalPath { get; set; } = string.Empty;
    public string SpecularPath { get; set; } = string.Empty;
    public float Alpha { get; set; } = 1.0f;
    public float Roughness { get; set; } = 0.5f;
    public bool EmissiveEnabled { get; set; }
    public MaterialColor EmissiveColor { get; set; } = new(0f, 0f, 0f);
    public float EmissiveMultiple { get; set; } = 1.0f;
    public bool IsDirty { get; set; }
}

/// <summary>
/// Pure C# studio model for NIF mesh hierarchy inspection, BGSM/BGEM PBR material
/// parameter editing, collision summary display, and automated NIF audit/fix checks.
/// </summary>
public sealed class NifMaterialStudioModel
{
    private readonly List<NifNodeSummary> _nodes = [];
    private readonly List<NifCollisionSummary> _collisions = [];
    private readonly List<NifAuditIssue> _auditIssues = [];

    public string MeshPath { get; private set; } = string.Empty;
    public IReadOnlyList<NifNodeSummary> Nodes => _nodes;
    public IReadOnlyList<NifCollisionSummary> Collisions => _collisions;
    public MaterialParameterSet Material { get; private set; } = new();
    public IReadOnlyList<NifAuditIssue> AuditIssues => _auditIssues;

    public int TotalVertices => _nodes.Sum(n => n.VertexCount);
    public int TotalTriangles => _nodes.Sum(n => n.TriangleCount);

    public void LoadMesh(
        string meshPath,
        IEnumerable<NifNodeSummary> nodes,
        IEnumerable<NifCollisionSummary>? collisions = null,
        MaterialParameterSet? material = null)
    {
        MeshPath = AssetDrawerModel.NormalizePath(meshPath);
        _nodes.Clear();
        _nodes.AddRange(nodes ?? []);
        _collisions.Clear();
        if (collisions != null) _collisions.AddRange(collisions);
        Material = material ?? new MaterialParameterSet();
        RunAudit();
    }

    public void LoadFromNif(string meshPath, NifFile nif, MaterialParameterSet? material = null)
    {
        ArgumentNullException.ThrowIfNull(nif);
        var nodeSummaries = new List<NifNodeSummary>();
        var shapesByParent = nif.Shapes
            .GroupBy(s => s.ParentNodeIndex)
            .ToDictionary(g => g.Key, g => g.ToList());

        for (int i = 0; i < nif.Nodes.Count; i++)
        {
            var node = nif.Nodes[i];
            int verts = 0;
            int tris = 0;
            bool skinned = false;
            string matPath = string.Empty;
            if (shapesByParent.TryGetValue(i, out var shapes))
            {
                verts = shapes.Sum(s => s.VertexCount);
                tris = shapes.Sum(s => s.TriangleCount);
                skinned = shapes.Any(s => s.IsSkinned);
                matPath = shapes.Select(s => s.Material).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? string.Empty;
            }
            nodeSummaries.Add(new NifNodeSummary(
                node.Block,
                node.Name,
                node.Type,
                node.ParentIndex,
                verts,
                tris,
                skinned,
                matPath));
        }

        var collisionSummaries = nif.Collisions
            .Select(c => new NifCollisionSummary(
                c.Block,
                c.Type,
                c.OwnerBlock,
                c.BodyId,
                c.Bytes.Length,
                c.TargetNode?.Name ?? string.Empty))
            .ToList();

        LoadMesh(meshPath, nodeSummaries, collisionSummaries, material);
    }

    public void ApplyMaterialFile(MaterialFile file, string materialPath)
    {
        ArgumentNullException.ThrowIfNull(file);
        var fieldNames = file.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var set = new MaterialParameterSet
        {
            MaterialPath = AssetDrawerModel.NormalizePath(materialPath),
            Format = file.Format,
            DiffusePath = fieldNames.Contains("DiffuseTexture") ? file.GetText("DiffuseTexture") : string.Empty,
            NormalPath = fieldNames.Contains("NormalTexture") ? file.GetText("NormalTexture") : string.Empty,
            SpecularPath = fieldNames.Contains("SmoothSpecTexture") ? file.GetText("SmoothSpecTexture") : string.Empty,
            Alpha = fieldNames.Contains("Alpha") ? Math.Clamp(file.GetF32("Alpha"), 0f, 1f) : 1.0f,
            Roughness = fieldNames.Contains("Smoothness") ? Math.Clamp(1f - file.GetF32("Smoothness"), 0f, 1f) : 0.5f,
            EmissiveEnabled = fieldNames.Contains("EmitEnabled") && file.GetBool("EmitEnabled"),
            EmissiveColor = fieldNames.Contains("EmittanceColor") ? file.GetColor("EmittanceColor") : new MaterialColor(0f, 0f, 0f),
            EmissiveMultiple = fieldNames.Contains("EmittanceMult") ? file.GetF32("EmittanceMult") : 1.0f,
            IsDirty = false,
        };
        Material = set;
        RunAudit();
    }

    public void SetTexturePaths(string diffusePath, string normalPath, string specularPath)
    {
        Material.DiffusePath = diffusePath ?? string.Empty;
        Material.NormalPath = normalPath ?? string.Empty;
        Material.SpecularPath = specularPath ?? string.Empty;
        Material.IsDirty = true;
    }

    public void SetAlpha(float alpha)
    {
        Material.Alpha = alpha;
        Material.IsDirty = true;
    }

    public void SetRoughness(float roughness)
    {
        Material.Roughness = roughness;
        Material.IsDirty = true;
    }

    public void SetEmissive(bool enabled, MaterialColor color, float multiple = 1.0f)
    {
        Material.EmissiveEnabled = enabled;
        Material.EmissiveColor = color;
        Material.EmissiveMultiple = Math.Max(0f, multiple);
        Material.IsDirty = true;
    }

    public IReadOnlyList<NifAuditIssue> RunAudit()
    {
        _auditIssues.Clear();

        if (_nodes.Count == 0)
        {
            _auditIssues.Add(new NifAuditIssue(
                NifAuditSeverity.Warning,
                "NIF_NO_NODES",
                MeshPath,
                "Mesh contains no scene nodes.",
                AutoFixable: false));
        }

        foreach (var node in _nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Name))
            {
                _auditIssues.Add(new NifAuditIssue(
                    NifAuditSeverity.Warning,
                    "NIF_UNNAMED_NODE",
                    $"Block {node.BlockIndex}",
                    "Node has an empty name; assign a stable identifier.",
                    AutoFixable: true));
            }

            if (node.MaterialPath.Contains('\\', StringComparison.Ordinal))
            {
                _auditIssues.Add(new NifAuditIssue(
                    NifAuditSeverity.Info,
                    "NIF_BACKSLASH_PATH",
                    node.Name,
                    $"Material path '{node.MaterialPath}' uses backslashes instead of forward slashes.",
                    AutoFixable: true));
            }

            if (node.VertexCount > 0 && node.TriangleCount == 0)
            {
                _auditIssues.Add(new NifAuditIssue(
                    NifAuditSeverity.Error,
                    "NIF_NO_TRIANGLES",
                    node.Name,
                    "Shape defines vertices without any triangle indices.",
                    AutoFixable: false));
            }
        }

        foreach (var col in _collisions)
        {
            if (col.ByteSize <= 0)
            {
                _auditIssues.Add(new NifAuditIssue(
                    NifAuditSeverity.Error,
                    "NIF_EMPTY_COLLISION",
                    col.TargetNodeName.Length > 0 ? col.TargetNodeName : $"Block {col.BlockIndex}",
                    "Collision block contains zero bytes.",
                    AutoFixable: false));
            }
        }

        CheckPathSlashes("MAT_DIFFUSE_SLASH", Material.DiffusePath, "Diffuse texture path uses backslashes.");
        CheckPathSlashes("MAT_NORMAL_SLASH", Material.NormalPath, "Normal texture path uses backslashes.");
        CheckPathSlashes("MAT_SPECULAR_SLASH", Material.SpecularPath, "Specular texture path uses backslashes.");

        if (Material.Alpha < 0f || Material.Alpha > 1f)
        {
            _auditIssues.Add(new NifAuditIssue(
                NifAuditSeverity.Warning,
                "MAT_ALPHA_RANGE",
                Material.MaterialPath,
                $"Alpha {Material.Alpha:0.###} is outside [0, 1].",
                AutoFixable: true));
        }

        if (Material.Roughness < 0f || Material.Roughness > 1f)
        {
            _auditIssues.Add(new NifAuditIssue(
                NifAuditSeverity.Warning,
                "MAT_ROUGHNESS_RANGE",
                Material.MaterialPath,
                $"Roughness {Material.Roughness:0.###} is outside [0, 1].",
                AutoFixable: true));
        }

        if (string.IsNullOrWhiteSpace(Material.DiffusePath) && !string.IsNullOrWhiteSpace(Material.MaterialPath))
        {
            _auditIssues.Add(new NifAuditIssue(
                NifAuditSeverity.Warning,
                "MAT_MISSING_DIFFUSE",
                Material.MaterialPath,
                "Material does not specify a diffuse texture path.",
                AutoFixable: false));
        }

        return _auditIssues;
    }

    public int AutoFixAll()
    {
        int fixedCount = 0;

        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            bool changed = false;
            string name = node.Name;
            string matPath = node.MaterialPath;

            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"Node_{node.BlockIndex}";
                changed = true;
                fixedCount++;
            }

            if (matPath.Contains('\\', StringComparison.Ordinal))
            {
                matPath = AssetDrawerModel.NormalizePath(matPath);
                changed = true;
                fixedCount++;
            }

            if (changed)
                _nodes[i] = node with { Name = name, MaterialPath = matPath };
        }

        if (Material.DiffusePath.Contains('\\', StringComparison.Ordinal))
        {
            Material.DiffusePath = AssetDrawerModel.NormalizePath(Material.DiffusePath);
            Material.IsDirty = true;
            fixedCount++;
        }
        if (Material.NormalPath.Contains('\\', StringComparison.Ordinal))
        {
            Material.NormalPath = AssetDrawerModel.NormalizePath(Material.NormalPath);
            Material.IsDirty = true;
            fixedCount++;
        }
        if (Material.SpecularPath.Contains('\\', StringComparison.Ordinal))
        {
            Material.SpecularPath = AssetDrawerModel.NormalizePath(Material.SpecularPath);
            Material.IsDirty = true;
            fixedCount++;
        }

        if (Material.Alpha < 0f || Material.Alpha > 1f)
        {
            Material.Alpha = Math.Clamp(Material.Alpha, 0f, 1f);
            Material.IsDirty = true;
            fixedCount++;
        }

        if (Material.Roughness < 0f || Material.Roughness > 1f)
        {
            Material.Roughness = Math.Clamp(Material.Roughness, 0f, 1f);
            Material.IsDirty = true;
            fixedCount++;
        }

        RunAudit();
        return fixedCount;
    }

    private void CheckPathSlashes(string code, string path, string message)
    {
        if (!string.IsNullOrEmpty(path) && path.Contains('\\', StringComparison.Ordinal))
        {
            _auditIssues.Add(new NifAuditIssue(
                NifAuditSeverity.Info,
                code,
                Material.MaterialPath,
                message,
                AutoFixable: true));
        }
    }
}
