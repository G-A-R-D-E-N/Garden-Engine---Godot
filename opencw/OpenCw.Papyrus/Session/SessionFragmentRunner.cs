namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;

internal sealed class SessionFragmentRunner
{
    internal const int MaxFragmentFailures = 64;
    private const int MaxFragmentRuns = 512;
    private readonly IScriptHost _host;
    private readonly QuestRuntime _quests;
    private readonly QuestStateMachine _questStages;
    private readonly List<FragmentFailure> _fragmentFailures = new();
    private readonly List<RanFragment> _fragmentRuns = new();
    private readonly Dictionary<(string Quest, string Script), ScriptInstance> _fragmentScripts = new();
    private readonly Dictionary<(string Reference, string Script), ScriptInstance> _terminalScripts = new();
    private readonly Dictionary<(string Reference, string Script), string> _unboundTerminalProperties = new();
    private readonly Dictionary<(string Reference, string Script), ScriptInstance> _packageScripts = new();
    private readonly Dictionary<string, string> _infoQuests = new(FormKeyComparer.Instance);
    private readonly List<(string Quest, ScriptInstance Script)> _shutdownWaits = new();
    private int _shutdownGeneration;

    public SessionFragmentRunner(IScriptHost host, QuestRuntime quests, QuestStateMachine questStages)
    {
        _host = host;
        _quests = quests;
        _questStages = questStages;
    }

    public IReadOnlyList<FragmentFailure> FragmentFailures => _fragmentFailures;
    public IReadOnlyList<RanFragment> FragmentRuns => _fragmentRuns;
    public Action<FragmentFailure>? FragmentFailed { get; set; }
    public string? FragmentCallbackError { get; private set; }
    public int FragmentsRun { get; private set; }
    public int FragmentsRefused { get; private set; }

    private bool AwaitsShutdownFragment(string quest)
    {
        if (_host is not RadicleScriptHost radicle) return false;
        _shutdownWaits.RemoveAll(wait => wait.Script.Detached || !radicle.IsRunning(wait.Script));
        return _shutdownWaits.Any(wait => wait.Quest == quest);
    }

    public void RecordCallbackError(Exception error) =>
        FragmentCallbackError = $"{error.GetType().Name}: {error.Message}";

    public List<string> DiscardFragmentScripts(string quest)
    {
        var failures = new List<string>();
        foreach (var key in _fragmentScripts.Keys.Where(key => key.Quest == quest).ToArray())
        {
            var instance = _fragmentScripts[key];
            _fragmentScripts.Remove(key);
            if (instance.Detached || _quests.InstancesFor(quest).Contains(instance)) continue;
            try { _host.Discard(instance); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                failures.Add($"{quest}: discard of {instance.ScriptName} failed: {error.Message}");
            }
        }
        return failures;
    }

    public int RunQueuedFragments(TimeSpan? budget, Func<string, QuestStartupInput?> startupFor)
    {
        if (_shutdownGeneration != _questStages.RestoreCount)
        {
            _shutdownGeneration = _questStages.RestoreCount;
            _shutdownWaits.Clear();
        }
        _questStages.AdvanceShutdowns(AwaitsShutdownFragment);
        var pending = _questStages.TakeQueuedFragments();
        if (pending.Count == 0) return 0;
        var runs = pending.Select(fragment => _questStages.EndedRuns(fragment.Quest)).ToArray();
        long startTimestamp = budget is not null ? Stopwatch.GetTimestamp() : 0;
        var ran = 0;
        for (var i = 0; i < pending.Count; i++)
        {
            if (i > 0 && budget is not null && Stopwatch.GetElapsedTime(startTimestamp) >= budget.Value)
            {
                _questStages.PrependQueuedFragments(pending.Where((fragment, at) => at >= i && _questStages.EndedRuns(fragment.Quest) == runs[at]).ToArray(), 0);
                break;
            }
            if (_questStages.EndedRuns(pending[i].Quest) != runs[i] && _questStages.StateOf(pending[i].Quest) != QuestState.Stopped) continue;
            if (RunAndRecord(pending[i], startupFor)) ran++;
        }
        FragmentsRun += ran;
        return ran;
    }

    public bool RunQuestFragments(string quest, Func<string, QuestStartupInput?> startupFor)
    {
        var seen = new HashSet<QueuedFragment>();
        var run = _questStages.EndedRuns(quest);
        var executed = 0;
        while (_questStages.EndedRuns(quest) == run)
        {
            var repeatable = _questStages.StageRules?.Invoke(quest)?.RepeatableStages == true;
            var taken = _questStages.TakeQueuedFragments(quest);
            var fresh = repeatable ? taken.ToArray() : taken.Where(seen.Add).ToArray();
            if (fresh.Length == 0) return true;
            for (var i = 0; i < fresh.Length; i++)
            {
                if (_questStages.EndedRuns(quest) != run) return true;
                if (executed >= MaxFragmentRuns)
                {
                    _questStages.PrependQueuedFragments(fresh, i);
                    return false;
                }
                executed++;
                if (RunAndRecord(fresh[i], startupFor)) FragmentsRun++;
            }
        }
        return true;
    }

    private bool RunAndRecord(QueuedFragment fragment, Func<string, QuestStartupInput?> startupFor)
    {
        string? failure;
        try { failure = RunFragment(fragment, startupFor); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { failure = $"{ex.GetType().Name}: {ex.Message}"; }
        if (failure is null)
        {
            if (_fragmentRuns.Count == MaxFragmentRuns) _fragmentRuns.RemoveAt(0);
            _fragmentRuns.Add(new RanFragment(fragment.Quest, fragment.Stage, fragment.Script, fragment.Function));
            return true;
        }
        FragmentsRefused++;
        var entry = new FragmentFailure(fragment.Quest, fragment.Stage, fragment.Script, fragment.Function, failure);
        if (_fragmentFailures.Count == MaxFragmentFailures) _fragmentFailures.RemoveAt(0);
        _fragmentFailures.Add(entry);
        try { FragmentFailed?.Invoke(entry); }
        catch (Exception error) when (error is not OutOfMemoryException) { RecordCallbackError(error); }
        return false;
    }

    public (bool Completed, string Detail) RunSceneFragment(string scene, string quest, SceneFragmentsDef fragments, string script, string function)
    {
        var key = (scene, script.ToLowerInvariant());
        var instance = TakeAttached(_fragmentScripts, key);
        var attached = false;
        try
        {
            if (instance is null)
            {
                if (!_host.HasScript(script)) return (false, $"the scene fragment script {script} is not available to the Papyrus host");
                if (_host.HasInvalidParentChain(script)) return (false, $"the scene fragment script {script} has an invalid parent chain");
                var owner = PapyrusOwnerId.ForForm(scene);
                var values = SessionReferenceBinder.BindSceneProperties(owner, quest, fragments, script);
                if (!TryAttachAndInit(script, owner, values, true, out instance, out var initError)) return (false, initError!);
                attached = true;
                _fragmentScripts[key] = instance;
            }
            var result = _host.RunEvent(instance, function);
            return result is { Completed: true } or { Reason: VmStopReason.Waiting }
                ? (true, "completed")
                : (false, $"the call did not complete: {Describe(result)}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _fragmentScripts.Remove(key);
            if (attached && instance is not null) DiscardQuietly(instance);
            return (false, $"the call threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    public string? OwningQuestOfInfo(string info) => _infoQuests.TryGetValue(info, out var quest) ? quest : null;

    public (bool Completed, string Detail) RunInfoFragment(string info, InfoVmadParse parse, InfoFragmentRow row, string? speaker, string? quest = null)
    {
        if (quest is not null) _infoQuests[info] = quest;
        var key = (info, row.Script.ToLowerInvariant());
        var instance = TakeAttached(_fragmentScripts, key);
        var attached = false;
        try
        {
            if (instance is null)
            {
                if (!_host.HasScript(row.Script)) return (false, $"the fragment script {row.Script} is not available to the Papyrus host");
                if (_host.HasInvalidParentChain(row.Script)) return (false, $"the fragment script {row.Script} has an invalid parent chain");
                var owner = PapyrusOwnerId.ForForm(info);
                if (SessionReferenceBinder.BindInfoProperties(owner, parse, row.Script, out var values) is { } bindError) return (false, bindError);
                if (!TryAttachAndInit(row.Script, owner, values, false, out instance, out var initError)) return (false, initError!);
                attached = true;
                _fragmentScripts[key] = instance;
            }
            var arguments = speaker is null ? Array.Empty<PapyrusValue>() : new[] { PapyrusValue.FromObject(new EngineObjectReference(speaker)) };
            var result = _host.RunEvent(instance, row.Function, arguments);
            if (result.Completed || result.Reason == VmStopReason.Waiting)
                return (true, $"{row.Script}.{row.Function} {(result.Completed ? "completed" : "waiting")}");
            _fragmentScripts.Remove(key);
            if (attached) DiscardQuietly(instance);
            return (false, $"{row.Script}.{row.Function} did not complete: {result.Reason} {result.Key} {result.Message}".TrimEnd());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _fragmentScripts.Remove(key);
            if (attached && instance is not null) DiscardQuietly(instance);
            return (false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    public (bool Completed, string Detail) RunTerminalFragment(string reference, string terminal, InfoVmadParse parse, string script, string function) =>
        RunBoundFragment(_terminalScripts, "TERM", reference, reference, parse, script, function);

    public (bool Completed, string Detail) RunTerminalMenuItem(string terminal, IReadOnlyList<ScriptAttachment> scripts, PapyrusValue[] arguments)
    {
        const string handler = "OnMenuItemRun";
        var failures = new List<string>();
        foreach (var attachment in scripts)
        {
            var key = (terminal.ToLowerInvariant(), attachment.Name.ToLowerInvariant());
            var instance = TakeAttached(_terminalScripts, key);
            try
            {
                if (instance is null)
                {
                    var owner = PapyrusOwnerId.ForForm(terminal);
                    var issues = new List<AttachIssue>();
                    if (SessionReferenceBinder.PrepareScript(_host, owner, attachment, issues) is not { } values)
                    {
                        failures.AddRange(issues.Select(issue => issue.Reason));
                        continue;
                    }
                    if (!TryAttachAndInit(attachment.Name, owner, values, true, out instance, out var initError))
                    {
                        failures.Add(initError!);
                        continue;
                    }
                    _terminalScripts[key] = instance;
                    if (issues.Count == 0) _unboundTerminalProperties.Remove(key);
                    else _unboundTerminalProperties[key] = $"{attachment.Name}: {string.Join(", ", issues.Select(issue => issue.Reason))}";
                }
                if (_unboundTerminalProperties.TryGetValue(key, out var unbound)) failures.Add(unbound);
                if (!instance.DefinesFunction(handler)) continue;
                var result = _host.RunEvent(instance, handler, arguments);
                if (result is not ({ Completed: true } or { Reason: VmStopReason.Waiting }))
                    failures.Add($"{attachment.Name}.{handler} did not complete: {Describe(result)}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures.Add($"{attachment.Name}: {ex.GetType().Name}: {ex.Message}");
            }
        }
        return failures.Count == 0 ? (true, "completed") : (false, string.Join("; ", failures));
    }

    public (bool Completed, string Detail) RunPackageFragment(string package, string actor, InfoVmadParse parse, string script, string function) =>
        RunBoundFragment(_packageScripts, "PACK", package, actor, parse, script, function);

    private (bool Completed, string Detail) RunBoundFragment(Dictionary<(string Reference, string Script), ScriptInstance> cache, string record,
        string ownerKey, string argument, InfoVmadParse parse, string script, string function)
    {
        if (parse.Failure is not null) return (false, parse.Failure);
        if (!string.Equals(parse.Script, script, StringComparison.OrdinalIgnoreCase)) return (false, $"fragment script does not match the bound {record} script");
        var key = (ownerKey.ToLowerInvariant(), script.ToLowerInvariant());
        var instance = TakeAttached(cache, key);
        try
        {
            if (instance is null)
            {
                if (!_host.HasScript(script) || _host.HasInvalidParentChain(script)) return (false, $"fragment script {script} is unavailable");
                var owner = PapyrusOwnerId.ForForm(ownerKey);
                if (SessionReferenceBinder.BindInfoProperties(owner, parse, script, out var values) is { } bindError) return (false, bindError);
                if (!TryAttachAndInit(script, owner, values, true, out instance, out var initError)) return (false, initError!);
                cache[key] = instance;
            }
            var arguments = new[] { PapyrusValue.FromObject(new EngineObjectReference(argument)) };
            var result = _host.RunEvent(instance, function, arguments);
            return result is { Completed: true } or { Reason: VmStopReason.Waiting }
                ? (true, "completed") : (false, $"the call did not complete: {Describe(result)}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            cache.Remove(key);
            if (instance is not null) DiscardQuietly(instance);
            return (false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private const string QuestNotStartedReason = "the quest never started";

    private string? RunFragment(QueuedFragment fragment, Func<string, QuestStartupInput?> startupFor)
    {
        if (!_quests.Started.Contains(fragment.Quest)) return QuestNotStartedReason;
        if (_questStages.StateOf(fragment.Quest) == QuestState.Stopped) return "the quest is stopped";
        var key = (fragment.Quest, fragment.Script.ToLowerInvariant());
        var instance = TakeAttached(_fragmentScripts, key);
        var attached = false;
        if (instance is null)
        {
            instance = _quests.InstancesFor(fragment.Quest).FirstOrDefault(entry =>
                string.Equals(entry.ScriptName, fragment.Script, StringComparison.OrdinalIgnoreCase));
            if (instance is null)
            {
                if (startupFor(fragment.Quest) is not { } input) return "the quest has no startup row after Quest.Start";
                var values = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase);
                if (!_host.HasScript(fragment.Script)) return "the fragment script is not available to the Papyrus host";
                if (_host.HasInvalidParentChain(fragment.Script)) return "the fragment script has an invalid parent chain";
                if (string.Equals(fragment.Script, input.Metadata?.FragmentScript, StringComparison.OrdinalIgnoreCase)
                    && QuestStartupBinding.PrepareFragmentScript(input, out values) is { } unbound)
                    return "the fragment script properties cannot be bound: " + unbound;
                try
                {
                    instance = _host.Attach(fragment.Script, values, PapyrusOwnerId.ForForm(fragment.Quest));
                    attached = true;
                    var init = _host.Initialize(instance);
                    if (init is not { Completed: true } and not { Reason: VmStopReason.Waiting })
                    {
                        _host.Discard(instance);
                        return "OnInit did not finish: " + Describe(init);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (attached && instance is not null) DiscardQuietly(instance);
                    return $"attach or init threw {ex.GetType().Name}: {ex.Message}";
                }
            }
            _fragmentScripts[key] = instance;
        }
        try
        {
            var result = _host.RunEvent(instance, fragment.Function);
            if (result.Reason is VmStopReason.Waiting or VmStopReason.BudgetExhausted && _questStages.StateOf(fragment.Quest) == QuestState.Stopping)
                _shutdownWaits.Add((fragment.Quest, instance));
            return result is { Completed: true } or { Reason: VmStopReason.Waiting } ? null : "the call did not complete: " + Describe(result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _fragmentScripts.Remove(key);
            if (attached || !_quests.InstancesFor(fragment.Quest).Contains(instance)) DiscardQuietly(instance);
            return $"the call threw {ex.GetType().Name}: {ex.Message}";
        }
    }

    private static ScriptInstance? TakeAttached(Dictionary<(string, string), ScriptInstance> cache, (string, string) key)
    {
        if (!cache.TryGetValue(key, out var instance)) return null;
        if (!instance.Detached) return instance;
        cache.Remove(key);
        return null;
    }

    private bool TryAttachAndInit(string script, PapyrusOwnerId owner, Dictionary<string, PapyrusValue> values,
        bool includeDetail, [NotNullWhen(true)] out ScriptInstance? instance, out string? error)
    {
        var created = _host.Attach(script, values, owner);
        try
        {
            var init = _host.Initialize(created);
            if (init is { Completed: true } or { Reason: VmStopReason.Waiting })
            {
                instance = created;
                error = null;
                return true;
            }
            DiscardQuietly(created);
            instance = null;
            error = includeDetail ? $"{script} did not finish OnInit: {Describe(init)}" : $"{script} did not finish OnInit";
            return false;
        }
        catch
        {
            DiscardQuietly(created);
            instance = null;
            throw;
        }
    }

    private void DiscardQuietly(ScriptInstance instance)
    {
        try { _host.Discard(instance); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.TraceWarning($"SessionFragmentRunner discard of {instance.ScriptName} failed: {error.Message}");
        }
    }

    private static string Describe(VmResult result) => $"{result.Reason} {result.Key} {result.Message}".TrimEnd();
}
