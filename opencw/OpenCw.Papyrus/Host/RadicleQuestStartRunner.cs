using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using InteropOwner = Radicle.Interop.PapyrusOwner;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;
using LifecycleInput = Radicle.Interop.QuestStartupInput;
using LifecycleProperty = Radicle.Interop.QuestLifecycleProperty;
using LifecycleRuntime = Radicle.Interop.PapyrusQuestLifecycle;
using RNative = Radicle.Interop.Native;

namespace OpenCommonwealth.Services.Papyrus.Host;

internal sealed class RadicleQuestStartRunner : IDisposable
{
    private readonly InteropRuntime _runtime;
    private readonly HostObjectTable _table;
    private readonly Func<ulong, string, IReadOnlyDictionary<string, PapyrusValue>, PapyrusOwnerId?, ScriptInstance> _wrap;
    private readonly Action<ScriptInstance, InteropOwner> _trackIdentity;
    private readonly Func<RNative.PapyrusLifecycle, ScriptLifecycle> _toLifecycle;
    private LifecycleRuntime? _lifecycle;
    private (PapyrusOwnerId Owner, IReadOnlyDictionary<string, Dictionary<string, PapyrusValue>> Values)? _starting;
    private readonly List<ScriptInstance> _startingInstances = new();

    internal RadicleQuestStartRunner(
        InteropRuntime runtime,
        HostObjectTable table,
        Func<ulong, string, IReadOnlyDictionary<string, PapyrusValue>, PapyrusOwnerId?, ScriptInstance> wrap,
        Action<ScriptInstance, InteropOwner> trackIdentity,
        Func<RNative.PapyrusLifecycle, ScriptLifecycle> toLifecycle)
    {
        _runtime = runtime;
        _table = table;
        _wrap = wrap;
        _trackIdentity = trackIdentity;
        _toLifecycle = toLifecycle;
    }

    internal HostQuestStart StartQuest(
        string quest,
        IReadOnlyList<string> scripts,
        IReadOnlyList<HostQuestProperty> properties,
        int fragments,
        int aliases,
        IReadOnlyDictionary<string, Dictionary<string, PapyrusValue>> values,
        int callbackDepth,
        Action replayUnpublished,
        Func<HashSet<long>> snapshotTokens,
        Action<HashSet<long>> pruneAddedTokens)
    {
        if (callbackDepth > 0) throw new InvalidOperationException("a quest cannot start inside a native callback");
        _startingInstances.Clear();
        var tokensBefore = snapshotTokens();
        Radicle.Interop.QuestStartupResult result;
        string? failure = null;
        var reasons = new List<string>();
        try
        {
            replayUnpublished();
            _starting = (PapyrusOwnerId.ForForm(quest), values);
            _lifecycle ??= new LifecycleRuntime(_runtime);
            var radicleProperties = properties.Select(p => new LifecycleProperty(p.Script, p.Name, p.Type, Text: p.Text, Real: p.Real, Integer: p.Integer, Boolean: p.Boolean)).ToArray();
            result = _lifecycle.Start(new[] { new LifecycleInput(quest, true, scripts, fragments, aliases, null, radicleProperties) });
        }
        catch (Exception error)
        {
            failure = error.Message;
            reasons.Add($"{quest}: {error.Message}");
            result = new Radicle.Interop.QuestStartupResult(false, 0, 0, reasons);
        }
        finally
        {
            _starting = null;
        }
        var adopted = _startingInstances.ToArray();
        _startingInstances.Clear();
        if (!result.Applied)
        {
            string? cleanupFailure = null;
            try { _lifecycle?.Stop(quest); }
            catch (Exception stop) { cleanupFailure = $"{quest}: stop failed: {stop.Message}"; }
            pruneAddedTokens(tokensBefore);
            foreach (var instance in adopted)
            {
                instance.Lifecycle = ScriptLifecycle.Failed;
                instance.Failure = failure ?? string.Join("; ", result.Reasons);
                instance.Detached = true;
                instance.Discarded = true;
            }
            return new HostQuestStart(false, adopted, result.AttachedScripts, string.Join("; ", result.Reasons), cleanupFailure);
        }
        var instances = new List<ScriptInstance>();
        if (_lifecycle is { } lifecycle)
        {
            var handles = lifecycle.InstancesFor(quest);
            for (var i = 0; i < handles.Count; ++i)
            {
                if (!_table.TryGetInstance(handles[i], out var instance) || instance is null)
                {
                    _starting = (PapyrusOwnerId.ForForm(quest), values);
                    instance = TryAdopt(handles[i]);
                    _starting = null;
                    _startingInstances.Clear();
                }
                if (instance is null) continue;
                instance.Lifecycle = _toLifecycle(_runtime.Lifecycle(handles[i]));
                instance.Failure = _runtime.Failure(handles[i]);
                instances.Add(instance);
            }
        }
        return new HostQuestStart(true, instances, result.AttachedScripts, null);
    }

    internal void StopQuest(string quest) => _lifecycle?.Stop(quest);

    internal ScriptInstance? TryAdopt(ulong handle)
    {
        if (_starting is not { } start) return null;
        var script = _runtime.InstanceScript(handle);
        if (script is null) return null;
        IReadOnlyDictionary<string, PapyrusValue> values = start.Values.TryGetValue(script, out var bound)
            ? bound : new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
        var instance = _wrap(handle, script, values, start.Owner);
        _trackIdentity(instance, RadicleValueAdapter.OwnerMap(start.Owner));
        instance.Lifecycle = ScriptLifecycle.Initializing;
        _startingInstances.Add(instance);
        return instance;
    }

    public void Dispose() => _lifecycle?.Dispose();
}
