using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

internal static class PlayImageSpaceHost
{
    private static int _imadSessionId = -1;

    static PlayImageSpaceHost()
    {
        ImageSpaceModifierBlender.Current.ModifierResolver ??= ResolveImageSpaceModifier;
    }

    public static ImageSpaceModifierBlender Modifiers => ImageSpaceModifierBlender.Current;

    public static ImageSpaceBlendState ActiveBlend
    {
        get
        {
            RefreshSession();
            return Modifiers.Evaluate();
        }
    }

    public static void Tick(double delta) => Modifiers.Tick(delta);

    public static void ResetOnRecordsAccepted()
    {
        Modifiers.ModifierResolver ??= ResolveImageSpaceModifier;
        Modifiers.ClearResolvedProfiles();
        _imadSessionId = PlayRecordAccess.RecordSessionId;
    }

    public static void EnsureResolver() =>
        Modifiers.ModifierResolver ??= ResolveImageSpaceModifier;

    private static void RefreshSession()
    {
        if (PlayRecordAccess.RecordSessionId == _imadSessionId) return;
        _imadSessionId = PlayRecordAccess.RecordSessionId;
        Modifiers.ClearResolvedProfiles();
    }

    private static Radicle.Interop.ImageSpaceModifier? ResolveImageSpaceModifier(string key)
    {
        if (!PlayRecordAccess.TryParseFormKey(key, out var formKey)) return null;
        return PlayRecordAccess.TryReadActiveRecords(records =>
            records.Environment.Winner(formKey) is { } record && string.Equals(records.Environment.Info(record).Signature, "IMAD", StringComparison.Ordinal)
                ? records.Environment.ImageSpaceModifier(record)
                : (Radicle.Interop.ImageSpaceModifier?)null, out var profile,
            onError: ex => GD.PrintErr($"[IMAD] {key}: failed to decode ImageSpaceModifier ({ex.GetType().Name}: {ex.Message})."))
            ? profile
            : null;
    }
}
