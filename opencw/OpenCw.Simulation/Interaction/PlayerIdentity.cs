namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;
public static class PlayerIdentity
{
    public const uint PlayerRefId = 0x14;
    public const uint PlayerBaseId = 0x7;
    public const string BaseEditorId = "Player";
    public const string BaseSignature = "NPC_";
    public static readonly string PlayerRefKey = $"{PlayerRefId:X6}:Fallout4.esm";
    public static readonly string PlayerBaseKey = $"{PlayerBaseId:X6}:Fallout4.esm";

    public static (string Ref, string Base)? Resolve(Func<string, string, string?> keyOf) =>
        keyOf(BaseEditorId, BaseSignature) is { Length: > 0 } basis ? (PlayerRefKey, basis) : null;

    public static (string Ref, string Base)? Resolve(IRecordReader records) =>
        records is null ? null : Resolve((id, signature) => records.FindEditorId(id, signature));

    public static string? ResolveBaseKey(Func<string, string, string?> keyOf) => Resolve(keyOf)?.Base;

    public static string? ResolveBaseKey(IRecordReader records) => Resolve(records)?.Base;

    public static string BaseKeyOrFallback(IRecordReader? records) =>
        records is null ? PlayerBaseKey : Resolve(records)?.Base ?? PlayerBaseKey;

    public static bool NeedsResolve(bool hasLoadOrder, int attemptedSession, int session) =>
        hasLoadOrder && attemptedSession != session;

    public static bool MetasStale(int cachedSession, int session, string? currentRef, string? currentBase, string refKey, string baseKey) =>
        cachedSession != session
        || !string.Equals(currentRef, refKey, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(currentBase, baseKey, StringComparison.OrdinalIgnoreCase);
}
}
