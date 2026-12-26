namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed record BuiltReference(PapyrusOwnerId Owner, string Cell, string? Scripts, bool Incomplete, PapyrusOwnerId? Workshop);

public sealed class BuiltReferenceScripts
{
    private readonly GameSession _session;

    public BuiltReferenceScripts(GameSession session) => _session = session;
    private sealed class Entry
    {
        public required BuiltReference Reference { get; set; }
        public bool Attached { get; set; }
        public bool Loaded { get; set; }
        public bool? Powered { get; set; }
    }

    private const string DestroyedEvent = "OnWorkshopObjectDestroyed";
    private readonly Dictionary<string, Entry> _built = new(StringComparer.Ordinal);
    private readonly HashSet<PapyrusOwnerId> _inMode = [];

    public IEnumerable<string> Loaded => _built.Where(pair => pair.Value.Loaded).Select(pair => pair.Key);

    public string? Load(BuiltReference reference, bool late = false)
    {
        var token = reference.Owner.Discriminator;
        if (_built.TryGetValue(token, out var entry)
            && (entry.Reference.Owner != reference.Owner || !FormKeyComparer.Instance.Equals(entry.Reference.Cell, reference.Cell)))
        {
            _session.RetireReference(entry.Reference.Owner);
            entry = null;
        }
        if (entry is null) _built[token] = entry = new Entry { Reference = reference };
        entry.Reference = reference;
        entry.Loaded = true;
        if (reference.Scripts is null && !reference.Incomplete) return null;
        var result = _session.AttachReference(reference.Cell, reference.Owner, reference.Scripts ?? "[]", reference.Incomplete);
        entry.Attached = result.Ready;
        if (!result.Ready) return result.Refusal ?? "a script's OnInit did not complete";
        _session.ReattachCell(reference.Cell, new HashSet<PapyrusOwnerId> { reference.Owner });
        _session.Lifecycle.TransitionLoad([reference.Owner]);
        if (late && reference.Workshop is { } bench && _inMode.Contains(bench))
            Send("OnWorkshopMode", reference.Owner, PapyrusValue.FromBool(true));
        return result.Refusal;
    }

    public void Unload(string token)
    {
        if (!_built.TryGetValue(token, out var entry) || !entry.Loaded) return;
        entry.Loaded = false;
        if (!entry.Attached) return;
        _session.Lifecycle.TransitionUnload([entry.Reference.Owner]);
        _session.ParkReference(entry.Reference.Owner);
    }

    public void Reset(Func<string, bool> survives)
    {
        foreach (var token in Loaded.ToArray()) Unload(token);
        foreach (var token in _built.Keys.Where(token => !survives(token)).ToArray())
        {
            _session.RetireReference(_built[token].Reference.Owner);
            _built.Remove(token);
        }
        foreach (var entry in _built.Values) entry.Powered = null;
        _inMode.Clear();
    }

    public void Linked(string token, PapyrusOwnerId workshop)
    {
        if (!_built.TryGetValue(token, out var entry) || entry.Reference.Workshop == workshop) return;
        entry.Reference = entry.Reference with { Workshop = workshop };
        if (entry.Loaded && entry.Attached && _inMode.Contains(workshop))
            Send("OnWorkshopMode", entry.Reference.Owner, PapyrusValue.FromBool(true));
    }

    public void Placed(string token)
    {
        if (!_built.TryGetValue(token, out var entry)) return;
        entry.Powered = false;
        var built = entry.Reference;
        // The object is told its workshop, the workshop is told the object.
        Send("OnWorkshopObjectPlaced", built.Owner, built.Workshop is { } bench ? Handle(bench) : PapyrusValue.None);
        if (built.Workshop is { } workshop) Send("OnWorkshopObjectPlaced", workshop, Handle(built.Owner));
    }

    public void Moved(string token)
    {
        if (_built.TryGetValue(token, out var entry)) Announce("OnWorkshopObjectMoved", entry.Reference);
    }

    public void Repaired(string token)
    {
        if (_built.TryGetValue(token, out var entry)) Announce("OnWorkshopObjectRepaired", entry.Reference);
    }

    public void Grabbed(string token)
    {
        if (_built.TryGetValue(token, out var entry)) Announce("OnWorkshopObjectGrabbed", entry.Reference);
    }

    public void Destroyed(string token)
    {
        if (!_built.TryGetValue(token, out var entry)) return;
        Announce(DestroyedEvent, entry.Reference);
        Unload(token);
        _built.Remove(token);
        // A handler still in a latent wait keeps its instance, or the wait would be cut off.
        _session.CloseReference(entry.Reference.Owner, DestroyedEvent);
        _session.DiscardClosedReferences();
    }

    public void Powered(string token, bool powered)
    {
        if (!_built.TryGetValue(token, out var entry) || !entry.Loaded || entry.Powered == powered) return;
        var baseline = entry.Powered is null;
        entry.Powered = powered;
        if (baseline || !entry.Attached) return;
        if (powered) Send("OnPowerOn", entry.Reference.Owner, PapyrusValue.None);
        else Send("OnPowerOff", entry.Reference.Owner);
    }

    public void WorkshopMode(PapyrusOwnerId workshop, bool start)
    {
        if (start) _inMode.Add(workshop);
        else _inMode.Remove(workshop);
        Send("OnWorkshopMode", workshop, PapyrusValue.FromBool(start));
        foreach (var entry in _built.Values.Where(entry => entry.Loaded && entry.Attached && entry.Reference.Workshop == workshop).ToArray())
            Send("OnWorkshopMode", entry.Reference.Owner, PapyrusValue.FromBool(start));
    }

    private void Announce(string eventName, BuiltReference reference)
    {
        Send(eventName, reference.Owner, Handle(reference.Owner));
        if (reference.Workshop is { } workshop) Send(eventName, workshop, Handle(reference.Owner));
    }

    private static PapyrusValue Handle(PapyrusOwnerId owner) =>
        PapyrusValue.FromObject(new EngineObjectReference(owner) { ScriptType = "ObjectReference" });

    private EventBatch Send(string eventName, PapyrusOwnerId target, params PapyrusValue[] arguments) =>
        _session.SendToReferenceAndAliases(eventName, target, arguments);
}
