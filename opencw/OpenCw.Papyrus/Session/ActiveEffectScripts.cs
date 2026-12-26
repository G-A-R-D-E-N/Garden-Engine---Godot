using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class ActiveEffectBindings
{
    private readonly Dictionary<ScriptInstance, (string Target, string Caster)> _bound = new();

    public void Bind(ScriptInstance script, string target, string caster) => _bound[script] = (target, caster);

    public void Release(ScriptInstance script) => _bound.Remove(script);

    public void Clear() => _bound.Clear();

    public string? TargetOf(ScriptInstance script) => _bound.TryGetValue(script, out var pair) ? pair.Target : null;

    public string? CasterOf(ScriptInstance script) => _bound.TryGetValue(script, out var pair) ? pair.Caster : null;
}

public sealed class ActiveEffectScripts
{
    private sealed record Running(ActiveMagicEffect Row, List<ScriptInstance> Scripts);
    private sealed class PendingInstant(ScriptInstance script, PapyrusValue[] args, bool finishing)
    {
        public ScriptInstance Script => script;
        public PapyrusValue[] Args => args;
        public bool Finishing { get; set; } = finishing;
    }

    private readonly ActiveMagicEffects _effects;
    private readonly ActiveEffectBindings _bindings;
    private readonly Func<string, IReadOnlyList<ScriptAttachment>?> _scriptsOf;
    private readonly Dictionary<string, IReadOnlyList<ScriptAttachment>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Running> _running = [];
    private readonly List<PendingInstant> _pendingInstants = [];
    private readonly List<ActiveMagicEffect> _deferredInstants = [];
    private IScriptHost? _host;
    private long _next;
    private long _generation;
    private bool _dirty;

    public ActiveEffectScripts(ActiveMagicEffects effects, ActiveEffectBindings bindings, Func<string, IReadOnlyList<ScriptAttachment>?> scriptsOf)
    {
        _effects = effects;
        _bindings = bindings;
        _scriptsOf = scriptsOf;
        _generation = _effects.Generation;
        _effects.Changed += (_, _) => _dirty = true;
    }

    public int Count => _running.Count;

    public int PendingInstantCount => _pendingInstants.Count;

    public void Reconcile(IScriptHost host)
    {
        if (!ReferenceEquals(host, _host))
        {
            _host = host;
            _running.Clear();
            _pendingInstants.Clear();
            _deferredInstants.Clear();
            _bindings.Clear();
            _cache.Clear();
            _generation = _effects.Generation;
            _dirty = true;
        }
        if (_generation != _effects.Generation)
        {
            _generation = _effects.Generation;
            _deferredInstants.Clear();
            _dirty = true;
        }
        AdvancePendingInstants(host);
        if (!_dirty && _deferredInstants.Count == 0) return;
        _dirty = false;
        var wanted = _effects.Capture().Where(row => Scripts(row.Effect).Count > 0).ToList();
        foreach (var gone in _running.ToArray())
        {
            var index = wanted.FindIndex(row => Matches(row, gone.Row));
            if (index >= 0) wanted.RemoveAt(index);
            else Finish(host, gone);
        }
        foreach (var row in wanted.Where(row => !row.Inactive)) Start(host, row);
        var queued = _deferredInstants.Concat(_effects.TakeInstantScripts()).ToArray();
        _deferredInstants.Clear();
        foreach (var instant in queued)
        {
            if (!TryScripts(instant.Effect, out var attachments))
            {
                _deferredInstants.Add(instant);
                continue;
            }
            if (attachments.Count > 0) RunInstant(host, instant, attachments);
        }
    }

    private void AdvancePendingInstants(IScriptHost host)
    {
        if (_pendingInstants.Count == 0) return;
        foreach (var pending in _pendingInstants.ToArray())
        {
            if (host.IsRunning(pending.Script)) continue;
            if (!pending.Finishing)
            {
                var finish = host.RunEvent(pending.Script, "OnEffectFinish", pending.Args);
                if (finish.Reason == VmStopReason.Waiting || host.IsRunning(pending.Script))
                {
                    pending.Finishing = true;
                    continue;
                }
            }
            _bindings.Release(pending.Script);
            host.Discard(pending.Script);
            _pendingInstants.Remove(pending);
        }
    }

    private void RunInstant(IScriptHost host, ActiveMagicEffect row, IReadOnlyList<ScriptAttachment> attachments)
    {
        var args = Arguments(row);
        foreach (var attachment in attachments)
        {
            var owner = PapyrusOwnerId.ForRuntimeInstance(row.Effect, ++_next);
            var issues = new List<AttachIssue>();
            if (SessionReferenceBinder.PrepareScript(host, owner, attachment, issues) is not { } properties)
            {
                ReportIssues(row.Effect, attachment.Name, issues);
                continue;
            }
            ReportIssues(row.Effect, attachment.Name, issues);
            var script = host.Attach(attachment.Name, properties, owner);
            _bindings.Bind(script, row.Target, CasterOf(row));
            host.Initialize(script);
            var start = host.RunEvent(script, "OnEffectStart", args);
            if (start.Reason == VmStopReason.Waiting || host.IsRunning(script))
            {
                _pendingInstants.Add(new PendingInstant(script, args, finishing: false));
                continue;
            }
            var finish = host.RunEvent(script, "OnEffectFinish", args);
            if (finish.Reason == VmStopReason.Waiting || host.IsRunning(script))
            {
                _pendingInstants.Add(new PendingInstant(script, args, finishing: true));
                continue;
            }
            _bindings.Release(script);
            host.Discard(script);
        }
    }

    private static void ReportIssues(string effect, string scriptName, List<AttachIssue> issues)
    {
        foreach (var issue in issues)
            global::OpenCommonwealth.Core.GardenLog.Warn($"[ActiveEffectScripts] {effect} ({scriptName}): {issue.Reason}");
    }

    private bool TryScripts(string effect, out IReadOnlyList<ScriptAttachment> scripts)
    {
        if (_cache.TryGetValue(effect, out var cached))
        {
            scripts = cached;
            return true;
        }
        if (_scriptsOf(effect) is not { } read)
        {
            scripts = [];
            return false;
        }
        scripts = _cache[effect] = read;
        return true;
    }

    private IReadOnlyList<ScriptAttachment> Scripts(string effect) =>
        TryScripts(effect, out var scripts) ? scripts : [];

    private void Start(IScriptHost host, ActiveMagicEffect row)
    {
        var args = Arguments(row);
        var running = new Running(row, []);
        _running.Add(running);
        foreach (var attachment in Scripts(row.Effect))
        {
            var owner = PapyrusOwnerId.ForRuntimeInstance(row.Effect, ++_next);
            if (SessionReferenceBinder.PrepareScript(host, owner, attachment, []) is not { } properties) continue;
            var script = host.Attach(attachment.Name, properties, owner);
            _bindings.Bind(script, row.Target, CasterOf(row));
            running.Scripts.Add(script);
            host.Initialize(script);
            host.RunEvent(script, "OnEffectStart", args);
        }
    }

    private void Finish(IScriptHost host, Running running)
    {
        _running.Remove(running);
        var args = Arguments(running.Row);
        foreach (var script in running.Scripts)
        {
            host.RunEvent(script, "OnEffectFinish", args);
            _bindings.Release(script);
            host.Discard(script);
        }
    }

    private static string CasterOf(ActiveMagicEffect row) => row.Caster.Length > 0 ? row.Caster : row.Target;

    private static PapyrusValue[] Arguments(ActiveMagicEffect row) => [Actor(row.Target), Actor(CasterOf(row))];

    private static PapyrusValue Actor(string key) => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Actor" });

    private static bool Matches(ActiveMagicEffect a, ActiveMagicEffect b) =>
        a.ApplicationId == b.ApplicationId
        && string.Equals(a.Target, b.Target, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Source, b.Source, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Effect, b.Effect, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Caster, b.Caster, StringComparison.OrdinalIgnoreCase)
        && a.Magnitude == b.Magnitude;
}
