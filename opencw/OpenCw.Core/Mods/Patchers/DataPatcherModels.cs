using System.Globalization;

namespace OpenCommonwealth.Core.Mods.Patchers;

public enum PatcherFormat
{
    Spid = 0,
    Kid = 1,
    RobCoPatcher = 2,
    BaseObjectSwapper = 3,
}

public enum PatchAction
{
    AddKeyword = 0,
    AddSpell = 1,
    AddPerk = 2,
    AddItem = 3,
    AddToLeveledList = 4,
    RemoveKeyword = 5,
    RemoveItem = 6,
    AddToContainer = 7,
    RemoveFromContainer = 8,
    RemoveFromLeveledList = 9,
    SetProperty = 10,
    SetFormProperty = 11,
    ClearEntries = 12,
    AddFaction = 13,
    SetFullName = 14,
    RemoveBipedSlot = 15,
    AddMagicEffect = 16,
    AddToFormList = 17,
    ChangeActorValue = 18,
    ChangeOmodProperty = 19,
    SwapBaseObject = 20,
    SwapReference = 21,
    SetObjectTransform = 22,
}

public sealed record PatchFormRef(
    string Raw,
    uint? FormId,
    string? PluginName,
    string? EditorId)
{
    public bool IsPluginFormId => FormId.HasValue && !string.IsNullOrEmpty(PluginName);

    public bool IsEditorId => !IsPluginFormId && !string.IsNullOrEmpty(EditorId);

    public static bool TryParse(string? raw, out PatchFormRef formRef)
    {
        formRef = new PatchFormRef(string.Empty, null, null, null);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            return false;

        var tildeIdx = trimmed.IndexOf('~');
        if (tildeIdx >= 0)
        {
            var idPart = trimmed[..tildeIdx].Trim();
            var pluginPart = trimmed[(tildeIdx + 1)..].Trim();
            if (string.IsNullOrEmpty(idPart) ||
                string.IsNullOrEmpty(pluginPart) ||
                pluginPart.Contains('~') ||
                pluginPart.Contains('|') ||
                pluginPart.Contains('='))
            {
                return false;
            }

            if (TryParseHexFormId(idPart, out var formId))
            {
                formRef = new PatchFormRef(trimmed, formId, pluginPart, null);
                return true;
            }

            return false;
        }

        if (trimmed.Contains('|') || trimmed.Contains('=') || trimmed.Any(char.IsWhiteSpace))
            return false;

        formRef = new PatchFormRef(trimmed, null, null, trimmed);
        return true;
    }

    public static bool TryParseRobCoPair(string? pluginPart, string? idPart, out PatchFormRef formRef)
    {
        formRef = new PatchFormRef(string.Empty, null, null, null);
        var plugin = pluginPart?.Trim();
        var id = idPart?.Trim();
        if (string.IsNullOrEmpty(plugin) || string.IsNullOrEmpty(id))
            return false;

        if (!TryParseHexFormId(id, out var formId))
            return false;

        formRef = new PatchFormRef($"0x{formId:X}~{plugin}", formId, plugin, null);
        return true;
    }

    public bool Matches(PatchFormRef other)
    {
        if (IsPluginFormId && other.IsPluginFormId)
        {
            return FormId == other.FormId &&
                   string.Equals(PluginName, other.PluginName, StringComparison.OrdinalIgnoreCase);
        }

        if (IsEditorId && other.IsEditorId)
            return string.Equals(EditorId, other.EditorId, StringComparison.OrdinalIgnoreCase);

        return string.Equals(Raw, other.Raw, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseHexFormId(string text, out uint formId)
    {
        var span = text.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            span = span[2..];

        if (span.IsEmpty || span.Length > 8)
        {
            formId = 0;
            return false;
        }

        return uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out formId);
    }
}

public sealed record DataPatchRule(
    PatcherFormat Format,
    string SourceFile,
    int LineNumber,
    PatchAction Action,
    PatchFormRef FormRef,
    string? RecordTypeFilter,
    IReadOnlyList<string> StringFilters,
    IReadOnlyList<PatchFormRef> FormFilters,
    int ChancePercent = 100,
    int Count = 1,
    string? PropertyName = null,
    string? PropertyValue = null,
    IReadOnlyList<string>? ModNameFilters = null);

public sealed record DataPatchDiagnostic(
    PatcherFormat Format,
    string SourceFile,
    int LineNumber,
    string Message,
    string RawLine);

public sealed record DataPatchPlan(
    IReadOnlyList<DataPatchRule> Rules,
    IReadOnlyList<DataPatchDiagnostic> Diagnostics,
    IReadOnlyList<string> SourceFiles)
{
    public static DataPatchPlan Empty { get; } = new(
        Array.Empty<DataPatchRule>(),
        Array.Empty<DataPatchDiagnostic>(),
        Array.Empty<string>());
}

public sealed record DataPatchParseResult(
    IReadOnlyList<DataPatchRule> Rules,
    IReadOnlyList<DataPatchDiagnostic> Diagnostics);
