using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum TradeWireAction : byte
{
    Request = 1,
    Accept = 2,
    SetItem = 3,
    SetCaps = 4,
    SetReady = 5,
    Confirm = 6,
    Cancel = 7,
}

public sealed record TradeWireCommand(
    TradeWireAction Action,
    uint TradeId,
    PlayerId TargetPlayer,
    string ItemKey,
    int QuantityOrCaps,
    bool Flag,
    string Reason);

public static class TradeWireCodec
{
    private const string CommandPrefix = "TCMD|";
    private const string SnapshotPrefix = "TSNAP|";
    private const string SleepProposePrefix = "SLEEP_PROPOSE|";
    private const string SleepVotePrefix = "SLEEP_VOTE|";
    private const string ReviveReqPrefix = "REVIVE_REQ|";

    public static string EncodeCommand(TradeWireCommand cmd)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        return string.Concat(
            CommandPrefix,
            ((byte)cmd.Action).ToString(CultureInfo.InvariantCulture),
            "|",
            cmd.TradeId.ToString(CultureInfo.InvariantCulture),
            "|",
            cmd.TargetPlayer.Value.ToString(CultureInfo.InvariantCulture),
            "|",
            EncodeField(cmd.ItemKey),
            "|",
            cmd.QuantityOrCaps.ToString(CultureInfo.InvariantCulture),
            "|",
            cmd.Flag ? "1" : "0",
            "|",
            EncodeField(cmd.Reason));
    }

    public static bool TryDecodeCommand(string payload, out TradeWireCommand? cmd)
    {
        cmd = null;
        if (string.IsNullOrEmpty(payload) || !payload.StartsWith(CommandPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = payload.Substring(CommandPrefix.Length).Split('|');
        if (parts.Length != 7)
        {
            return false;
        }

        if (!byte.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var actionRaw)
            || actionRaw < (byte)TradeWireAction.Request
            || actionRaw > (byte)TradeWireAction.Cancel)
        {
            return false;
        }

        if (!uint.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tradeId)
            || !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var targetRaw)
            || !TryDecodeField(parts[3], out var itemKey)
            || !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var qtyOrCaps)
            || !TryDecodeField(parts[6], out var reason))
        {
            return false;
        }

        bool flag;
        if (parts[5] == "1")
        {
            flag = true;
        }
        else if (parts[5] == "0")
        {
            flag = false;
        }
        else
        {
            return false;
        }

        cmd = new TradeWireCommand(
            (TradeWireAction)actionRaw,
            tradeId,
            new PlayerId(targetRaw),
            itemKey,
            qtyOrCaps,
            flag,
            reason);
        return true;
    }

    public static string EncodeSnapshot(TradeSessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return string.Concat(
            SnapshotPrefix,
            snapshot.TradeId.ToString(CultureInfo.InvariantCulture),
            "|",
            snapshot.Initiator.Value.ToString(CultureInfo.InvariantCulture),
            "|",
            snapshot.Target.Value.ToString(CultureInfo.InvariantCulture),
            "|",
            ((byte)snapshot.State).ToString(CultureInfo.InvariantCulture),
            "|",
            EncodeOffer(snapshot.InitiatorOffer),
            "|",
            EncodeOffer(snapshot.TargetOffer),
            "|",
            EncodeField(snapshot.StatusNote));
    }

    public static bool TryDecodeSnapshot(string payload, out TradeSessionSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrEmpty(payload) || !payload.StartsWith(SnapshotPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = payload.Substring(SnapshotPrefix.Length).Split('|');
        if (parts.Length != 7)
        {
            return false;
        }

        if (!uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tradeId)
            || !uint.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var initRaw)
            || !uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var targetRaw)
            || !byte.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stateRaw)
            || stateRaw > (byte)TradeSessionState.Cancelled
            || !TryDecodeOffer(parts[4], out var initOffer)
            || !TryDecodeOffer(parts[5], out var targetOffer)
            || !TryDecodeField(parts[6], out var statusNote))
        {
            return false;
        }

        snapshot = new TradeSessionSnapshot(
            tradeId,
            new PlayerId(initRaw),
            new PlayerId(targetRaw),
            (TradeSessionState)stateRaw,
            initOffer!,
            targetOffer!,
            statusNote);
        return true;
    }

    public static string EncodeSleepProposal(int hours)
    {
        int clamped = hours < 1 ? 1 : (hours > 24 ? 24 : hours);
        return string.Concat(SleepProposePrefix, clamped.ToString(CultureInfo.InvariantCulture));
    }

    public static string EncodeSleepVote(bool accept)
    {
        return string.Concat(SleepVotePrefix, accept ? "1" : "0");
    }

    public static string EncodeReviveRequest(PlayerId downed, bool hasStimpak)
    {
        return string.Concat(
            ReviveReqPrefix,
            downed.Value.ToString(CultureInfo.InvariantCulture),
            "|",
            hasStimpak ? "1" : "0");
    }

    public static bool TryDecodePartyControl(string payload, out string kind, out int intArg, out bool boolArg)
    {
        kind = string.Empty;
        intArg = 0;
        boolArg = false;

        if (string.IsNullOrEmpty(payload))
        {
            return false;
        }

        if (payload.StartsWith(SleepProposePrefix, StringComparison.Ordinal))
        {
            var raw = payload.Substring(SleepProposePrefix.Length);
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) || hours <= 0)
            {
                return false;
            }

            kind = "SLEEP_PROPOSE";
            intArg = hours;
            boolArg = false;
            return true;
        }

        if (payload.StartsWith(SleepVotePrefix, StringComparison.Ordinal))
        {
            var raw = payload.Substring(SleepVotePrefix.Length);
            if (raw != "1" && raw != "0")
            {
                return false;
            }

            kind = "SLEEP_VOTE";
            intArg = 0;
            boolArg = raw == "1";
            return true;
        }

        if (payload.StartsWith(ReviveReqPrefix, StringComparison.Ordinal))
        {
            var parts = payload.Substring(ReviveReqPrefix.Length).Split('|');
            if (parts.Length != 2)
            {
                return false;
            }

            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var downedRaw)
                || downedRaw <= 0
                || (parts[1] != "1" && parts[1] != "0"))
            {
                return false;
            }

            kind = "REVIVE_REQ";
            intArg = downedRaw;
            boolArg = parts[1] == "1";
            return true;
        }

        return false;
    }

    private static string EncodeOffer(TradeOfferSnapshot offer)
    {
        var sb = new StringBuilder();
        sb.Append(offer.Owner.Value.ToString(CultureInfo.InvariantCulture));
        sb.Append(';');
        sb.Append(offer.Caps.ToString(CultureInfo.InvariantCulture));
        sb.Append(';');
        sb.Append(offer.IsReady ? '1' : '0');
        sb.Append(';');
        sb.Append(offer.IsConfirmed ? '1' : '0');
        sb.Append(';');

        bool first = true;
        foreach (var pair in offer.Items)
        {
            if (!first)
            {
                sb.Append(',');
            }
            first = false;
            sb.Append(EncodeField(pair.Key));
            sb.Append(':');
            sb.Append(pair.Value.ToString(CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static bool TryDecodeOffer(string raw, out TradeOfferSnapshot? offer)
    {
        offer = null;
        var fields = raw.Split(';');
        if (fields.Length != 5)
        {
            return false;
        }

        if (!uint.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ownerRaw)
            || !int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var caps)
            || caps < 0
            || (fields[2] != "1" && fields[2] != "0")
            || (fields[3] != "1" && fields[3] != "0"))
        {
            return false;
        }

        var items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (fields[4].Length > 0)
        {
            var entries = fields[4].Split(',');
            if (entries.Length > PlayerTradeEscrow.MaxDistinctOfferItems)
            {
                return false;
            }

            for (int i = 0; i < entries.Length; i++)
            {
                var sep = entries[i].IndexOf(':');
                if (sep <= 0)
                {
                    return false;
                }

                var keyEncoded = entries[i].Substring(0, sep);
                var countRaw = entries[i].Substring(sep + 1);
                if (!TryDecodeField(keyEncoded, out var key)
                    || string.IsNullOrEmpty(key)
                    || !int.TryParse(countRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
                    || count <= 0)
                {
                    return false;
                }

                items[key] = count;
            }
        }

        offer = new TradeOfferSnapshot(
            new PlayerId(ownerRaw),
            items,
            caps,
            fields[2] == "1",
            fields[3] == "1");
        return true;
    }

    private static string EncodeField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    }

    private static bool TryDecodeField(string encoded, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrEmpty(encoded))
        {
            return true;
        }

        try
        {
            var bytes = Convert.FromBase64String(encoded);
            value = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
