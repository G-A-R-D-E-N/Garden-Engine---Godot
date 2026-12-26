using System;
using System.Collections.Generic;
using System.Linq;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.Worldbuilding;

public enum PrevisStatus
{
    Intact,
    BrokenPrecombine,
    BrokenPrevis,
    Missing,
}

public sealed record PrevisCellAuditRow(
    FormKey CellFormKey,
    string CellEditorId,
    PrevisStatus Status,
    string BreakingPlugin,
    bool TimestampMismatch);

public sealed record PrevisAuditSummary(
    int Total,
    int Intact,
    int BrokenPrecombine,
    int BrokenPrevis,
    int Missing);

public sealed class LodBakePlan
{
    public FormKey? WorldspaceFormKey { get; set; }
    public bool BuildTerrainLod { get; set; } = true;
    public bool BuildObjectLod { get; set; } = true;
    public bool BuildTreeLod { get; set; } = true;
    public int AtlasSize { get; set; } = 4096;
    public int LodLevels { get; set; } = 4;

    public bool IsValid(out string reason)
    {
        if (!WorldspaceFormKey.HasValue)
        {
            reason = "Select a target worldspace before generating LOD.";
            return false;
        }
        if (!BuildTerrainLod && !BuildObjectLod && !BuildTreeLod)
        {
            reason = "Enable at least one LOD output (terrain, object, or tree).";
            return false;
        }
        if (AtlasSize is < 256 or > 16384 || (AtlasSize & (AtlasSize - 1)) != 0)
        {
            reason = "Atlas size must be a power of two between 256 and 16384.";
            return false;
        }
        if (LodLevels is < 1 or > 5)
        {
            reason = "LOD levels must be between 1 and 5.";
            return false;
        }
        reason = string.Empty;
        return true;
    }
}

/// <summary>
/// Pure C# previs broken-cell auditor and worldspace LOD generation plan model.
/// </summary>
public sealed class PrevisLodStudioModel
{
    private readonly List<PrevisCellAuditRow> _auditRows = new();

    public IReadOnlyList<PrevisCellAuditRow> AuditRows => _auditRows;
    public LodBakePlan LodPlan { get; } = new();

    public event Action? Changed;

    public static PrevisStatus ClassifyCell(
        bool hasPrecombine,
        bool hasPrevis,
        bool modifiedByLaterPlugin,
        bool timestampMismatch)
    {
        if (!hasPrecombine && !hasPrevis)
            return PrevisStatus.Missing;
        if (modifiedByLaterPlugin && !hasPrecombine)
            return PrevisStatus.BrokenPrecombine;
        if (timestampMismatch || modifiedByLaterPlugin)
            return PrevisStatus.BrokenPrevis;
        if (!hasPrecombine)
            return PrevisStatus.BrokenPrecombine;
        if (!hasPrevis)
            return PrevisStatus.BrokenPrevis;
        return PrevisStatus.Intact;
    }

    public void SetAuditRows(IEnumerable<PrevisCellAuditRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _auditRows.Clear();
        _auditRows.AddRange(rows);
        Changed?.Invoke();
    }

    public void AddOrUpdateAuditRow(PrevisCellAuditRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        int idx = _auditRows.FindIndex(r => r.CellFormKey == row.CellFormKey);
        if (idx >= 0)
            _auditRows[idx] = row;
        else
            _auditRows.Add(row);
        Changed?.Invoke();
    }

    public PrevisAuditSummary GetSummary()
    {
        int intact = 0, brokenCombine = 0, brokenPrevis = 0, missing = 0;
        foreach (var row in _auditRows)
        {
            if (row.Status == PrevisStatus.Intact) intact++;
            else if (row.Status == PrevisStatus.BrokenPrecombine) brokenCombine++;
            else if (row.Status == PrevisStatus.BrokenPrevis) brokenPrevis++;
            else if (row.Status == PrevisStatus.Missing) missing++;
        }
        return new PrevisAuditSummary(_auditRows.Count, intact, brokenCombine, brokenPrevis, missing);
    }

    public void NotifyChanged() => Changed?.Invoke();
}
