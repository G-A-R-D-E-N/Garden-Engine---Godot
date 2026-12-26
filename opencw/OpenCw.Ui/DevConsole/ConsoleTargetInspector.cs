using System.Globalization;
using System.Text;

namespace OpenCommonwealth.Services.Ui.DevConsole;

/// <summary>
/// Native Better Console target inspector formatting structured metadata
/// for the currently picked console reference.
/// </summary>
public static class ConsoleTargetInspector
{
    public static string Format(ConsoleTarget? target)
    {
        if (target is null)
            return "=== TARGET INSPECTOR ===\nNo reference selected (click an object in world or run 'prid <id>').";

        var sb = new StringBuilder();
        sb.AppendLine("=== TARGET INSPECTOR ===");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Name: {target.Name}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"RefID: {target.Id}");
        if (!string.IsNullOrWhiteSpace(target.BaseFormId))
            sb.AppendLine(CultureInfo.InvariantCulture, $"BaseID: {target.BaseFormId}");
        if (!string.IsNullOrWhiteSpace(target.RecordType))
            sb.AppendLine(CultureInfo.InvariantCulture, $"Type: {target.RecordType}");
        if (!string.IsNullOrWhiteSpace(target.EditorId))
            sb.AppendLine(CultureInfo.InvariantCulture, $"EditorID: {target.EditorId}");
        if (!string.IsNullOrWhiteSpace(target.PluginName))
            sb.AppendLine(CultureInfo.InvariantCulture, $"Plugin: {target.PluginName}");
        return sb.ToString().TrimEnd();
    }
}
