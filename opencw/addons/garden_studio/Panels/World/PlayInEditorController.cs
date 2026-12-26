#if TOOLS
using System;
using Godot;
using OpenCommonwealth.Editor.World3D;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Studio.World;

public sealed record PieLaunchResult(bool Launched, string StatusMessage, PieLaunchPlan Plan);

/// <summary>
/// Connects <see cref="PieLaunchModel"/> to Godot's EditorInterface Play-in-Editor entry points
/// with validation warnings and status reporting.
/// </summary>
public static class PlayInEditorController
{
    public static PieLaunchResult Launch(
        FormKey? cellFormKey,
        FormKey? worldspaceFormKey,
        Vector3 cameraPosition,
        Vector3 cameraRotationRad,
        string? activePluginPath,
        bool hasUnsavedEdits = false,
        string? customScenePath = null)
    {
        var plan = PieLaunchModel.BuildPlan(
            cellFormKey: cellFormKey,
            worldspaceFormKey: worldspaceFormKey,
            cameraPosition: new Vec3D((float)cameraPosition.X, (float)cameraPosition.Y, (float)cameraPosition.Z),
            cameraRotationRad: new Vec3D((float)cameraRotationRad.X, (float)cameraRotationRad.Y, (float)cameraRotationRad.Z),
            activePluginPath: activePluginPath,
            hasUnsavedEdits: hasUnsavedEdits,
            targetScenePath: customScenePath);

        string summary = PieLaunchModel.FormatStatusSummary(plan);
        if (!plan.CanLaunch)
            return new PieLaunchResult(false, $"Cannot launch PIE: {summary}", plan);

        try
        {
            var editor = EditorInterface.Singleton;
            if (!string.IsNullOrWhiteSpace(customScenePath))
                editor.PlayCustomScene(customScenePath);
            else
                editor.PlayMainScene();

            return new PieLaunchResult(true, summary, plan);
        }
        catch (Exception ex)
        {
            return new PieLaunchResult(false, $"PIE launch failed: {ex.Message}", plan);
        }
    }
}
#endif
