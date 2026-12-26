namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;
public static class PlayerIdentity
{
    public const string MasterPlugin = "Fallout4.esm";
    public const uint PlayerRefId = 0x14;
    public const uint PlayerBaseId = 0x7;
    public const string BaseEditorId = "Player";
    public const string BaseSignature = "NPC_";
    public const string RemotePlayerRefPrefix = "player:";
    public static readonly string PlayerRefKey = $"{PlayerRefId:X6}:{MasterPlugin}";
    public static readonly string PlayerBaseKey = $"{PlayerBaseId:X6}:{MasterPlugin}";
#pragma warning disable GRD007 // the engine fixes the game master and the player NPC_/REFR ids; Radicle holds the same constants (k_game_master, k_player_base_form_id, k_player_ref_form_id) and no record lists them
    public static readonly global::Radicle.Interop.FormKey PlayerBaseForm = new(MasterPlugin, PlayerBaseId);
#pragma warning restore GRD007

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

    public static string RefKeyFor(PlayerId playerId)
    {
        if (!playerId.IsValid)
        {
            return string.Empty;
        }

        if (playerId == PlayerId.Primary)
        {
            return PlayerRefKey;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{RemotePlayerRefPrefix}{playerId.Value}");
    }

    public static bool IsPlayerRefKey(string? refKey) => TryParsePlayerId(refKey, out _);

    public static bool TryParsePlayerId(string? refKey, out PlayerId playerId)
    {
        playerId = PlayerId.None;
        if (string.IsNullOrWhiteSpace(refKey))
        {
            return false;
        }

        var span = refKey.AsSpan().Trim();
        if (span.Equals(PlayerRefKey.AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            playerId = PlayerId.Primary;
            return true;
        }

        if (span.StartsWith(RemotePlayerRefPrefix.AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            var idPart = span[RemotePlayerRefPrefix.Length..];
            if (uint.TryParse(idPart, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value != 0u)
            {
                playerId = new PlayerId(value);
                return true;
            }
        }

        return false;
    }
}
}
