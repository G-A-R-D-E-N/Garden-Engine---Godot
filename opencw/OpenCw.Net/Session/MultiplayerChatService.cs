using System;
using System.Collections.Generic;
using System.Text;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum ChatChannelKind : byte
{
    Global = 0,
    Party = 1,
    Proximity = 2,
    Whisper = 3,
    System = 4,
    Admin = 5,
}

public enum ChatSlashCommandKind
{
    None,
    Global,
    Party,
    Proximity,
    Whisper,
    Trade,
    Ready,
    Unstuck,
    Help,
}

public sealed record ParsedChatInput(
    ChatChannelKind Channel,
    ChatSlashCommandKind Command,
    string TargetName,
    string Body);

public sealed record RoutedChatMessage(
    ChatChannelKind Channel,
    PlayerId SenderId,
    string SenderName,
    string Body,
    double TimestampSeconds,
    IReadOnlyList<PlayerId> Recipients);

public sealed class MultiplayerChatService
{
    public const int MaxMessageLength = 240;
    public const double ProximityRadiusMeters = 35.0;
    public const int RateLimitCount = 5;
    public const double RateLimitWindowSeconds = 4.0;
    public const int MaxHistory = 100;

    private readonly object _sync = new();
    private readonly Dictionary<PlayerId, Queue<double>> _rateBuckets = new();
    private readonly List<RoutedChatMessage> _history = new(MaxHistory);

    public static ParsedChatInput ParseInput(string rawInput, ChatChannelKind defaultChannel = ChatChannelKind.Global)
    {
        var sanitized = SanitizeText(rawInput, MaxMessageLength);
        if (sanitized.Length == 0)
        {
            return new ParsedChatInput(defaultChannel, ChatSlashCommandKind.None, string.Empty, string.Empty);
        }

        if (!sanitized.StartsWith('/'))
        {
            return new ParsedChatInput(defaultChannel, ChatSlashCommandKind.None, string.Empty, sanitized);
        }

        var firstSpace = sanitized.IndexOf(' ');
        var cmdToken = firstSpace < 0 ? sanitized : sanitized[..firstSpace];
        var remainder = firstSpace < 0 ? string.Empty : sanitized[(firstSpace + 1)..].Trim();

        if (cmdToken.Equals("/g", StringComparison.OrdinalIgnoreCase)
            || cmdToken.Equals("/global", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedChatInput(ChatChannelKind.Global, ChatSlashCommandKind.Global, string.Empty, remainder);
        }

        if (cmdToken.Equals("/p", StringComparison.OrdinalIgnoreCase)
            || cmdToken.Equals("/party", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedChatInput(ChatChannelKind.Party, ChatSlashCommandKind.Party, string.Empty, remainder);
        }

        if (cmdToken.Equals("/l", StringComparison.OrdinalIgnoreCase)
            || cmdToken.Equals("/local", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedChatInput(ChatChannelKind.Proximity, ChatSlashCommandKind.Proximity, string.Empty, remainder);
        }

        if (cmdToken.Equals("/w", StringComparison.OrdinalIgnoreCase)
            || cmdToken.Equals("/whisper", StringComparison.OrdinalIgnoreCase)
            || cmdToken.Equals("/tell", StringComparison.OrdinalIgnoreCase))
        {
            var nextSpace = remainder.IndexOf(' ');
            if (nextSpace < 0)
            {
                return new ParsedChatInput(ChatChannelKind.Whisper, ChatSlashCommandKind.Whisper, remainder, string.Empty);
            }

            var targetName = remainder[..nextSpace].Trim();
            var body = remainder[(nextSpace + 1)..].Trim();
            return new ParsedChatInput(ChatChannelKind.Whisper, ChatSlashCommandKind.Whisper, targetName, body);
        }

        if (cmdToken.Equals("/trade", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedChatInput(ChatChannelKind.System, ChatSlashCommandKind.Trade, remainder, string.Empty);
        }

        if (cmdToken.Equals("/ready", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedChatInput(ChatChannelKind.System, ChatSlashCommandKind.Ready, string.Empty, string.Empty);
        }

        if (cmdToken.Equals("/unstuck", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedChatInput(ChatChannelKind.System, ChatSlashCommandKind.Unstuck, string.Empty, string.Empty);
        }

        if (cmdToken.Equals("/help", StringComparison.OrdinalIgnoreCase))
        {
            return new ParsedChatInput(ChatChannelKind.System, ChatSlashCommandKind.Help, string.Empty, string.Empty);
        }

        return new ParsedChatInput(defaultChannel, ChatSlashCommandKind.None, string.Empty, sanitized);
    }

    public bool ProcessPlayerMessage(
        PlayerId senderId,
        string senderName,
        string rawInput,
        ChatChannelKind defaultChannel,
        double nowSeconds,
        IReadOnlyList<(PlayerId Id, string Name, string? CellKey, EngineVector3 Position)> activePlayers,
        out RoutedChatMessage? routed,
        out ParsedChatInput parsed,
        out string? error,
        bool allowPrivilegedChannels = false)
    {
        ArgumentNullException.ThrowIfNull(activePlayers);
        routed = null;
        var effectiveDefault = (!allowPrivilegedChannels && defaultChannel > ChatChannelKind.Whisper)
            ? ChatChannelKind.Global
            : defaultChannel;
        parsed = ParseInput(rawInput, effectiveDefault);
        if (!allowPrivilegedChannels && parsed.Channel > ChatChannelKind.Whisper)
        {
            parsed = parsed with { Channel = ChatChannelKind.Global };
        }

        if (!senderId.IsValid)
        {
            error = "Invalid sender.";
            return false;
        }

        if (!CheckRateLimit(senderId, nowSeconds))
        {
            error = "You are sending messages too quickly.";
            return false;
        }

        if (parsed.Command is ChatSlashCommandKind.Trade
            or ChatSlashCommandKind.Ready
            or ChatSlashCommandKind.Unstuck
            or ChatSlashCommandKind.Help)
        {
            error = null;
            return true;
        }

        if (string.IsNullOrWhiteSpace(parsed.Body))
        {
            error = "Message cannot be empty.";
            return false;
        }

        var safeSender = string.IsNullOrWhiteSpace(senderName) ? senderId.ToString() : SanitizeText(senderName, 48);
        var recipients = new List<PlayerId>();

        if (parsed.Channel == ChatChannelKind.Whisper)
        {
            if (string.IsNullOrWhiteSpace(parsed.TargetName))
            {
                error = "Usage: /w <player> <message>";
                return false;
            }

            PlayerId? targetId = null;
            var targetSpec = parsed.TargetName.Trim();
            if (targetSpec.Length > 1 && targetSpec[0] == '#' && uint.TryParse(targetSpec.AsSpan(1), out var numericId))
            {
                for (var i = 0; i < activePlayers.Count; i++)
                {
                    if (activePlayers[i].Id.Value == numericId)
                    {
                        targetId = activePlayers[i].Id;
                        break;
                    }
                }
            }
            else
            {
                var matchCount = 0;
                for (var i = 0; i < activePlayers.Count; i++)
                {
                    if (string.Equals(activePlayers[i].Name, targetSpec, StringComparison.OrdinalIgnoreCase))
                    {
                        targetId = activePlayers[i].Id;
                        matchCount++;
                    }
                }

                if (matchCount > 1)
                {
                    error = string.Concat("Multiple players match '", targetSpec, "'; use /w #<playerId> <message>.");
                    return false;
                }
            }

            if (targetId is null)
            {
                error = string.Concat("Player '", parsed.TargetName, "' not found.");
                return false;
            }

            recipients.Add(targetId.Value);
            if (targetId.Value != senderId)
            {
                recipients.Add(senderId);
            }
        }
        else if (parsed.Channel == ChatChannelKind.Proximity)
        {
            string? senderCell = null;
            var senderPos = EngineVector3.Zero;
            var foundSender = false;
            for (var i = 0; i < activePlayers.Count; i++)
            {
                if (activePlayers[i].Id == senderId)
                {
                    senderCell = activePlayers[i].CellKey;
                    senderPos = activePlayers[i].Position;
                    foundSender = true;
                    break;
                }
            }

            var maxDistSq = ProximityRadiusMeters * ProximityRadiusMeters;
            for (var i = 0; i < activePlayers.Count; i++)
            {
                var candidate = activePlayers[i];
                if (candidate.Id == senderId)
                {
                    recipients.Add(candidate.Id);
                    continue;
                }

                if (!foundSender)
                {
                    continue;
                }

                if (!CellsMatch(senderCell, candidate.CellKey))
                {
                    continue;
                }

                var dx = candidate.Position.X - senderPos.X;
                var dy = candidate.Position.Y - senderPos.Y;
                var dz = candidate.Position.Z - senderPos.Z;
                if (((dx * dx) + (dy * dy) + (dz * dz)) <= maxDistSq)
                {
                    recipients.Add(candidate.Id);
                }
            }
        }
        else
        {
            for (var i = 0; i < activePlayers.Count; i++)
            {
                if (activePlayers[i].Id.IsValid)
                {
                    recipients.Add(activePlayers[i].Id);
                }
            }
        }

        routed = new RoutedChatMessage(parsed.Channel, senderId, safeSender, parsed.Body, nowSeconds, recipients);
        RecordHistory(routed);
        error = null;
        return true;
    }

    public RoutedChatMessage CreateSystemMessage(
        string text,
        double nowSeconds,
        IReadOnlyList<PlayerId> recipients)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        var sanitized = SanitizeText(text, MaxMessageLength);
        var message = new RoutedChatMessage(
            ChatChannelKind.System,
            PlayerId.None,
            "System",
            sanitized,
            nowSeconds,
            new List<PlayerId>(recipients));
        RecordHistory(message);
        return message;
    }

    public IReadOnlyList<RoutedChatMessage> GetRecentHistory(int maxCount = 50)
    {
        if (maxCount <= 0)
        {
            return Array.Empty<RoutedChatMessage>();
        }

        lock (_sync)
        {
            if (_history.Count == 0)
            {
                return Array.Empty<RoutedChatMessage>();
            }

            var take = Math.Min(maxCount, _history.Count);
            var start = _history.Count - take;
            var result = new RoutedChatMessage[take];
            for (var i = 0; i < take; i++)
            {
                result[i] = _history[start + i];
            }

            return result;
        }
    }

    public void RemovePlayer(PlayerId playerId)
    {
        lock (_sync)
        {
            _rateBuckets.Remove(playerId);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _rateBuckets.Clear();
            _history.Clear();
        }
    }

    private bool CheckRateLimit(PlayerId senderId, double nowSeconds)
    {
        lock (_sync)
        {
            if (!_rateBuckets.TryGetValue(senderId, out var queue))
            {
                queue = new Queue<double>(RateLimitCount + 1);
                _rateBuckets[senderId] = queue;
            }

            var cutoff = nowSeconds - RateLimitWindowSeconds;
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= RateLimitCount)
            {
                return false;
            }

            queue.Enqueue(nowSeconds);
            return true;
        }
    }

    private void RecordHistory(RoutedChatMessage message)
    {
        lock (_sync)
        {
            if (_history.Count >= MaxHistory)
            {
                _history.RemoveAt(0);
            }

            _history.Add(message);
        }
    }

    private static bool CellsMatch(string? left, string? right)
    {
        var leftEmpty = string.IsNullOrWhiteSpace(left);
        var rightEmpty = string.IsNullOrWhiteSpace(right);
        if (leftEmpty && rightEmpty)
        {
            return true;
        }

        if (leftEmpty != rightEmpty)
        {
            return false;
        }

        return string.Equals(left!.Trim(), right!.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(raw.Length, maxLength));
        for (var i = 0; i < raw.Length && builder.Length < maxLength; i++)
        {
            var c = raw[i];
            if (char.IsControl(c))
            {
                if (c is '\t' or '\r' or '\n')
                {
                    builder.Append(' ');
                }

                continue;
            }

            builder.Append(c);
        }

        return builder.ToString().Trim();
    }
}
