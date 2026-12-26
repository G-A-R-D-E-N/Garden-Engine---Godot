using OpenCommonwealth.Services.Papyrus.Records;
namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;

internal static class CacheFixture
{
    internal const string DataFolder = "project-authored";

    internal static ScriptSourceCandidate Candidate(string name, byte[] pex) =>
        new(name, ScriptSourceKind.Loose, DataFolder, 0, pex.Length, () => pex);

    internal static ScriptSourceCandidate[] Candidates(params ScriptSpec[] scripts) =>
        ConformanceScripts.Compile(scripts.Select(script => (script.Name, script.Source)))
            .Select(compiled => Candidate(compiled.Key, compiled.Value)).ToArray();

    internal static ScriptCacheBuildResult Build(IScriptCacheStore store, IEnumerable<ScriptSourceCandidate> candidates,
        IReadOnlyList<QuestStartupInput>? questStartup = null) =>
        ScriptCacheBuilder.Build(candidates, DataFolder, store, questStartup: questStartup);

    internal static ScriptCacheBuildResult Build(IScriptCacheStore store, params ScriptSpec[] scripts) =>
        Build(store, Candidates(scripts));
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using InteropCompiler = Radicle.Interop.PapyrusCompiler;

internal static class ConformanceScripts
{
    internal const string Static =
        "Scriptname Probe\n" +
        "Function Sink(Int number, Float fraction, Bool flag, String label) global native\n" +
        "Function Run()\n" +
        "  Sink(7, 2.5, True, \"hi\")\n" +
        "EndFunction\n";

    internal const string Instance =
        "Scriptname Probe\n" +
        "Function Poke() native\n" +
        "Function Run()\n" +
        "  Poke()\n" +
        "EndFunction\n";

    internal const string Boot =
        "Scriptname Boot\n" +
        "Function OnInit()\n" +
        "EndFunction\n" +
        "Function Run()\n" +
        "EndFunction\n";

    internal const string Fragile =
        "Scriptname Fragile\n" +
        "Function Boom() global native\n" +
        "Function OnInit()\n" +
        "  Boom()\n" +
        "EndFunction\n" +
        "Function Run()\n" +
        "EndFunction\n";

    internal const string Latent =
        "Scriptname Probe\n" +
        "Int Function Park() global native\n" +
        "Function Sink(Int number) global native\n" +
        "Function Run()\n" +
        "  Int got = Park()\n" +
        "  Sink(got)\n" +
        "EndFunction\n";

    internal const string Spin =
        "Scriptname Spin\n" +
        "Function Run()\n" +
        "  Int n = 0\n" +
        "  While n == 0\n" +
        "    n = 0\n" +
        "  EndWhile\n" +
        "EndFunction\n";

    internal const string Quick =
        "Scriptname Quick\n" +
        "Function Run()\n" +
        "EndFunction\n";

    internal const string Property =
        "Scriptname Probe\n" +
        "Int Property Count Auto\n" +
        "Function Sink(Int number) global native\n" +
        "Function Read(Probe target)\n" +
        "  Sink(target.Count)\n" +
        "EndFunction\n";

    internal const string Override =
        "Scriptname Probe\n" +
        "Function Sink(Int number) global native\n" +
        "Function Ping()\n" +
        "  Sink(1)\n" +
        "EndFunction\n";

    internal const string Empty =
        "Scriptname Probe\n" +
        "Function Run()\n" +
        "EndFunction\n";

    internal static IReadOnlyDictionary<string, byte[]> Compile(IEnumerable<(string Name, string Source)> scripts)
    {
        var batch = scripts.ToArray();
        var root = Directory.CreateTempSubdirectory("opencw-papyrus-").FullName;
        try
        {
            foreach (var (name, source) in batch)
            {
                File.WriteAllBytes(Path.Combine(root, name + ".psc"), Encoding.UTF8.GetBytes(source));
            }
            var pex = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var (name, source) in batch)
            {
                var compile = InteropCompiler.CompileSource(Encoding.UTF8.GetBytes(source), name + ".psc", imports: root);
                using var compiled = compile.Pex
                    ?? throw new InvalidOperationException($"{name}.psc did not compile: " +
                        string.Join("; ", compile.Diagnostics.Select(d => $"{d.Severity} {d.Code} {d.Line}:{d.Column} {d.Message}")));
                pex[name] = compiled.ToBytes();
            }
            return pex;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public abstract class HostFixture : IDisposable
{
    protected readonly List<IScriptHost> Hosts = new();

    protected IScriptHost Track(IScriptHost host)
    {
        Hosts.Add(host);
        return host;
    }

    public virtual void Dispose()
    {
        foreach (var host in Hosts)
        {
            TestHosts.Dispose(host);
        }
        Hosts.Clear();
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class RadicleHostConformance : ScriptHostConformance
{
    private const string TwoEvents =
        "Scriptname Probe\n" +
        "Int Function Park() global native\n" +
        "Function Sink(Int number) global native\n" +
        "Function Run()\n" +
        "  Int got = Park()\n" +
        "  Sink(got)\n" +
        "EndFunction\n" +
        "Function Other()\n" +
        "  Sink(2)\n" +
        "EndFunction\n";

    private const string SelfCount =
        "Scriptname Probe\n" +
        "Int Property Count Auto\n" +
        "Function Sink(Int number) global native\n" +
        "Function Read()\n" +
        "  Sink(Count)\n" +
        "EndFunction\n";

    private const string WriteOther =
        "Scriptname Probe\n" +
        "Int Property Count Auto\n" +
        "Function Sink(Int number) global native\n" +
        "Function Write(Probe target)\n" +
        "  target.Count = 9\n" +
        "EndFunction\n" +
        "Function Read(Probe target)\n" +
        "  Sink(target.Count)\n" +
        "EndFunction\n";

    protected override IScriptHost Create(IReadOnlyDictionary<string, byte[]> pex, EvidenceGate gate) =>
        new RadicleScriptHost(gate, pex.Values);

    [Fact]
    public void RunEventRunsOnlyItsOwnCall()
    {
        var host = Open(("Probe", TwoEvents));
        var received = new List<PapyrusValue>();
        host.RegisterNative(new NativeId("Probe", "Park"), _ => throw new NativeWait(7));
        host.RegisterNative(new NativeId("Probe", "Sink"), arguments =>
        {
            received.AddRange(arguments);
            return PapyrusValue.None;
        });
        var instance = Ready(host, "Probe");

        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);
        Assert.True(host.CompleteLatent(7, PapyrusValue.FromInt(3)));

        var other = host.RunEvent(instance, "Other");
        Assert.True(other.Completed, Describe(other));
        Assert.Equal(2L, Assert.Single(received).Integer);

        for (var step = 0; step < 10 && received.Count < 2; ++step)
        {
            host.RunStep(512);
        }
        Assert.Equal(2, received.Count);
        Assert.Equal(3L, received[1].Integer);
    }

    [Fact]
    public void SameScriptReadsAttachedAutoProperty()
    {
        var host = Open(("Probe", SelfCount));
        var received = new List<PapyrusValue>();
        host.RegisterNative(new NativeId("Probe", "Sink"), arguments =>
        {
            received.AddRange(arguments);
            return PapyrusValue.None;
        });
        var properties = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase)
        {
            ["Count"] = PapyrusValue.FromInt(5),
        };
        var instance = Ready(host, "Probe", properties);

        var result = host.RunEvent(instance, "Read");

        Assert.True(result.Completed, Describe(result));
        Assert.Equal(5L, Assert.Single(received).Integer);
    }

    [Fact]
    public void ScriptWritesAnotherInstanceProperty()
    {
        var host = Open(("Probe", WriteOther));
        var received = new List<PapyrusValue>();
        host.RegisterNative(new NativeId("Probe", "Sink"), arguments =>
        {
            received.AddRange(arguments);
            return PapyrusValue.None;
        });
        var writer = Ready(host, "Probe");
        var target = Ready(host, "Probe");

        var wrote = host.RunEvent(writer, "Write", PapyrusValue.FromObject(target));
        Assert.True(wrote.Completed, Describe(wrote));

        var read = host.RunEvent(target, "Read", PapyrusValue.FromObject(target));
        Assert.True(read.Completed, Describe(read));
        Assert.Equal(9L, Assert.Single(received).Integer);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public abstract class ScriptHostConformance : IDisposable
{
    private readonly List<IScriptHost> _hosts = new();

    protected abstract IScriptHost Create(IReadOnlyDictionary<string, byte[]> pex, EvidenceGate gate);

    public void Dispose()
    {
        foreach (var host in _hosts)
        {
            (host as IDisposable)?.Dispose();
        }
    }

    protected static EvidenceGate Gate() => TestHosts.DefaultGate();

    protected IScriptHost Open(params (string Name, string Source)[] scripts)
    {
        var host = Create(ConformanceScripts.Compile(scripts), Gate());
        _hosts.Add(host);
        return host;
    }

    protected string Describe(VmResult result) =>
        $"{GetType().Name}: {result.Reason} key={result.Key} message={result.Message}";

    protected ScriptInstance Ready(IScriptHost host, string script,
        IReadOnlyDictionary<string, PapyrusValue>? properties = null)
    {
        var instance = host.Attach(script, properties);
        var initialized = host.Initialize(instance);
        Assert.True(initialized.Completed, $"OnInit of {script}: {Describe(initialized)}");
        return instance;
    }

    [Fact]
    public void StaticNativeRoundTrip()
    {
        var host = Open(("Probe", ConformanceScripts.Static));
        var received = new List<PapyrusValue>();
        host.RegisterNative(new NativeId("Probe", "Sink"), arguments =>
        {
            received.AddRange(arguments);
            return PapyrusValue.None;
        });

        var result = host.RunEvent(Ready(host, "Probe"), "Run");

        Assert.True(result.Completed, Describe(result));
        Assert.Equal(4, received.Count);
        Assert.Equal(7L, received[0].Integer);
        Assert.Equal(2.5, received[1].Real);
        Assert.True(received[2].Flag);
        Assert.Equal("hi", received[3].Text);
    }

    [Fact]
    public void ScriptInstanceNativeSelf()
    {
        var host = Open(("Probe", ConformanceScripts.Instance));
        ScriptInstance? seen = null;
        host.RegisterNative(new NativeId("Probe", "Poke"), (target, _) =>
        {
            seen = target.Reference as ScriptInstance;
            return PapyrusValue.None;
        }, NativeTargetKind.ScriptInstance);
        var instance = Ready(host, "Probe");

        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, Describe(run));

        Assert.Same(instance, seen);
        Assert.Equal("Probe", seen!.ScriptName);
    }

    [Fact]
    public void OnInitBarrier()
    {
        var host = Open(("Boot", ConformanceScripts.Boot), ("Fragile", ConformanceScripts.Fragile));
        host.RegisterNative(new NativeId("Fragile", "Boom"), _ => throw new InvalidOperationException("boom"));

        var boot = host.Attach("Boot");
        Assert.False(host.RunEvent(boot, "Run").Completed);
        Assert.Equal(ScriptLifecycle.NotInitialized, boot.Lifecycle);
        var bootInit = host.Initialize(boot);
        Assert.True(bootInit.Completed, Describe(bootInit));
        Assert.Equal(ScriptLifecycle.Ready, boot.Lifecycle);
        var bootAgain = host.Initialize(boot);
        Assert.True(bootAgain.Completed, Describe(bootAgain));
        var bootRun = host.RunEvent(boot, "Run");
        Assert.True(bootRun.Completed, Describe(bootRun));

        var fragile = host.Attach("Fragile");
        Assert.False(host.Initialize(fragile).Completed);
        Assert.Equal(ScriptLifecycle.Failed, fragile.Lifecycle);
        Assert.False(host.RunEvent(fragile, "Run").Completed);
    }

    [Fact]
    public void LatentWait()
    {
        var host = Open(("Probe", ConformanceScripts.Latent));
        var received = new List<PapyrusValue>();
        host.RegisterNative(new NativeId("Probe", "Park"), _ => throw new NativeWait(7));
        host.RegisterNative(new NativeId("Probe", "Sink"), arguments =>
        {
            received.AddRange(arguments);
            return PapyrusValue.None;
        });
        var instance = Ready(host, "Probe");

        var parked = host.RunEvent(instance, "Run");

        Assert.Equal(VmStopReason.Waiting, parked.Reason);
        Assert.Equal(1, host.WaitingCount);
        Assert.True(host.CompleteLatent(7, PapyrusValue.FromInt(3)));
        for (var step = 0; step < 10 && host.WaitingCount > 0; ++step)
        {
            host.RunStep(512);
        }
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(3L, Assert.Single(received).Integer);
        Assert.False(host.CompleteLatent(7, PapyrusValue.FromInt(4)));
    }

    [Fact]
    public void BudgetBounded()
    {
        var host = Open(("Spin", ConformanceScripts.Spin), ("Quick", ConformanceScripts.Quick));
        var spin = Ready(host, "Spin");
        var quick = Ready(host, "Quick");

        Assert.Equal(VmStopReason.BudgetExhausted, host.RunEvent(spin, "Run").Reason);
        var quickRun = host.RunEvent(quick, "Run");
        Assert.True(quickRun.Completed, Describe(quickRun));
    }

    [Fact]
    public void Overrides()
    {
        var host = Open(("Probe", ConformanceScripts.Override));
        var received = new List<PapyrusValue>();
        host.RegisterNative(new NativeId("Probe", "Sink"), arguments =>
        {
            received.AddRange(arguments);
            return PapyrusValue.None;
        });
        var handle = true;
        var registry = new ScriptOverrideRegistry(host.Gate);
        registry.Register("Probe", "Ping", 0, _ => handle
            ? OverrideResult.Handled(PapyrusValue.FromInt(7))
            : OverrideResult.Declined());
        host.Overrides = registry;
        var instance = Ready(host, "Probe");

        var handled = host.RunEvent(instance, "Ping");
        Assert.True(handled.Completed, Describe(handled));
        Assert.Equal(7L, handled.Value.Integer);
        Assert.Empty(received);

        handle = false;
        var pinged = host.RunEvent(instance, "Ping");
        Assert.True(pinged.Completed, Describe(pinged));
        Assert.Equal(1L, Assert.Single(received).Integer);
    }

    [Fact]
    public void HostShape()
    {
        var host = Open(("Probe", ConformanceScripts.Empty));

        Assert.True(host.HasScript("Probe"));
        Assert.False(host.HasScript("Nope"));
        Assert.False(host.HasInvalidParentChain("Probe"));

        var first = host.Attach("Probe");
        var second = host.Attach("Probe");
        var third = host.Attach("Probe");
        Assert.Equal(new[] { first, second, third }, host.Instances);
    }

    [Fact]
    public void AttachWithProperties()
    {
        var received = new List<PapyrusValue>();
        var properties = new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase)
        {
            ["Count"] = PapyrusValue.FromInt(5),
        };
        IScriptHost host;
        ScriptInstance instance;
        try
        {
            host = Open(("Probe", ConformanceScripts.Property));
            host.RegisterNative(new NativeId("Probe", "Sink"), arguments =>
            {
                received.AddRange(arguments);
                return PapyrusValue.None;
            });
            instance = Ready(host, "Probe", properties);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"{GetType().Name}: {ex}", ex);
        }

        var result = host.RunEvent(instance, "Read", PapyrusValue.FromObject(instance));

        Assert.True(result.Completed, Describe(result));
        Assert.Equal(5L, Assert.Single(received).Integer);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Host;

public enum HostKind
{
    Radicle,
}

public sealed record ScriptSpec(string Name, string Source);

public static class TestHosts
{
    internal static readonly (string Key, string Status)[] PolicyRows =
    {
        (EvidenceKeys.Frames, "ENGINE_POLICY"),
        (EvidenceKeys.Return, "ENGINE_POLICY"),
        (EvidenceKeys.Parameters, "ENGINE_POLICY"),
        (EvidenceKeys.Assignment, "ENGINE_POLICY"),
        (EvidenceKeys.Arithmetic, "ENGINE_POLICY"),
        (EvidenceKeys.Types, "ENGINE_POLICY"),
        (EvidenceKeys.Dispatch, "ENGINE_POLICY"),
        (EvidenceKeys.Arrays, "ENGINE_POLICY"),
        (EvidenceKeys.Structs, "ENGINE_POLICY"),
        (EvidenceKeys.States, "ENGINE_POLICY"),
        (EvidenceKeys.Variables, "ENGINE_POLICY"),
        (EvidenceKeys.Waits, "APPROXIMATED"),
        (EvidenceKeys.NativeTarget, "ENGINE_POLICY"),
        (EvidenceKeys.OnInitBarrier, "ENGINE_POLICY"),
        (EvidenceKeys.EventDuringOnInit, "APPROXIMATED"),
        (EvidenceKeys.SchedulerBudget, "ENGINE_POLICY"),
        (EvidenceKeys.Host, "ENGINE_POLICY"),
        (EvidenceKeys.FailClosed, "ENGINE_POLICY"),
        (NativeWait.Key, "APPROXIMATED"),
        (ScriptOverrideRegistry.Key, "ENGINE_POLICY"),
    };

    public static IEnumerable<object[]> HostKinds
    {
        get
        {
            yield return new object[] { HostKind.Radicle };
        }
    }

    public static EvidenceGate DefaultGate() => Build(PolicyRows.ToDictionary(row => row.Key, row => row.Status, StringComparer.Ordinal));

    public static EvidenceGate Gate(params (string Key, string Status)[] extra)
    {
        var rows = PolicyRows.ToDictionary(row => row.Key, row => row.Status, StringComparer.Ordinal);
        foreach (var (key, status) in extra)
        {
            rows[key] = status;
        }
        return Build(rows);
    }

    public static EvidenceGate GateDenying(string denied, params string[] extraEnginePolicyKeys)
    {
        var rows = PolicyRows.ToDictionary(row => row.Key, row => row.Status, StringComparer.Ordinal);
        foreach (var key in extraEnginePolicyKeys)
        {
            rows.TryAdd(key, "ENGINE_POLICY");
        }
        rows[denied] = "UNPROVEN";
        return Build(rows);
    }

    private static EvidenceGate Build(IReadOnlyDictionary<string, string> rows)
    {
        var entries = rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Value}\"}}");
        return new EvidenceGate(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", entries)}]}}"));
    }

    public static ScriptSpec Events(string name, params string[] eventNames) =>
        new(name, $"Scriptname {name}\n" + string.Concat(eventNames.Select(entry => HandlerBody(EventSignature(entry)))));

    public static ScriptSpec Stub(string name, string? extends = null, params string[] members) =>
        new(name, $"Scriptname {name}{(extends is null ? string.Empty : " extends " + extends)}\n" +
            string.Concat(members.Select(member => member + "\n")));

    public static string FailingOnInitSource(string name) =>
        $"Scriptname {name}\n" +
        "Function Boom() global native\n" +
        "Function OnInit()\n" +
        "  Boom()\n" +
        "EndFunction\n";

    public static NativeId BoomNative(string script) => new(script, "Boom");

    public static void RegisterBoom(IScriptHost host, string script) =>
        host.RegisterNative(BoomNative(script), _ => throw new InvalidOperationException("boom"));

    private static string EventSignature(string entry) => entry.Contains('(') ? entry : entry + "()";

    private static string HandlerBody(string signature) =>
        signature[..signature.IndexOf('(')].Contains('.')
            ? $"Event {signature}\nEndEvent\n"
            : $"Function {signature}\nEndFunction\n";

    public static IScriptHost Create(HostKind kind, EvidenceGate gate, params ScriptSpec[] scripts)
    {
        var pex = ConformanceScripts.Compile(scripts.Select(script => (script.Name, script.Source)));
        return kind switch
        {
            HostKind.Radicle => Radicle(pex, gate),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    public static void Dispose(IScriptHost host)
    {
        if (host is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    public static int NativeTargetRefusals(IScriptHost host) => host switch
    {
        RadicleScriptHost radicle => radicle.NativeTargetRefusals,
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
    };

    public static int RefusedEvents(IScriptHost host) => host switch
    {
        RadicleScriptHost radicle => radicle.RefusedEvents,
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
    };

    public static (int Ready, int Parked, int WaitingEvents, int RefusedCompletions) Counters(IScriptHost host) => host switch
    {
        RadicleScriptHost radicle => (radicle.Stats.Ready, radicle.Stats.Parked, radicle.Stats.WaitingEvents,
            radicle.RefusedCompletions),
        _ => throw new ArgumentOutOfRangeException(nameof(host), host, null),
    };

    public static string Describe(IScriptHost host, VmResult? result)
    {
        var parts = new List<string>
        {
            result is null
                ? "result=none"
                : $"reason={result.Reason} key={result.Key ?? "-"} message={result.Message ?? "-"} instructions={result.Instructions}",
            $"host={host.GetType().Name} instances={host.Instances.Count}",
        };
        switch (host)
        {
            case RadicleScriptHost radicle:
                parts.Add($"refusedEvents={radicle.RefusedEvents} nativeTargetRefusals={radicle.NativeTargetRefusals}");
                parts.Add($"lastNativeFailure={radicle.LastNativeFailure ?? "-"}");
                parts.Add($"lastRegistrationFailure={radicle.LastRegistrationFailure ?? "-"}");
                parts.Add($"lastFailure={radicle.LastFailureSummary ?? "-"}");
                break;
        }
        return string.Join("; ", parts);
    }

    private static IScriptHost Radicle(IReadOnlyDictionary<string, byte[]> pex, EvidenceGate gate)
    {
        return new RadicleScriptHost(gate, pex.Values);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
internal static class TestRepository
{
    internal static string? FindRoot()
    {
        var configured = Environment.GetEnvironmentVariable("OPENCW_REPO_ROOT");
        if (!string.IsNullOrEmpty(configured) && Directory.Exists(configured))
        {
            return configured;
        }
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "opencw", "project.godot"))
                && Path.Exists(Path.Combine(directory.FullName, ".git")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        return null;
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed class TestActorStateHost : IActorStateHost
{
    public Func<string, bool>? Reevaluator { get; init; }
    public ActorValueBaseReader? BaseReader { get; init; }
    public Func<string, IReadOnlyList<EngineObjectReference>>? TargetReader { get; init; }
    public Action<string>? Logger { get; init; }

    public bool ReevaluatePackage(string actorKey) => Reevaluator?.Invoke(actorKey) ?? false;
    public double? ReadActorValueBase(string reference, string value, out string source)
    {
        if (BaseReader != null) return BaseReader(reference, value, out source);
        source = "";
        return null;
    }
    public IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey) =>
        TargetReader?.Invoke(actorKey) ?? Array.Empty<EngineObjectReference>();
    public void Log(string message) => Logger?.Invoke(message);
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using OpenCommonwealth.Services.Papyrus.Natives;

public sealed class StartupHostCallbacks : IStartupNativeHost
{
    public Action<string> Log { get; init; } = _ => { };
    void IStartupNativeHost.Log(string message) => Log(message);
    public Func<int>? Difficulty { get; init; }
    public Func<string, bool>? IsPluginInstalled { get; init; }
    public Action<bool>? SetPlayerAiDriven { get; init; }
    public Action? RequestAutoSave { get; init; }
    public Action? RequestSave { get; init; }
    public Func<bool>? IsInMenuMode { get; init; }
    public Func<double?>? RealHoursPlayed { get; init; }
    public Action<int>? StopSoundInstance { get; init; }
    public Action<string, bool>? SetCamSwitch { get; init; }
    public Action<string, bool>? SetMusicType { get; init; }
    public Action<string?, bool, double>? ChangeImageSpace { get; init; }
    public Action<string, string?, double>? PopImageSpace { get; init; }
    public Action<string>? PreloadTargetArea { get; init; }
    public Action<string, bool>? SetRadioOn { get; init; }
    public Func<string, bool>? IsRadioOn { get; init; }
    public Func<string, string, string, string, bool>? HasDirectLos { get; init; }
    public Func<string, bool>? IsTalking { get; init; }
    public Action<string, string>? MergeNamingRules { get; init; }

    bool IStartupNativeHost.HasDifficulty => Difficulty is not null;
    int IStartupNativeHost.Difficulty() => Difficulty!();
    bool IStartupNativeHost.HasIsPluginInstalled => IsPluginInstalled is not null;
    bool IStartupNativeHost.IsPluginInstalled(string arg0) => IsPluginInstalled!(arg0);
    bool IStartupNativeHost.HasSetPlayerAiDriven => SetPlayerAiDriven is not null;
    void IStartupNativeHost.SetPlayerAiDriven(bool arg0) => SetPlayerAiDriven!(arg0);
    bool IStartupNativeHost.HasRequestAutoSave => RequestAutoSave is not null;
    void IStartupNativeHost.RequestAutoSave() => RequestAutoSave!();
    bool IStartupNativeHost.HasRequestSave => RequestSave is not null;
    void IStartupNativeHost.RequestSave() => RequestSave!();
    bool IStartupNativeHost.HasIsInMenuMode => IsInMenuMode is not null;
    bool IStartupNativeHost.IsInMenuMode() => IsInMenuMode!();
    bool IStartupNativeHost.HasRealHoursPlayed => RealHoursPlayed is not null;
    double? IStartupNativeHost.RealHoursPlayed() => RealHoursPlayed!();
    bool IStartupNativeHost.HasStopSoundInstance => StopSoundInstance is not null;
    void IStartupNativeHost.StopSoundInstance(int arg0) => StopSoundInstance!(arg0);
    bool IStartupNativeHost.HasSetCamSwitch => SetCamSwitch is not null;
    void IStartupNativeHost.SetCamSwitch(string arg0, bool arg1) => SetCamSwitch!(arg0, arg1);
    bool IStartupNativeHost.HasSetMusicType => SetMusicType is not null;
    void IStartupNativeHost.SetMusicType(string arg0, bool arg1) => SetMusicType!(arg0, arg1);
    bool IStartupNativeHost.HasChangeImageSpace => ChangeImageSpace is not null;
    void IStartupNativeHost.ChangeImageSpace(string? arg0, bool arg1, double arg2) => ChangeImageSpace!(arg0, arg1, arg2);
    bool IStartupNativeHost.HasPopImageSpace => PopImageSpace is not null;
    void IStartupNativeHost.PopImageSpace(string arg0, string? arg1, double arg2) => PopImageSpace!(arg0, arg1, arg2);
    bool IStartupNativeHost.HasPreloadTargetArea => PreloadTargetArea is not null;
    void IStartupNativeHost.PreloadTargetArea(string arg0) => PreloadTargetArea!(arg0);
    bool IStartupNativeHost.HasSetRadioOn => SetRadioOn is not null;
    void IStartupNativeHost.SetRadioOn(string arg0, bool arg1) => SetRadioOn!(arg0, arg1);
    bool IStartupNativeHost.HasIsRadioOn => IsRadioOn is not null;
    bool IStartupNativeHost.IsRadioOn(string arg0) => IsRadioOn!(arg0);
    bool IStartupNativeHost.HasHasDirectLos => HasDirectLos is not null;
    bool IStartupNativeHost.HasDirectLos(string arg0, string arg1, string arg2, string arg3) => HasDirectLos!(arg0, arg1, arg2, arg3);
    bool IStartupNativeHost.HasIsTalking => IsTalking is not null;
    bool IStartupNativeHost.IsTalking(string arg0) => IsTalking!(arg0);
    bool IStartupNativeHost.HasMergeNamingRules => MergeNamingRules is not null;
    void IStartupNativeHost.MergeNamingRules(string arg0, string arg1) => MergeNamingRules!(arg0, arg1);
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class RecordingUiService : IUiService
{
    private readonly List<string> _notifications = new();
    private readonly List<string> _messages = new();
    private readonly List<string> _terminal = new();
    private readonly List<string> _shown = new();
    private readonly List<HelpMessage> _help = new();
    private readonly List<string> _hiddenHelp = new();
    private readonly List<Action<int>> _answers = new();
    private readonly List<CancellationToken> _cancellations = new();
    private readonly List<string> _menus = new();
    private readonly Dictionary<(string Menu, string Path), PapyrusValue> _values = new();
    private readonly List<(string Menu, string Path, PapyrusValue Value)> _sets = new();
    private readonly List<(string Menu, string Path, int Count)> _invocations = new();

    public IReadOnlyList<string> Notifications => _notifications;

    public IReadOnlyList<string> Messages => _messages;

    public IReadOnlyList<string> TerminalLines => _terminal;

    public IReadOnlyList<string> Shown => _shown;

    public List<IReadOnlyList<string>> ShownButtons { get; } = new();

    public IReadOnlyList<HelpMessage> Help => _help;

    public IReadOnlyList<string> HiddenHelp => _hiddenHelp;

    public IReadOnlyList<Action<int>> Answers => _answers;

    public IReadOnlyList<CancellationToken> Cancellations => _cancellations;

    public IReadOnlyList<string> Menus => _menus;

    public IReadOnlyList<(string Menu, string Path, PapyrusValue Value)> Sets => _sets;

    public IReadOnlyList<(string Menu, string Path, int Count)> Invocations => _invocations;

    public int? AnswerAtOnce { get; set; }

    public Exception? ShowFailure { get; set; }

    public void Notify(string text) => _notifications.Add(text);

    public void MessageBox(string text) => _messages.Add(text);

    public void ShowMessage(string text, IReadOnlyList<string> buttons, Action<int> answer, CancellationToken cancelled)
    {
        ShownButtons.Add(buttons);
        ShowMessage(text, answer, cancelled);
    }

    public void ShowMessage(string text, Action<int> answer, CancellationToken cancelled)
    {
        if (ShowFailure is { } failure) throw failure;
        _shown.Add(text);
        _answers.Add(answer);
        _cancellations.Add(cancelled);
        if (AnswerAtOnce is { } choice) answer(choice);
    }

    public void Terminal(string text) => _terminal.Add(text);

    public void ShowHelp(HelpMessage help) => _help.Add(help);

    public void HideHelp(string message) => _hiddenHelp.Add(message);

    public int HelpClears { get; private set; }

    public void ClearHelp() => HelpClears++;

    public bool OpenMenu(string menu)
    {
        _menus.Add(menu);
        return true;
    }

    public bool IsMenuOpen(string menu) => _menus.Contains(menu);

    public PapyrusValue Get(string menu, string path) =>
        _values.TryGetValue((menu, path), out var value) ? value : PapyrusValue.None;

    public void Set(string menu, string path, PapyrusValue value)
    {
        _sets.Add((menu, path, value));
        _values[(menu, path)] = value;
    }

    public PapyrusValue Invoke(string menu, string path, IReadOnlyList<PapyrusValue> arguments)
    {
        _invocations.Add((menu, path, arguments.Count));
        return PapyrusValue.FromInt(arguments.Count);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using AssetResolver = Radicle.Interop.AssetResolver;
using FormKey = Radicle.Interop.FormKey;
using FurnitureClipDirs = OpenCommonwealth.Services.FurnitureClipDirs;
using FurnitureClips = OpenCommonwealth.Services.FurnitureClips;
using FurnitureMarkerSides = Radicle.Interop.FurnitureMarkerSides;
using RaceSubgraphRow = Radicle.Interop.RaceSubgraphRow;
using Record = Radicle.Interop.Record;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using OpenCommonwealth.Tests;
using Xunit;
using OpenCommonwealth.Services.Papyrus.Session;

public sealed class RealDataFactAttribute : FactAttribute
{
    public RealDataFactAttribute()
    {
        if (Fo4Data.Master is null)
        {
            Skip = "FO4_DATA_DIR does not contain Fallout4.esm";
        }
    }
}

public sealed class RealGameExeFactAttribute : FactAttribute
{
    public static string? Exe => Fo4Data.Master is null
        ? null
        : Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Fo4Data.Folder!)))!, "Fallout4.exe");

    public RealGameExeFactAttribute()
    {
        if (!File.Exists(Exe))
        {
            Skip = "FO4_DATA_DIR does not contain Fallout4.esm with Fallout4.exe in the folder above it";
        }
    }
}

[Trait("Category", "RealData")]
public sealed class RegistryCorpusRealTests
{
    private static readonly Regex Figure = new(@"(?<![A-Za-z0-9_])(?:\d{1,3}(?:,\d{3})+|\d+)(?![A-Za-z0-9_])");

    private static readonly Lazy<IReadOnlyDictionary<string, int?[]>> Measured = new(Measure);

    internal static string? DataDirectory => Fo4Data.Folder;

    [RealDataFact]
    public void EveryQuestRowCitesTheQuestCountOfTheMaster()
    {
        AssertFigure("quest.vmad.scripts_and_properties", 0);
        AssertFigure("quest.vmad.fragment_names", 0);
        AssertFigure("quest.vmad.alias_scripts", 0);
    }

    [RealDataFact]
    public void TheStageFragmentCountMatchesTheRegistry() => AssertFigure("quest.vmad.fragment_names", 1);

    [RealDataFact]
    public void TheAliasScriptCountMatchesTheRegistry() => AssertFigure("quest.vmad.alias_scripts", 1);

    [RealDataFact]
    public void TheOfficialArchivesHoldTheCitedPexEntries() => AssertFigure("cache.archive_extraction", 0);

    private static void AssertFigure(string key, int position)
    {
        var measured = Measured.Value;
        var figures = RegistryFigures(key);
        Assert.True(figures.Length > position, $"{key}: source_detail holds {figures.Length} figures");
        Assert.Equal(figures[position], measured[key][position]);
    }

    private static int[] RegistryFigures(string key)
    {
        using var resource = typeof(GameSession).Assembly.GetManifestResourceStream("OpenCw.Papyrus.EvidenceRegistry")
            ?? throw new InvalidOperationException("the evidence registry is not embedded");
        using var registry = JsonDocument.Parse(resource);
        foreach (var row in registry.RootElement.GetProperty("rows").EnumerateArray())
        {
            if (row.GetProperty("key").GetString() != key) continue;
            return Figure.Matches(row.GetProperty("source_detail").GetString()!)
                .Select(match => int.Parse(match.Value.Replace(",", ""))).ToArray();
        }
        throw new InvalidOperationException($"no registry row {key}");
    }

    private static IReadOnlyDictionary<string, int?[]> Measure()
    {
        var data = DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        var quests = QuestDefinition.ReadAll(RecordEnvironmentAdapter.Of(environment));
        var fragments = 0;
        var aliasScripts = 0;
        foreach (var quest in quests)
        {
            var runtime = quest.ReadRuntime(RecordEnvironmentAdapter.Of(environment));
            fragments += runtime.Fragments.Count;
            aliasScripts += runtime.AliasScripts.Count;
        }

        using var assets = Fo4Data.Assets()!;
        var pex = assets.List(null, ".pex", includeShadowed: true).Count(listing => listing.Location.Origin == Radicle.Interop.Native.AssetOrigin.Archive);

        var measured = new Dictionary<string, int?[]>
        {
            ["quest.vmad.scripts_and_properties"] = new int?[] { quests.Count },
            ["quest.vmad.fragment_names"] = new int?[] { quests.Count, fragments },
            ["quest.vmad.alias_scripts"] = new int?[] { quests.Count, aliasScripts },
            ["cache.archive_extraction"] = new int?[] { pex },
        };
        var output = Environment.GetEnvironmentVariable("REGISTRY_MEASUREMENTS_OUT");
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, "registry-measurements.json");
        File.WriteAllText(output, JsonSerializer.Serialize(measured, new JsonSerializerOptions { WriteIndented = true }));
        return measured;
    }
}

[Trait("Category", "RealData")]
public sealed class FurnitureClipRealTests
{
    private const ushort FurnitureRole = 2;
    private const ushort ThirdPerson = 0;
    private const string TemplateRacePath = @"RACE\SubgraphTemplateRace";
    private const string AdditiveRacePath = @"RACE\SubgraphAdditiveRace";
    private const FurnitureMarkerSides AllSides = FurnitureMarkerSides.Front | FurnitureMarkerSides.Rear | FurnitureMarkerSides.Right | FurnitureMarkerSides.Left;

    private static readonly (string Label, string Needle)[] Samples = { ("chair", "Chair"), ("bed", "Bed"), ("workbench", "Workbench") };

    private sealed record Resolved(string Id, IReadOnlyList<string> Dirs, FurnitureClips Clips, bool WidenedChangesDirs);

    [RealDataFact]
    public void HumanRaceFurnitureRowsResolveClipFilesForAChairABedAndAWorkbench()
    {
        var data = RegistryCorpusRealTests.DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        using var assets = AssetResolver.Open(data, AssetResolver.ArchiveLoadOrder(data, Array.Empty<string>(), new[] { "Fallout4.esm" }));
        var human = environment.FindEditorId("HumanRace", "RACE") ?? throw new InvalidOperationException("HumanRace is not in Fallout4.esm");
        var humanKey = environment.Info(human).FormKey;

        var reads = new List<(FormKey Race, IReadOnlyList<RaceSubgraphRow> Rows)>();
        var parent = new Dictionary<FormKey, FormKey>();
        var chain = FurnitureClipDirs.RaceChain(key =>
        {
            var race = ReadRace(environment, key);
            reads.Add((key, race.Rows));
            foreach (var link in race.Additive.Cast<FormKey?>().Append(race.Template))
                if (link is { } child && !child.Equals(humanKey)) parent.TryAdd(child, key);
            return race;
        }, humanKey);
        int Depth(FormKey key)
        {
            var depth = 1;
            while (parent.TryGetValue(key, out var up)) { key = up; depth++; }
            return depth;
        }

        var names = new Dictionary<FormKey, string>();
        string Name(FormKey? key)
        {
            if (key is not { } k) return "none";
            if (!names.TryGetValue(k, out var name))
                names[k] = name = environment.Winner(k) is { } record ? environment.Info(record).EditorId ?? k.ToString() : k.ToString();
            return name;
        }
        string Names(IEnumerable<FormKey?> keys) => string.Join(",", keys.Select(Name).OrderBy(n => n, StringComparer.Ordinal));

        var raceKeywords = environment.RecordKeywords(human).Cast<FormKey?>().ToArray();
        var furnitureRows = reads.SelectMany(r => r.Rows.Select(row => (r.Race, Row: row)))
            .Where(r => r.Row.Role == FurnitureRole && r.Row.Perspective == ThirdPerson).ToList();
        var everyActorKeyword = raceKeywords.Concat(furnitureRows.SelectMany(r => r.Row.ActorKeywords)).Where(k => k is not null).Distinct().ToArray();
        var furniture = environment.WinnersOf("FURN").Select(record =>
        {
            var info = environment.Info(record);
            return (Id: info.EditorId ?? info.FormKey.ToString(), Key: info.FormKey.ToString(), Keywords: environment.FurnitureKeywords(record));
        }).OrderBy(f => f.Id, StringComparer.Ordinal).ThenBy(f => f.Key, StringComparer.Ordinal).ToList();

        var listed = new Dictionary<string, IReadOnlyCollection<string>>();
        IReadOnlyCollection<string> Files(string dir)
        {
            if (!listed.TryGetValue(dir, out var files))
                listed[dir] = files = FurnitureClips.DirectFiles(dir, assets.List(dir + "/", ".hkx").Select(l => l.Path));
            return files;
        }
        var resolved = furniture.Select(f =>
        {
            var dirs = FurnitureClipDirs.Directories(chain, f.Keywords, raceKeywords);
            var widened = FurnitureClipDirs.Directories(chain, f.Keywords, everyActorKeyword);
            var clips = FurnitureClips.Pick(dirs, Files, FurnitureClips.SidesOf(AllSides));
            return new Resolved(f.Id, dirs, clips, !dirs.SequenceEqual(widened));
        }).ToList();

        var lines = new List<string>
        {
            "furniture clip table, HumanRace, Fallout4.esm",
            "race keywords: " + Names(raceKeywords),
            "races read: " + string.Join("; ", reads.Select(r => $"{Name(r.Race)} depth {Depth(r.Race)} rows {r.Rows.Count}")),
            "furniture rows: " + furnitureRows.Count,
            string.Empty,
            "table A: furniture third person rows in read order (index | race | depth | target keywords | actor keywords | actor keywords covered by race keywords | prefixes | FURN matched)",
        };
        for (var i = 0; i < furnitureRows.Count; i++)
        {
            var (race, row) = furnitureRows[i];
            var actors = row.ActorKeywords.Where(k => k is not null).ToList();
            var covered = actors.Count == 0 ? "none" : actors.Any(k => raceKeywords.Contains(k)) ? "yes" : "NO";
            var matched = furniture.Count(f => row.TargetKeywords.Any(t => t is { } key && f.Keywords.Contains(key)));
            lines.Add($"{i} | {Name(race)} | {Depth(race)} | {Names(row.TargetKeywords)} | {Names(actors)} | {covered} | {string.Join(";", row.PathPrefixes)} | {matched}");
        }
        lines.Add(string.Empty);
        lines.Add($"table B: FURN with a directory or a sample name (of {resolved.Count} FURN, {resolved.Count(r => r.Dirs.Count > 0)} with a directory, {resolved.Count(r => r.Clips.Entries().Any())} with a clip, {resolved.Count(r => r.WidenedChangesDirs)} whose directories change with every actor keyword) (editor ID | directories | enter | pose | exit | actor keywords change the directories)");
        foreach (var r in resolved.Where(r => r.Dirs.Count > 0 || Samples.Any(s => r.Id.Contains(s.Needle, StringComparison.OrdinalIgnoreCase))))
            lines.Add($"{r.Id} | {string.Join(";", r.Dirs)} | {r.Clips.Enter ?? "-"} | {r.Clips.Pose ?? "-"} | {r.Clips.Exit ?? "-"} | {(r.WidenedChangesDirs ? "YES" : "no")}");
        var output = Environment.GetEnvironmentVariable("FURNITURE_CLIP_TABLE_OUT");
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, "furniture-clip-table.txt");
        File.WriteAllText(output, string.Join("\n", lines) + "\n");

        Assert.NotEmpty(furnitureRows);
        Assert.Contains(resolved, r => r.Dirs.Count > 0);
    }

    private static (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive) ReadRace(RadicleEnvironment environment, FormKey race)
    {
        if (environment.Winner(race) is not { } record) return (Array.Empty<RaceSubgraphRow>(), null, Array.Empty<FormKey>());
        var additive = new List<FormKey>();
        if (environment.TryListSize(record, AdditiveRacePath, out var count))
            for (var i = 0; i < count; i++)
                if (Link(environment, record, AdditiveRacePath, i) is { } added) additive.Add(added);
        return (environment.RaceSubgraphs(record), Link(environment, record, TemplateRacePath, 0), additive);
    }

    private static FormKey? Link(RadicleEnvironment environment, Record record, string path, int index)
    {
        if (environment.GetField(record, path, index) is not { Length: > 0 } text) return null;
        var colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1 ||
            !uint.TryParse(text.AsSpan(0, colon), System.Globalization.NumberStyles.HexNumber, null, out var id)) return null;
        return new FormKey(text[(colon + 1)..], id);
    }
}
}
