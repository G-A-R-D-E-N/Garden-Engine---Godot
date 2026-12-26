using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using InstanceKey = (int Kind, string Base, string Discriminator, string Script);
using InteropIdentity = Radicle.Interop.PapyrusInstanceIdentity;
using InteropObjectRef = Radicle.Interop.PapyrusObjectRef;
using InteropOwner = Radicle.Interop.PapyrusOwner;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;
using InteropStateReport = Radicle.Interop.PapyrusInstanceStateReport;

namespace OpenCommonwealth.Services.Papyrus.Host;

public sealed record HostEngineHandle(ulong Handle, string Identity, PapyrusOwnerId? Owner);

public sealed record HostStateCapture(string Blob, string Digest, IReadOnlyList<HostEngineHandle> Engine);

public sealed record ScriptReferenceReport(int Resolved, IReadOnlyList<string> Unresolved);

internal sealed class RadicleHostStateStore
{
    private sealed record RetainedState(string Blob, IReadOnlyDictionary<ulong, ulong> Remap, HashSet<InstanceKey> Done);
    private sealed record AwaitingRestore(RetainedState State, InteropOwner Owner, InstanceKey Key);

    private RetainedState? _retained;
    private readonly Dictionary<ScriptInstance, (InteropOwner Owner, InstanceKey Key)> _identities = new();
    private readonly Dictionary<ScriptInstance, AwaitingRestore> _awaiting = new();
    private readonly List<string> _lateRestoreRefusals = new();
    private readonly List<SavedReference> _pendingReferences = new();

    internal int LateRestoredInstances { get; private set; }
    internal int LateResolvedReferences { get; private set; }
    internal IReadOnlyList<string> LateRestoreRefusals => _lateRestoreRefusals;

    internal void AddRefusal(string message) => _lateRestoreRefusals.Add(message);

    internal HostStateCapture CaptureState(InteropRuntime runtime, HostObjectTable table, int callbackDepth)
    {
        if (callbackDepth > 0) throw new InvalidOperationException("the state cannot be captured inside a native callback");
        var (blob, digest, handles) = runtime.CaptureState();
        if (_retained is { } retained)
        {
            (blob, handles) = StateReferences.Carry(blob, retained.Blob, id => !retained.Done.Contains(KeyOf(id)), retained.Remap, _pendingReferences);
            digest = Sha256Hex.OfText(blob);
        }
        var engine = handles.Select(handle => table.TryGetEngine(handle, out var reference) && reference is not null
            ? new HostEngineHandle(handle, reference.Identity, reference.Owner)
            : throw new KeyNotFoundException($"the engine handle {handle} is not in the host table")).ToArray();
        return new HostStateCapture(blob, digest, engine);
    }

    internal InteropStateReport RestoreState(InteropRuntime runtime, HostObjectTable table, string blob, IReadOnlyList<HostEngineHandle> engine, bool skipUnknown, int callbackDepth)
    {
        if (callbackDepth > 0) throw new InvalidOperationException("the state cannot be restored inside a native callback");
        DropRetainedState();
        var remap = new Dictionary<ulong, ulong>();
        foreach (var saved in engine)
            remap[saved.Handle] = table.HandleOf(saved.Owner is { } owner ? new EngineObjectReference(owner) : new EngineObjectReference(saved.Identity));
        var report = runtime.RestoreState(blob, skipUnknown, remap);
        if (report.SkippedInstances > 0)
        {
            _retained = new RetainedState(blob, remap, _identities.Values.Select(entry => entry.Key).ToHashSet());
            TrackUnresolvedReferences(blob, _retained.Done);
        }
        return report;
    }

    internal void DropRetainedState()
    {
        _retained = null;
        _awaiting.Clear();
        _pendingReferences.Clear();
    }

    private static InstanceKey KeyOf(SavedInstanceId id) => (id.Kind, id.Base, id.Discriminator, id.Script.ToLowerInvariant());

    private static InstanceKey KeyOf(InteropOwner owner, string script) =>
        ((int)owner.Kind, owner.BaseFormKey, owner.Discriminator, script.ToLowerInvariant());

    private void TrackUnresolvedReferences(string blob, HashSet<InstanceKey> live)
    {
        try
        {
            _pendingReferences.AddRange(StateReferences.Scan(blob).Where(reference => !live.Contains(KeyOf(reference.Holder)) || !live.Contains(KeyOf(reference.Target))));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _lateRestoreRefusals.Add($"references were not scanned: {error.Message}");
        }
    }

    internal ScriptReferenceReport ResolveReferences(InteropRuntime runtime, HostObjectTable table, int callbackDepth)
    {
        var resolved = 0;
        if (callbackDepth == 0 && _retained is { } retained)
        {
            var live = new Dictionary<InstanceKey, ScriptInstance>();
            foreach (var (instance, identity) in _identities) live[identity.Key] = instance;
            foreach (var reference in _pendingReferences.ToArray())
            {
                var holderKey = KeyOf(reference.Holder);
                if (!retained.Done.Contains(holderKey) || !live.TryGetValue(holderKey, out var holder) || !live.TryGetValue(KeyOf(reference.Target), out var target)) continue;
                if (reference.Nested) continue;
                try
                {
                    var handle = table.HandleOf(holder);
                    if (!runtime.TryGetVariable(handle, reference.Variable, out var current)) continue;
                    if (current is null)
                    {
                        runtime.SetVariable(handle, reference.Variable, new InteropObjectRef(table.HandleOf(target), reference.Type, reference.State));
                        resolved++;
                    }
                    _pendingReferences.Remove(reference);
                }
                catch (Exception refusal) when (refusal is not OutOfMemoryException)
                {
                    _lateRestoreRefusals.Add($"{reference.Name}: {refusal.Message}");
                }
            }
        }
        LateResolvedReferences += resolved;
        return new ScriptReferenceReport(resolved, _pendingReferences.Select(reference => reference.Name).ToArray());
    }

    internal void TrackIdentity(ScriptInstance instance, InteropOwner owner)
    {
        var key = KeyOf(owner, instance.ScriptName);
        _identities[instance] = (owner, key);
        if (_retained is { } retained && !retained.Done.Contains(key)) _awaiting[instance] = new AwaitingRestore(retained, owner, key);
    }

    internal void ForgetIdentity(ScriptInstance instance)
    {
        _identities.Remove(instance);
        _awaiting.Remove(instance);
    }

    internal void ApplyAwaitingRestore(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance, int callbackDepth)
    {
        if (!_awaiting.Remove(instance, out var pending) || !pending.State.Done.Add(pending.Key)) return;
        try
        {
            var report = runtime.RestoreInstances(pending.State.Blob, new[] { new InteropIdentity(pending.Owner, instance.ScriptName) }, true, pending.State.Remap);
            LateRestoredInstances += report.Instances;
            var live = _identities.Values.Select(entry => entry.Key).ToHashSet();
            _pendingReferences.RemoveAll(reference => KeyOf(reference.Holder) == pending.Key && live.Contains(KeyOf(reference.Target)));
            ResolveReferences(runtime, table, callbackDepth);
        }
        catch (Exception refusal)
        {
            _lateRestoreRefusals.Add($"{instance.ScriptName} on {pending.Owner.BaseFormKey}: {refusal.Message}");
        }
    }
}
