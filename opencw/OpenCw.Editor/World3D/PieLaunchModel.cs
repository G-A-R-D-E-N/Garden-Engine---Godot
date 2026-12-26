using System;
using System.Collections.Generic;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.World3D;

public sealed record PieLaunchPlan(
    FormKey? CellFormKey,
    FormKey? WorldspaceFormKey,
    Vec3D SpawnPosition,
    Vec3D SpawnRotationRad,
    string? ActivePluginPath,
    IReadOnlyList<string> Warnings)
{
    public bool HasWarnings => Warnings.Count > 0;
    public bool HasTargetLocation => CellFormKey.HasValue || WorldspaceFormKey.HasValue;
    public bool CanLaunch => float.IsFinite(SpawnPosition.X) &&
                             float.IsFinite(SpawnPosition.Y) &&
                             float.IsFinite(SpawnPosition.Z);
}

/// <summary>
/// Builds and validates Play-in-Editor launch plans from the active editor camera
/// coordinates, selected cell/worldspace, and active plugin path.
/// </summary>
public static class PieLaunchModel
{
    public static PieLaunchPlan BuildPlan(
        FormKey? cellFormKey,
        FormKey? worldspaceFormKey,
        Vec3D cameraPosition,
        Vec3D cameraRotationRad,
        string? activePluginPath,
        bool hasUnsavedEdits = false,
        string? targetScenePath = null)
    {
        var warnings = new List<string>();

        if (!cellFormKey.HasValue && !worldspaceFormKey.HasValue)
            warnings.Add("No CELL or WRLD is selected; PIE will fall back to the default play scene.");

        if (string.IsNullOrWhiteSpace(activePluginPath))
            warnings.Add("No active plugin is set; unsaved edits will not be loaded in PIE.");

        if (hasUnsavedEdits)
            warnings.Add("Unsaved edits exist in the active plugin; save before launching PIE for accurate testing.");

        if (!float.IsFinite(cameraPosition.X) || !float.IsFinite(cameraPosition.Y) || !float.IsFinite(cameraPosition.Z))
            warnings.Add("Editor camera position contains non-finite coordinates.");

        if (!float.IsFinite(cameraRotationRad.X) || !float.IsFinite(cameraRotationRad.Y) || !float.IsFinite(cameraRotationRad.Z))
            warnings.Add("Editor camera rotation contains non-finite values; rotation will be reset to zero.");

        if (targetScenePath is not null && string.IsNullOrWhiteSpace(targetScenePath))
            warnings.Add("Custom PIE scene path is empty; falling back to the main scene.");

        var safeRotation = float.IsFinite(cameraRotationRad.X) &&
                           float.IsFinite(cameraRotationRad.Y) &&
                           float.IsFinite(cameraRotationRad.Z)
            ? cameraRotationRad
            : Vec3D.Zero;

        return new PieLaunchPlan(
            CellFormKey: cellFormKey,
            WorldspaceFormKey: worldspaceFormKey,
            SpawnPosition: cameraPosition,
            SpawnRotationRad: safeRotation,
            ActivePluginPath: string.IsNullOrWhiteSpace(activePluginPath) ? null : activePluginPath.Trim(),
            Warnings: warnings);
    }

    public static string FormatStatusSummary(PieLaunchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var target = plan.CellFormKey.HasValue
            ? $"CELL {plan.CellFormKey.Value}"
            : plan.WorldspaceFormKey.HasValue
                ? $"WRLD {plan.WorldspaceFormKey.Value}"
                : "Default Scene";

        var warningSuffix = plan.Warnings.Count > 0 ? $" ({plan.Warnings.Count} warning(s))" : string.Empty;
        return $"PIE -> {target} @ ({plan.SpawnPosition.X:0.#}, {plan.SpawnPosition.Y:0.#}, {plan.SpawnPosition.Z:0.#}){warningSuffix}";
    }
}
