using Godot;
using Radicle.Interop;
using IdleMarkerFlags = Radicle.Interop.IdleMarkerFlags;

namespace OpenCommonwealth.Services.Interaction;

public static class SandboxFacts
{
    public static bool IsIgnored(FormKey reference) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            if (records.Winner(reference) is not { } placed || records.Info(placed).Signature != "REFR") return false;
            var data = records.Environment.PlacedReference(placed);
            return data.IgnoredBySandbox
                || (data.Base is { } baseKey && records.Winner(baseKey) is { } basis && records.Info(basis).Signature == "IDLM"
                    && ((records.Environment.IdleMarker(basis).FlagSet ?? IdleMarkerFlags.None) & IdleMarkerFlags.IgnoredBySandbox) != 0);
        }, out var ignored, ex => GD.PushWarning($"SandboxFacts read failed: {ex.Message}")) && ignored;
}
