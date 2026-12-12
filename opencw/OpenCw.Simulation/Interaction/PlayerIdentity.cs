namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public static class PlayerIdentity
{
    public const uint PlayerRefId = 0x14;
    public static readonly string PlayerRefKey = $"{PlayerRefId:X6}:Fallout4.esm";
    public const string BaseEditorId = "Player";

    public static (string Ref, string Base)? Resolve(Func<string, string, string?> keyOf) =>
        keyOf(BaseEditorId, "NPC_") is { Length: > 0 } basis ? (PlayerRefKey, basis) : null;

    public static bool NeedsResolve(bool hasLoadOrder, int attemptedSession, int session) =>
        hasLoadOrder && attemptedSession != session;

    public static bool MetasStale(int cachedSession, int session, string? currentRef, string? currentBase, string refKey, string baseKey) =>
        cachedSession != session
        || !string.Equals(currentRef, refKey, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(currentBase, baseKey, StringComparison.OrdinalIgnoreCase);
}
}
