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

    private readonly ActiveMagicEffects _effects;
    private readonly ActiveEffectBindings _bindings;
    private readonly Func<string, IReadOnlyList<ScriptAttachment>?> _scriptsOf;
    private readonly Dictionary<string, IReadOnlyList<ScriptAttachment>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Running> _running = [];
    private IScriptHost? _host;
    private long _next;
    private bool _dirty;

    public ActiveEffectScripts(ActiveMagicEffects effects, ActiveEffectBindings bindings, Func<string, IReadOnlyList<ScriptAttachment>?> scriptsOf)
    {
        _effects = effects;
        _bindings = bindings;
        _scriptsOf = scriptsOf;
        _effects.Changed += (_, _) => _dirty = true;
    }

    public int Count => _running.Count;

    public void Reconcile(IScriptHost host)
    {
        if (!ReferenceEquals(host, _host))
        {
            _host = host;
            _running.Clear();
            _bindings.Clear();
            _cache.Clear();
            _dirty = true;
        }
        if (!_dirty) return;
        _dirty = false;
        var wanted = _effects.Capture().Where(row => Scripts(row.Effect).Count > 0).ToList();
        foreach (var gone in _running.ToArray())
        {
            var index = wanted.FindIndex(row => Matches(row, gone.Row));
            if (index >= 0) wanted.RemoveAt(index);
            else Finish(host, gone);
        }
        foreach (var row in wanted) Start(host, row);
    }

    private IReadOnlyList<ScriptAttachment> Scripts(string effect)
    {
        if (_cache.TryGetValue(effect, out var scripts)) return scripts;
        if (_scriptsOf(effect) is not { } read) return [];
        return _cache[effect] = read;
    }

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
