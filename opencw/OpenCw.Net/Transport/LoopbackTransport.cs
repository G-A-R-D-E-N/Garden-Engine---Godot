using System;
using System.Collections.Concurrent;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Transport;

public sealed class LoopbackTransport : INetTransport
{
    private enum QueuedEventKind : byte
    {
        Connected,
        Disconnected,
        Data,
    }

    private readonly record struct QueuedEvent(
        QueuedEventKind Kind,
        PeerId Peer,
        string AccountId,
        DisconnectReason Reason,
        string Detail,
        byte[]? Payload,
        DeliveryChannel Channel);

    private readonly ConcurrentQueue<QueuedEvent> _inbox = new();
    private readonly object _gate = new();
    private LoopbackTransport? _remote;
    private string _localAccountId = "local-host";
    private bool _isRunning;
    private bool _isServer;
    private bool _peerConnected;
    private bool _disposed;

    private LoopbackTransport(bool isServer, string localAccountId)
    {
        _isServer = isServer;
        _localAccountId = string.IsNullOrWhiteSpace(localAccountId) ? "local-host" : localAccountId;
    }

    public static (LoopbackTransport Server, LoopbackTransport Client) CreatePair(string localAccountId = "local-host")
    {
        var server = new LoopbackTransport(true, "server");
        var client = new LoopbackTransport(false, localAccountId);
        server._remote = client;
        client._remote = server;
        return (server, client);
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _isRunning;
            }
        }
    }

    public bool IsServer
    {
        get
        {
            lock (_gate)
            {
                return _isServer;
            }
        }
    }

    public bool StartServer(NetListenConfig config)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }
            _isServer = true;
            _isRunning = true;
            TryCompletePairHandshakeLocked();
            return true;
        }
    }

    public bool Connect(NetEndpoint endpoint)
    {
        if (endpoint.Kind != NetEndpointKind.Loopback)
        {
            return false;
        }
        lock (_gate)
        {
            if (_disposed || _remote is null)
            {
                return false;
            }
            _isServer = false;
            _isRunning = true;
            TryCompletePairHandshakeLocked();
            return true;
        }
    }

    public void Stop()
    {
        LoopbackTransport? remote;
        bool wasConnected;
        bool wasServer;
        lock (_gate)
        {
            if (!_isRunning)
            {
                return;
            }
            _isRunning = false;
            wasConnected = _peerConnected;
            _peerConnected = false;
            wasServer = _isServer;
            remote = _remote;
        }

        if (wasConnected && remote is not null)
        {
            var reason = wasServer ? DisconnectReason.HostShutdown : DisconnectReason.Graceful;
            var detail = wasServer ? "Host stopped." : "Client disconnected.";
            remote.NotifyRemoteDisconnect(reason, detail);
        }
    }

    public void PollEvents(INetEventSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        while (_inbox.TryDequeue(out var ev))
        {
            if (ev.Kind == QueuedEventKind.Connected)
            {
                sink.OnPeerConnected(ev.Peer, ev.AccountId);
            }
            else if (ev.Kind == QueuedEventKind.Disconnected)
            {
                sink.OnPeerDisconnected(ev.Peer, ev.Reason, ev.Detail);
            }
            else if (ev.Kind == QueuedEventKind.Data)
            {
                sink.OnDataReceived(ev.Peer, ev.Payload ?? Array.Empty<byte>(), ev.Channel);
            }
        }
    }

    public bool Send(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (peer != PeerId.LoopbackHost)
        {
            return false;
        }
        LoopbackTransport? remote;
        lock (_gate)
        {
            if (!_isRunning || !_peerConnected || _remote is null)
            {
                return false;
            }
            remote = _remote;
        }
        var copy = payload.ToArray();
        remote._inbox.Enqueue(new QueuedEvent(
            QueuedEventKind.Data,
            PeerId.LoopbackHost,
            string.Empty,
            DisconnectReason.Graceful,
            string.Empty,
            copy,
            channel));
        return true;
    }

    public void Broadcast(ReadOnlySpan<byte> payload, DeliveryChannel channel, PeerId? exclude = null)
    {
        if (exclude.HasValue && exclude.Value == PeerId.LoopbackHost)
        {
            return;
        }
        Send(PeerId.LoopbackHost, payload, channel);
    }

    public void Disconnect(PeerId peer, DisconnectReason reason, string detail = "")
    {
        if (peer != PeerId.LoopbackHost)
        {
            return;
        }
        LoopbackTransport? remote;
        bool wasConnected;
        lock (_gate)
        {
            wasConnected = _peerConnected;
            _peerConnected = false;
            remote = _remote;
        }
        if (wasConnected)
        {
            _inbox.Enqueue(new QueuedEvent(
                QueuedEventKind.Disconnected,
                PeerId.LoopbackHost,
                string.Empty,
                reason,
                detail ?? string.Empty,
                null,
                DeliveryChannel.Control));
            remote?.NotifyRemoteDisconnect(reason, detail ?? string.Empty);
        }
    }

    public int GetRoundTripTimeMs(PeerId peer) => 0;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }
        Stop();
    }

    private void TryCompletePairHandshakeLocked()
    {
        var remote = _remote;
        if (remote is null || _peerConnected)
        {
            return;
        }
        if (!remote._isRunning)
        {
            return;
        }
        _peerConnected = true;
        remote._peerConnected = true;
        if (_isServer)
        {
            _inbox.Enqueue(new QueuedEvent(
                QueuedEventKind.Connected,
                PeerId.LoopbackHost,
                remote._localAccountId,
                DisconnectReason.Graceful,
                string.Empty,
                null,
                DeliveryChannel.Control));
            remote._inbox.Enqueue(new QueuedEvent(
                QueuedEventKind.Connected,
                PeerId.LoopbackHost,
                _localAccountId,
                DisconnectReason.Graceful,
                string.Empty,
                null,
                DeliveryChannel.Control));
        }
        else
        {
            remote._inbox.Enqueue(new QueuedEvent(
                QueuedEventKind.Connected,
                PeerId.LoopbackHost,
                _localAccountId,
                DisconnectReason.Graceful,
                string.Empty,
                null,
                DeliveryChannel.Control));
            _inbox.Enqueue(new QueuedEvent(
                QueuedEventKind.Connected,
                PeerId.LoopbackHost,
                remote._localAccountId,
                DisconnectReason.Graceful,
                string.Empty,
                null,
                DeliveryChannel.Control));
        }
    }

    private void NotifyRemoteDisconnect(DisconnectReason reason, string detail)
    {
        bool shouldEmit;
        lock (_gate)
        {
            shouldEmit = _peerConnected;
            _peerConnected = false;
        }
        if (shouldEmit)
        {
            _inbox.Enqueue(new QueuedEvent(
                QueuedEventKind.Disconnected,
                PeerId.LoopbackHost,
                string.Empty,
                reason,
                detail,
                null,
                DeliveryChannel.Control));
        }
    }
}
