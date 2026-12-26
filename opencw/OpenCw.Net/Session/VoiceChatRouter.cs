using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;

namespace OpenCommonwealth.Net.Session;

public enum VoiceChannelMode : byte
{
    Proximity = 0,
    Party = 1,
}

public enum VoiceInputMode : byte
{
    PushToTalk = 0,
    OpenMic = 1,
    Muted = 2,
}

public sealed class VoiceChatRouter
{
    public const double DefaultProximityRangeMeters = 30.0;
    public const int MaxFramesPerSecond = 65;
    public const double SpeakerHoldSeconds = 0.35;

    private readonly object _sync = new();
    private readonly Dictionary<PlayerId, HashSet<PlayerId>> _peerMutes = new();
    private readonly HashSet<PlayerId> _serverMuted = new();
    private readonly Dictionary<PlayerId, double> _lastSpokeSeconds = new();
    private readonly Dictionary<PlayerId, Queue<double>> _rateBuckets = new();

    public void SetPeerMuted(PlayerId listener, PlayerId speaker, bool muted)
    {
        if (!listener.IsValid || !speaker.IsValid || listener == speaker)
        {
            return;
        }

        lock (_sync)
        {
            if (muted)
            {
                if (!_peerMutes.TryGetValue(listener, out var set))
                {
                    set = new HashSet<PlayerId>();
                    _peerMutes[listener] = set;
                }

                set.Add(speaker);
            }
            else if (_peerMutes.TryGetValue(listener, out var set))
            {
                set.Remove(speaker);
                if (set.Count == 0)
                {
                    _peerMutes.Remove(listener);
                }
            }
        }
    }

    public bool IsPeerMuted(PlayerId listener, PlayerId speaker)
    {
        if (!listener.IsValid || !speaker.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            return _peerMutes.TryGetValue(listener, out var set) && set.Contains(speaker);
        }
    }

    public void SetServerMuted(PlayerId speaker, bool muted)
    {
        if (!speaker.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            if (muted)
            {
                _serverMuted.Add(speaker);
            }
            else
            {
                _serverMuted.Remove(speaker);
            }
        }
    }

    public bool IsServerMuted(PlayerId speaker)
    {
        if (!speaker.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            return _serverMuted.Contains(speaker);
        }
    }

    public void RecordSpeakerActivity(PlayerId speaker, double nowSeconds)
    {
        if (!speaker.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            _lastSpokeSeconds[speaker] = nowSeconds;
        }
    }

    public bool IsSpeaking(PlayerId speaker, double nowSeconds)
    {
        if (!speaker.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_lastSpokeSeconds.TryGetValue(speaker, out var last))
            {
                return false;
            }

            return nowSeconds >= last && (nowSeconds - last) <= SpeakerHoldSeconds;
        }
    }

    public void RemovePlayer(PlayerId player)
    {
        lock (_sync)
        {
            _serverMuted.Remove(player);
            _lastSpokeSeconds.Remove(player);
            _rateBuckets.Remove(player);
            _peerMutes.Remove(player);

            List<PlayerId>? emptyKeys = null;
            foreach (var pair in _peerMutes)
            {
                pair.Value.Remove(player);
                if (pair.Value.Count == 0)
                {
                    emptyKeys ??= new List<PlayerId>();
                    emptyKeys.Add(pair.Key);
                }
            }

            if (emptyKeys is not null)
            {
                for (int i = 0; i < emptyKeys.Count; i++)
                {
                    _peerMutes.Remove(emptyKeys[i]);
                }
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _peerMutes.Clear();
            _serverMuted.Clear();
            _lastSpokeSeconds.Clear();
            _rateBuckets.Clear();
        }
    }

    public bool RouteVoiceFrame(
        PlayerId sender,
        VoiceFrameMessage frame,
        double nowSeconds,
        IReadOnlyList<(PlayerId Id, string WorldspaceKey, string? InteriorCellKey, EngineVector3 Position)> activePlayers,
        List<PlayerId> recipientsOut)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(activePlayers);
        ArgumentNullException.ThrowIfNull(recipientsOut);
        recipientsOut.Clear();

        if (!sender.IsValid
            || frame.AudioPayload is null
            || frame.AudioPayload.Length == 0
            || frame.AudioPayload.Length > VoiceFrameMessage.MaxVoicePayloadBytes)
        {
            return false;
        }

        if (frame.ChannelMode > (byte)VoiceChannelMode.Party)
        {
            return false;
        }

        lock (_sync)
        {
            if (_serverMuted.Contains(sender))
            {
                return false;
            }

            if (!CheckRateLimitLocked(sender, nowSeconds))
            {
                return false;
            }

            _lastSpokeSeconds[sender] = nowSeconds;

            if (frame.ChannelMode == (byte)VoiceChannelMode.Party)
            {
                for (int i = 0; i < activePlayers.Count; i++)
                {
                    var candidate = activePlayers[i];
                    if (!candidate.Id.IsValid || candidate.Id == sender)
                    {
                        continue;
                    }

                    if (IsPeerMutedLocked(candidate.Id, sender))
                    {
                        continue;
                    }

                    recipientsOut.Add(candidate.Id);
                }

                return true;
            }

            string senderWorld = string.Empty;
            string senderInterior = string.Empty;
            EngineVector3 senderPos = EngineVector3.Zero;
            bool foundSender = false;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                if (activePlayers[i].Id == sender)
                {
                    senderWorld = NormalizeKey(activePlayers[i].WorldspaceKey);
                    senderInterior = NormalizeKey(activePlayers[i].InteriorCellKey);
                    senderPos = activePlayers[i].Position;
                    foundSender = true;
                    break;
                }
            }

            if (!foundSender)
            {
                return false;
            }

            double maxDistSq = DefaultProximityRangeMeters * DefaultProximityRangeMeters;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                var candidate = activePlayers[i];
                if (!candidate.Id.IsValid || candidate.Id == sender)
                {
                    continue;
                }

                if (IsPeerMutedLocked(candidate.Id, sender))
                {
                    continue;
                }

                if (!string.Equals(senderWorld, NormalizeKey(candidate.WorldspaceKey), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(senderInterior, NormalizeKey(candidate.InteriorCellKey), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                double dx = candidate.Position.X - senderPos.X;
                double dy = candidate.Position.Y - senderPos.Y;
                double dz = candidate.Position.Z - senderPos.Z;
                if (((dx * dx) + (dy * dy) + (dz * dz)) <= maxDistSq)
                {
                    recipientsOut.Add(candidate.Id);
                }
            }

            return true;
        }
    }

    private bool CheckRateLimitLocked(PlayerId sender, double nowSeconds)
    {
        if (!_rateBuckets.TryGetValue(sender, out var queue))
        {
            queue = new Queue<double>(MaxFramesPerSecond + 2);
            _rateBuckets[sender] = queue;
        }

        double cutoff = nowSeconds - 1.0;
        while (queue.Count > 0 && queue.Peek() <= cutoff)
        {
            queue.Dequeue();
        }

        if (queue.Count >= MaxFramesPerSecond)
        {
            return false;
        }

        queue.Enqueue(nowSeconds);
        return true;
    }

    private bool IsPeerMutedLocked(PlayerId listener, PlayerId speaker)
    {
        return _peerMutes.TryGetValue(listener, out var set) && set.Contains(speaker);
    }

    private static string NormalizeKey(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
    }
}
