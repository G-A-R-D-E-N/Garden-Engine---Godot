using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Transport;

public sealed class CompositeTransport : INetTransport
{
    private readonly record struct ChildPeerKey(int ChildIndex, PeerId InnerPeer);

    private sealed class ChildSinkAdapter : INetEventSink
    {
        private readonly CompositeTransport _owner;
        private readonly int _childIndex;

        public ChildSinkAdapter(CompositeTransport owner, int childIndex)
        {
            _owner = owner;
            _childIndex = childIndex;
        }

        public INetEventSink? ActiveSink { get; set; }

        public void OnPeerConnected(PeerId peer, string accountId)
        {
            var compositeId = _owner.RegisterPeer(_childIndex, peer);
            ActiveSink?.OnPeerConnected(compositeId, accountId);
        }

        public void OnPeerDisconnected(PeerId peer, DisconnectReason reason, string detail)
        {
            if (_owner.TryUnregisterPeer(_childIndex, peer, out var compositeId))
            {
                ActiveSink?.OnPeerDisconnected(compositeId, reason, detail);
            }
        }

        public void OnDataReceived(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
        {
            if (_owner.TryResolveCompositePeer(_childIndex, peer, out var compositeId))
            {
                ActiveSink?.OnDataReceived(compositeId, payload, channel);
            }
        }
    }

    private readonly List<INetTransport> _children = new();
    private readonly List<ChildSinkAdapter> _adapters = new();
    private readonly Dictionary<PeerId, ChildPeerKey> _compositeToChild = new();
    private readonly Dictionary<ChildPeerKey, PeerId> _childToComposite = new();
    private uint _nextCompositePeerId = 2u;
    private bool _isRunning;
    private bool _isServer;
    private bool _disposed;

    public CompositeTransport(params INetTransport[] transports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        for (var i = 0; i < transports.Length; i++)
        {
            AddTransport(transports[i]);
        }
    }

    public CompositeTransport(IEnumerable<INetTransport> transports)
    {
        ArgumentNullException.ThrowIfNull(transports);
        foreach (var transport in transports)
        {
            AddTransport(transport);
        }
    }

    public IReadOnlyList<INetTransport> ChildTransports => _children;

    public int ActiveTransportCount
    {
        get
        {
            var active = 0;
            for (var i = 0; i < _children.Count; i++)
            {
                if (_children[i].IsRunning)
                {
                    active++;
                }
            }
            return active;
        }
    }

    public bool IsRunning => _isRunning && ActiveTransportCount > 0;

    public bool IsServer => _isServer;

    public void AddTransport(INetTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var index = _children.Count;
        _children.Add(transport);
        _adapters.Add(new ChildSinkAdapter(this, index));
    }

    public bool StartServer(NetListenConfig config)
    {
        if (_disposed || _children.Count == 0)
        {
            return false;
        }
        var startedAny = false;
        for (var i = 0; i < _children.Count; i++)
        {
            if (_children[i].StartServer(config))
            {
                startedAny = true;
            }
        }
        _isServer = startedAny;
        _isRunning = startedAny;
        return startedAny;
    }

    public bool Connect(NetEndpoint endpoint)
    {
        if (_disposed || _children.Count == 0)
        {
            return false;
        }
        for (var i = 0; i < _children.Count; i++)
        {
            if (_children[i].Connect(endpoint))
            {
                _isServer = false;
                _isRunning = true;
                return true;
            }
        }
        return false;
    }

    public void Stop()
    {
        for (var i = 0; i < _children.Count; i++)
        {
            _children[i].Stop();
        }
        _compositeToChild.Clear();
        _childToComposite.Clear();
        _isRunning = false;
        _isServer = false;
    }

    public void PollEvents(INetEventSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (!_isRunning)
        {
            return;
        }
        for (var i = 0; i < _children.Count; i++)
        {
            var child = _children[i];
            if (!child.IsRunning)
            {
                continue;
            }
            var adapter = _adapters[i];
            adapter.ActiveSink = sink;
            try
            {
                child.PollEvents(adapter);
            }
            finally
            {
                adapter.ActiveSink = null;
            }
        }
    }

    public bool Send(PeerId peer, ReadOnlySpan<byte> payload, DeliveryChannel channel)
    {
        if (!_isRunning || !_compositeToChild.TryGetValue(peer, out var childKey))
        {
            return false;
        }
        return _children[childKey.ChildIndex].Send(childKey.InnerPeer, payload, channel);
    }

    public void Broadcast(ReadOnlySpan<byte> payload, DeliveryChannel channel, PeerId? exclude = null)
    {
        if (!_isRunning || _compositeToChild.Count == 0)
        {
            return;
        }
        var targets = new List<KeyValuePair<PeerId, ChildPeerKey>>(_compositeToChild);
        for (var i = 0; i < targets.Count; i++)
        {
            var entry = targets[i];
            if (exclude.HasValue && exclude.Value == entry.Key)
            {
                continue;
            }
            _children[entry.Value.ChildIndex].Send(entry.Value.InnerPeer, payload, channel);
        }
    }

    public void Disconnect(PeerId peer, DisconnectReason reason, string detail = "")
    {
        if (!_compositeToChild.Remove(peer, out var childKey))
        {
            return;
        }
        _childToComposite.Remove(childKey);
        _children[childKey.ChildIndex].Disconnect(childKey.InnerPeer, reason, detail);
    }

    public int GetRoundTripTimeMs(PeerId peer)
    {
        if (!_compositeToChild.TryGetValue(peer, out var childKey))
        {
            return 0;
        }
        return _children[childKey.ChildIndex].GetRoundTripTimeMs(childKey.InnerPeer);
    }

    public bool TryGetChildTransport(PeerId compositePeer, out INetTransport? transport, out PeerId innerPeer)
    {
        if (_compositeToChild.TryGetValue(compositePeer, out var childKey))
        {
            transport = _children[childKey.ChildIndex];
            innerPeer = childKey.InnerPeer;
            return true;
        }
        transport = null;
        innerPeer = PeerId.None;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Stop();
        for (var i = 0; i < _children.Count; i++)
        {
            _children[i].Dispose();
        }
    }

    private PeerId RegisterPeer(int childIndex, PeerId innerPeer)
    {
        var key = new ChildPeerKey(childIndex, innerPeer);
        if (_childToComposite.TryGetValue(key, out var existing))
        {
            return existing;
        }
        PeerId assigned;
        if (_children[childIndex] is LoopbackTransport && innerPeer == PeerId.LoopbackHost && !_compositeToChild.ContainsKey(PeerId.LoopbackHost))
        {
            assigned = PeerId.LoopbackHost;
        }
        else
        {
            assigned = new PeerId(_nextCompositePeerId++);
            while (_compositeToChild.ContainsKey(assigned))
            {
                assigned = new PeerId(_nextCompositePeerId++);
            }
        }
        _childToComposite[key] = assigned;
        _compositeToChild[assigned] = key;
        return assigned;
    }

    private bool TryUnregisterPeer(int childIndex, PeerId innerPeer, out PeerId compositeId)
    {
        var key = new ChildPeerKey(childIndex, innerPeer);
        if (_childToComposite.Remove(key, out compositeId))
        {
            _compositeToChild.Remove(compositeId);
            return true;
        }
        compositeId = PeerId.None;
        return false;
    }

    private bool TryResolveCompositePeer(int childIndex, PeerId innerPeer, out PeerId compositeId)
    {
        return _childToComposite.TryGetValue(new ChildPeerKey(childIndex, innerPeer), out compositeId);
    }
}
