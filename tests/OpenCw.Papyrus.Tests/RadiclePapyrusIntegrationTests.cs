namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop.Native;
using PapyrusValueKind = OpenCommonwealth.Services.Papyrus.Vm.PapyrusValueKind;
using Xunit;
using System.Text;
using InteropCallbacks = Radicle.Interop.PapyrusHostCallbacks;
using InteropCompiler = Radicle.Interop.PapyrusCompiler;
using InteropOwner = Radicle.Interop.PapyrusOwner;
using InteropRemoteTarget = Radicle.Interop.PapyrusRemoteTarget;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;
using RNative = Radicle.Interop.Native;
using RadicleException = Radicle.Interop.RadicleException;
using PapyrusClock = Radicle.Interop.Native.PapyrusClock;
using PapyrusLifecycle = Radicle.Interop.Native.PapyrusLifecycle;
using PapyrusOwnerKind = Radicle.Interop.Native.PapyrusOwnerKind;
using PapyrusOverrideOutcome = Radicle.Interop.Native.PapyrusOverrideOutcome;
using PapyrusStatus = Radicle.Interop.Native.PapyrusStatus;
using OpenCommonwealth.Services.Papyrus.Session;
using System.IO;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Papyrus.LiveState;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Quest;
using QuestRuntime = OpenCommonwealth.Services.Papyrus.Quest.QuestRuntime;
using QuestStartupInput = OpenCommonwealth.Services.Papyrus.Quest.QuestStartupInput;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.Vmad;
using InteropObjectRef = Radicle.Interop.PapyrusObjectRef;
using OpenCommonwealth.Core;
using InventoryNatives = OpenCommonwealth.Services.Papyrus.Natives.InventoryServiceNativeAdapters;
using OpenCommonwealth.Simulation.Services;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OpenCommonwealth.Generated;
using OpenCommonwealth.Generators;

public class RadiclePapyrusHostTests
{
    [Fact]
    public void TheBindingAndTheLoadedLibraryAgreeOnThePinnedAbi()
    {
        Assert.Equal((uint)RadiclePin.AbiVersion, RadicleNative.CompiledAbiVersion);
        Assert.Equal((uint)RadiclePin.AbiVersion, RadicleNative.AbiVersion());
    }

    [Fact]
    public void TheScriptHostRunsAFunctionAndReceivesItsNativeCallback()
    {
        var calls = new List<(string Script, string Function, int ArgumentCount)>();
        using var host = new RadicleScriptHost(TestHosts.Gate(), new[] { TestPex.CallNativeScript() });
        host.RegisterNative(new NativeId("Tool", "Bonus"), arguments =>
        {
            calls.Add(("Tool", "Bonus", arguments.Count));
            return PapyrusValue.FromInt(42);
        });

        var instance = host.Attach("Main");
        var initialized = host.Initialize(instance);
        Assert.True(initialized.Completed, TestHosts.Describe(host, initialized));
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(PapyrusValueKind.Int, result.Value.Kind);
        Assert.Equal(42, result.Value.Integer);
        var call = Assert.Single(calls);
        Assert.Equal("Tool", call.Script);
        Assert.Equal("Bonus", call.Function);
        Assert.Equal(0, call.ArgumentCount);
    }
}

internal static class TestPex
{
    private static readonly string[] Table = { "", "Main", "Int", "Run", "Tool", "Bonus", "bonus" };

    public static byte[] CallNativeScript()
    {
        var body = new Writer();
        body.U16(Index(""));
        body.U16(Index(""));
        body.U8(0);
        body.U32(0);
        body.U16(Index(""));
        body.U16(0);
        body.U16(0);
        body.U16(0);
        body.U16(1);
        body.U16(Index(""));
        body.U16(1);
        body.U16(Index("Run"));
        body.U16(Index("Int"));
        body.U16(Index(""));
        body.U32(0);
        body.U8(0);
        body.U16(0);
        body.U16(1);
        body.U16(Index("bonus"));
        body.U16(Index("Int"));
        body.U16(2);
        body.U8(25);
        body.Value(2, Index("Tool"));
        body.Value(2, Index("Bonus"));
        body.Value(1, Index("bonus"));
        body.Value(3, 0u);
        body.U8(26);
        body.Value(1, Index("bonus"));

        var bodyBytes = body.ToArray();
        var file = new Writer();
        file.U32(0xFA57C0DE);
        file.U8(3);
        file.U8(9);
        file.U16(2);
        file.I64(0);
        file.Latin1("Test.psc");
        file.Latin1("");
        file.Latin1("");
        file.U16((ushort)Table.Length);
        foreach (var entry in Table) file.Latin1(entry);
        file.U8(0);
        file.U16(0);
        file.U16(1);
        file.U16(Index("Main"));
        file.U32((uint)bodyBytes.Length);
        file.Append(bodyBytes);
        return file.ToArray();
    }

    private static ushort Index(string text)
    {
        var index = Array.IndexOf(Table, text);
        Assert.True(index >= 0, $"the test string table has no entry for \"{text}\"");
        return (ushort)index;
    }

    private sealed class Writer
    {
        private readonly List<byte> _bytes = new();

        public void U8(byte value) => _bytes.Add(value);

        public void U16(ushort value)
        {
            _bytes.Add((byte)value);
            _bytes.Add((byte)(value >> 8));
        }

        public void U32(uint value)
        {
            _bytes.Add((byte)value);
            _bytes.Add((byte)(value >> 8));
            _bytes.Add((byte)(value >> 16));
            _bytes.Add((byte)(value >> 24));
        }

        public void I64(long value)
        {
            U32((uint)value);
            U32((uint)((ulong)value >> 32));
        }

        public void Latin1(string text)
        {
            Assert.True(text.Length <= ushort.MaxValue);
            U16((ushort)text.Length);
            foreach (var ch in text) _bytes.Add((byte)ch);
        }

        public void Value(byte tag, ushort index)
        {
            U8(tag);
            if (tag == 1 || tag == 2) U16(index);
        }

        public void Value(byte tag, uint number)
        {
            U8(tag);
            if (tag == 3) U32(number);
        }

        public void Append(IReadOnlyList<byte> other) => _bytes.AddRange(other);

        public byte[] ToArray() => _bytes.ToArray();
    }
}

public class RadiclePapyrusRuntimeTests
{
    private const string Source =
        "Scriptname Probe\nInt total\nInt Property Count Auto\n" +
        "Int Function Hit() global native\nInt Function Wait() global native\n" +
        "Function Ping()\n  total = Hit()\nEndFunction\n" +
        "Function Run()\n  total = Wait()\nEndFunction\n";

    private static readonly InteropOwner Actor = new(PapyrusOwnerKind.Form, "000800:Probe.esp");
    private static readonly InteropOwner Other = new(PapyrusOwnerKind.Form, "000900:Probe.esp");
    private static readonly InteropOwner Quest = new(PapyrusOwnerKind.Form, "000801:Quests.esp");

    private static byte[] CompileProbe()
    {
        using var pex = InteropCompiler.CompileSource(Encoding.UTF8.GetBytes(Source), "Probe.psc").Pex
            ?? throw new InvalidOperationException("Probe.psc did not compile");
        return pex.ToBytes();
    }

    private static InteropRuntime Create(InteropCallbacks? host = null)
    {
        var runtime = new InteropRuntime(host);
        try { runtime.AddPex(CompileProbe()); }
        catch
        {
            runtime.Dispose();
            throw;
        }
        return runtime;
    }

    [Fact]
    public void AttachWithPropertiesStoresTheValueAndReadsItBackWithoutCase()
    {
        using var runtime = Create();
        var instance = runtime.AttachWithProperties("Probe", Actor, new Dictionary<string, object?> { ["Count"] = 5 });
        Assert.True(runtime.TryGetProperty(instance, "COUNT", out var count));
        Assert.Equal(5, count);
        Assert.False(runtime.TryGetProperty(instance, "Missing", out _));
        Assert.Throws<RadicleException>(() => runtime.AttachWithProperties("Probe", Other,
            new Dictionary<string, object?> { ["Count"] = 1, ["COUNT"] = 2 }));
        Assert.Equal(PapyrusLifecycle.NotInitialized, runtime.Lifecycle(instance));
    }

    [Fact]
    public void AnEventRunsTheManagedNativeCallbackAndStoresItsResult()
    {
        var calls = new List<string>();
        using var runtime = Create(new InteropCallbacks(CallNative: (string script, string function, IReadOnlyList<object?> args, out object? result) =>
        {
            calls.Add(function);
            result = 42;
            return true;
        }));
        runtime.RegisterNative("Probe", "Hit");
        var instance = runtime.Attach("Probe", Actor);
        Assert.Equal(PapyrusStatus.Ok, runtime.Initialize(instance));
        Assert.Equal(PapyrusLifecycle.Ready, runtime.Lifecycle(instance));
        Assert.Equal(PapyrusStatus.Ok, runtime.SendEvent(instance, "Ping"));
        Assert.Equal(1, runtime.Step(512).Completed);
        Assert.Equal(new[] { "Hit" }, calls);
        Assert.True(runtime.TryGetVariable(instance, "total", out var total));
        Assert.Equal(42, total);
        runtime.SetVariable(instance, "total", 7);
        Assert.True(runtime.TryGetVariable(instance, "TOTAL", out total));
        Assert.Equal(7, total);
    }

    [Fact]
    public void ALatentNativeParksTheRunUntilItIsCompletedOnce()
    {
        using var runtime = Create(new InteropCallbacks(BeginLatent: (_, _, _) => 9));
        runtime.RegisterNative("Probe", "Wait", latent: true);
        var instance = runtime.Attach("Probe", Actor);
        runtime.Initialize(instance);
        runtime.SendEvent(instance, "Run");
        Assert.Equal(1, runtime.Step(512).Waiting);
        Assert.True(runtime.CompleteLatent(9, 3));
        Assert.Equal(1, runtime.Step(512).Completed);
        Assert.True(runtime.TryGetVariable(instance, "total", out var total));
        Assert.Equal(3, total);
        Assert.False(runtime.CompleteLatent(9, 4));
    }

    [Fact]
    public void ARegisteredOverrideRunsInsteadOfTheScriptBody()
    {
        var seen = new List<(ulong Instance, string Function)>();
        var natives = 0;
        using var runtime = Create(new InteropCallbacks(
            CallNative: (string script, string function, IReadOnlyList<object?> args, out object? result) =>
            {
                natives++;
                result = 1;
                return true;
            },
            Override: (ulong instance, string function, IReadOnlyList<object?> args, out PapyrusOverrideOutcome outcome, out object? result) =>
            {
                seen.Add((instance, function));
                outcome = PapyrusOverrideOutcome.Handled;
                result = 7;
                return true;
            }));
        runtime.RegisterNative("Probe", "Hit");
        runtime.RegisterOverride("Probe", "Ping");
        var instance = runtime.Attach("Probe", Actor);
        runtime.Initialize(instance);
        runtime.SendEvent(instance, "Ping");
        runtime.Step(512);
        Assert.Equal(new[] { (instance, "Ping") }, seen);
        Assert.Equal(0, natives);
    }

    [Fact]
    public void RemoteEventsMatchEveryRegisteredTargetInHandleOrderUntilUnregisteredOrDetached()
    {
        using var runtime = Create();
        var first = runtime.Attach("Probe", Actor);
        var second = runtime.Attach("Probe", Other);
        var firstHandle = runtime.RegisterRemoteEvent(first, Quest, "Quest.OnStageSet");
        var secondHandle = runtime.RegisterRemoteEvent(second, Quest, "quest.onstageset");

        var matched = runtime.MatchRemoteEvent(Quest, "QUEST.ONSTAGESET");
        Assert.Equal(new[] { new InteropRemoteTarget(firstHandle, first), new InteropRemoteTarget(secondHandle, second) }, matched);

        Assert.True(runtime.Unregister(firstHandle));
        Assert.Equal(new[] { new InteropRemoteTarget(secondHandle, second) }, runtime.MatchRemoteEvent(Quest, "Quest.OnStageSet"));
        Assert.True(runtime.Detach(second));
        Assert.Empty(runtime.MatchRemoteEvent(Quest, "Quest.OnStageSet"));
    }

    [Fact]
    public void ADisposedRuntimeRefusesFurtherCalls()
    {
        var runtime = Create();
        var instance = runtime.Attach("Probe", Actor);
        Assert.Equal(PapyrusStatus.Ok, runtime.Initialize(instance));
        runtime.Dispose();
        Assert.Throws<ObjectDisposedException>(() => runtime.Step(1));
        Assert.Throws<ObjectDisposedException>(() => runtime.AddPex(new byte[] { 0 }));
    }

    [Fact]
    public void InstanceStateIsTheAutoStateName()
    {
        using var pex = InteropCompiler.CompileSource(
            Encoding.UTF8.GetBytes("Scriptname Staged\nAuto State Idle\n    Function Poke()\n    EndFunction\nEndState\n"), "Staged.psc").Pex
            ?? throw new InvalidOperationException("Staged.psc did not compile");
        using var runtime = new InteropRuntime();
        runtime.AddPex(pex.ToBytes());
        var instance = runtime.Attach("Staged", Actor);
        Assert.Equal("Idle", runtime.InstanceState(instance));
    }

    [Fact]
    public void FailureAndInstanceStateReadTheInstanceRecord()
    {
        using var runtime = Create();
        var healthy = runtime.Attach("Probe", Actor);
        Assert.Null(runtime.Failure(healthy));
        Assert.Equal(PapyrusStatus.Ok, runtime.Initialize(healthy));
        Assert.Null(runtime.Failure(healthy));
        Assert.Equal("no such instance", runtime.Failure(healthy + 100));
        Assert.Equal(string.Empty, runtime.InstanceState(healthy + 100));

        runtime.RegisterOverride("Probe", "OnInit");
        var refused = runtime.Attach("Probe", Other);
        Assert.Equal(PapyrusStatus.HostError, runtime.Initialize(refused));
        Assert.Equal(PapyrusLifecycle.Failed, runtime.Lifecycle(refused));
        Assert.Equal("the script does not define OnInit", runtime.Failure(refused));
    }

    [Fact]
    public void TheGateRefusesInitializeUntilItAllows()
    {
        var keys = new List<string>();
        var allow = false;
        using var runtime = Create(new InteropCallbacks(Gate: key =>
        {
            keys.Add(key);
            return allow;
        }));
        var instance = runtime.Attach("Probe", Actor);
        Assert.Equal(PapyrusStatus.GateRefused, runtime.Initialize(instance));
        Assert.Equal(PapyrusLifecycle.NotInitialized, runtime.Lifecycle(instance));
        allow = true;
        Assert.Equal(PapyrusStatus.Ok, runtime.Initialize(instance));
        Assert.Equal(PapyrusLifecycle.Ready, runtime.Lifecycle(instance));
        Assert.Equal(new[] { "vm.lifecycle.oninit_barrier", "vm.lifecycle.oninit_barrier" }, keys);
    }

    [Fact]
    public void AThrowingGateSurfacesFromTheInitializeThatRanIt()
    {
        using var runtime = Create(new InteropCallbacks(Gate: key => throw new InvalidOperationException("gate failed")));
        var instance = runtime.Attach("Probe", Actor);
        var thrown = Assert.Throws<InvalidOperationException>(() => runtime.Initialize(instance));
        Assert.Equal("gate failed", thrown.Message);
    }

    [Fact]
    public void AnOverrideThatReturnsFalseLetsTheScriptBodyRun()
    {
        var natives = 0;
        using var runtime = Create(new InteropCallbacks(
            CallNative: (string script, string function, IReadOnlyList<object?> args, out object? result) =>
            {
                natives++;
                result = 1;
                return true;
            },
            Override: (ulong instance, string function, IReadOnlyList<object?> args, out PapyrusOverrideOutcome outcome, out object? result) =>
            {
                outcome = PapyrusOverrideOutcome.Handled;
                result = 99;
                return false;
            }));
        runtime.RegisterNative("Probe", "Hit");
        runtime.RegisterOverride("Probe", "Ping");
        var instance = runtime.Attach("Probe", Actor);
        runtime.Initialize(instance);
        Assert.Equal(PapyrusStatus.Ok, runtime.SendEvent(instance, "Ping"));
        Assert.Equal(1, runtime.Step(512).Completed);
        Assert.Equal(1, natives);
    }

    [Fact]
    public void AThrowingOverrideSurfacesFromTheSendEventThatRanIt()
    {
        using var runtime = Create(new InteropCallbacks(
            Override: (ulong instance, string function, IReadOnlyList<object?> args, out PapyrusOverrideOutcome outcome, out object? result) =>
            {
                throw new InvalidOperationException("override failed");
            }));
        runtime.RegisterOverride("Probe", "Ping");
        var instance = runtime.Attach("Probe", Actor);
        runtime.Initialize(instance);
        var thrown = Assert.Throws<InvalidOperationException>(() => runtime.SendEvent(instance, "Ping"));
        Assert.Equal("override failed", thrown.Message);
    }

    [Fact]
    public void AThrowingNativeHandlerSurfacesFromTheStepThatRanIt()
    {
        using var runtime = Create(new InteropCallbacks(
            CallNative: (string script, string function, IReadOnlyList<object?> args, out object? result) =>
            {
                throw new InvalidOperationException("native failed");
            }));
        runtime.RegisterNative("Probe", "Hit");
        var instance = runtime.Attach("Probe", Actor);
        runtime.Initialize(instance);
        runtime.SendEvent(instance, "Ping");
        var thrown = Assert.Throws<InvalidOperationException>(() => runtime.Step(512));
        Assert.Equal("native failed", thrown.Message);
    }

    [Fact]
    public void DisposeFromACallbackIsRefusedWhileTheNativeCallIsRunning()
    {
        InteropRuntime? runtime = null;
        runtime = Create(new InteropCallbacks(
            CallNative: (string script, string function, IReadOnlyList<object?> args, out object? result) =>
            {
                result = null;
                runtime!.Dispose();
                return true;
            }));
        try
        {
            runtime.RegisterNative("Probe", "Hit");
            var instance = runtime.Attach("Probe", Actor);
            runtime.Initialize(instance);
            runtime.SendEvent(instance, "Ping");
            Assert.Throws<InvalidOperationException>(() => runtime!.Step(512));
            Assert.True(runtime.Detach(instance));
        }
        finally { runtime.Dispose(); }
    }

    [Fact]
    public void ARealTimeTimerFiresOncePerWholeIntervalAndANonRepeatingTimerRetires()
    {
        using var runtime = Create();
        var instance = runtime.Attach("Probe", Actor);
        var repeating = runtime.RegisterTimer(instance, 1.0, 1, PapyrusClock.RealTime);
        var once = runtime.RegisterTimer(instance, 1.0, 0, PapyrusClock.RealTime);
        Assert.Equal(3, runtime.AdvanceClock("GameSession", 2.5, PapyrusClock.RealTime));
        Assert.Equal(1, runtime.AdvanceClock("GameSession", 1.0, PapyrusClock.RealTime));
        Assert.False(runtime.Unregister(once));
        Assert.True(runtime.Unregister(repeating));
    }

    [Fact]
    public void TheClockRefusesForeignOwnersNegativeTimeAndUnknownInstancesAndSkipsOtherClocks()
    {
        using var runtime = Create();
        var instance = runtime.Attach("Probe", Actor);
        var game = runtime.RegisterTimer(instance, 1.0, 1, PapyrusClock.GameTime);
        Assert.Throws<RadicleException>(() => runtime.AdvanceClock("Other", 1.0, PapyrusClock.RealTime));
        Assert.Throws<RadicleException>(() => runtime.AdvanceClock("GameSession", -1.0, PapyrusClock.RealTime));
        Assert.Equal(0, runtime.AdvanceClock("GameSession", 5.0, PapyrusClock.RealTime));
        Assert.True(runtime.Unregister(game));
        Assert.Throws<RadicleException>(() => runtime.RegisterTimer(instance + 100, 1.0, 1, PapyrusClock.RealTime));
    }
}

public class RadiclePinConsistencyTests
{
    [Fact]
    public void TheEnginePinIsThePinTheRuntimeRecords()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);

        var cmake = Path.Combine(root!, "opencw", "native", "radicle", "CMakeLists.txt");
        Assert.True(File.Exists(cmake), $"expected the engine's Radicle pin at {cmake}");

        var match = Regex.Match(Encoding.UTF8.GetString(File.ReadAllBytes(cmake)), @"set\(RADICLE_COMMIT\s+([0-9a-f]{40})\)");
        Assert.True(match.Success, "the engine's CMakeLists.txt does not declare RADICLE_COMMIT");

        Assert.Equal(RadiclePin.Commit, match.Groups[1].Value);
    }
}

public sealed class ReadinessGateTests
{
    [Fact]
    public void Every_subsystem_starts_not_started_and_the_gate_is_not_ready()
    {
        var gate = new ReadinessGate();
        foreach (var subsystem in Enum.GetValues<Subsystem>())
            Assert.Equal(ReadyState.NotStarted, gate.StatusOf(subsystem).State);
        Assert.False(gate.AllReady);
        Assert.Equal(Enum.GetValues<Subsystem>(), gate.NotReady.ToArray());
    }

    [Fact]
    public void The_subsystems_report_separately()
    {
        var gate = new ReadinessGate();
        gate.Ready(Subsystem.Vm);
        gate.Pending(Subsystem.Quests);
        gate.Fail(Subsystem.Nav, new FileNotFoundException("navmesh"));

        Assert.Equal(ReadyState.Ready, gate.StatusOf(Subsystem.Vm).State);
        Assert.Equal(ReadyState.Pending, gate.StatusOf(Subsystem.Quests).State);
        Assert.Equal(ReadyState.Failed, gate.StatusOf(Subsystem.Nav).State);
        Assert.Equal(ReadyState.NotStarted, gate.StatusOf(Subsystem.Actors).State);
        Assert.Equal(ReadyState.NotStarted, gate.StatusOf(Subsystem.Audio).State);
        Assert.DoesNotContain(Subsystem.Vm, gate.NotReady);
        Assert.Equal(Enum.GetValues<Subsystem>().Length - 1, gate.NotReady.Count);
    }

    [Fact]
    public void The_gate_is_ready_only_when_every_subsystem_is()
    {
        var gate = new ReadinessGate();
        foreach (var subsystem in Enum.GetValues<Subsystem>())
        {
            Assert.False(gate.AllReady);
            gate.Ready(subsystem);
        }
        Assert.True(gate.AllReady);
        Assert.Empty(gate.NotReady);
    }

    [Fact]
    public void Animation_dialogue_and_scenes_report_on_their_own_and_hold_the_gate_back()
    {
        var gate = new ReadinessGate();
        foreach (var subsystem in new[] { Subsystem.Actors, Subsystem.Vm, Subsystem.Quests, Subsystem.Nav, Subsystem.Audio })
            gate.Ready(subsystem);
        Assert.False(gate.AllReady);
        Assert.Equal(new[] { Subsystem.Animation, Subsystem.Dialogue, Subsystem.Scenes }, gate.NotReady.ToArray());

        var rig = new InvalidOperationException("Npc_1: BindPose");
        gate.Pending(Subsystem.Dialogue);
        gate.Fail(Subsystem.Animation, rig);
        gate.Ready(Subsystem.Scenes);
        Assert.Equal(ReadyState.Pending, gate.StatusOf(Subsystem.Dialogue).State);
        Assert.Equal(ReadyState.Failed, gate.StatusOf(Subsystem.Animation).State);
        Assert.Same(rig, gate.StatusOf(Subsystem.Animation).Error);
        Assert.Equal(ReadyState.Ready, gate.StatusOf(Subsystem.Scenes).State);
        Assert.Contains("Animation=Failed (InvalidOperationException: Npc_1: BindPose)", gate.Describe());
        Assert.Contains("Dialogue=Pending", gate.Describe());

        gate.Ready(Subsystem.Dialogue);
        gate.Ready(Subsystem.Animation);
        Assert.True(gate.AllReady);
    }

    [Fact]
    public void The_original_five_subsystems_keep_their_numeric_values()
    {
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, new[] { Subsystem.Actors, Subsystem.Vm, Subsystem.Quests, Subsystem.Nav, Subsystem.Audio }.Select(s => (int)s));
    }

    [Fact]
    public void A_failure_keeps_the_original_exception_object_and_describe_names_it()
    {
        var gate = new ReadinessGate();
        var error = new InvalidDataException("navmesh version 3");
        gate.Fail(Subsystem.Nav, error);

        Assert.Same(error, gate.StatusOf(Subsystem.Nav).Error);
        Assert.Contains("Nav=Failed (InvalidDataException: navmesh version 3)", gate.Describe());
        Assert.Contains("Vm=NotStarted", gate.Describe());
    }

    [Fact]
    public void A_repeated_failure_counts_and_keeps_the_latest_error_and_a_retry_clears_it_but_not_the_count()
    {
        var gate = new ReadinessGate();
        var first = new InvalidOperationException("first");
        var second = new InvalidOperationException("second");
        gate.Fail(Subsystem.Audio, first);
        gate.Fail(Subsystem.Audio, second);
        Assert.Same(second, gate.StatusOf(Subsystem.Audio).Error);
        Assert.Equal(2, gate.StatusOf(Subsystem.Audio).Failures);

        gate.Pending(Subsystem.Audio);
        Assert.Null(gate.StatusOf(Subsystem.Audio).Error);
        Assert.Equal(2, gate.StatusOf(Subsystem.Audio).Failures);
        gate.Ready(Subsystem.Audio);
        Assert.Equal(ReadyState.Ready, gate.StatusOf(Subsystem.Audio).State);
        Assert.Equal(2, gate.StatusOf(Subsystem.Audio).Failures);
    }

    [Fact]
    public void A_null_exception_is_refused_rather_than_recorded_as_a_failure_without_a_cause()
    {
        var gate = new ReadinessGate();
        Assert.Throws<ArgumentNullException>(() => gate.Fail(Subsystem.Vm, null!));
        Assert.Equal(ReadyState.NotStarted, gate.StatusOf(Subsystem.Vm).State);
    }

    [Fact]
    public void Changed_fires_once_per_report_with_the_new_status()
    {
        var gate = new ReadinessGate();
        var seen = new List<(Subsystem, ReadyState)>();
        gate.Changed += (subsystem, status) => seen.Add((subsystem, status.State));

        gate.Pending(Subsystem.Quests);
        gate.Ready(Subsystem.Quests);
        gate.Fail(Subsystem.Actors, new Exception("x"));

        Assert.Equal(new[] { (Subsystem.Quests, ReadyState.Pending), (Subsystem.Quests, ReadyState.Ready), (Subsystem.Actors, ReadyState.Failed) }, seen);
    }

    [Fact]
    public void The_trace_records_each_transition_only_while_a_sink_is_set()
    {
        var trace = new RuntimeTrace();
        var gate = new ReadinessGate(trace);
        gate.Pending(Subsystem.Vm);

        var lines = new List<(string, string)>();
        trace.Sink = (category, message) => lines.Add((category, message));
        gate.Ready(Subsystem.Vm);
        gate.Fail(Subsystem.Nav, new FileNotFoundException("navmesh"));

        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.Equal("Readiness", line.Item1));
        Assert.Equal("Vm -> Ready", lines[0].Item2);
        Assert.Equal("Nav -> Failed (FileNotFoundException: navmesh)", lines[1].Item2);
    }

    [Fact]
    public void A_throwing_subscriber_does_not_block_the_others_or_mask_the_report_and_is_kept()
    {
        var gate = new ReadinessGate();
        var seen = new List<ReadyState>();
        var boom = new InvalidOperationException("subscriber");
        gate.Changed += (_, _) => throw boom;
        gate.Changed += (_, status) => seen.Add(status.State);
        var original = new FileNotFoundException("navmesh");

        gate.Fail(Subsystem.Nav, original);

        Assert.Same(original, gate.StatusOf(Subsystem.Nav).Error);
        Assert.Equal(new[] { ReadyState.Failed }, seen);
        Assert.Same(boom, Assert.Single(gate.ObserverErrors));
    }

    [Fact]
    public void A_throwing_trace_sink_does_not_stop_the_report()
    {
        var trace = new RuntimeTrace { Sink = (_, _) => throw new InvalidOperationException("sink") };
        var gate = new ReadinessGate(trace);
        var seen = new List<ReadyState>();
        gate.Changed += (_, status) => seen.Add(status.State);

        gate.Fail(Subsystem.Audio, new Exception("x"));

        Assert.Equal(ReadyState.Failed, gate.StatusOf(Subsystem.Audio).State);
        Assert.Equal(new[] { ReadyState.Failed }, seen);
        Assert.Equal("sink", trace.SinkFailure!.Message);
    }

    [Fact]
    public void Concurrent_reports_lose_no_failure_count()
    {
        var gate = new ReadinessGate();
        Parallel.For(0, 200, _ => gate.Fail(Subsystem.Actors, new Exception("x")));
        Assert.Equal(200, gate.StatusOf(Subsystem.Actors).Failures);
    }
}

public sealed class ReviewRegressionTests : HostFixture
{
    private const string OnInitEmpty = "Function OnInit()\nEndFunction\n";

    private static EvidenceGate Gate() => TestHosts.Gate(
        (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"));

    private IScriptHost Host(HostKind kind, params string[] members) =>
        Track(TestHosts.Create(kind, Gate(), TestHosts.Stub("Review", null, members)));

    private IScriptHost FailingHost(HostKind kind) =>
        Track(TestHosts.Create(kind, Gate(), new ScriptSpec("Review", TestHosts.FailingOnInitSource("Review"))));

    private static ScriptInstance Ready(IScriptHost host)
    {
        var instance = host.Attach("Review");
        var initialized = host.Initialize(instance);
        Assert.True(initialized.Completed, TestHosts.Describe(host, initialized));
        return instance;
    }

    private static ScriptOverrideRegistry Overrides(IScriptHost host)
    {
        var registry = new ScriptOverrideRegistry(host.Gate);
        host.Overrides = registry;
        return registry;
    }

    public static IEnumerable<object[]> HostAndCount()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            yield return new object[] { host[0], 0 };
            yield return new object[] { host[0], 2 };
        }
    }

    [Theory]
    [MemberData(nameof(HostAndCount))]
    public void AnyCountOverridesRefuseWrongDeclaredArgumentCounts(HostKind kind, int count)
    {
        var host = Host(kind, "Function Run(Int value)\nEndFunction\n");
        var overrides = Overrides(host);
        var instance = Ready(host);
        var calls = 0;
        overrides.Register("Review", "Run", ScriptOverrideRegistry.AnyParameterCount, _ =>
        {
            calls++;
            return OverrideResult.Handled(PapyrusValue.None);
        });
        var result = host.RunEvent(instance, "Run", Enumerable.Repeat(PapyrusValue.None, count).ToArray());
        Assert.False(result.Completed);
        Assert.Equal(0, calls);
        Assert.Equal(1, ((RadicleScriptHost)host).Stats.OverridesRefused);
        var accepted = host.RunEvent(instance, "Run", PapyrusValue.None);
        Assert.True(accepted.Completed, TestHosts.Describe(host, accepted));
        Assert.Equal(1, calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RegisteredArityCannotOverrideTheDeclaredArgumentCount(HostKind kind)
    {
        var host = Host(kind, "Function Run(Int value)\nEndFunction\n");
        var overrides = Overrides(host);
        var instance = Ready(host);
        var calls = 0;
        overrides.Register("Review", "Run", 0, _ => { calls++; return OverrideResult.Handled(PapyrusValue.None); });
        Assert.False(host.RunEvent(instance, "Run").Completed);
        Assert.Equal(0, calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void RepeatedDetachKeepsParkedInstancesAndTheirReferenceBindings(HostKind kind)
    {
        var host = Host(kind, "Int Property Value Auto");
        var session = new CellScriptSession(host);
        var first = session.Bind("Cell", "First", "Review",
            new Dictionary<string, PapyrusValue>(StringComparer.OrdinalIgnoreCase) { ["Value"] = PapyrusValue.FromInt(7) });
        var second = session.Bind("Cell", "Second", "Review");
        Assert.True(host.Initialize(first).Completed);
        session.DetachCell("Cell");
        session.DetachCell("Cell");
        Assert.Equal(2, session.ParkedInstances);
        Assert.Equal(2, session.ReattachCell("Cell").Count);
        Assert.Same(first, session.InstanceFor("First"));
        Assert.Same(second, session.InstanceFor("Second"));
        Assert.Equal(ScriptLifecycle.Ready, first.Lifecycle);
        Assert.Equal(7, first.Properties["Value"].Integer);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void FailedInitializationStaysFailedOnRetry(HostKind kind)
    {
        var host = FailingHost(kind);
        var calls = 0;
        host.RegisterNative(TestHosts.BoomNative("Review"), _ =>
        {
            calls++;
            throw new InvalidOperationException("deliberate failure");
        });
        var instance = host.Attach("Review");
        Assert.False(host.Initialize(instance).Completed);
        var failure = instance.Failure;
        var retry = host.Initialize(instance);
        Assert.False(retry.Completed);
        Assert.Equal(VmStopReason.ModelError, retry.Reason);
        Assert.Equal(EvidenceKeys.OnInitBarrier, retry.Key);
        Assert.Equal(failure, instance.Failure);
        Assert.Equal(ScriptLifecycle.Failed, instance.Lifecycle);
        Assert.Equal(1, calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void NamedCallsSelectOnlyTheRequestedFunction(HostKind kind)
    {
        var host = Host(kind, "Int Function First()\n  Return 1\nEndFunction\n", "Int Function Other()\n  Return 2\nEndFunction\n");
        var instance = Ready(host);
        var other = host.RunEvent(instance, "other");
        Assert.True(other.Completed, TestHosts.Describe(host, other));
        Assert.Equal(2, other.Value.Integer);
        Assert.Equal(VmStopReason.ModelError, host.RunEvent(instance, "Missing").Reason);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void InitializationWithoutOnInitDoesNotRunAnArbitraryEvent(HostKind kind)
    {
        var host = Host(kind, "Function Boom() global native", "Function OnActivate()\n  Boom()\nEndFunction\n");
        var calls = 0;
        host.RegisterNative(TestHosts.BoomNative("Review"), _ => { calls++; return PapyrusValue.None; });
        var instance = host.Attach("Review");
        var initialized = host.Initialize(instance);
        Assert.True(initialized.Completed, TestHosts.Describe(host, initialized));
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.Equal(0, initialized.Instructions);
        Assert.Equal(0, calls);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ThrowingNativeFailsInitializationClosed(HostKind kind)
    {
        var host = FailingHost(kind);
        TestHosts.RegisterBoom(host, "Review");
        var instance = host.Attach("Review");
        Assert.Equal(VmStopReason.ModelError, host.Initialize(instance).Reason);
        Assert.Equal(ScriptLifecycle.Failed, instance.Lifecycle);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void HostRefusesUndeclaredAndUninitializedEvents(HostKind kind)
    {
        var host = Host(kind, OnInitEmpty);
        var instance = host.Attach("Review");
        var early = host.RunEvent(instance, "OnInit");
        Assert.Equal(VmStopReason.ModelError, early.Reason);
        Assert.Equal(EvidenceKeys.OnInitBarrier, early.Key);
        Assert.True(host.Initialize(instance).Completed);
        Assert.Equal(VmStopReason.ModelError, host.RunEvent(instance, "Missing").Reason);
        Assert.Equal(2, TestHosts.RefusedEvents(host));
        Assert.Equal(0, host.RunStep(100));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AQuestWithAMissingScriptIsBlockedAndTheOtherQuestStarts(HostKind kind)
    {
        var host = Host(kind, OnInitEmpty);
        var runtime = new QuestRuntime(host.Gate);
        var result = runtime.StartNewGame(new[]
        {
            new QuestStartupInput("A", true, new[] { "Review" }, 0, 0),
            new QuestStartupInput("B", true, new[] { "Missing" }, 0, 0),
        }, host);
        Assert.True(result.Applied);
        Assert.Contains("B: missing script Missing", string.Join(" ", result.Reasons), StringComparison.Ordinal);
        Assert.Equal("B", Assert.Single(result.Blocked).Quest);
        Assert.Equal("Review", Assert.Single(host.Instances).ScriptName);
        Assert.Equal(new[] { "A" }, runtime.Started);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ReattachPreservesTwoReferencesWithTheSameScript(HostKind kind)
    {
        var session = new CellScriptSession(Host(kind, OnInitEmpty));
        var first = session.Bind("Cell", "First", "Review");
        var second = session.Bind("Cell", "Second", "Review");
        session.DetachCell("Cell");
        session.ReattachCell("Cell");
        Assert.Same(first, session.InstanceFor("First"));
        Assert.Same(second, session.InstanceFor("Second"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void OverridesUseTheHostEntryPathOnce(HostKind kind)
    {
        var host = Host(kind, "Function Boom() global native", "Function Run()\n  Boom()\nEndFunction\n");
        var boom = 0;
        host.RegisterNative(TestHosts.BoomNative("Review"), _ => { boom++; return PapyrusValue.None; });
        var overrides = Overrides(host);
        var instance = Ready(host);
        var calls = 0;
        overrides.Register("Review", "Run", 0, _ => { calls++; return OverrideResult.Handled(PapyrusValue.None); });
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(1, calls);
        Assert.Equal(0, boom);
        Assert.Equal(0, host.RunStep(1));
    }

    private const string Budgeted =
        "Scriptname Review\n" +
        "Function Count() global native\n" +
        "Function Record(Int value) global native\n" +
        "Function Burn(Int rounds)\n" +
        "  Int n = 0\n" +
        "  While n < rounds\n" +
        "    n += 1\n" +
        "  EndWhile\n" +
        "EndFunction\n" +
        "Function First()\n  Burn(10)\n  Count()\nEndFunction\n" +
        "Function Second()\n  Count()\n  Burn(5)\nEndFunction\n" +
        "Function Run()\n  Int got = Nested(7)\n  Record(got)\nEndFunction\n" +
        "Int Function Nested(Int value)\n  Count()\n  Return value\nEndFunction\n";

    private RadicleScriptHost RadicleHost(params string[] members) =>
        (RadicleScriptHost)Host(HostKind.Radicle, members);

    [Theory]
    [InlineData(16, "First", 0, 2)]
    [InlineData(16, "Second", 0, 1)]
    [InlineData(2, "Run", 1, 2)]
    public void BudgetSlicesDoNotRepeatNativeEffectsOrLoseReturnSlots(int stepBudget, string function, int records, int parked)
    {
        var host = new RadicleScriptHost(Gate(), ConformanceScripts.Compile(new[] { ("Review", Budgeted) }).Values,
            stepBudget: stepBudget);
        Track(host);
        var calls = 0;
        var values = new List<long>();
        host.RegisterNative(new NativeId("Review", "Count"), _ => { calls++; return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Review", "Record"), args => { values.Add(args[0].Integer); return PapyrusValue.None; });
        var instance = Ready(host);

        var result = host.RunEvent(instance, function);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(1, calls);
        Assert.Equal(records, values.Count);
        if (records == 1) Assert.Equal(7, values[0]);
        Assert.Equal(parked, host.Stats.Parked);
        Assert.Equal(0, host.Stats.Dropped);
        Assert.Equal(0, host.RunStep(100));
    }

    [Fact]
    public void DepthExhaustionReturnsItsDedicatedStopReason()
    {
        var host = RadicleHost("Function Recurse()\n  Recurse()\nEndFunction\n");
        var result = host.RunEvent(Ready(host), "Recurse");
        Assert.Equal(VmStopReason.FrameDepthExceeded, result.Reason);
    }

    [Fact]
    public void ParkLimitsBelongToEachEventInstance()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, Gate(),
            new ScriptSpec("Spin", ConformanceScripts.Spin)));
        var first = host.Attach("Spin");
        var second = host.Attach("Spin");
        Assert.True(host.Initialize(first).Completed);
        Assert.True(host.Initialize(second).Completed);
        foreach (var instance in new[] { first, second })
        {
            var result = host.RunEvent(instance, "Run");
            Assert.Equal(VmStopReason.BudgetExhausted, result.Reason);
            Assert.Contains("dropped", result.Message!, StringComparison.Ordinal);
        }
        Assert.Equal(2, host.Stats.Dropped);
        Assert.Equal(14, host.Stats.Parked);
        Assert.Equal(0, host.Stats.Ready);
    }

    [Fact]
    public void AutoPropertyWritesOnAnotherInstanceUseItsVariableWithoutARefusal()
    {
        var host = RadicleHost("Int Property Value Auto",
            "Function Poke(Review other)\n  other.Value = 4\nEndFunction\n",
            "Int Function Peek(Review other)\n  Return other.Value\nEndFunction\n");
        var instance = Ready(host);
        var other = PapyrusValue.FromObject(Ready(host));

        var poked = host.RunEvent(instance, "Poke", other);
        var peeked = host.RunEvent(instance, "Peek", other);

        Assert.True(poked.Completed, TestHosts.Describe(host, poked));
        Assert.True(peeked.Completed, TestHosts.Describe(host, peeked));
        Assert.Equal(4, peeked.Value.Integer);
        Assert.Equal(0, host.Stats.NativeTargetRefusals);
    }
}

public class VmadValueBinderTests
{
    [Fact]
    public void ReviewObjectBindingRetainsAnEngineReferenceInsteadOfAString()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Target", "Object", Object: "000800:Quests.esp"),
        });
        var property = Assert.Single(report.Properties);
        Assert.Equal(PapyrusValueKind.Object, property.Value.Kind);
        Assert.Equal("000800:Quests.esp", Assert.IsType<EngineObjectReference>(property.Value.Reference).Identity);
        Assert.Null(property.Value.Text);
        Assert.Equal(1, report.Bound);
    }

    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("000800:Quests.esp", "000A00");
    private static readonly PapyrusOwnerId Other = PapyrusOwnerId.ForPlacedReference("000800:Quests.esp", "000A01");

    [Fact]
    public void ScalarShapesBind()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Count", "Int", Integer: 7),
            new VmadValueShape("Scale", "Float", Real: 1.5),
            new VmadValueShape("Enabled", "Bool", Boolean: true),
            new VmadValueShape("Label", "String", Text: "hello"),
        });

        Assert.True(report.Clean);
        Assert.Equal(4, report.Bound);
        Assert.Equal(0, report.Unsupported);
        Assert.Equal(7, report.Properties.Single(property => property.Name == "Count").Value.Integer);
        Assert.Equal("hello", report.Properties.Single(property => property.Name == "Label").Value.Text);
    }

    [Fact]
    public void AnObjectWithNoReferenceBindsAsNoneAtTopLevelAndInArrays()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Dangling", "Object"),
            new VmadValueShape("Refs", "Array", ElementCount: 2, ElementType: "Object", Elements: new[]
            {
                new VmadValueShape("", "Object", Object: "000800:Quests.esp"),
                new VmadValueShape("", "Object"),
            }),
        });

        var dangling = report.Properties.Single(property => property.Name == "Dangling");
        Assert.Equal(BoundKind.Object, dangling.Kind);
        Assert.True(dangling.IsBound);
        Assert.Equal(PapyrusValueKind.None, dangling.Value.Kind);
        Assert.Null(dangling.Value.Reference);
        var refs = report.Properties.Single(property => property.Name == "Refs").Value.Elements!;
        Assert.Equal("000800:Quests.esp", Assert.IsType<EngineObjectReference>(refs[0].Reference).Identity);
        Assert.Equal(PapyrusValueKind.None, refs[1].Kind);
        Assert.Equal(2, report.Bound);
        Assert.Equal(0, report.Unsupported);
    }

    [Fact]
    public void ABlankObjectReferenceIsStillRefused()
    {
        var report = VmadValueBinder.Bind(Owner, new[] { new VmadValueShape("Blank", "Object", Object: " ") });

        Assert.Equal(BoundKind.Unsupported, Assert.Single(report.Properties).Kind);
        Assert.Equal(1, report.Unsupported);
    }

    [Fact]
    public void AnObjectWithoutAnAliasBinds()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Target", "Object", Object: "000800:Quests.esp"),
        });

        Assert.Equal(BoundKind.Object, Assert.Single(report.Properties).Kind);
        Assert.Equal(1, report.Bound);
    }

    [Fact]
    public void AnAliasBoundObjectIsExplicitAndNotDefaulted()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Target", "Object", HasAlias: true, Object: "000800:Quests.esp"),
        });

        var property = Assert.Single(report.Properties);
        Assert.Equal(BoundKind.Unsupported, property.Kind);
        Assert.False(property.IsBound);
        Assert.Contains("alias", property.Reason!, StringComparison.Ordinal);
        Assert.Equal(0, report.SilentlyDefaulted);
        Assert.Single(report.UnsupportedShapes);
    }

    [Fact]
    public void ArrayAndStructShapesAreExplicitWithTheirElementCount()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Items", "Array", ElementCount: 3),
            new VmadValueShape("Pair", "Struct", ElementCount: 2),
        });

        Assert.Equal(2, report.Unsupported);
        Assert.Contains("3 elements", string.Join(" ", report.UnsupportedShapes), StringComparison.Ordinal);
        Assert.Contains("2 members", string.Join(" ", report.UnsupportedShapes), StringComparison.Ordinal);
        Assert.All(report.Properties, property => Assert.Equal(BoundKind.Unsupported, property.Kind));
    }

    [Fact]
    public void AStructBindsItsMembersAsOneValue()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Config", "Struct", ElementCount: 3, Members: new[]
            {
                new VmadValueShape("Speed", "Int", Integer: 7),
                new VmadValueShape("Label", "String", Text: "go"),
                new VmadValueShape("Target", "Object", Object: "000800:Quests.esp"),
            }),
        });

        var property = Assert.Single(report.Properties);
        Assert.Equal(BoundKind.Struct, property.Kind);
        Assert.True(property.IsBound);
        Assert.Equal(1, report.Bound);
        Assert.Equal(PapyrusValueKind.Struct, property.Value.Kind);
        Assert.Equal(7, property.Value.Members!["speed"].Integer);
        Assert.Equal("go", property.Value.Members["Label"].Text);
        Assert.Equal("000800:Quests.esp", Assert.IsType<EngineObjectReference>(property.Value.Members["TARGET"].Reference).Identity);
    }

    [Fact]
    public void AStructMemberCanBeANestedStructOrAScalarArray()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Outer", "Struct", ElementCount: 2, Members: new[]
            {
                new VmadValueShape("Inner", "Struct", ElementCount: 1, Members: new[] { new VmadValueShape("Depth", "Int", Integer: 2) }),
                new VmadValueShape("Counts", "Array", ElementCount: 2, ElementType: "Int", Elements: new[]
                {
                    new VmadValueShape("", "Int", Integer: 4), new VmadValueShape("", "Int", Integer: 9),
                }),
            }),
        });

        var outer = Assert.Single(report.Properties).Value;
        Assert.Equal(2, outer.Members!["Inner"].Members!["Depth"].Integer);
        Assert.Equal(new long[] { 4, 9 }, outer.Members["Counts"].Elements!.Select(item => item.Integer).ToArray());
    }

    [Fact]
    public void AStructWithAnUnbindableMemberOrNoMembersIsRefusedWhole()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Aliased", "Struct", ElementCount: 2, Members: new[]
            {
                new VmadValueShape("Speed", "Int", Integer: 7),
                new VmadValueShape("Link", "Object", HasAlias: true, Object: "000800:Quests.esp"),
            }),
            new VmadValueShape("Empty", "Struct", ElementCount: 0),
            new VmadValueShape("Short", "Struct", ElementCount: 2, Members: new[] { new VmadValueShape("Speed", "Int", Integer: 7) }),
        });

        Assert.Equal(0, report.Bound);
        Assert.All(report.Properties, property => Assert.Equal(BoundKind.Unsupported, property.Kind));
        Assert.All(report.Properties, property => Assert.Equal(PapyrusValueKind.None, property.Value.Kind));
    }

    [Fact]
    public void AStructMemberWithNoObjectReferenceBindsAsNone()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Unset", "Struct", ElementCount: 1, Members: new[] { new VmadValueShape("Link", "Object") }),
        });

        var property = Assert.Single(report.Properties);
        Assert.Equal(BoundKind.Struct, property.Kind);
        Assert.Equal(PapyrusValueKind.None, property.Value.Members!["Link"].Kind);
    }

    [Fact]
    public void AStructArrayBindsEachElementsMembersIncludingNamedStructTypeNames()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Rows", "Array", ElementCount: 2, ElementType: "Struct", Elements: new[]
            {
                new VmadValueShape("", "Struct", ElementCount: 1, Members: new[] { new VmadValueShape("Speed", "Int", Integer: 7) }),
                new VmadValueShape("", "Struct", ElementCount: 1, Members: new[] { new VmadValueShape("Speed", "Int", Integer: 9) }),
            }),
            new VmadValueShape("Named", "Array", ElementCount: 1, ElementType: "QuestScript#Config", Elements: new[]
            {
                new VmadValueShape("", "Struct", ElementCount: 1, Members: new[] { new VmadValueShape("Speed", "Int", Integer: 7) }),
            }),
        });

        var rows = report.Properties.Single(property => property.Name == "Rows");
        Assert.Equal(BoundKind.Array, rows.Kind);
        Assert.Equal(new long[] { 7, 9 }, rows.Value.Elements!.Select(item => item.Members!["speed"].Integer).ToArray());
        var named = report.Properties.Single(property => property.Name == "Named");
        Assert.Equal(BoundKind.Array, named.Kind);
        Assert.Equal(new long[] { 7 }, named.Value.Elements!.Select(item => item.Members!["speed"].Integer).ToArray());
        Assert.Equal(2, report.Bound);
    }

    [Fact]
    public void ANulInsideAStructMemberRefusesTheStructBeforeRadicle()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Config", "Struct", ElementCount: 1, Members: new[] { new VmadValueShape("Label", "String", Text: "a\0b") }),
        });

        var property = Assert.Single(report.Properties);
        Assert.Equal(BoundKind.Unsupported, property.Kind);
        Assert.Contains("embedded NUL", property.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AVariableShapeIsExplicit()
    {
        var report = VmadValueBinder.Bind(Owner, new[] { new VmadValueShape("Anything", "Variable") });

        Assert.Contains("Variable", Assert.Single(report.Properties).Reason!, StringComparison.Ordinal);
        Assert.Equal(1, report.Unsupported);
    }

    [Fact]
    public void EveryPropertyStaysOwnerLocal()
    {
        var first = VmadValueBinder.Bind(Owner, new[] { new VmadValueShape("Count", "Int", Integer: 1) });
        var second = VmadValueBinder.Bind(Other, new[] { new VmadValueShape("Count", "Int", Integer: 2) });

        Assert.Equal(Owner, Assert.Single(first.Properties).Owner);
        Assert.Equal(Other, Assert.Single(second.Properties).Owner);
        Assert.Equal(1, first.Properties[0].Value.Integer);
        Assert.Equal(2, second.Properties[0].Value.Integer);
    }

    [Fact]
    public void NoSupportedValueIsSilentlyDefaultedAndTheReportIsDeterministic()
    {
        var shapes = new List<VmadValueShape>
        {
            new("Zeta", "Array", ElementCount: 1),
            new("Alpha", "Int", Integer: 4),
            new("Beta", "Object", HasAlias: true),
            new("Gamma", "Unknown"),
        };

        var report = VmadValueBinder.Bind(Owner, shapes);
        var shuffled = VmadValueBinder.Bind(Owner, shapes.AsEnumerable().Reverse());

        Assert.True(report.Clean);
        Assert.Equal(0, report.SilentlyDefaulted);
        Assert.Equal(1, report.Bound);
        Assert.Equal(3, report.Unsupported);
        Assert.Equal(report.Properties.Count, report.Bound + report.Unsupported);
        Assert.Equal(report.ToReport(), shuffled.ToReport());
        Assert.Equal(report.Digest(), shuffled.Digest());
    }

    [Fact]
    public void TheAdapterReportsWhatRadicleBindsForTheSameShapes()
    {
        var ours = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Count", "Int", Integer: 7),
            new VmadValueShape("Scale", "Float", Real: 1.5),
            new VmadValueShape("Enabled", "Bool", Boolean: true),
            new VmadValueShape("Label", "String", Text: "hello"),
            new VmadValueShape("Target", "Object", Object: "000800:Quests.esp"),
            new VmadValueShape("Bound", "Object", HasAlias: true, Object: "000800:Quests.esp"),
            new VmadValueShape("Items", "Array", ElementCount: 3),
            new VmadValueShape("Anything", "Variable"),
        });
        var radicle = Radicle.Interop.VmadBinder.Bind(
            Radicle.Interop.VmadOwner.ForPlacedReference("000800:Quests.esp", "000A00"),
            new[]
            {
                new Radicle.Interop.VmadShape("Count", "Int", Integer: 7),
                new Radicle.Interop.VmadShape("Scale", "Float", Real: 1.5),
                new Radicle.Interop.VmadShape("Enabled", "Bool", Boolean: true),
                new Radicle.Interop.VmadShape("Label", "String", Text: "hello"),
                new Radicle.Interop.VmadShape("Target", "Object", Object: "000800:Quests.esp"),
                new Radicle.Interop.VmadShape("Bound", "Object", HasAlias: true, Object: "000800:Quests.esp"),
                new Radicle.Interop.VmadShape("Items", "Array", ElementCount: 3),
                new Radicle.Interop.VmadShape("Anything", "Variable"),
            });

        Assert.Equal(radicle.Bound, ours.Bound);
        Assert.Equal(radicle.Unsupported, ours.Unsupported);
        Assert.Equal(radicle.UnsupportedShapes, ours.UnsupportedShapes);
        Assert.Equal(radicle.Properties.Select(property => (property.Name, property.Kind.ToString(), property.Reason)),
            ours.Properties.Select(property => (property.Name, property.Kind.ToString(), property.Reason)));
        Assert.Equal(1.5f, (float)ours.Properties.Single(property => property.Name == "Scale").Value.Real);
        Assert.True(ours.Properties.Single(property => property.Name == "Enabled").Value.Flag);
        Assert.Equal("hello", ours.Properties.Single(property => property.Name == "Label").Value.Text);
        Assert.All(radicle.Properties, property => Assert.Equal(Owner.Key, property.OwnerKey));
        Assert.All(ours.Properties, property => Assert.Equal(Owner, property.Owner));
    }

    [Fact]
    public void ValuesOutsideTheSingleWidthPapyrusTypesAreRefused()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Big", "Int", Integer: 2147483648L),
            new VmadValueShape("Fine", "Int", Integer: 2147483647L),
            new VmadValueShape("Tenth", "Float", Real: 0.1d),
            new VmadValueShape("Half", "Float", Real: 1.5d),
        });
        Assert.Equal(2, report.Bound);
        Assert.Equal(2, report.Unsupported);
        Assert.Equal(new[] { "Big", "Tenth" },
            report.Properties.Where(property => !property.IsBound).Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(2147483647L, report.Properties.Single(property => property.Name == "Fine").Value.Integer);
    }

    [Fact]
    public void AShapeWithAnEmbeddedNulIsUnsupportedAndTheRestStillBind()
    {
        var report = VmadValueBinder.Bind(Owner, new[]
        {
            new VmadValueShape("Good", "Int", Integer: 3),
            new VmadValueShape("Bad", "String", Text: "a\0text"),
            new VmadValueShape("Also\0Bad", "Int", Integer: 1),
        });
        Assert.Equal(1, report.Bound);
        Assert.Equal(2, report.Unsupported);
        Assert.Equal(3, report.Properties.Count);
        Assert.False(report.Properties.Single(property => property.Name == "Bad").IsBound);
        Assert.Equal(3, report.Properties.Single(property => property.Name == "Good").Value.Integer);
        Assert.Contains($"{Owner.Key} Bad: the shape carries an embedded NUL", report.UnsupportedShapes);
        Assert.Contains($"{Owner.Key} Also\0Bad: the shape carries an embedded NUL", report.UnsupportedShapes);
    }

    [Fact]
    public void EveryOwnerKindCrossesToRadicleWithTheSameKey()
    {
        var owners = new[]
        {
            PapyrusOwnerId.ForForm("000800:Quests.esp"),
            PapyrusOwnerId.ForPlacedReference("000800:Quests.esp", "000A00"),
            PapyrusOwnerId.ForDynamicReference("000800:Quests.esp", "ff000001"),
            PapyrusOwnerId.ForQuestAlias("000800:Quests.esp", 4),
            PapyrusOwnerId.ForRuntimeInstance("000800:Quests.esp", 9),
        };
        Assert.Equal(Enum.GetValues<PapyrusOwnerKind>().Length, owners.Select(owner => owner.Kind).Distinct().Count());
        foreach (var owner in owners)
        {
            var radicle = Radicle.Interop.VmadBinder.Bind(
                new Radicle.Interop.VmadOwner((Radicle.Interop.Native.PapyrusOwnerKind)owner.Kind, owner.BaseFormKey, owner.Discriminator),
                new[] { new Radicle.Interop.VmadShape("Count", "Int", Integer: 1) });
            Assert.Equal(owner.Key, Assert.Single(radicle.Properties).OwnerKey);
            Assert.Equal(owner, Assert.Single(VmadValueBinder.Bind(owner,
                new[] { new VmadValueShape("Count", "Int", Integer: 1) }).Properties).Owner);
        }
    }
}

public class RadicleHostAdapterTests
{
    private const ulong EngineBit = 0x8000000000000000UL;

    private static RadicleValueAdapter Adapter(HostObjectTable? table = null) =>
        new(table ?? new HostObjectTable());

    private sealed class TypeMetadata : IHostTypeMetadata
    {
        public bool ScriptInherits(string script, string required) => false;
        public string? StructMemberType(string structType, string member) =>
            structType == "Quest#Outer" && member == "Nested" ? "Quest#Inner" : null;
    }

    [Fact]
    public void StructMemberTypesComeFromHostMetadata()
    {
        var adapter = new RadicleValueAdapter(new HostObjectTable()) { TypeMetadata = new TypeMetadata() };
        var nested = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue>());
        var outer = PapyrusValue.FromStruct(new Dictionary<string, PapyrusValue> { ["Nested"] = nested });

        var result = Assert.IsType<Radicle.Interop.PapyrusStructValue>(adapter.ToRadicle(outer, "Quest#Outer"));
        Assert.Equal("Quest#Inner", Assert.IsType<Radicle.Interop.PapyrusStructValue>(result.Members["Nested"]).TypeName);
    }

    [Fact]
    public void IntegerOutsideRadicleIntRangeWrapsInsteadOfThrowing()
    {
        var adapter = Adapter();

        Assert.Equal(int.MinValue, Assert.IsType<int>(adapter.ToRadicle(PapyrusValue.FromInt((long)int.MaxValue + 1))));
        Assert.Equal(int.MaxValue, Assert.IsType<int>(adapter.ToRadicle(PapyrusValue.FromInt((long)int.MinValue - 1))));
        Assert.Equal(int.MinValue, Assert.IsType<int>(adapter.ToRadicle(PapyrusValue.FromInt(int.MinValue))));
        Assert.Equal(int.MaxValue, Assert.IsType<int>(adapter.ToRadicle(PapyrusValue.FromInt(int.MaxValue))));
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(int.MaxValue)]
    public void Int32RoundTripsThroughRadicleUnchanged(int number)
    {
        var adapter = Adapter();

        var raw = Assert.IsType<int>(adapter.ToRadicle(PapyrusValue.FromInt(number)));
        Assert.Equal(number, raw);
        Assert.Equal(number, adapter.FromRadicle(raw).Integer);
    }

    [Fact]
    public void FloatNarrowsToSingleAndWidensBack()
    {
        var adapter = Adapter();

        var narrowed = Assert.IsType<float>(adapter.ToRadicle(PapyrusValue.FromFloat(0.1)));
        Assert.Equal((float)0.1, narrowed);

        var widened = adapter.FromRadicle(narrowed);
        Assert.Equal(PapyrusValueKind.Float, widened.Kind);
        Assert.Equal((double)(float)0.1, widened.Real);
    }

    [Fact]
    public void ScalarsRoundTripThroughRadicle()
    {
        var adapter = Adapter();

        Assert.Null(adapter.ToRadicle(PapyrusValue.None));
        Assert.Equal(PapyrusValueKind.None, adapter.FromRadicle(null).Kind);

        Assert.Equal(42, Assert.IsType<int>(adapter.ToRadicle(PapyrusValue.FromInt(42))));
        Assert.Equal(42L, adapter.FromRadicle(42).Integer);

        Assert.Equal(true, Assert.IsType<bool>(adapter.ToRadicle(PapyrusValue.FromBool(true))));
        Assert.True(adapter.FromRadicle(true).Flag);

        Assert.Equal("text", Assert.IsType<string>(adapter.ToRadicle(PapyrusValue.FromString("text"))));
        Assert.Equal("text", adapter.FromRadicle("text").Text);
    }

    [Fact]
    public void EngineObjectRoundTripsThroughBitSixtyThreeHandle()
    {
        var adapter = Adapter();
        var engine = new EngineObjectReference("000123:Quests.esp");

        var raw = Assert.IsType<InteropObjectRef>(adapter.ToRadicle(PapyrusValue.FromObject(engine)));
        Assert.Equal(EngineBit | 1UL, raw.Handle);
        Assert.Equal(string.Empty, raw.Type);
        Assert.Equal(string.Empty, raw.State);

        var back = adapter.FromRadicle(raw);
        Assert.Equal(PapyrusValueKind.Object, back.Kind);
        Assert.Same(engine, back.Reference);
    }

    [Fact]
    public void EngineObjectsInternByIdentityNotRecordEquality()
    {
        var adapter = Adapter();
        var withOwner = new EngineObjectReference(PapyrusOwnerId.ForForm("000123:Quests.esp"));
        var bare = new EngineObjectReference(withOwner.Identity);
        var other = new EngineObjectReference("000456:Quests.esp");
        Assert.NotEqual(withOwner, bare);

        var first = Assert.IsType<InteropObjectRef>(adapter.ToRadicle(PapyrusValue.FromObject(withOwner)));
        var second = Assert.IsType<InteropObjectRef>(adapter.ToRadicle(PapyrusValue.FromObject(bare)));
        var third = Assert.IsType<InteropObjectRef>(adapter.ToRadicle(PapyrusValue.FromObject(other)));

        Assert.Equal(first.Handle, second.Handle);
        Assert.Equal(EngineBit | 1UL, first.Handle);
        Assert.NotEqual(first.Handle, third.Handle);
        Assert.Equal(EngineBit | 2UL, third.Handle);
        Assert.Same(withOwner, adapter.FromRadicle(second).Reference);
    }

    [Fact]
    public void UnregisteredHandlesAreRefused()
    {
        var adapter = Adapter();

        Assert.Throws<KeyNotFoundException>(() => adapter.FromRadicle(new InteropObjectRef(EngineBit | 9UL, "", "")));
        Assert.Throws<KeyNotFoundException>(() => adapter.FromRadicle(new InteropObjectRef(7UL, "", "")));
    }

    [Fact]
    public void UnsupportedTypesAreRefused()
    {
        var adapter = Adapter();

        Assert.Throws<NotSupportedException>(() => adapter.ToRadicle(PapyrusValue.FromObject(new object())));
        Assert.Throws<NotSupportedException>(() => adapter.FromRadicle(1L));
        Assert.Throws<NotSupportedException>(() => adapter.FromRadicle(1.0));
    }

    [Fact]
    public void StatusesMapToVmStopReasons()
    {
        AssertStop(RNative.PapyrusStatus.Ok, VmStopReason.Completed);
        AssertStop(RNative.PapyrusStatus.InstructionBudgetExceeded, VmStopReason.BudgetExhausted);
        AssertStop(RNative.PapyrusStatus.Paused, VmStopReason.Paused);
        AssertStop(RNative.PapyrusStatus.Latent, VmStopReason.Waiting);
        AssertStop(RNative.PapyrusStatus.GateRefused, VmStopReason.GateStopped);
        AssertStop(RNative.PapyrusStatus.CallDepthExceeded, VmStopReason.FrameDepthExceeded);
        AssertStop(RNative.PapyrusStatus.HostError, VmStopReason.NativeFailed);
        AssertStop(RNative.PapyrusStatus.UnknownOpcode, VmStopReason.ModelError);
        AssertStop(RNative.PapyrusStatus.UnsupportedOpcode, VmStopReason.ModelError);
        AssertStop(RNative.PapyrusStatus.FunctionNotFound, VmStopReason.ModelError);
        AssertStop(RNative.PapyrusStatus.InternalError, VmStopReason.ModelError);
    }

    [Fact]
    public void OwnerKindsKeepRadicleOrdinals()
    {
        Assert.Equal((int)PapyrusOwnerKind.Form, (int)RNative.PapyrusOwnerKind.Form);
        Assert.Equal((int)PapyrusOwnerKind.PlacedReference, (int)RNative.PapyrusOwnerKind.PlacedReference);
        Assert.Equal((int)PapyrusOwnerKind.DynamicReference, (int)RNative.PapyrusOwnerKind.DynamicReference);
        Assert.Equal((int)PapyrusOwnerKind.QuestAlias, (int)RNative.PapyrusOwnerKind.QuestAlias);
        Assert.Equal((int)PapyrusOwnerKind.RuntimeInstance, (int)RNative.PapyrusOwnerKind.RuntimeInstance);

        var form = RadicleValueAdapter.OwnerMap(PapyrusOwnerId.ForForm("000123:Fallout4.esm"));
        Assert.Equal(RNative.PapyrusOwnerKind.Form, form.Kind);
        Assert.Equal("000123:Fallout4.esm", form.BaseFormKey);
        Assert.Equal("", form.Discriminator);

        Assert.Equal(RNative.PapyrusOwnerKind.PlacedReference,
            RadicleValueAdapter.OwnerMap(PapyrusOwnerId.ForPlacedReference("000123:Fallout4.esm", "placed")).Kind);
        Assert.Equal(RNative.PapyrusOwnerKind.DynamicReference,
            RadicleValueAdapter.OwnerMap(PapyrusOwnerId.ForDynamicReference("000123:Fallout4.esm", "dynamic")).Kind);
        Assert.Equal(RNative.PapyrusOwnerKind.QuestAlias,
            RadicleValueAdapter.OwnerMap(PapyrusOwnerId.ForQuestAlias("000124:Quests.esp", 2)).Kind);

        var instance = RadicleValueAdapter.OwnerMap(PapyrusOwnerId.ForRuntimeInstance("000125:Quests.esp", 3));
        Assert.Equal(RNative.PapyrusOwnerKind.RuntimeInstance, instance.Kind);
        Assert.Equal("000125:Quests.esp", instance.BaseFormKey);
        Assert.Equal("3", instance.Discriminator);
    }

    private static void AssertStop(RNative.PapyrusStatus status, VmStopReason reason)
    {
        var result = RadicleValueAdapter.StatusMap(status, 7);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(status.ToString(), result.Key);
        Assert.Equal(7, result.Instructions);
        Assert.Equal(PapyrusValueKind.None, result.Value.Kind);
    }
}

public sealed class RadicleStartupStagesTests
{
    private static QuestStartupInput Quest(string name) => new(name, true, Array.Empty<string>(), 0, 0);

    [Fact]
    public void NoInputsIdentifiesNothingWithAnEmptyReport()
    {
        var result = RadicleStartupStages.Identify(Array.Empty<QuestStartupInput>());

        Assert.Empty(result.Stages);
        Assert.Equal((0, 0, string.Empty), (result.Unresolved, result.Refused, result.Report));
    }

    [Fact]
    public void QuestsThatCarryNoStageListAreLeftOutWithoutAskingTheNativeLibrary()
    {
        var result = RadicleStartupStages.Identify(new[] { Quest("A"), Quest("B") });

        Assert.Empty(result.Stages);
        Assert.Equal((0, 0, string.Empty), (result.Unresolved, result.Refused, result.Report));
    }
}

public sealed class GeneratedDispatchHostTests : HostFixture
{
    [Fact]
    public void ScriptsDispatchWiredServicesAndKeepOtherLegacyBindings()
    {
        var faction = TestHosts.Stub("Faction", null,
            "Function ModCrimeGold(Int amount, Bool violent = false) native",
            "Int Function GetCrimeGold() native");
        var sound = TestHosts.Stub("Sound", null, "Int Function Play(ObjectReference source) native");
        var reference = TestHosts.Stub("ObjectReference", null);
        var input = TestHosts.Stub("InputEnableLayer", null,
            "InputEnableLayer Function Create() global native",
            "Function EnableMovement(Bool enabled = true) native");
        var legacy = TestHosts.Stub("Legacy", null, "Int Function Abs(Int value) global native");
        var user = new ScriptSpec("GeneratedUser", "Scriptname GeneratedUser\n" +
            "Faction Property CrimeFaction Auto\nSound Property Noise Auto\nObjectReference Property Source Auto\n" +
            "Int Property Total Auto\nInt Property Played Auto\nEvent OnInit()\n" +
            "  CrimeFaction.ModCrimeGold(12)\n  CrimeFaction.ModCrimeGold(7, true)\n" +
            "  Total = CrimeFaction.GetCrimeGold() + Legacy.Abs(-3)\n" +
            "  Played = Noise.Play(Source)\n  InputEnableLayer layer = InputEnableLayer.Create()\n" +
            "  layer.EnableMovement(false)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), faction, sound, reference, input, legacy, user));
        var factions = new FactionService();
        var layers = new InputLayerService();
        string? playedSound = null;
        string? playedSource = null;
        var av = new AudioVisualService(playSound: (key, source) =>
        {
            playedSound = key;
            playedSource = source;
            return new AudioPlayHandle(42);
        });
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), factions, layers, new InventoryService(), new QuestSceneService(), av, new UiMenuService());
        host.RegisterGeneratedNative(new NativeId("Faction", "ModCrimeGold"), services, NativeTargetKind.EngineObject);
        host.RegisterGeneratedNative(new NativeId("Faction", "GetCrimeGold"), services, NativeTargetKind.EngineObject);
        host.RegisterGeneratedNative(new NativeId("Sound", "Play"), services, NativeTargetKind.EngineObject);
        host.RegisterGeneratedNative(new NativeId("InputEnableLayer", "Create"), services, NativeTargetKind.Static);
        host.RegisterGeneratedNative(new NativeId("InputEnableLayer", "EnableMovement"), services, NativeTargetKind.EngineObject);
        host.RegisterNative(new NativeId("Legacy", "Abs"), args => PapyrusValue.FromInt(Math.Abs(args[0].Integer)));
        var instance = host.Attach("GeneratedUser", new Dictionary<string, PapyrusValue>
        {
            ["CrimeFaction"] = PapyrusValue.FromObject(new EngineObjectReference("000100:Fallout4.esm")),
            ["Noise"] = PapyrusValue.FromObject(new EngineObjectReference("000200:Fallout4.esm")),
            ["Source"] = PapyrusValue.FromObject(new EngineObjectReference("000300:Fallout4.esm")),
        });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.TryReadScalarProperty(instance, "Total", out var total));
        Assert.Equal(22, total);
        Assert.True(host.TryReadScalarProperty(instance, "Played", out var played));
        Assert.Equal(42, played);
        Assert.Equal(12, factions.GetCrimeGold("000100:Fallout4.esm"));
        Assert.Equal(7, factions.GetCrimeGold("000100:Fallout4.esm", violent: true));
        Assert.Equal("000200:Fallout4.esm", playedSound);
        Assert.Equal("000300:Fallout4.esm", playedSource);
        Assert.False(layers.IsControlEnabled(InputLayerFlags.Movement));
    }
    [Fact]
    public void ActorHeadTrackingUsesExplicitFalseArgument()
    {
        var actor = TestHosts.Stub("Actor", null, "Function SetHeadTracking(Bool enabled = true) native");
        var user = new ScriptSpec("TrackingUser", "Scriptname TrackingUser\nActor Property Subject Auto\n" +
            "Event OnInit()\n  Subject.SetHeadTracking(false)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), actor, user));
        var presentation = new ActorPresentationService();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            presentation, new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        host.RegisterGeneratedNative(new NativeId("Actor", "SetHeadTracking"), services, NativeTargetKind.EngineObject);
        var instance = host.Attach("TrackingUser", new Dictionary<string, PapyrusValue>
        {
            ["Subject"] = PapyrusValue.FromObject(new EngineObjectReference("000400:Fallout4.esm")),
        });

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.False(presentation.GetState("000400:Fallout4.esm").HeadTrackingEnabled);
    }

    [Fact]
    public void ReplacingAnOptedInBindingRestoresLegacyDispatch()
    {
        var game = TestHosts.Stub("Game", null, "Bool Function IsFastTravelEnabled() global native");
        var user = new ScriptSpec("FallbackUser", "Scriptname FallbackUser\nBool Property Result Auto\n" +
            "Event OnInit()\n  Result = Game.IsFastTravelEnabled()\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), game, user));
        var world = new WorldQueryService();
        var input = new InputLayerService();
        input.SetFastTravelEnabled(false);
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), input, new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        var id = new NativeId("Game", "IsFastTravelEnabled");
        host.RegisterNative(id, _ => PapyrusValue.FromBool(true));
        host.EnableGeneratedDispatch(services, [id]);
        var generated = host.Attach("FallbackUser");
        Assert.True(host.Initialize(generated).Completed, generated.Failure);
        Assert.True(host.TryReadScalarProperty(generated, "Result", out var selected));
        Assert.Equal(false, selected);

        host.RegisterNative(id, _ => PapyrusValue.FromBool(true));
        var legacy = host.Attach("FallbackUser");
        Assert.True(host.Initialize(legacy).Completed, legacy.Failure);
        Assert.True(host.TryReadScalarProperty(legacy, "Result", out var fallback));
        Assert.Equal(true, fallback);
    }

    [Fact]
    public void AttachedScriptPassedAsArgumentUnwrapsToItsOwnerReference()
    {
        var reference = TestHosts.Stub("ObjectReference", null,
            "Function RemoveAllItems(ObjectReference akTransferTo = None, Bool abKeepOwnership = false) native",
            "Function RemoveItem(Form akItem, Int aiCount = 1, Bool abSilent = false, ObjectReference akOtherContainer = None) native");
        var form = TestHosts.Stub("Form", null);
        var user = new ScriptSpec("ChestScript", "Scriptname ChestScript extends ObjectReference\n" +
            "ObjectReference Property Source Auto\nForm Property Item Auto\nEvent OnInit()\n" +
            "  Source.RemoveItem(Item, 1, true, Self)\n  Source.RemoveAllItems(Self)\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), form, reference, user));
        var inventory = new InventoryService();
        inventory.AddItem("000300:Fallout4.esm", "000500:Fallout4.esm", 3);
        inventory.AddItem("000300:Fallout4.esm", "000600:Fallout4.esm", 2);
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), inventory, new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        host.RegisterGeneratedNative(new NativeId("ObjectReference", "RemoveItem"), services, NativeTargetKind.EngineObject);
        host.RegisterGeneratedNative(new NativeId("ObjectReference", "RemoveAllItems"), services, NativeTargetKind.EngineObject);
        var instance = host.Attach("ChestScript", new Dictionary<string, PapyrusValue>
        {
            ["Source"] = PapyrusValue.FromObject(new EngineObjectReference("000300:Fallout4.esm")),
            ["Item"] = PapyrusValue.FromObject(new EngineObjectReference("000500:Fallout4.esm")),
        }, PapyrusOwnerId.ForPlacedReference("000700:Fallout4.esm", "000800:Fallout4.esm"));

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.Equal(3, inventory.GetItemCount("000800:Fallout4.esm", "000500:Fallout4.esm"));
        Assert.Equal(2, inventory.GetItemCount("000800:Fallout4.esm", "000600:Fallout4.esm"));
        Assert.Equal(0, inventory.GetItemCount("000300:Fallout4.esm", "000500:Fallout4.esm"));
    }

    [Fact]
    public void PlacedReferencePassedAsInventoryItemIsRefusedLikeLegacy()
    {
        var reference = TestHosts.Stub("ObjectReference", "Form",
            "Function AddItem(Form akItem, Int aiCount = 1, Bool abSilent = false) native",
            "Int Function GetItemCount(Form akItem = None) native");
        var form = TestHosts.Stub("Form", null);
        var user = new ScriptSpec("ItemUser", "Scriptname ItemUser extends ObjectReference\n" +
            "ObjectReference Property Source Auto\n" +
            "ObjectReference Property PlacedItem Auto\n" +
            "ObjectReference Property DynamicItem Auto\n" +
            "Form Property Item Auto\n" +
            "Int Property PlacedCount Auto\n" +
            "Int Property DynamicCount Auto\n" +
            "Int Property ItemCount Auto\n" +
            "Int Property Total Auto\n" +
            "Event OnInit()\n" +
            "  Source.AddItem(PlacedItem, 1, true)\n" +
            "  Source.AddItem(DynamicItem, 1, true)\n" +
            "  Source.AddItem(Item, 2, true)\n" +
            "  PlacedCount = Source.GetItemCount(PlacedItem)\n" +
            "  DynamicCount = Source.GetItemCount(DynamicItem)\n" +
            "  ItemCount = Source.GetItemCount(Item)\n" +
            "  Total = Source.GetItemCount()\n" +
            "EndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), form, reference, user));
        var inventory = new InventoryService();
        inventory.AddItem("000300:Fallout4.esm", "000600:Fallout4.esm", 5);
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), inventory, new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        host.RegisterGeneratedNative(new NativeId("ObjectReference", "AddItem"), services, NativeTargetKind.EngineObject);
        host.RegisterGeneratedNative(new NativeId("ObjectReference", "GetItemCount"), services, NativeTargetKind.EngineObject);
        var instance = host.Attach("ItemUser", new Dictionary<string, PapyrusValue>
        {
            ["Source"] = PapyrusValue.FromObject(new EngineObjectReference("000300:Fallout4.esm")),
            ["PlacedItem"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000500:Fallout4.esm", "000500:Fallout4.esm"))),
            ["DynamicItem"] = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForDynamicReference("000500:Fallout4.esm", "Ref:Ref_A"))),
            ["Item"] = PapyrusValue.FromObject(new EngineObjectReference("000700:Fallout4.esm")),
        }, PapyrusOwnerId.ForPlacedReference("000800:Fallout4.esm", "000900:Fallout4.esm"));

        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.Equal(0, inventory.GetItemCount("000300:Fallout4.esm", "000500:Fallout4.esm"));
        Assert.Equal(2, inventory.GetItemCount("000300:Fallout4.esm", "000700:Fallout4.esm"));
        Assert.True(host.TryReadScalarProperty(instance, "PlacedCount", out var placed));
        Assert.Equal(0, placed);
        Assert.True(host.TryReadScalarProperty(instance, "DynamicCount", out var dynamic));
        Assert.Equal(0, dynamic);
        Assert.True(host.TryReadScalarProperty(instance, "ItemCount", out var item));
        Assert.Equal(2, item);
        Assert.True(host.TryReadScalarProperty(instance, "Total", out var total));
        Assert.Equal(7, total);
    }

    [Fact]
    public void APlacedReferenceWithoutABaseKeyIsRefusedAsAnInventoryItemByItsOwnerKind()
    {
        var inventory = new InventoryService();
        inventory.AddItem("000300:Fallout4.esm", "000500:Fallout4.esm", 5);
        var source = EngineValue.FromReference(new EngineRefHandle("000300:Fallout4.esm"));
        var placed = EngineValue.FromReference(new EngineRefHandle("000500:Fallout4.esm", null, 0, FormOwner: false));
        var form = EngineValue.FromReference(new EngineRefHandle("000500:Fallout4.esm", null, 0, FormOwner: true));

        InventoryNatives.AddItem(inventory, source, placed, 2, true);
        InventoryNatives.RemoveItem(inventory, source, placed, 3, true);

        Assert.Equal(5, inventory.GetItemCount("000300:Fallout4.esm", "000500:Fallout4.esm"));
        Assert.Equal(0, InventoryNatives.GetItemCount(inventory, source, placed));
        Assert.Equal(5, InventoryNatives.GetItemCount(inventory, source, form));
    }

    private const string GatedKey = "system.gated_probe";
    private const string GatedReason = "bound to the faction crime gold service";
    private const string GatedFaction = "000100:Fallout4.esm";
    private static readonly NativeId GatedMod = new("Faction", "ModCrimeGold");
    private static readonly NativeId GatedGet = new("Faction", "GetCrimeGold");

    private static readonly GameplayNativeFamily[] GatedFamilies =
    {
        new("faction-crime", "Garden.Interaction", GatedKey, GatedMod),
        new("faction-crime", "Garden.Interaction", GatedKey, GatedGet),
    };

    private RadicleScriptHost GatedHost(EvidenceGate gate) =>
        (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Faction", null,
                "Function ModCrimeGold(Int amount, Bool violent = false) native",
                "Int Function GetCrimeGold() native"),
            new ScriptSpec("GatedUser", "Scriptname GatedUser\nFaction Property CrimeFaction Auto\nInt Property Total Auto\n" +
                "Event OnInit()\n  CrimeFaction.ModCrimeGold(12)\n  Total = CrimeFaction.GetCrimeGold()\nEndEvent\n")));

    private static EngineServicesContainer GatedServices(FactionService factions)
    {
        var world = new WorldQueryService();
        return new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), factions, new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
    }

    private static ScriptInstance GatedUser(RadicleScriptHost host) => host.Attach("GatedUser", new Dictionary<string, PapyrusValue>
    {
        ["CrimeFaction"] = PapyrusValue.FromObject(new EngineObjectReference(GatedFaction)),
    });

    private static AdapterReport LegacyGatedBind(RadicleScriptHost host, EvidenceGate gate) =>
        global::OpenCommonwealth.Services.Papyrus.Natives.NativeBinding.Bind(host, gate, GatedKey, GatedReason, NativeTargetKind.EngineObject, null,
            GatedFamilies.Select(family => new global::OpenCommonwealth.Services.Papyrus.Natives.NativeBinding.Native(family, (_, _) => PapyrusValue.None)).ToArray());

    [Fact]
    public void GatedGeneratedBindRunsTheGeneratedBodiesAndReportsLikeTheLegacyBind()
    {
        var legacyGate = TestHosts.DefaultGate();
        var legacy = LegacyGatedBind(GatedHost(legacyGate), legacyGate);
        var gate = TestHosts.DefaultGate();
        var host = GatedHost(gate);
        var factions = new FactionService();

        var report = host.BindGeneratedNatives(gate, GatedServices(factions), GatedKey, GatedReason, NativeTargetKind.EngineObject, null, GatedFamilies);

        Assert.Equal(legacy.ToReport(), report.ToReport());
        Assert.Equal((2, 0), (report.Bound, report.Unbound));
        Assert.Equal(1, gate.Stops[GatedKey]);
        Assert.Equal(legacyGate.Stops[GatedKey], gate.Stops[GatedKey]);
        var instance = GatedUser(host);
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.Equal(12, factions.GetCrimeGold(GatedFaction));
        Assert.True(host.TryReadScalarProperty(instance, "Total", out var total));
        Assert.Equal(12, total);
    }

    [Fact]
    public void GatedGeneratedBindPreservesAnExistingRegistrationAndReportsTheConflictLikeLegacy()
    {
        var legacyGate = TestHosts.DefaultGate();
        var legacyHost = GatedHost(legacyGate);
        Assert.True(legacyHost.TryRegisterNative(GatedMod, (_, _) => PapyrusValue.None, NativeTargetKind.EngineObject));
        var legacy = LegacyGatedBind(legacyHost, legacyGate);
        var gate = TestHosts.DefaultGate();
        var host = GatedHost(gate);
        var preserved = new int[1];
        Assert.True(host.TryRegisterNative(GatedMod, (_, _) => { preserved[0]++; return PapyrusValue.None; }, NativeTargetKind.EngineObject));
        var factions = new FactionService();

        var report = host.BindGeneratedNatives(gate, GatedServices(factions), GatedKey, GatedReason, NativeTargetKind.EngineObject, null, GatedFamilies);

        Assert.Equal(legacy.ToReport(), report.ToReport());
        Assert.Equal((1, 1), (report.Bound, report.Unbound));
        Assert.Equal(AdapterState.Conflict, report.Natives[0].State);
        Assert.Equal("registration conflict: the existing handler was preserved", report.Natives[0].Reason);
        Assert.Equal(AdapterState.Bound, report.Natives[1].State);
        var instance = GatedUser(host);
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.Equal(1, preserved[0]);
        Assert.Equal(0, factions.GetCrimeGold(GatedFaction));
        Assert.True(host.TryReadScalarProperty(instance, "Total", out var total));
        Assert.Equal(0, total);
    }

    [Fact]
    public void AGeneratedRegistrationIsFirstWinsAndAnUnregisteredNativeFailsTheCall()
    {
        var host = GatedHost(TestHosts.DefaultGate());
        var factions = new FactionService();
        var services = GatedServices(factions);

        Assert.True(host.TryRegisterGeneratedNative(GatedMod, services, NativeTargetKind.EngineObject));
        Assert.False(host.TryRegisterGeneratedNative(GatedMod, services, NativeTargetKind.EngineObject));
        Assert.True(host.IsNativeRegistered(GatedMod));
        Assert.False(host.IsNativeRegistered(GatedGet));

        var instance = GatedUser(host);
        Assert.False(host.Initialize(instance).Completed);
        Assert.Contains("Faction.GetCrimeGold", instance.Failure);
        Assert.Equal(12, factions.GetCrimeGold(GatedFaction));
    }

    [Fact]
    public void ARadicleBuiltInAnswersItselfWhileAnUnregisteredNativeIsReportedAsUnbound()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("Math", null, "Int Function floor(Float afValue) native global"),
            TestHosts.Stub("Gone", null, "Function Vanish() native global"),
            new ScriptSpec("BuiltInUser", "Scriptname BuiltInUser\n" +
                "Int Property Floored Auto\n" +
                "Function Go()\n" +
                "  Floored = Math.floor(2.75)\n" +
                "  Gone.Vanish()\n" +
                "EndFunction\n")));
        var floor = new NativeId("Math", "floor");
        host.RegisterNative(floor, _ => PapyrusValue.FromInt(99));
        Assert.False(host.IsNativeRegistered(floor));
        var instance = host.Attach("BuiltInUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        var result = host.RunEvent(instance, "Go");

        Assert.False(result.Completed);
        Assert.True(host.TryReadScalarProperty(instance, "Floored", out var floored));
        Assert.Equal(2, floored);
        var unbound = Assert.Single(host.UnboundNatives, native => native.Script.Equals("Gone", StringComparison.OrdinalIgnoreCase)
            && native.Function.Equals("Vanish", StringComparison.OrdinalIgnoreCase));
        Assert.True(unbound.Hits >= 1);
        Assert.DoesNotContain(host.UnboundNatives, native => native.Script.Equals("Math", StringComparison.OrdinalIgnoreCase));
    }
}

public static class SampleCompatibilityTargets
{
    [PapyrusNative("Stacked", "Add")]
    [CtdaCondition(9002, "StackedAdd")]
    [ConsoleCommand("stacked_add", Alias = "stacked_alias")]
    public static int StackedAdd(int left, int right) => left + right;

    [PapyrusNative("TestGame", "AddInts", IsGlobal = true)]
    public static int AddInts(int left, int right) => left + right;

    [PapyrusNative("TestActor", "GetDifficulty")]
    public static int GetDifficulty(IActorStateService actorState) => actorState.GetDifficulty();

    [PapyrusNative("TestDefaults", "FormatGreeting")]
    public static string FormatGreeting(string name, string prefix = "Hello") => $"{prefix}, {name}!";

    [PapyrusNative("TestStub", "UnwiredNative", IsUnimplementedStub = true)]
    public static int UnwiredNative(string target) =>
        StrictRefusal.ReturnUnimplemented<int>(CompatibilitySurfaceKind.PapyrusNative, "TestStub.UnwiredNative", target);

    [CtdaCondition(9001, "TestGetStage", FirstParamIsQuest = true)]
    public static double EvaluateQuestStage(IQuestSceneService questScenes, string questKey) =>
        questScenes.GetQuestStage(questKey);

    [ConsoleCommand("test_echo", Alias = "te", Usage = "test_echo <message>")]
    public static string EchoCommand(string message) => message;

    [ConsoleCommand("test_water", RequiresTarget = false)]
    public static double SampleWaterDepth(IWaterSurfaceHost waterHost, EngineVector3 position) =>
        waterHost.SampleWaterAt(position).Depth;

    [PapyrusNative("ReceiverProbe", "Combine")]
    public static EngineValue Combine([PapyrusReceiver] EngineValue self, PapyrusNativeContext context, IEngineServices services, EngineValue value) =>
        EngineValue.FromInt(self.AsInt64() + context.Receiver.AsInt64() + value.AsInt64() + (ReferenceEquals(context.Services, services) ? 1 : 0));

    [PapyrusNative("ReceiverProbe", "Raw")]
    public static EngineValue Raw([PapyrusReceiver] EngineValue self, IReadOnlyList<EngineValue> values) =>
        EngineValue.FromInt(self.AsInt64() + values.Count);

    [PapyrusNative("ReceiverProbe", "Identity")]
    public static bool Identity(PapyrusNativeContext context) =>
        context.OwnerKind == "QuestAlias" && context.InstanceId == 42 && ReferenceEquals(context.ScriptInstanceContext, IdentityMarker);

    public static readonly object IdentityMarker = new();

    [PapyrusNative("TestUInt", "EchoHighUInt32", IsGlobal = true)]
    public static uint EchoHighUInt32(uint value) => value;
}

public sealed class StubEngineServices :
    IEngineServices,
    IWorldQueryService,
    IWorldMutationService,
    IActorStateService,
    IActorPresentationService,
    IFactionService,
    IInputLayerService,
    IInventoryService,
    IQuestSceneService,
    IAudioVisualService,
    IUiMenuService,
    ILeveledSpawnService,
    IVolumetricLightingService,
    IEnvironmentAtmosphereQuery,
    INpcStateSnapshotSource,
    INavDoorVerdictSink,
    IActorNavHost,
    ICellLightSink,
    IPocketProbeSink,
    IWaterSurfaceHost,
    IGameSaveOrchestrator
{
    private readonly Dictionary<string, EngineValue> _menuValues = new(StringComparer.OrdinalIgnoreCase);

    public int DifficultyValue { get; set; } = 2;
    public Dictionary<string, int> QuestStages { get; } = new(StringComparer.OrdinalIgnoreCase);
    public double WaterDepthValue { get; set; } = 3.5;

    public IWorldQueryService WorldQuery => this;
    public IWorldMutationService WorldMutation => this;
    public IActorStateService ActorState => this;
    public IActorPresentationService ActorPresentation => this;
    public IFactionService Factions => this;
    public IInputLayerService InputLayers => this;
    public IInventoryService Inventory => this;
    public IQuestSceneService QuestScenes => this;
    public IAudioVisualService AudioVisual => this;
    public IUiMenuService UiMenus => this;
    public ILeveledSpawnService? LeveledSpawns => this;
    public IVolumetricLightingService VolumetricLighting => this;

    public bool TryGetService(EngineServiceSlot slot, out object? service)
    {
        if (slot == EngineServiceSlot.VolumetricLighting)
        {
            service = VolumetricLighting;
            return true;
        }
        service = slot switch
        {
            EngineServiceSlot.WorldQuery => WorldQuery,
            EngineServiceSlot.WorldMutation => WorldMutation,
            EngineServiceSlot.ActorState => ActorState,
            EngineServiceSlot.ActorPresentation => ActorPresentation,
            EngineServiceSlot.Faction => Factions,
            EngineServiceSlot.InputLayer => InputLayers,
            EngineServiceSlot.Inventory => Inventory,
            EngineServiceSlot.QuestScene => QuestScenes,
            EngineServiceSlot.AudioVisual => AudioVisual,
            EngineServiceSlot.UiMenu => UiMenus,
            EngineServiceSlot.LeveledSpawn => LeveledSpawns,
            EngineServiceSlot.ScriptHostState => ((IEngineServices)this).ScriptHostState,
            _ => null,
        };
        return service is not null;
    }

    public bool CellExists(string cellKey) => !string.IsNullOrWhiteSpace(cellKey);
    public string? GetCurrentCellKey() => "SanctuaryPrewar";
    public string? GetCurrentWorldspaceKey() => "Prewar";
    public bool TryGetReferencePosition(string refKey, out EngineVector3 position) { position = EngineVector3.Zero; return false; }
    public bool TryGetReferenceTransform(string refKey, out EngineTransform transform) { transform = EngineTransform.Identity; return false; }
    public bool IsReferenceEnabled(string refKey) => true;
    public bool IsReferenceLoaded(string refKey) => true;
    public bool IsDoorLocked(string doorRefKey) => false;
    public int GetLockLevel(string doorRefKey) => 0;
    public bool HasDirectLineOfSight(string sourceRefKey, string targetRefKey) => true;
    public double GetDistance(string fromRefKey, string toRefKey) => 0.0;
    public bool IsPluginInstalled(string pluginName) => string.Equals(pluginName, "Fallout4.esm", StringComparison.OrdinalIgnoreCase);
    public double GetGlobalValue(string globalKey) => 0.0;
    public IReadOnlyList<string> FindReferencesInCell(string cellKey, string? baseFilterKey = null) => Array.Empty<string>();

    public bool SetReferenceEnabled(string refKey, bool enabled, bool fadeIn) => true;
    public bool MoveReferenceTo(string refKey, string targetRefKey, EngineVector3 offset, bool matchRotation) => true;
    public bool MoveReferenceToPosition(string refKey, string cellKey, EngineTransform transform) => true;
    public string? PlaceAtReference(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled) => null;
    public bool DeleteReference(string refKey) => true;
    public bool SetDoorLocked(string doorRefKey, bool locked, bool isLockOperation) => true;
    public bool SetLockLevel(string doorRefKey, int lockLevel) => true;
    public bool SetOpenState(string refKey, bool open, bool immediate) => true;
    public bool SetActivateTextOverride(string refKey, string? text) => true;
    public bool SetGlobalValue(string globalKey, double value) => true;
    public void PreloadTargetArea(string refKey) { }
    public bool ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) => true;

    public bool IsActorAlive(string actorRefKey) => true;
    public bool IsActorDead(string actorRefKey) => false;
    public bool TryGetActorDead(string actorRefKey, out bool dead) { dead = false; return true; }
    public bool IsActorUnconscious(string actorRefKey) => false;
    public bool IsActorBleedingOut(string actorRefKey) => false;
    public bool IsActorInCombat(string actorRefKey) => false;
    public bool IsActorSneaking(string actorRefKey) => false;
    public bool IsActorTalking(string actorRefKey) => false;
    public bool TryGetActorValue(string actorRefKey, string valueName, out ActorValueEntry entry) { entry = default; return false; }
    public bool SetActorValue(string actorRefKey, string valueName, double value) => true;
    public bool ModifyActorValue(string actorRefKey, string valueName, ActorValueModifierKind modifier, double delta) => true;
    public bool DamageActorValue(string actorRefKey, string valueName, double delta) => true;
    public bool RestoreActorValue(string actorRefKey, string valueName, double delta) => true;
    public bool EvaluatePackages(string actorRefKey) => true;
    public bool KillActor(string actorRefKey, string? killerRefKey = null) => true;
    public bool ResurrectActor(string actorRefKey) => true;
    public bool SetPlayerAiDriven(bool aiDriven) => true;
    public int GetDifficulty() => DifficultyValue;

    public bool PlayIdleAnimation(string actorRefKey, string idleKey) => true;
    public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) => true;
    public bool SendAnimationEvent(string refKey, string eventName) => true;
    public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => true;
    public bool ClearLookAtTarget(string actorRefKey) => true;
    public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => true;
    public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) => true;
    public bool ClearExpressionOverride(string actorRefKey) => true;
    public bool AttachHeadPart(string actorRefKey, string headPartKey) => true;
    public bool UpdateBodyPreset(string actorRefKey, string presetJson) => true;

    public bool IsInFaction(string actorRefKey, string factionKey) => false;
    public int GetFactionRank(string actorRefKey, string factionKey) => -1;
    public bool TryGetFactionRank(string actorRefKey, string factionKey, out int rank) { rank = -1; return true; }
    public bool TryGetCrimeFaction(string actorRefKey, out string? factionKey) { factionKey = null; return false; }
    public bool SetCrimeFaction(string actorRefKey, string? factionKey) => true;
    public bool SetFactionRank(string actorRefKey, string factionKey, int rank) => true;
    public bool AddToFaction(string actorRefKey, string factionKey) => true;
    public bool RemoveFromFaction(string actorRefKey, string factionKey) => true;
    public bool AreFactionsAllies(string factionAKey, string factionBKey) => false;
    public bool AreFactionsEnemies(string factionAKey, string factionBKey) => false;
    public bool SetFactionAlly(string factionAKey, string factionBKey, bool oneWay = false) => true;
    public bool SetFactionEnemy(string factionAKey, string factionBKey, bool oneWay = false) => true;
    public int GetCrimeGold(string factionKey, bool violent = false) => 0;
    public bool ModifyCrimeGold(string factionKey, int delta, bool violent = false) => true;

    public int CreateLayer(InputLayerFlags disabledFlags, string ownerTag) => 1;
    public bool ReleaseLayer(int layerId) => true;
    public bool SetLayerFlags(int layerId, InputLayerFlags disabledFlags) => true;
    public bool IsControlEnabled(InputLayerFlags control) => true;
    public InputLayerFlags GetEffectiveDisabledFlags() => InputLayerFlags.None;
    public bool SetCameraSwitchEnabled(int layerId, bool enabled) => true;
    public bool SetLayerControlEnabled(int layerId, InputLayerFlags control, bool enabled) => true;
    public bool SetPlayerMovementEnabled(int layerId, bool enabled) => true;
    public bool SetFastTravelEnabled(bool enabled) => true;
    public bool IsFastTravelEnabled() => true;
    public void ClearAllLayers() { }

    public int GetItemCount(string containerRefKey, string itemKey) => 0;
    public bool AddItem(string containerRefKey, string itemKey, int count, bool silent = false) => true;
    public bool RemoveItem(string containerRefKey, string itemKey, int count, bool silent = false, string? targetContainerRefKey = null) => true;
    public bool RemoveAllItems(string containerRefKey, string? targetContainerRefKey = null, bool keepOwnership = false) => true;
    public bool EquipItem(string actorRefKey, string itemKey, bool preventRemoval = false, bool silent = false) => true;
    public bool UnequipItem(string actorRefKey, string itemKey, bool preventEquip = false, bool silent = false) => true;
    public bool IsItemEquipped(string actorRefKey, string itemKey) => false;
    public IReadOnlyList<InventoryItemEntry> GetInventoryItems(string containerRefKey) => Array.Empty<InventoryItemEntry>();
    public double GetTotalWeight(string containerRefKey) => 0.0;
    public bool HasKeywordInInventory(string containerRefKey, string keywordKey) => false;

    public bool IsQuestRunning(string questKey) => QuestStages.ContainsKey(questKey);
    public bool IsQuestCompleted(string questKey) => false;
    public int GetQuestStage(string questKey) => QuestStages.GetValueOrDefault(questKey, 0);
    public bool IsQuestStageDone(string questKey, int stage) => GetQuestStage(questKey) >= stage;
    public bool StartQuest(string questKey) => true;
    public bool StopQuest(string questKey) => true;
    public bool CompleteQuest(string questKey) => true;
    public bool SetQuestStage(string questKey, int stage) { QuestStages[questKey] = stage; return true; }
    public bool SetObjectiveDisplayed(string questKey, int objectiveIndex, bool displayed, bool force = false) => true;
    public bool SetObjectiveCompleted(string questKey, int objectiveIndex, bool completed) => true;
    public bool ForceAliasToReference(string questKey, string aliasName, string refKey) => true;
    public bool ClearAlias(string questKey, string aliasName) => true;
    public bool StartScene(string sceneKey) => true;
    public bool StopScene(string sceneKey) => true;
    public bool IsScenePlaying(string sceneKey) => false;
    public QuestStageStatus GetQuestStatus(string questKey) => new(questKey, GetQuestStage(questKey), IsQuestRunning(questKey), false, false);

    public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => new(1);
    public bool StopSound(AudioPlayHandle handle) => true;
    public bool SetMusicTypeActive(string musicTypeKey, bool active) => true;
    public bool SetRadioStationActive(string radioRefKey, bool active) => true;
    public bool IsRadioStationActive(string radioRefKey) => false;
    public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0) => true;
    public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds) => true;
    public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => true;
    public bool RemoveImageSpaceModifier(string imodKey) => true;
    public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0) => true;
    public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF) => true;

    public bool IsInMenuMode() => false;
    public bool IsMenuOpen(string menuName) => false;
    public bool OpenMenu(string menuName) => true;
    public bool CloseMenu(string menuName) => true;
    public MenuModalMode GetActiveModalMode() => MenuModalMode.None;
    public void ShowNotification(string text) { }
    public void ShowMessageBox(string text) { }
    public void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default) => onAnswered(0);
    public void ShowTerminalText(string text) { }
    public EngineValue GetMenuValue(string menuName, string memberPath) => _menuValues.GetValueOrDefault(menuName + ":" + memberPath, EngineValue.None);
    public void SetMenuValue(string menuName, string memberPath, EngineValue value) => _menuValues[menuName + ":" + memberPath] = value;
    public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments) => EngineValue.None;

    public IReadOnlyList<LeveledSpawnEntry> ResolveItems(string listKey, int count, ulong seed, int playerLevel, string? placedRefKey, double gameHours) => Array.Empty<LeveledSpawnEntry>();
    public string? ResolveActor(string listKey, int playerLevel, ulong seed, string? placedRefKey, double gameHours) => null;
    public int LevelForPlaced(string? placedRefKey, int playerLevel, double gameHours) => playerLevel;
    public bool CellAttached(string cellKey, int playerLevel, double gameHours) => true;
    public bool CellDetached(string cellKey, double gameHours, bool cleared) => true;

    public VolumetricLightingSnapshot? GetCurrentVolumetricLighting() => null;
    public bool TryGetVolumetricLightingForWeather(string weatherKey, out VolumetricLightingSnapshot? snapshot) { snapshot = null; return false; }
    public bool TryGetVolumetricLighting(string volumetricKey, out VolumetricLightingSnapshot? snapshot) { snapshot = null; return false; }
    public bool RefreshVolumetricLightingForWeather(string weatherKey) => false;
    public void ClearVolumetricLighting() { }

    public WeatherAtmosphereSnapshot GetCurrentAtmosphere() => new("0000015E:Fallout4.esm", 0.25, 10.0, 1000.0, 45.0, 90.0, 80000.0, 0.2, 1200.0, false, 10.5);
    public bool TryGetCurrentWeatherKey(out string? weatherKey) { weatherKey = "0000015E:Fallout4.esm"; return true; }
    public double GetCurrentGameHour() => 10.5;
    public bool InteriorViewActive() => false;

    public bool TryGetNpcSnapshot(string refKey, out NpcStateSnapshot? snapshot) { snapshot = null; return false; }
    public IReadOnlyList<NpcStateSnapshot> CaptureActiveNpcSnapshots() => Array.Empty<NpcStateSnapshot>();
    public void RestoreNpcSnapshots(IReadOnlyList<NpcStateSnapshot> snapshots) { }

    public NavDoorVerdictKind QueryDoorVerdict(string doorFormKey, string? actorRefKey) => NavDoorVerdictKind.Passable;
    public void NotifyDoorStateChanged(string doorFormKey, bool isOpen, bool isLocked) { }
    public void InvalidateNavDoorCache(string? cellKey = null) { }

    public bool TryGetActorPosition(string actorRefKey, out EngineVector3 position) { position = EngineVector3.Zero; return false; }
    public bool TryRequestMoveTo(string actorRefKey, EngineVector3 destination, double speedScale, double arrivalRadius) => true;
    public bool StopMovement(string actorRefKey) => true;
    public bool IsMoving(string actorRefKey) => false;

    public void RegisterCellLights(string cellKey, IReadOnlyList<CellLightDescriptor> lights) { }
    public void UpdateCellLightState(string lightKey, bool enabled, double intensityScale = 1.0) { }
    public void ClearCellLights(string cellKey) { }

    public void RegisterPocketProbes(string cellKey, IReadOnlyList<PocketProbeDescriptor> probes) { }
    public void SetSkyStandInLuminance(double storageLuminance) { }
    public void ResetSkyStandInLuminance() { }
    public void InvalidatePocketProbes(bool interiorOnly) { }

    public WaterSurfaceSample SampleWaterAt(EngineVector3 worldPosition) =>
        new(true, 0.0, WaterDepthValue, EngineVector3.Zero, "DefaultWater");
    public bool TryGetWaterHeight(double worldX, double worldZ, out double height) { height = 0.0; return true; }
    public bool IsSubmerged(EngineVector3 worldPosition) => worldPosition.Y < 0.0;

    public SaveOperationOutcome SaveToSlot(string slotId, string? directory = null) => new(true, slotId);
    public SaveOperationOutcome LoadFromSlot(string slotId, string? directory = null) => new(true, slotId);
    public IReadOnlyList<SaveSlotDescriptor> ListSaveSlots(string? directory = null) => Array.Empty<SaveSlotDescriptor>();
    public bool CanSaveCurrently(out string? refusalReason) { refusalReason = null; return true; }
    public void ResetWorldForNewGame() { }
}

public sealed class CoreAndGeneratorTests
{
    [Fact]
    public void EngineServices_and_all_subsystem_and_boundary_interfaces_resolve_cleanly()
    {
        var services = new StubEngineServices();
        IEngineServices engine = services;

        foreach (EngineServiceSlot slot in Enum.GetValues<EngineServiceSlot>())
        {
            Assert.True(engine.TryGetService(slot, out var resolved));
            Assert.NotNull(resolved);
        }

        Assert.Same(services.WorldQuery, engine.WorldQuery);
        Assert.Same(services.WorldMutation, engine.WorldMutation);
        Assert.Same(services.ActorState, engine.ActorState);
        Assert.Same(services.ActorPresentation, engine.ActorPresentation);
        Assert.Same(services.Factions, engine.Factions);
        Assert.Same(services.InputLayers, engine.InputLayers);
        Assert.Same(services.Inventory, engine.Inventory);
        Assert.Same(services.QuestScenes, engine.QuestScenes);
        Assert.Same(services.AudioVisual, engine.AudioVisual);
        Assert.Same(services.UiMenus, engine.UiMenus);
        Assert.Same(services.LeveledSpawns, engine.LeveledSpawns);
        Assert.Same(services.VolumetricLighting, engine.VolumetricLighting);
        Assert.True(engine.TryGetService(EngineServiceSlot.VolumetricLighting, out var volumetricLighting));
        Assert.Same(services.VolumetricLighting, volumetricLighting);

        Assert.IsAssignableFrom<IEnvironmentAtmosphereQuery>(services);
        Assert.IsAssignableFrom<IVolumetricLightingService>(services);
        Assert.IsAssignableFrom<INpcStateSnapshotSource>(services);
        Assert.IsAssignableFrom<INavDoorVerdictSink>(services);
        Assert.IsAssignableFrom<IActorNavHost>(services);
        Assert.IsAssignableFrom<ICellLightSink>(services);
        Assert.IsAssignableFrom<IPocketProbeSink>(services);
        Assert.IsAssignableFrom<IWaterSurfaceHost>(services);
        Assert.IsAssignableFrom<IGameSaveOrchestrator>(services);
    }

    [Fact]
    public void Core_value_types_parse_and_convert_predictably()
    {
        Assert.True(EngineFormKey.TryParse("00001EA6:Fallout4.esm", out var key));
        Assert.Equal("Fallout4.esm", key.PluginName);
        Assert.Equal(0x1EA6u, key.LocalId);
        Assert.Equal("001EA6:Fallout4.esm", key.ToString());
        Assert.False(EngineFormKey.TryParse("not-a-form-key", out _));

        var v = new EngineVector3(3.0, 4.0, 0.0);
        Assert.Equal(5.0, v.Length, 6);
        Assert.Equal(5.0, v.DistanceTo(EngineVector3.Zero), 6);

        Assert.True(EngineValue.FromBool(true).AsBool());
        Assert.Equal(42L, EngineValue.FromInt(42).AsInt64());
        Assert.Equal(12.5, EngineValue.FromFloat(12.5).AsDouble(), 6);
        Assert.Equal("abc", EngineValue.FromString("abc").AsString());
    }

    [Fact]
    public void StrictRefusal_and_UnimplementedNativeException_fail_closed_and_notify_observers()
    {
        CompatibilitySurfaceKind? observedSurface = null;
        string? observedKey = null;
        void Handler(CompatibilitySurfaceKind surface, string key, string message)
        {
            if (key != "test_mode") return;
            observedSurface = surface;
            observedKey = key;
        }

        StrictRefusal.RefusalObserved += Handler;
        try
        {
            var ex = Assert.Throws<UnimplementedNativeException>(() =>
                StrictRefusal.ThrowUnimplemented(CompatibilitySurfaceKind.ConsoleCommand, "test_mode", "missing host"));
            Assert.Equal(CompatibilitySurfaceKind.ConsoleCommand, ex.Surface);
            Assert.Equal("test_mode", ex.Key);
            Assert.Equal(RefusalReason.Unimplemented, ex.Reason);
            Assert.True(StrictRefusal.IsStrictRefusal(ex));
            Assert.Equal(CompatibilitySurfaceKind.ConsoleCommand, observedSurface);
            Assert.Equal("test_mode", observedKey);
        }
        finally
        {
            StrictRefusal.RefusalObserved -= Handler;
        }
    }

    [Fact]
    public void Generated_registry_enumerates_and_dispatches_all_three_compatibility_surfaces()
    {
        var services = new StubEngineServices { DifficultyValue = 4, WaterDepthValue = 7.25 };
        services.QuestStages["MQ101"] = 110;

        Assert.Equal(14, OpenCwPapyrusTestsGeneratedRegistry.AllEntries.Count);
        Assert.Equal(9, OpenCwPapyrusTestsGeneratedRegistry.PapyrusNatives.Count);
        Assert.Equal(2, OpenCwPapyrusTestsGeneratedRegistry.CtdaConditions.Count);
        Assert.Equal(3, OpenCwPapyrusTestsGeneratedRegistry.ConsoleCommands.Count);

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "testgame",
            "addints",
            null,
            new[] { EngineValue.FromInt(17), EngineValue.FromInt(25) },
            out var addResult));
        Assert.Equal(42L, addResult.AsInt64());

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "TestActor",
            "GetDifficulty",
            services,
            Array.Empty<EngineValue>(),
            out var diffResult));
        Assert.Equal(4L, diffResult.AsInt64());

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "TestDefaults",
            "FormatGreeting",
            null,
            new[] { EngineValue.FromString("Codsworth") },
            out var greetResult));
        Assert.Equal("Hello, Codsworth!", greetResult.AsString());

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchCtdaCondition(
            "testgetstage",
            services,
            new[] { EngineValue.FromString("MQ101") },
            out var ctdaByName));
        Assert.Equal(110.0, ctdaByName.AsDouble(), 6);

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchCtdaConditionById(
            9001,
            services,
            new[] { EngineValue.FromString("MQ101") },
            out var ctdaById));
        Assert.Equal(110.0, ctdaById.AsDouble(), 6);

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchConsoleCommand(
            "te",
            null,
            new[] { EngineValue.FromString("echoed") },
            out var aliasResult));
        Assert.Equal("echoed", aliasResult.AsString());

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchConsoleCommand(
            "test_water",
            services,
            new[] { EngineValue.FromArray(new[] { EngineValue.FromFloat(1.0), EngineValue.FromFloat(2.0), EngineValue.FromFloat(3.0) }) },
            out var waterResult));
        Assert.Equal(7.25, waterResult.AsDouble(), 6);

        Assert.False(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "Missing",
            "Native",
            services,
            Array.Empty<EngineValue>(),
            out _));
    }

    [Fact]
    public void Papyrus_dispatch_passes_receiver_context_services_and_separate_arguments()
    {
        var services = new StubEngineServices();
        var context = new PapyrusNativeContext(EngineValue.FromInt(10), services);
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "ReceiverProbe", "Combine", context, new[] { EngineValue.FromInt(3) }, out var result));
        Assert.Equal(24, result.AsInt64());
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "ReceiverProbe", "Raw", context, new[] { EngineValue.FromInt(1), EngineValue.FromInt(2) }, out result));
        Assert.Equal(12, result.AsInt64());
        var identity = new PapyrusNativeContext(EngineValue.None, services, "QuestAlias", 42, SampleCompatibilityTargets.IdentityMarker);
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "ReceiverProbe", "Identity", identity, Array.Empty<EngineValue>(), out result));
        Assert.True(result.AsBool());
        Assert.Throws<UnimplementedNativeException>(() => OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "ReceiverProbe", "Combine", new PapyrusNativeContext(EngineValue.FromInt(10), null), new[] { EngineValue.FromInt(3) }, out _));
        Assert.False(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "ReceiverProbe", "Missing", context, Array.Empty<EngineValue>(), out result));
        Assert.Equal(EngineValue.None, result);
    }

    [Fact]
    public void Generated_registry_fails_closed_on_missing_service_or_unimplemented_stub()
    {
        var missingServiceEx = Assert.Throws<UnimplementedNativeException>(() =>
            OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
                "TestActor",
                "GetDifficulty",
                null,
                Array.Empty<EngineValue>(),
                out _));
        Assert.Equal(RefusalReason.MissingService, missingServiceEx.Reason);

        var stubEx = Assert.Throws<UnimplementedNativeException>(() =>
            OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
                "TestStub",
                "UnwiredNative",
                null,
                new[] { EngineValue.FromString("player") },
                out _));
        Assert.Equal(RefusalReason.Unimplemented, stubEx.Reason);
        Assert.Equal("TestStub.UnwiredNative", stubEx.Key);
    }

    [Fact]
    public void Generated_uint32_return_preserves_unsigned_high_bit()
    {
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "TestUInt",
            "EchoHighUInt32",
            null,
            new[] { EngineValue.FromInt64(0x80000001L) },
            out var highResult));
        Assert.Equal(0x80000001L, highResult.AsInt64());

        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative(
            "TestUInt",
            "EchoHighUInt32",
            null,
            new[] { EngineValue.FromInt64(0xFFFFFFFFL) },
            out var maxResult));
        Assert.Equal(0xFFFFFFFFL, maxResult.AsInt64());
    }

    [Fact]
    public void EngineValue_AsInt64_handles_finite_range_and_refuses_overflow_or_nonfinite()
    {
        Assert.Equal(42L, EngineValue.FromFloat(42.9).AsInt64());
        Assert.Equal(-42L, EngineValue.FromFloat(-42.9).AsInt64());
        Assert.Equal(long.MinValue, EngineValue.FromFloat(-9.2233720368547758E18).AsInt64());

        double[] invalidFloats =
        {
            double.NaN,
            double.PositiveInfinity,
            double.NegativeInfinity,
            9.2233720368547758E18,
            1e20,
            -1e20,
        };

        foreach (var bad in invalidFloats)
        {
            var ex = Assert.Throws<UnimplementedNativeException>(() => EngineValue.FromFloat(bad).AsInt64());
            Assert.Equal(CompatibilitySurfaceKind.PapyrusNative, ex.Surface);
            Assert.Equal("EngineValue.AsInt64", ex.Key);
            Assert.Equal(RefusalReason.InvalidArgument, ex.Reason);
        }
    }

    [Fact]
    public void CompatibilityDispatch_ArgVector3_only_defaults_on_missing_or_none_with_default()
    {
        var validArgs = new[]
        {
            EngineValue.FromArray(new[]
            {
                EngineValue.FromFloat(1.5),
                EngineValue.FromFloat(-2.5),
                EngineValue.FromFloat(3.5),
            }),
        };
        Assert.Equal(new EngineVector3(1.5, -2.5, 3.5), CompatibilityDispatch.ArgVector3(validArgs, 0, hasDefault: false, "test.vec"));

        Assert.Equal(EngineVector3.Zero, CompatibilityDispatch.ArgVector3(Array.Empty<EngineValue>(), 0, hasDefault: true, "test.vec"));
        Assert.Equal(EngineVector3.Zero, CompatibilityDispatch.ArgVector3(new[] { EngineValue.None }, 0, hasDefault: true, "test.vec"));

        var noneNoDefault = Assert.Throws<UnimplementedNativeException>(() =>
            CompatibilityDispatch.ArgVector3(new[] { EngineValue.None }, 0, hasDefault: false, "test.vec"));
        Assert.Equal(RefusalReason.InvalidArgument, noneNoDefault.Reason);
        Assert.Equal("test.vec", noneNoDefault.Key);
        Assert.Contains("argument 0 is not a 3-element vector", noneNoDefault.Message, StringComparison.Ordinal);

        var wrongScalarWithDefault = Assert.Throws<UnimplementedNativeException>(() =>
            CompatibilityDispatch.ArgVector3(new[] { EngineValue.FromInt(5) }, 0, hasDefault: true, "test.vec"));
        Assert.Equal(RefusalReason.InvalidArgument, wrongScalarWithDefault.Reason);
        Assert.Contains("argument 0 is not a 3-element vector", wrongScalarWithDefault.Message, StringComparison.Ordinal);

        var shortArrayWithDefault = Assert.Throws<UnimplementedNativeException>(() =>
            CompatibilityDispatch.ArgVector3(
                new[] { EngineValue.FromArray(new[] { EngineValue.FromFloat(1.0), EngineValue.FromFloat(2.0) }) },
                0,
                hasDefault: true,
                "test.vec"));
        Assert.Equal(RefusalReason.InvalidArgument, shortArrayWithDefault.Reason);
        Assert.Contains("argument 0 is not a 3-element vector", shortArrayWithDefault.Message, StringComparison.Ordinal);

        var omittedNoDefault = Assert.Throws<UnimplementedNativeException>(() =>
            CompatibilityDispatch.ArgVector3(Array.Empty<EngineValue>(), 0, hasDefault: false, "test.vec"));
        Assert.Equal(RefusalReason.InvalidArgument, omittedNoDefault.Reason);

        var services = new StubEngineServices();
        var dispatchedBad = Assert.Throws<UnimplementedNativeException>(() =>
            OpenCwPapyrusTestsGeneratedRegistry.TryDispatchConsoleCommand(
                "test_water",
                services,
                new[] { EngineValue.FromString("not-a-vector") },
                out _));
        Assert.Equal(RefusalReason.InvalidArgument, dispatchedBad.Reason);
        Assert.Equal("test_water", dispatchedBad.Key);
    }

    [Fact]
    public void CompatibilityDispatch_ArgFormKey_handles_none_or_empty_and_refuses_malformed_values()
    {
        Assert.True(EngineFormKey.TryParse("00001EA6:Fallout4.esm", out var expected));
        Assert.Equal(expected, CompatibilityDispatch.ArgFormKey(new[] { EngineValue.FromString("00001EA6:Fallout4.esm") }, 0, hasDefault: false, "test.form"));

        Assert.Equal(EngineFormKey.Empty, CompatibilityDispatch.ArgFormKey(Array.Empty<EngineValue>(), 0, hasDefault: true, "test.form"));
        Assert.Equal(EngineFormKey.Empty, CompatibilityDispatch.ArgFormKey(new[] { EngineValue.None }, 0, hasDefault: true, "test.form"));
        Assert.Equal(EngineFormKey.Empty, CompatibilityDispatch.ArgFormKey(new[] { EngineValue.None }, 0, hasDefault: false, "test.form"));
        Assert.Equal(EngineFormKey.Empty, CompatibilityDispatch.ArgFormKey(new[] { EngineValue.FromString(string.Empty) }, 0, hasDefault: false, "test.form"));
        Assert.Equal(EngineFormKey.Empty, CompatibilityDispatch.ArgFormKey(new[] { EngineValue.FromString("   ") }, 0, hasDefault: true, "test.form"));

        var omittedNoDefault = Assert.Throws<UnimplementedNativeException>(() =>
            CompatibilityDispatch.ArgFormKey(Array.Empty<EngineValue>(), 0, hasDefault: false, "test.form"));
        Assert.Equal(RefusalReason.InvalidArgument, omittedNoDefault.Reason);

        EngineValue[] invalidValues =
        {
            EngineValue.FromString("not-a-form-key"),
            EngineValue.FromInt(42),
            EngineValue.FromFloat(3.5),
            EngineValue.FromBool(true),
        };

        foreach (var bad in invalidValues)
        {
            var ex = Assert.Throws<UnimplementedNativeException>(() =>
                CompatibilityDispatch.ArgFormKey(new[] { bad }, 0, hasDefault: true, "test.form"));
            Assert.Equal(CompatibilitySurfaceKind.PapyrusNative, ex.Surface);
            Assert.Equal("test.form", ex.Key);
            Assert.Equal(RefusalReason.InvalidArgument, ex.Reason);
            Assert.Contains("argument 0 is not a valid form key", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Stacked_attributes_dispatch_on_every_surface()
    {
        var args = new[] { EngineValue.FromInt(3), EngineValue.FromInt(4) };
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchPapyrusNative("Stacked", "Add", null, args, out var result));
        Assert.Equal(7, result.AsInt64());
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchCtdaCondition("StackedAdd", null, args, out result));
        Assert.Equal(7, result.AsInt64());
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchCtdaConditionById(9002, null, args, out result));
        Assert.Equal(7, result.AsInt64());
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchConsoleCommand("stacked_add", null, args, out result));
        Assert.Equal(7, result.AsInt64());
        Assert.True(OpenCwPapyrusTestsGeneratedRegistry.TryDispatchConsoleCommand("stacked_alias", null, args, out result));
        Assert.Equal(7, result.AsInt64());
    }

    [Fact]
    public void Generator_reports_shared_errors_once_per_overload()
    {
        const string source = """
            using OpenCommonwealth.Core;
            public static class Targets
            {
                [PapyrusNative("Test", "First"), CtdaCondition("First"), ConsoleCommand("first")]
                public static int Bad(ref int value) => value;
                [PapyrusNative("Test", "Second"), ConsoleCommand("second")]
                public static int Bad(ref long value) => (int)value;
                [PapyrusNative("Test", "Stub", IsUnimplementedStub = true), ConsoleCommand("stub", IsUnimplementedStub = true)]
                public static int Stub() => 0;
                [PapyrusNative("", "Bad"), ConsoleCommand("")]
                public static int EmptyKeys() => 0;
            }
            """;
        var (diagnostics, _) = RunCompatibilityGenerator(source);
        var signatures = diagnostics.Where(d => d.Id == "OCW002").ToList();
        Assert.Equal(4, signatures.Count);
        Assert.Equal(2, signatures.Count(d => d.GetMessage().Contains("cannot use ref", StringComparison.Ordinal)));
        Assert.Equal(2, signatures.Count(d => d.GetMessage().Contains("registration key cannot be empty", StringComparison.Ordinal)));
        Assert.Single(diagnostics.Where(d => d.Id == "OCW003"));
    }

    [Fact]
    public void Generator_emits_uint32_via_FromInt64_and_compiles_valid_registrations()
    {
        const string source = """
            using OpenCommonwealth.Core;

            namespace Probe;

            public static class ValidTargets
            {
                [PapyrusNative("Probe", "EchoUInt")]
                public static uint EchoUInt(uint value) => value;

                [PapyrusNative("Probe", "ValidStub", IsUnimplementedStub = true)]
                public static int ValidStub() =>
                    StrictRefusal.ReturnUnimplemented<int>(CompatibilitySurfaceKind.PapyrusNative, "Probe.ValidStub");
            }
            """;

        var (diagnostics, outputCompilation) = RunCompatibilityGenerator(source);
        Assert.Empty(diagnostics);
        Assert.Empty(outputCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var generatedTree = Assert.Single(outputCompilation.SyntaxTrees.Where(t =>
            t.FilePath.EndsWith("GeneratorDiagnosticProbeGeneratedRegistry.g.cs", StringComparison.Ordinal)));
        var generatedText = generatedTree.GetText().ToString();
        Assert.Contains("EngineValue.FromInt64(global::Probe.ValidTargets.EchoUInt(", generatedText, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_reports_OCW001_on_duplicate_keys_and_console_alias_collisions()
    {
        const string source = """
            using OpenCommonwealth.Core;

            namespace Probe;

            public static class DuplicateTargets
            {
                [PapyrusNative("DupScope", "DupMethod")]
                public static int First() => 1;

                [PapyrusNative("dupscope", "dupmethod")]
                public static int Second() => 2;

                [ConsoleCommand("cmd_alpha")]
                public static void Alpha()
                {
                    StrictRefusal.ThrowUnimplemented(CompatibilitySurfaceKind.ConsoleCommand, "cmd_alpha");
                }

                [ConsoleCommand("cmd_zeta", Alias = "cmd_alpha")]
                public static void Zeta()
                {
                    StrictRefusal.ThrowUnimplemented(CompatibilitySurfaceKind.ConsoleCommand, "cmd_zeta");
                }

                [ConsoleCommand("cmd_self", Alias = "CMD_SELF")]
                public static void SelfAlias()
                {
                    StrictRefusal.ThrowUnimplemented(CompatibilitySurfaceKind.ConsoleCommand, "cmd_self");
                }
            }
            """;

        var (diagnostics, _) = RunCompatibilityGenerator(source);
        var ocw001 = diagnostics.Where(d => d.Id == "OCW001").ToList();
        Assert.Equal(3, ocw001.Count);
        Assert.Contains(ocw001, d => d.GetMessage().Contains("dupscope.dupmethod", StringComparison.Ordinal));
        Assert.Contains(ocw001, d => d.GetMessage().Contains("cmd_alpha", StringComparison.Ordinal));
        Assert.Contains(ocw001, d => d.GetMessage().Contains("CMD_SELF", StringComparison.Ordinal));
    }

    [Fact]
    public void Generator_reports_OCW002_on_unsupported_signatures()
    {
        const string source = """
            using System;
            using OpenCommonwealth.Core;

            namespace Probe;

            public static class BadSignatureTargets
            {
                [PapyrusNative("BadSig", "UnsupportedParam")]
                public static void UnsupportedParam(Guid value)
                {
                    _ = value;
                }

                [PapyrusNative("BadSig", "UnsupportedReturn")]
                public static Guid UnsupportedReturn() => Guid.Empty;

                [PapyrusNative("BadSig", "RefParam")]
                public static int RefParam(ref int value) => value;
            }
            """;

        var (diagnostics, _) = RunCompatibilityGenerator(source);
        var ocw002 = diagnostics.Where(d => d.Id == "OCW002").ToList();
        Assert.Equal(3, ocw002.Count);
    }

    [Fact]
    public void Generator_rejects_invalid_receiver_and_context_signatures()
    {
        const string source = """
            using OpenCommonwealth.Core;
            public static class Targets
            {
                [PapyrusNative("Probe", "WrongType")]
                public static int WrongType([PapyrusReceiver] int self) => self;
                [PapyrusNative("Probe", "Duplicate")]
                public static EngineValue Duplicate([PapyrusReceiver] EngineValue a, [PapyrusReceiver] EngineValue b) => a;
                [ConsoleCommand("bad_context")]
                public static int WrongSurface(PapyrusNativeContext context) => 1;
            }
            """;
        var (diagnostics, _) = RunCompatibilityGenerator(source);
        Assert.Equal(3, diagnostics.Count(d => d.Id == "OCW002"));
    }

    [Fact]
    public void Generator_emits_each_stacked_surface_once_and_compiles()
    {
        const string source = """
            using OpenCommonwealth.Core;

            namespace Probe;

            public static class Targets
            {
                [PapyrusNative("Probe", "Sum")]
                [CtdaCondition("ProbeSum")]
                [ConsoleCommand("probe_sum")]
                public static int Sum(int left, int right) => left + right;
            }
            """;
        var (diagnostics, outputCompilation) = RunCompatibilityGenerator(source);
        Assert.Empty(diagnostics);
        Assert.Empty(outputCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var generatedText = Assert.Single(outputCompilation.SyntaxTrees.Where(t =>
            t.FilePath.EndsWith("GeneratorDiagnosticProbeGeneratedRegistry.g.cs", StringComparison.Ordinal))).GetText().ToString();
        Assert.Equal(6, CountOccurrences(generatedText, "\"Probe.Targets\", \"Sum\", false)"));
        Assert.Equal(3, CountOccurrences(generatedText, "global::Probe.Targets.Sum("));
        foreach (var surface in new[] { "PapyrusNative", "CtdaCondition", "ConsoleCommand" })
            Assert.Equal(2, CountOccurrences(generatedText, "new(CompatibilitySurfaceKind." + surface + ", "));
    }

    [Fact]
    public void Generator_blocks_stacking_a_context_method_on_a_surface_that_cannot_supply_the_context()
    {
        const string source = """
            using OpenCommonwealth.Core;
            public static class Targets
            {
                [PapyrusNative("Probe", "PapyrusOnlyContext")]
                [ConsoleCommand("probe_papyrus_ctx")]
                public static bool PapyrusOnlyContext(PapyrusNativeContext context) => context.Services is null;
                [PapyrusNative("Probe", "ConsoleOnlyContext")]
                [ConsoleCommand("probe_console_ctx")]
                public static void ConsoleOnlyContext(ConsoleCommandContext context) { _ = context; }
                [PapyrusNative("Probe", "NoContext")]
                [ConsoleCommand("probe_no_ctx")]
                public static int NoContext(int value) => value;
            }
            """;
        var (diagnostics, _) = RunCompatibilityGenerator(source);
        var errors = diagnostics.Where(d => d.Id == "OCW002").Select(d => d.GetMessage()).ToList();
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, m => m.Contains("PapyrusNativeContext requires", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("ConsoleCommandContext requires", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, m => m.Contains("NoContext", StringComparison.Ordinal));
    }

    [Fact]
    public void Generator_reports_OCW004_when_stacked_surfaces_disagree_on_the_stub_flag()
    {
        const string source = """
            using OpenCommonwealth.Core;

            namespace Probe;

            public static class Targets
            {
                [PapyrusNative("Probe", "Mixed")]
                [CtdaCondition("ProbeMixed", IsUnimplementedStub = true)]
                public static int Mixed() =>
                    StrictRefusal.ReturnUnimplemented<int>(CompatibilitySurfaceKind.CtdaCondition, "ProbeMixed");

                [PapyrusNative("Probe", "Both", IsUnimplementedStub = true)]
                [ConsoleCommand("probe_both", IsUnimplementedStub = true)]
                public static int Both() =>
                    StrictRefusal.ReturnUnimplemented<int>(CompatibilitySurfaceKind.PapyrusNative, "Probe.Both");
            }
            """;
        var (diagnostics, outputCompilation) = RunCompatibilityGenerator(source);
        var stackErrors = diagnostics.Where(d => d.Id == "OCW004").ToList();
        var error = Assert.Single(stackErrors);
        Assert.Contains("Mixed", error.GetMessage(), StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostics, d => d.Id != "OCW004");
        var generatedText = Assert.Single(outputCompilation.SyntaxTrees.Where(t =>
            t.FilePath.EndsWith("GeneratorDiagnosticProbeGeneratedRegistry.g.cs", StringComparison.Ordinal))).GetText().ToString();
        Assert.DoesNotContain("Mixed", generatedText, StringComparison.Ordinal);
        Assert.Equal(4, CountOccurrences(generatedText, "\"Probe.Targets\", \"Both\", true)"));
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    [Fact]
    public void Generator_reports_OCW003_on_stubs_missing_StrictRefusal()
    {
        const string source = """
            using System;
            using OpenCommonwealth.Core;

            namespace Probe;

            public static class BadStubTargets
            {
                [PapyrusNative("BadStub", "StubWithoutRefusal", IsUnimplementedStub = true)]
                public static int StubWithoutRefusal() => 0;

                [PapyrusNative("BadStub", "EmptyBody")]
                public static void EmptyBody()
                {
                }

                [PapyrusNative("BadStub", "ThrowsNotImplemented")]
                public static int ThrowsNotImplemented() => throw new NotImplementedException();
            }
            """;

        var (diagnostics, _) = RunCompatibilityGenerator(source);
        var ocw003 = diagnostics.Where(d => d.Id == "OCW003").ToList();
        Assert.Equal(3, ocw003.Count);
    }

    private static (IReadOnlyList<Diagnostic> Diagnostics, Compilation OutputCompilation) RunCompatibilityGenerator(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var references = new List<MetadataReference>();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);

        void AddAssembly(string path)
        {
            if (!string.IsNullOrEmpty(path) && seenPaths.Add(path))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var fileName = Path.GetFileName(path);
                if (fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fileName, "mscorlib.dll", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fileName, "netstandard.dll", StringComparison.OrdinalIgnoreCase))
                {
                    AddAssembly(path);
                }
            }
        }

        AddAssembly(typeof(object).Assembly.Location);
        AddAssembly(typeof(Enumerable).Assembly.Location);
        AddAssembly(typeof(EngineValue).Assembly.Location);

        var compilation = CSharpCompilation.Create(
            "GeneratorDiagnosticProbe",
            new[] { syntaxTree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new CompatibilityRegistryGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
        return (diagnostics, outputCompilation);
    }
}

public sealed class ParentNativeDispatchTests : HostFixture
{
    private static readonly NativeId Answer = new("Base", "Answer");

    private static readonly ScriptSpec BaseSpec = new("Base",
        "Scriptname Base\n" +
        "Int Function Answer(Int aiValue) native\n");

    private static readonly ScriptSpec ChildSpec = new("Child",
        "Scriptname Child extends Base\n" +
        "Int Function Run()\n" +
        "  Int got = parent.Answer(21)\n" +
        "  Observer.Record(got)\n" +
        "  Return got\n" +
        "EndFunction\n" +
        "Int Function Answer(Int aiValue)\n" +
        "  Return -1\n" +
        "EndFunction\n");

    private static readonly ScriptSpec ObserverSpec = TestHosts.Stub("Observer", null,
        "Function Record(Int aiValue) global native");

    private static EvidenceGate Gate(string? denied = null) =>
        denied is null ? TestHosts.DefaultGate() : TestHosts.GateDenying(denied);

    private IScriptHost Host(HostKind kind, string? denied = null)
    {
        var host = Track(TestHosts.Create(kind, Gate(denied), BaseSpec, ChildSpec, ObserverSpec));
        host.RegisterNative(new NativeId("Observer", "Record"), _ => PapyrusValue.None);
        return host;
    }

    private static ScriptInstance Attach(IScriptHost host)
    {
        var instance = host.Attach("Child");
        Assert.True(host.Initialize(instance).Completed);
        return instance;
    }

    public static IEnumerable<object[]> HostAndBool()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            yield return new object[] { host[0], false };
            yield return new object[] { host[0], true };
        }
    }

    public static IEnumerable<object[]> HostAndDeniedKey()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            yield return new object[] { host[0], EvidenceKeys.NativeTarget };
        }
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ParentNativeReceivesChildSelfArgumentsAndReturnsToTheCaller(HostKind kind)
    {
        var host = Host(kind);
        var instance = Attach(host);
        var calls = 0;
        host.RegisterNative(Answer, (self, arguments) =>
        {
            calls++;
            Assert.Same(instance, self.Reference);
            Assert.Equal(PapyrusValue.FromInt(21), Assert.Single(arguments));
            return PapyrusValue.FromInt(42);
        }, NativeTargetKind.ScriptInstance);

        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(1, calls);
        Assert.Equal(PapyrusValue.FromInt(42), result.Value);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnboundParentNativeRefusesInsteadOfRunningAnEmptyBody(HostKind kind)
    {
        var host = Host(kind);
        var result = host.RunEvent(Attach(host), "Run");

        Assert.False(result.Completed);
    }

    [Theory]
    [MemberData(nameof(HostAndBool))]
    public void AParentNativeWaitRetainsItsAnswerAcrossDetach(HostKind kind, bool completeBeforeDetach)
    {
        var host = Host(kind);
        var calls = 0;
        var observed = new List<PapyrusValue>();
        host.RegisterNative(Answer, _ => { calls++; throw new NativeWait(1); }, NativeTargetKind.ScriptInstance);
        host.RegisterNative(new NativeId("Observer", "Record"), args =>
        {
            observed.Add(Assert.Single(args));
            return PapyrusValue.None;
        });
        var session = new CellScriptSession(host);
        var instance = session.Bind("cell", "reference", "Child");
        Assert.True(host.Initialize(instance).Completed);

        Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Run").Reason);
        Assert.Equal(1, host.WaitingCount);
        Assert.Empty(observed);
        if (completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(42)));
        session.DetachCell("cell");
        if (!completeBeforeDetach) Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(42)));
        session.Tick(32);
        session.ReattachCell("cell");
        session.Tick(32);

        Assert.Equal(PapyrusValue.FromInt(42), Assert.Single(observed));
        Assert.Equal(1, calls);
        Assert.Equal(0, host.WaitingCount);
        Assert.False(host.CompleteLatent(1, PapyrusValue.None));
    }

    [Theory]
    [MemberData(nameof(HostAndBool))]
    public void ADirectNativeDeclarationCannotExecuteAsAnEmptyBytecodeFrame(HostKind kind, bool onInit)
    {
        var name = onInit ? "OnInit" : "Run";
        var host = Track(TestHosts.Create(kind, Gate(),
            new ScriptSpec("NativeDecl", $"Scriptname NativeDecl\nFunction {name}() native\n")));
        var instance = host.Attach("NativeDecl");
        var initialized = host.Initialize(instance);
        var result = onInit ? initialized : host.RunEvent(instance, name);

        Assert.False(result.Completed);
        Assert.Equal(onInit ? ScriptLifecycle.Failed : ScriptLifecycle.Ready, instance.Lifecycle);
    }
}

public sealed class UnsupportedNativeOverlapTests : HostFixture
{
    private sealed class World : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "x");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
    }

    private static readonly string[] Keys =
    {
        SceneNativeAdapters.SystemKey, AliasNativeAdapters.SystemKey, ActorPackageNativeAdapters.SystemKey, CoreNativeAdapters.SystemKey,
        CustomEventNativeAdapters.SystemKey, EventRegistrationNativeAdapters.SystemKey, ActorValueNativeAdapters.SystemKey,
        KeywordNativeAdapters.SystemKey, ReferencePositionNativeAdapters.SystemKey, UnsupportedNativeAdapters.SystemKey,
    };

    private (IScriptHost Host, List<AdapterReport> Real, EvidenceGate Gate) BindRealAdapters(HostKind kind)
    {
        var gate = TestHosts.Gate(Keys.Select(key => (key, "ENGINE_POLICY")).ToArray());
        var host = Track(TestHosts.Create(kind, gate));
        var world = new World();
        var real = new List<AdapterReport>
        {
            new SceneNativeAdapters(host, gate, new SceneRuntime(_ => null, world), world, _ => { }).Bind(),
            new AliasNativeAdapters(host, gate, new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null), _ => null).Bind(),
            new CoreNativeAdapters(host, gate, () => null, () => null, _ => { }).Bind(),
            new CustomEventNativeAdapters(host, gate, new CustomEventRegistry()).Bind(),
            new EventRegistrationNativeAdapters(host, gate, new EventRegistrations()).Bind(),
            new ActorValueNativeAdapters(host, gate, new ActorValueOverlay()).Bind(),
            new KeywordNativeAdapters(host, gate, new KeywordOverlay(), _ => null).Bind(),
            new ReferencePositionNativeAdapters(host, gate, _ => null).Bind(),
            new ActorPackageNativeAdapters(host, gate, _ => true, _ => { }).Bind(),
        };
        return (host, real, gate);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheProductionUnsupportedTableShadowsNoRealAdapterAndLosesNoSceneOrAliasNative(HostKind kind)
    {
        var (host, real, gate) = BindRealAdapters(kind);

        var refusals = new UnsupportedNativeAdapters(host, gate, _ => { }).Bind();

        Assert.All(refusals.Natives, outcome => Assert.Equal(AdapterState.Unsupported, outcome.State));
        Assert.All(real.Take(2).SelectMany(report => report.Natives), outcome => Assert.Equal(AdapterState.Bound, outcome.State));
        Assert.Contains(real[8].Natives, outcome => outcome.Family.Native == ActorPackageNativeAdapters.EvaluateFamily.Native && outcome.State == AdapterState.Bound);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ARowForANativeARealAdapterBoundIsReportedAsAConflict(HostKind kind)
    {
        var (host, _, gate) = BindRealAdapters(kind);
        var stale = UnsupportedNativeAdapters.Table.Append(("Actor", "EvaluatePackage", "AI package system", NativeTargetKind.EngineObject)).ToList();

        var refusals = new UnsupportedNativeAdapters(host, gate, _ => { }).Bind(stale);

        Assert.Equal(new[] { "EvaluatePackage" }, refusals.Natives.Where(outcome => outcome.State == AdapterState.Conflict).Select(outcome => outcome.Family.Native.Function));
    }
}

public sealed class AliasAndSiblingCastTests : HostFixture
{
    private const string Quest = "000100:Test.esm";
    private const string OtherQuest = "000200:Test.esm";
    private static readonly PapyrusOwnerId ActorPlaced = PapyrusOwnerId.ForPlacedReference("000800:Test.esm", "000801:Test.esm");
    private static readonly PapyrusOwnerId PropPlaced = PapyrusOwnerId.ForPlacedReference("000900:Test.esm", "000901:Test.esm");

    [Fact]
    public void ReferenceAliasGetActorRefResolvesTypedActorAndRunsActorMethod()
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference", "Bool Function PlayIdle(Form akIdle) native"),
            new ScriptSpec("ReferenceAlias",
                "Scriptname ReferenceAlias\n" +
                "ObjectReference Function GetReference() native\n" +
                "Actor Function GetActorRef()\n" +
                "  Return GetReference() as Actor\n" +
                "EndFunction\n"),
            TestHosts.Stub("Probe", null, "ReferenceAlias Function Alias() global native", "Form Function IdleForm() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "Bool Function Run()\n" +
                "  Actor a = Probe.Alias().GetActorRef()\n" +
                "  Return a.PlayIdle(Probe.IdleForm())\n" +
                "EndFunction\n")));

        string? playedOn = null;
        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1))));
        host.RegisterNative(new NativeId("Probe", "IdleForm"), _ => PapyrusValue.FromObject(new EngineObjectReference("000777:Test.esm") { ScriptType = "Form" }));
        host.RegisterNative(new NativeId("Actor", "PlayIdle"), (self, _) =>
        {
            playedOn = ((EngineObjectReference)self.Reference!).Identity;
            return PapyrusValue.FromBool(true);
        }, NativeTargetKind.EngineObject);

        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "000800:Test.esm") },
            fill => fill.Target == "000800:Test.esm" ? "000801:Test.esm" : null);
        new AliasNativeAdapters(host, gate, resolver,
            refKey => refKey == "000801:Test.esm" ? new EngineObjectReference(ActorPlaced) { ScriptType = "Actor" } : null).Bind();

        var caller = host.Attach("Caller");
        Assert.True(host.Initialize(caller).Completed);

        var result = host.RunEvent(caller, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.Equal(ActorPlaced.Key, playedOn);
    }

    [Fact]
    public void ReferenceAliasGetActorRefStillSucceedsWhenActorHasNonActorRefScriptAttached()
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference", "Bool Function PlayIdle(Form akIdle) native"),
            new ScriptSpec("GenericRefScript", "Scriptname GenericRefScript extends ObjectReference\n"),
            new ScriptSpec("ReferenceAlias",
                "Scriptname ReferenceAlias\n" +
                "ObjectReference Function GetReference() native\n" +
                "Actor Function GetActorRef()\n" +
                "  Return GetReference() as Actor\n" +
                "EndFunction\n"),
            TestHosts.Stub("Probe", null, "ReferenceAlias Function Alias() global native", "Form Function IdleForm() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "Bool Function Run()\n" +
                "  Actor a = Probe.Alias().GetActorRef()\n" +
                "  Return a.PlayIdle(Probe.IdleForm())\n" +
                "EndFunction\n")));

        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1))));
        host.RegisterNative(new NativeId("Probe", "IdleForm"), _ => PapyrusValue.FromObject(new EngineObjectReference("000777:Test.esm") { ScriptType = "Form" }));
        host.RegisterNative(new NativeId("Actor", "PlayIdle"), (_, _) => PapyrusValue.FromBool(true), NativeTargetKind.EngineObject);

        var attached = host.Attach("GenericRefScript", owner: ActorPlaced);
        Assert.True(host.Initialize(attached).Completed);

        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "000800:Test.esm") },
            fill => fill.Target == "000800:Test.esm" ? "000801:Test.esm" : null);
        new AliasNativeAdapters(host, gate, resolver,
            refKey => refKey == "000801:Test.esm" ? new EngineObjectReference(ActorPlaced) { ScriptType = "Actor" } : null).Bind();

        var caller = host.Attach("Caller");
        Assert.True(host.Initialize(caller).Completed);

        var result = host.RunEvent(caller, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
    }

    [Fact]
    public void ReferenceAliasGetActorRefReturnsNoneForNonActorReference()
    {
        var gate = TestHosts.Gate((AliasNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            new ScriptSpec("ReferenceAlias",
                "Scriptname ReferenceAlias\n" +
                "ObjectReference Function GetReference() native\n" +
                "Actor Function GetActorRef()\n" +
                "  Return GetReference() as Actor\n" +
                "EndFunction\n"),
            TestHosts.Stub("Probe", null, "ReferenceAlias Function Alias() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\n" +
                "Actor Function Get()\n" +
                "  Return Probe.Alias().GetActorRef()\n" +
                "EndFunction\n")));

        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1))));
        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "000900:Test.esm") },
            fill => fill.Target == "000900:Test.esm" ? "000901:Test.esm" : null);
        new AliasNativeAdapters(host, gate, resolver,
            refKey => refKey == "000901:Test.esm" ? new EngineObjectReference(PropPlaced) { ScriptType = "ObjectReference" } : null).Bind();

        var caller = host.Attach("Caller");
        Assert.True(host.Initialize(caller).Completed);

        var result = host.RunEvent(caller, "Get");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(PapyrusValueKind.None, result.Value.Kind);
    }

    [Fact]
    public void CastEngineHandleResolvesSiblingScriptOnSameQuestOwner()
    {
        var gate = TestHosts.Gate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Quest", "Form"),
            new ScriptSpec("MainQuestScript", "Scriptname MainQuestScript extends Quest\n"),
            new ScriptSpec("QuestFragment", "Scriptname QuestFragment extends Quest\n"),
            new ScriptSpec("OtherQuestScript", "Scriptname OtherQuestScript extends Quest\n")));

        var questOwner = PapyrusOwnerId.ForForm(Quest);
        var otherOwner = PapyrusOwnerId.ForForm(OtherQuest);

        var mainScript = host.Attach("MainQuestScript", owner: questOwner);
        var fragment = host.Attach("QuestFragment", owner: questOwner);
        var otherScript = host.Attach("OtherQuestScript", owner: otherOwner);
        Assert.True(host.Initialize(mainScript).Completed);
        Assert.True(host.Initialize(fragment).Completed);
        Assert.True(host.Initialize(otherScript).Completed);

        var fragmentRef = new PapyrusObjectRef(fragment.HostId, fragment.ScriptName, "");
        Assert.Equal(mainScript.HostId, host.CastEngineHandle(fragmentRef, "MainQuestScript"));
        Assert.Null(host.CastEngineHandle(fragmentRef, "OtherQuestScript"));
        Assert.Null(host.CastEngineHandle(fragmentRef, "Quest"));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;

public sealed class RadicleSceneActionTests
{
    private const uint IgnoreForCompletion = 1u << 19;
    private static readonly FormKey PackageA = new("Test.esm", 0x100);
    private static readonly FormKey PackageB = new("Test.esm", 0x101);

    private static SceneAction Action(SceneActionType type, SceneActionTarget? target, uint flags = IgnoreForCompletion) =>
        new((ushort)type, null, 1, 7, flags, 0, 0, Array.Empty<ScenePayload>()) { Target = target };

    private static (SceneActionDef? Def, string Refusal) Read(SceneAction action)
    {
        var refusals = new List<string>();
        var def = RadicleSceneSource.ReadAction(action, refusals);
        return (def, string.Join("; ", refusals));
    }

    [Fact]
    public void RadioTopicAndStartSceneEntriesAreRetained()
    {
        var radio = Read(Action(SceneActionType.Radio, new RadioActionTarget(false, PackageA, null, 3, null)));
        var start = Read(Action(SceneActionType.StartScene, new StartSceneActionTarget(false, null,
            new[] { new SceneStartSceneEntry(PackageB, 0, null, Array.Empty<DialogueCondition>()) }, false)));
        Assert.Empty(radio.Refusal);
        Assert.Equal(SceneActionKind.Radio, radio.Def!.Kind);
        Assert.Equal(PackageA.ToString(), radio.Def.Target);
        Assert.Empty(start.Refusal);
        Assert.Equal(SceneActionKind.StartScene, start.Def!.Kind);
        Assert.Equal(PackageB.ToString(), start.Def.Target);
    }

    [Fact]
    public void ATimerWithOnlyADurationIsKept()
    {
        var (def, refusal) = Read(Action(SceneActionType.Timer, new TimerActionTarget(false, 4f, null, null)));

        Assert.Empty(refusal);
        Assert.Equal(SceneActionKind.Timer, def!.Kind);
        Assert.Equal(4.0, def.Seconds);
    }

    [Fact]
    public void ATimerThatSetsAQuestStageIsKeptWithItsStage()
    {
        var (def, refusal) = Read(Action(SceneActionType.Timer, new TimerActionTarget(false, 4f, null, 20)));

        Assert.Empty(refusal);
        Assert.NotNull(def);
        Assert.Equal(SceneActionKind.Timer, def!.Kind);
        Assert.Equal(4.0, def.Seconds);
        Assert.Equal(20, def.QuestStage);
    }

    [Fact]
    public void AMalformedTimerDefaultsCleanlyWithoutRefusal()
    {
        var (def, refusal) = Read(Action(SceneActionType.Timer, new TimerActionTarget(true, 4f, null, null)));

        Assert.Empty(refusal);
        Assert.NotNull(def);
        Assert.Equal(SceneActionKind.Timer, def!.Kind);
    }

    [Fact]
    public void APackageActionWithOnePackageIsKept()
    {
        var (def, refusal) = Read(Action(SceneActionType.Package, new PackageActionTarget(false, new[] { PackageA })));

        Assert.Empty(refusal);
        Assert.Equal(PackageA.ToString(), def!.Target);
    }

    [Fact]
    public void AMalformedPackageActionWithOnePackageIsKeptWithoutRefusal()
    {
        var (def, refusal) = Read(Action(SceneActionType.Package, new PackageActionTarget(true, new[] { PackageA })));

        Assert.Empty(refusal);
        Assert.Equal(PackageA.ToString(), def!.Target);
    }

    [Fact]
    public void APackageActionWithSeveralPackagesReportsTheUnsupportedPackages()
    {
        var refusals = new List<string>();
        var notes = new List<string>();
        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.Package, new PackageActionTarget(false, new[] { PackageA, PackageB })), refusals, notes: notes);

        Assert.Empty(refusals);
        Assert.Contains("multiple packages", Assert.Single(notes));
        Assert.Equal(PackageA.ToString(), def!.Target);
    }

    [Fact]
    public void UnsupportedAndTargetlessActionsAreReported()
    {
        var refusals = new List<string>();
        var notes = new List<string>();
        var unsupported = RadicleSceneSource.ReadAction(Action((SceneActionType)ushort.MaxValue, null), refusals, notes: notes);
        var (missing, missingReason) = Read(Action(SceneActionType.Package, null));

        Assert.Null(unsupported);
        Assert.Empty(refusals);
        Assert.Contains("unsupported type", Assert.Single(notes));
        Assert.Null(missing);
        Assert.Contains("no resolvable target", missingReason);
    }

    [Fact]
    public void TruncatedSceneVmadFailsLoudly()
    {
        var error = Assert.Throws<InvalidOperationException>(() => RadicleSceneSource.ReadVmadFragments(new byte[3], _ => null));
        Assert.Contains("decode scene VMAD", error.Message);
        Assert.Contains("truncated", error.InnerException!.Message);
    }

    [Fact]
    public void TruncatedScenePhaseCountFailsLoudly()
    {
        byte[] vmad = [5, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1];
        var error = Assert.Throws<InvalidOperationException>(() => RadicleSceneSource.ReadVmadFragments(vmad, _ => null));
        Assert.Contains("truncated scene phase count", error.InnerException!.Message);
    }

    [Fact]
    public void ANullPackageEntryNextToARealOneUsesTheRealPackageWithoutRefusal()
    {
        var payload = new[] { new ScenePayload("PNAM", new byte[4]), new ScenePayload("PNAM", new byte[] { 0, 1, 0, 0 }) };
        var action = Action(SceneActionType.Package, new PackageActionTarget(false, new[] { PackageA })) with { Payload = payload };

        var (def, refusal) = Read(action);

        Assert.Empty(refusal);
        Assert.Equal(PackageA.ToString(), def!.Target);
    }

    [Fact]
    public void ASinglePhasePackageActionWithoutTheFlagCountsTowardCompletion()
    {
        var (def, refusal) = Read(Action(SceneActionType.Package, new PackageActionTarget(false, new[] { PackageA }), 0));

        Assert.Empty(refusal);
        Assert.NotNull(def);
        Assert.False(def!.IgnoreForCompletion);
    }

    private static PlayerDialogueActionTarget Menu(bool malformed = false) =>
        new(malformed, new SceneReplyLinks(null, null, null, null), new SceneReplyLinks(null, null, null, null), new SceneReplyLinks(null, null, null, null),
            new SceneReplyLinks(null, null, null, null), Array.Empty<int>(), null, null);

    [Fact]
    public void APlayerDialogueActionIsKeptAsAHostOnlyAction()
    {
        var refusals = new List<string>();
        var host = new List<string>();

        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.PlayerDialogue, Menu(), 0), refusals, host);

        Assert.Empty(refusals);
        Assert.Equal(SceneActionKind.PlayerDialogue, def!.Kind);
        Assert.Contains("player dialogue action", Assert.Single(host));
    }

    [Theory]
    [InlineData(0u, true)]
    [InlineData(1u << 8, false)]
    public void AnNpcResponseActionKeepsOneReplyTopicPerPlayerChoice(uint flags, bool negativeKept)
    {
        var target = new NpcResponseActionTarget(false, new SceneReplyLinks(PackageA, PackageB, null, null),
            new SceneReplyLinks(null, null, null, null), Array.Empty<int>(), null);
        var refusals = new List<string>();

        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.NpcResponseDialogue, target, flags), refusals);

        Assert.Empty(refusals);
        Assert.Equal(SceneActionKind.Dialogue, def!.Kind);
        Assert.Equal(new[] { PackageA.ToString(), negativeKept ? PackageB.ToString() : null, null, null }, def.Replies);
    }

    [Theory]
    [InlineData(1u << 19)]
    [InlineData(1u << 7)]
    public void APlayerDialogueActionWithExtraFlagsIsKeptGracefully(uint flags)
    {
        var refusals = new List<string>();
        var host = new List<string>();

        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.PlayerDialogue, Menu(), flags), refusals, host);

        Assert.Empty(refusals);
        Assert.NotNull(def);
        Assert.Equal(SceneActionKind.PlayerDialogue, def!.Kind);
        Assert.True(def.IgnoreForCompletion);
    }

    [Fact]
    public void AMalformedPlayerDialogueActionIsKeptGracefully()
    {
        var refusals = new List<string>();

        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.PlayerDialogue, Menu(true), 0), refusals, new List<string>());

        Assert.Empty(refusals);
        Assert.NotNull(def);
        Assert.Equal(SceneActionKind.PlayerDialogue, def!.Kind);
    }

    [Fact]
    public void AnUnflaggedPackageSpanningPhasesIsHostOnlyAndOneInASinglePhaseHoldsIt()
    {
        var spanning = Action(SceneActionType.Package, new PackageActionTarget(false, new[] { PackageA }), 0) with { EndPhase = 9 };
        var single = Action(SceneActionType.Package, new PackageActionTarget(false, new[] { PackageA }), 0);
        var refusals = new List<string>();
        var host = new List<string>();

        var spanningDef = RadicleSceneSource.ReadAction(spanning, refusals, host);
        var singleDef = RadicleSceneSource.ReadAction(single, refusals, host);

        Assert.NotNull(spanningDef);
        Assert.NotNull(singleDef);
        Assert.False(singleDef!.IgnoreForCompletion);
        Assert.Contains("spans phases", Assert.Single(host));
        Assert.Empty(refusals);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class WaitingCallerTests : HostFixture
{
    private static readonly string[] Keys =
    {
        EvidenceKeys.Frames,
        EvidenceKeys.Return,
        EvidenceKeys.Parameters,
        EvidenceKeys.NativeTarget,
        EvidenceKeys.OnInitBarrier,
        EvidenceKeys.SchedulerBudget,
        EvidenceKeys.Dispatch,
        NativeWait.Key,
        QuestRuntime.FragmentTimingKey,
        PapyrusEventBridge.KeyPrefix + "OnWait",
    };

    private static readonly ScriptSpec ExternalSpec = new("External",
        "Scriptname External\n" +
        "Int Function Answer() global native\n" +
        "Function Observe(String value) global native\n" +
        "Function Report(Int value) global native\n");

    private static readonly ScriptSpec LaterOwnerSpec = new("LaterOwner",
        "Scriptname LaterOwner\n" +
        Handler("OnWait", 0, "External.Observe(\"later\")"));

    private static EvidenceGate Gate() => TestHosts.Gate(Keys.Select(key => (key, "ENGINE_POLICY")).ToArray());

    private static string Parameters(int count) =>
        string.Join(", ", Enumerable.Range(0, count).Select(index => $"Int arg{index}"));

    private static string Handler(string name, int parameters, params string[] body) =>
        $"Function {name}({Parameters(parameters)})\n" +
        string.Concat(body.Select(line => "  " + line + "\n")) +
        "EndFunction\n";

    private static string Caller(int parameters) =>
        "Scriptname Caller\n" +
        Handler("Wait", parameters, "Int got = External.Answer()", "External.Report(got)") +
        Handler("OnWait", parameters, "Int got = External.Answer()", "External.Report(got)");

    private (IScriptHost Host, ScriptInstance Instance, List<string> Seen) Setup(HostKind kind,
        int parameters = 0)
    {
        var host = Track(TestHosts.Create(kind, Gate(),
            new ScriptSpec("Caller", Caller(parameters)),
            LaterOwnerSpec, ExternalSpec));
        host.RegisterNative(new NativeId("External", "Answer"), _ => throw new NativeWait(1));
        var seen = new List<string>();
        host.RegisterNative(new NativeId("External", "Observe"), arguments =>
        {
            seen.Add(arguments[0].ToString());
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("External", "Report"), arguments =>
        {
            seen.Add(arguments[0].ToString());
            return PapyrusValue.None;
        });
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return (host, instance, seen);
    }

    private static void Complete(IScriptHost host, List<string> seen, params string[] expected)
    {
        Assert.Equal(1, host.WaitingCount);
        Assert.True(host.CompleteLatent(1, PapyrusValue.FromInt(42)));
        Assert.Equal(1, host.RunStep(64));
        Assert.Equal(0, host.WaitingCount);
        Assert.Equal(expected, seen.Select(value => value.ToLowerInvariant()));
        Assert.Equal(0, host.RunStep(64));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void BridgeWaitIsPendingWithoutStoppingDeliveryToLaterOwners(HostKind kind)
    {
        var (host, instance, seen) = Setup(kind);
        var bridge = new PapyrusEventBridge(host, Gate());
        var first = PapyrusOwnerId.ForPlacedReference("Actor", "a");
        var second = PapyrusOwnerId.ForPlacedReference("Actor", "b");
        bridge.Register(first, instance);
        var later = host.Attach("LaterOwner");
        Assert.True(host.Initialize(later).Completed);
        bridge.Register(second, later);
        var batch = bridge.Send(new EngineEvent("OnWait", Array.Empty<PapyrusValue>()));
        Assert.Equal(EventDelivery.Pending, batch.Outcomes[0].Result);
        Assert.Equal(new[] { first, second }, batch.Outcomes.Select(outcome => outcome.Owner));
        Assert.Equal(EventDelivery.Delivered, batch.Outcomes[1].Result);
        Assert.Contains("latent", batch.Outcomes[0].Reason);
        Assert.DoesNotContain("later owners", batch.Outcomes[0].Reason);
        Assert.Equal(1, bridge.Pending);
        Assert.Equal(1, batch.Pending);
        Assert.Equal(1, batch.Delivered);
        Assert.Equal(1, bridge.Delivered);
        Assert.Equal(0, bridge.Refused + bridge.SkippedParked + bridge.NoHandler + bridge.UnknownOwner);
        Assert.Equal("later", Assert.Single(seen));
        Complete(host, seen, "later", "42");
        Assert.Equal(1, bridge.Pending);
        Assert.Equal(1, bridge.Delivered);
        Assert.Equal(0, bridge.Refused + bridge.SkippedParked + bridge.NoHandler + bridge.UnknownOwner);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AMiddleBroadcastWaitDoesNotSuppressTheThirdRecipient(HostKind kind)
    {
        var (host, waiting, seen) = Setup(kind);
        var bridge = new PapyrusEventBridge(host, Gate());
        var owners = new[] { "a", "b", "c" }
            .Select(reference => PapyrusOwnerId.ForPlacedReference("Actor", reference)).ToArray();
        var first = host.Attach("LaterOwner");
        var third = host.Attach("LaterOwner");
        Assert.True(host.Initialize(first).Completed);
        Assert.True(host.Initialize(third).Completed);
        bridge.Register(owners[2], third);
        bridge.Register(owners[1], waiting);
        bridge.Register(owners[0], first);
        var batch = bridge.Send(new EngineEvent("OnWait", Array.Empty<PapyrusValue>()));
        Assert.Equal(new[] { EventDelivery.Delivered, EventDelivery.Pending, EventDelivery.Delivered },
            batch.Outcomes.Select(outcome => outcome.Result));
        Assert.Equal(owners, batch.Outcomes.Select(outcome => outcome.Owner));
        Assert.Equal(2, batch.Delivered);
        Assert.Equal(1, batch.Pending);
        Assert.Equal(0, batch.Refused + batch.SkippedParked + batch.NoHandler + batch.UnknownOwner);
        Assert.Equal(new[] { "later", "later" }, seen);
        Assert.Equal(2, bridge.Delivered);
        Assert.Equal(1, bridge.Pending);
        Complete(host, seen, "later", "later", "42");
        Assert.Equal(2, bridge.Delivered);
        Assert.Equal(1, bridge.Pending);
        Assert.Equal(0, bridge.Refused + bridge.SkippedParked + bridge.NoHandler + bridge.UnknownOwner);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void CellActivationAlreadyPreservesTheWaitingResult(HostKind kind)
    {
        var (host, _, seen) = Setup(kind);
        var session = new CellScriptSession(host);
        var instance = session.Bind("cell", "reference", "Caller");
        Assert.True(host.Initialize(instance).Completed);
        var activation = session.Activate("reference", "Wait");
        Assert.True(activation.Reached);
        Assert.Equal(VmStopReason.Waiting, activation.Result!.Reason);
        Assert.Equal(0, session.RefusedActivations);
        Complete(host, seen, "42");
        Assert.Equal(1, session.Activations);
        Assert.Equal(0, session.RefusedActivations);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void OrdinaryRefusalsStillCountInEveryCaller(HostKind kind)
    {
        var (host, _, _) = Setup(kind);
        var owner = PapyrusOwnerId.ForPlacedReference("Actor", "reference");
        var bridge = new PapyrusEventBridge(host, Gate());
        bridge.Register(owner, host.Attach("Caller"));
        Assert.Equal(EventDelivery.Refused, Assert.Single(bridge.Send(
            new EngineEvent("OnWait", Array.Empty<PapyrusValue>())).Outcomes).Result);
        Assert.Equal(1, bridge.Refused);
    }
}
}

namespace OpenCommonwealth.Tests.Papyrus
{
using OpenCommonwealth.Services.Papyrus.LiveState;
using Xunit;

public sealed class PapyrusStartGateTests
{
    [Theory]
    [InlineData(StartupState.Ready, false, StartGate.Proceed)]
    [InlineData(StartupState.Ready, true, StartGate.Proceed)]
    [InlineData(StartupState.Failed, false, StartGate.ProceedLimited)]
    [InlineData(StartupState.Failed, true, StartGate.ProceedLimited)]
    [InlineData(StartupState.Pending, false, StartGate.Wait)]
    [InlineData(StartupState.Pending, true, StartGate.TimedOut)]
    public void TheGateDecidesFromTheStartupStateAndTheDeadline(StartupState state, bool timedOut, StartGate expected) =>
        Assert.Equal(expected, PapyrusStartGate.Decide(state, timedOut));

    [Fact]
    public void AFailedStartupStaysFailedAfterALateCompletionSoTheGateStaysLimited()
    {
        var outcome = new StartupOutcome();
        outcome.Fail(new InvalidOperationException("script cache missing"));
        outcome.Complete();
        Assert.Equal(StartGate.ProceedLimited, PapyrusStartGate.Decide(outcome.State, false));
    }

    [Fact]
    public void ALoadFailureAfterAWaitDegradesToLimitedPlayInsteadOfBlocking()
    {
        var outcome = new StartupOutcome();
        Assert.Equal(StartGate.Wait, PapyrusStartGate.Decide(outcome.State, false));
        outcome.Fail(new InvalidOperationException("script cache missing"));
        Assert.Equal(StartGate.ProceedLimited, PapyrusStartGate.Decide(outcome.State, true));
    }
}

public sealed class ReentrantReadTests
{
    [Fact]
    public void AReadOutsideAnyLockTakesAndReleasesTheReadLock()
    {
        using var gate = new ReaderWriterLockSlim();
        var heldInside = ReentrantRead.Run(gate, () => gate.IsReadLockHeld);
        Assert.True(heldInside);
        Assert.False(gate.IsReadLockHeld);
    }

    [Fact]
    public void ANestedReadUnderAHeldReadLockDoesNotThrow()
    {
        using var gate = new ReaderWriterLockSlim();
        gate.EnterReadLock();
        try { Assert.Equal(7, ReentrantRead.Run(gate, () => 7)); }
        finally { gate.ExitReadLock(); }
        Assert.False(gate.IsReadLockHeld);
    }

    [Fact]
    public void AReadUnderTheWriteLockDoesNotThrowAndKeepsTheWriteLock()
    {
        using var gate = new ReaderWriterLockSlim();
        gate.EnterWriteLock();
        try { Assert.Equal(1, ReentrantRead.Run(gate, () => 1)); Assert.True(gate.IsWriteLockHeld); }
        finally { gate.ExitWriteLock(); }
    }

    [Fact]
    public void ADoublyNestedReadReleasesTheOuterLockOnlyOnce()
    {
        using var gate = new ReaderWriterLockSlim();
        var depth = ReentrantRead.Run(gate, () => ReentrantRead.Run(gate, () => gate.CurrentReadCount));
        Assert.Equal(1, depth);
        Assert.Equal(0, gate.CurrentReadCount);
    }

    [Fact]
    public void AThrowingReadStillReleasesTheLock()
    {
        using var gate = new ReaderWriterLockSlim();
        Assert.Throws<InvalidOperationException>(() => ReentrantRead.Run<int>(gate, () => throw new InvalidOperationException()));
        Assert.False(gate.IsReadLockHeld);
    }
}

public sealed class SessionLeaseTests
{
    [Fact]
    public void AnUnstampedLeaseIsNeverCurrent() =>
        Assert.False(new SessionLease().IsCurrent(_ => true));

    [Fact]
    public void ALeaseIsLiveOnlyWhileItsSessionIdIsCurrent()
    {
        var lease = new SessionLease { Id = 3 };
        Assert.True(lease.IsLive(id => id == 3));
        Assert.False(lease.IsLive(id => id == 4));
    }

    [Fact]
    public void RetirementSucceedsOnceAndEndsTheLeaseEvenWhileTheSessionIsCurrent()
    {
        var lease = new SessionLease { Id = 3 };
        Assert.True(lease.Retire());
        Assert.False(lease.Retire());
        Assert.True(lease.Retired);
        Assert.False(lease.IsLive(_ => true));
        Assert.True(lease.IsCurrent(_ => true));
    }

    [Fact]
    public void ARetiredLeaseNeverStartsAPendingStartupSoTheGateTimesOut()
    {
        var lease = new SessionLease { Id = 3 };
        var outcome = new StartupOutcome();
        lease.Retire();
        if (lease.IsLive(_ => true)) outcome.Complete();
        Assert.Equal(StartupState.Pending, outcome.State);
        Assert.Equal(StartGate.Wait, PapyrusStartGate.Decide(outcome.State, false));
        Assert.Equal(StartGate.TimedOut, PapyrusStartGate.Decide(outcome.State, true));
    }

    [Fact]
    public void AStartupFailureBeforeRetirementStaysFailedAndLimitedAfterRetirement()
    {
        var lease = new SessionLease { Id = 3 };
        var outcome = new StartupOutcome();
        Assert.True(outcome.Fail(new InvalidOperationException("quest bind failed")));
        Assert.True(lease.Retire());
        Assert.False(outcome.Complete());
        Assert.Equal(StartGate.ProceedLimited, PapyrusStartGate.Decide(outcome.State, true));
    }

    [Fact]
    public void ASupersededSessionIsNotLiveSoItsPendingStartupIsNeverCompleted()
    {
        var lease = new SessionLease { Id = 3 };
        var outcome = new StartupOutcome();
        var current = 4;
        if (lease.IsLive(id => id == current)) outcome.Complete();
        Assert.Equal(StartupState.Pending, outcome.State);
        Assert.False(lease.Retired);
    }

    [Fact]
    public void ARetirementAfterAReadyStartupKeepsTheStartupReady()
    {
        var lease = new SessionLease { Id = 3 };
        var outcome = new StartupOutcome();
        Assert.True(outcome.Complete());
        Assert.True(lease.Retire());
        Assert.False(outcome.Fail(new InvalidOperationException("late")));
        Assert.Equal(StartGate.Proceed, PapyrusStartGate.Decide(outcome.State, true));
    }

    [Fact]
    public void RetirementRunsEveryTeardownStepInOrderAndReleasesTheNodeLast()
    {
        var lease = new SessionLease { Id = 3 };
        var target = new RecordingTarget();
        Assert.True(SessionRetirement.Run(lease, target, true));
        Assert.Equal(new[]
        {
            "StopProcessing", "DetachStreams", "ClearQuestState", "DetachUi",
            "DisposeSession", "DisposePendingLoad", "ReleaseNode",
        }, target.Steps);
        Assert.True(lease.Retired);
    }

    [Fact]
    public void ASecondRetirementRunsNoTeardownStep()
    {
        var lease = new SessionLease { Id = 3 };
        var target = new RecordingTarget();
        SessionRetirement.Run(lease, target, true);
        target.Steps.Clear();
        Assert.False(SessionRetirement.Run(lease, target, true));
        Assert.Empty(target.Steps);
    }

    [Fact]
    public void ATeardownThatMustNotFreeTheNodeStillDetachesAndDisposesEverything()
    {
        var lease = new SessionLease { Id = 3 };
        var target = new RecordingTarget();
        Assert.True(SessionRetirement.Run(lease, target, false));
        Assert.DoesNotContain("ReleaseNode", target.Steps);
        Assert.Contains("DetachStreams", target.Steps);
        Assert.Contains("DisposeSession", target.Steps);
        Assert.Contains("DisposePendingLoad", target.Steps);
    }

    [Fact]
    public void TheSessionIsDisposedBeforeAPendingLoadIsAbandonedAndAfterStreamsDetach()
    {
        var lease = new SessionLease { Id = 3 };
        var target = new RecordingTarget();
        SessionRetirement.Run(lease, target, true);
        Assert.Contains("DetachStreams", target.Steps);
        Assert.Contains("DisposeSession", target.Steps);
        Assert.Contains("DisposePendingLoad", target.Steps);
        Assert.True(target.Steps.IndexOf("DetachStreams") < target.Steps.IndexOf("DisposeSession"));
        Assert.True(target.Steps.IndexOf("DisposeSession") < target.Steps.IndexOf("DisposePendingLoad"));
    }

    [Fact]
    public async Task AnAbandonedLoadIsDisposedOnceItArrives()
    {
        var load = new TaskCompletionSource<int>();
        var arrived = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        PendingSessionLoad.Abandon(load.Task, value => arrived.SetResult(value));
        Assert.False(arrived.Task.IsCompleted);
        load.SetResult(9);
        Assert.Equal(9, await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void AnAbandonedLoadThatFailsDisposesNothing()
    {
        var load = new TaskCompletionSource<int>();
        var disposed = 0;
        PendingSessionLoad.Abandon(load.Task, _ => Interlocked.Increment(ref disposed));
        load.SetException(new InvalidOperationException("script cache missing"));
        Assert.Throws<AggregateException>(() => load.Task.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, Volatile.Read(ref disposed));
    }

    private sealed class RecordingTarget : ISessionRetirementTarget
    {
        public List<string> Steps { get; } = new();

        public void StopProcessing() => Steps.Add("StopProcessing");
        public void DetachStreams() => Steps.Add("DetachStreams");
        public void ClearQuestState() => Steps.Add("ClearQuestState");
        public void DetachUi() => Steps.Add("DetachUi");
        public void DisposeSession() => Steps.Add("DisposeSession");
        public void DisposePendingLoad() => Steps.Add("DisposePendingLoad");
        public void ReleaseNode() => Steps.Add("ReleaseNode");
    }
}

public sealed class StartupOutcomeTests
{
    [Fact]
    public void FailureIsLatchedAgainstLateCompletion()
    {
        var outcome = new StartupOutcome();
        var failure = new InvalidOperationException("startup timed out");

        Assert.True(outcome.Fail(failure));
        Assert.False(outcome.Complete());
        Assert.Equal(StartupState.Failed, outcome.State);
        Assert.Same(failure, outcome.Error);
    }

    [Fact]
    public void CompletionIsTerminal()
    {
        var outcome = new StartupOutcome();

        Assert.True(outcome.Complete());
        Assert.False(outcome.Fail(new InvalidOperationException("late failure")));
        Assert.Equal(StartupState.Ready, outcome.State);
        Assert.Null(outcome.Error);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services;
using Radicle.Interop;
using Xunit;

public sealed class FxSystemConverterTests
{
    private sealed class BinaryBuilder
    {
        private readonly List<byte> _bytes = new();

        public void U8(byte value) => _bytes.Add(value);

        public void U16(ushort value)
        {
            U8((byte)value);
            U8((byte)(value >> 8));
        }

        public void U32(uint value)
        {
            U16((ushort)value);
            U16((ushort)(value >> 16));
        }

        public void I32(int value) => U32(unchecked((uint)value));

        public void F32(float value) => U32(BitConverter.SingleToUInt32Bits(value));

        public void Text(string value)
        {
            foreach (var ch in value) U8((byte)ch);
        }

        public void Sized(string value)
        {
            U32((uint)value.Length);
            Text(value);
        }

        public void ShortString(string value)
        {
            U8((byte)value.Length);
            Text(value);
        }

        public void Append(byte[] bytes) => _bytes.AddRange(bytes);

        public byte[] Bytes() => _bytes.ToArray();
    }

    private static byte[] BuildParticleNifFixture()
    {
        byte[] Prefix(uint order, int target)
        {
            var p = new BinaryBuilder();
            p.I32(1);
            p.U32(order);
            p.I32(target);
            p.U8(1);
            return p.Bytes();
        }

        var scale = new BinaryBuilder();
        scale.Append(Prefix(2500, 2));
        scale.U32(3);
        foreach (var value in new[] { 0f, 1f, 0.5f }) scale.F32(value);

        var blocks = new (string Type, byte[] Data)[]
        {
            ("BSPSysScaleModifier", scale.Bytes()),
            ("NiPSysPositionModifier", Prefix(6000, -1)),
            ("NiPSysPositionModifier", Prefix(6000, -1)),
        };
        var types = new List<string>();
        var typeIndices = new List<ushort>();
        foreach (var (type, _) in blocks)
        {
            var idx = types.IndexOf(type);
            if (idx < 0)
            {
                types.Add(type);
                idx = types.Count - 1;
            }
            typeIndices.Add((ushort)idx);
        }

        var w = new BinaryBuilder();
        w.Text("Gamebryo File Format, Version 20.2.0.7\n");
        w.U32(0x14020007U);
        w.U8(1);
        w.U32(12);
        w.U32((uint)blocks.Length);
        w.U32(130);
        for (var i = 0; i < 4; ++i) w.ShortString("");
        w.U16((ushort)types.Count);
        foreach (var type in types) w.Sized(type);
        foreach (var index in typeIndices) w.U16(index);
        foreach (var (_, data) in blocks) w.U32((uint)data.Length);
        string[] strings = { "Sys", "Mod" };
        w.U32((uint)strings.Length);
        w.U32(0);
        foreach (var value in strings) w.Sized(value);
        w.U32(0);
        foreach (var (_, data) in blocks) w.Append(data);
        w.U32(1);
        w.I32(0);
        return w.Bytes();
    }

    private static byte[] U32(params uint[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();
    private static byte[] F32(params float[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();
    private static byte[] Z(string text) => Encoding.ASCII.GetBytes(text + "\0");

    private static byte[] BuildPlugin(params (string Sig, uint FormId, (string Sub, byte[] Data)[] Subs)[] recordsByGroupSig)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);

        void WriteRec(string sig, uint formId, (string Sub, byte[] Data)[] subs)
        {
            var payload = subs.SelectMany(s =>
                Encoding.ASCII.GetBytes(s.Sub).Concat(BitConverter.GetBytes((ushort)s.Data.Length)).Concat(s.Data)).ToArray();
            w.Write(Encoding.ASCII.GetBytes(sig));
            w.Write((uint)payload.Length);
            w.Write(0u);
            w.Write(formId);
            w.Write(0u);
            w.Write((ushort)131);
            w.Write((ushort)0);
            w.Write(payload);
        }

        WriteRec("TES4", 0, new[] { ("HEDR", F32(1.0f).Concat(U32(0, 0x900)).ToArray()) });

        foreach (var group in recordsByGroupSig.GroupBy(r => r.Sig))
        {
            using var inner = new MemoryStream();
            using (var iw = new BinaryWriter(inner))
            {
                foreach (var rec in group)
                {
                    var payload = rec.Subs.SelectMany(s =>
                        Encoding.ASCII.GetBytes(s.Sub).Concat(BitConverter.GetBytes((ushort)s.Data.Length)).Concat(s.Data)).ToArray();
                    iw.Write(Encoding.ASCII.GetBytes(rec.Sig));
                    iw.Write((uint)payload.Length);
                    iw.Write(0u);
                    iw.Write(rec.FormId);
                    iw.Write(0u);
                    iw.Write((ushort)131);
                    iw.Write((ushort)0);
                    iw.Write(payload);
                }
            }
            var body = inner.ToArray();
            w.Write(Encoding.ASCII.GetBytes("GRUP"));
            w.Write((uint)(24 + body.Length));
            w.Write(Encoding.ASCII.GetBytes(group.Key));
            w.Write(0);
            w.Write(0u);
            w.Write(0u);
            w.Write(body);
        }

        return stream.ToArray();
    }

    private static NifParticleBlockInfo Block(int id, string type, string name, params (string Key, double[] Values)[] fields) =>
        new(id, type, name, "", fields.ToDictionary(f => f.Key, f => f.Values, StringComparer.Ordinal));

    [Fact]
    public void ConvertNifReadsNativeParticleNifAndRejectsInvalidInputs()
    {
        var nifBytes = BuildParticleNifFixture();
        var result = FxSystemConverter.ConvertNif(nifBytes, "Meshes/Effects/TestScale.nif");

        Assert.Equal("Meshes/Effects/TestScale.nif", result.SourcePath);
        Assert.Equal(3, result.RawBlockCount);
        Assert.Empty(result.Systems);
        Assert.Equal(3, result.StandaloneModifiers.Count);

        var scale = result.StandaloneModifiers[0];
        Assert.Equal("BSPSysScaleModifier", scale.Type);
        Assert.Equal("Mod", scale.Name);
        Assert.Equal(2500d, scale.Order);
        Assert.True(scale.Active);
        Assert.Equal(new[] { 0d, 1d, 0.5d }, scale.Parameters["scales"]);
        Assert.Equal(6000d, result.StandaloneModifiers[1].Order);

        Assert.Throws<ArgumentException>(() => FxSystemConverter.ConvertNif(ReadOnlySpan<byte>.Empty, "Meshes/Empty.nif"));
        Assert.Throws<RadicleException>(() => FxSystemConverter.ConvertNif(Enumerable.Repeat((byte)7, 16).ToArray(), "Meshes/Bad.nif"));
    }

    [Fact]
    public void ConvertBlocksConvertsTwelveFo4FxHostsAndRoundTripsJson()
    {
        var hosts = new (string Path, string EmitterType, string ModifierType, int MaxVertices, int ActiveCount, bool Master)[]
        {
            ("Meshes/Effects/CampfireFlame01.nif", "NiPSysCylinderEmitter", "BSPSysSimpleColorModifier", 256, 64, false),
            ("Meshes/Effects/SaugusFoundrySparks.nif", "NiPSysBoxEmitter", "NiPSysGravityModifier", 512, 128, false),
            ("Meshes/Effects/SteamVent01.nif", "NiPSysSphereEmitter", "NiPSysDragModifier", 192, 48, false),
            ("Meshes/Effects/ChimneySmoke01.nif", "NiPSysCylinderEmitter", "BSPSysScaleModifier", 320, 80, false),
            ("Meshes/Effects/WaterfallMist01.nif", "NiPSysBoxEmitter", "BSPSysLODModifier", 400, 96, false),
            ("Meshes/Effects/RadstormDust01.nif", "NiPSysBoxEmitter", "NiPSysWindModifier", 600, 140, false),
            ("Meshes/Effects/PlasmaMuzzle01.nif", "NiPSysSphereEmitter", "NiPSysRotationModifier", 128, 32, false),
            ("Meshes/Effects/LaserImpact01.nif", "NiPSysMeshEmitter", "BSPSysSubTexModifier", 96, 24, false),
            ("Meshes/Effects/CryoMist01.nif", "NiPSysCylinderEmitter", "NiPSysAgeDeathModifier", 220, 55, false),
            ("Meshes/Effects/FragExplosionDebris01.nif", "NiPSysSphereEmitter", "NiPSysSpawnModifier", 384, 110, false),
            ("Meshes/Effects/OilSlickFire01.nif", "NiPSysBoxEmitter", "NiPSysPositionModifier", 280, 72, false),
            ("Meshes/Effects/GlowingSporesMaster01.nif", "NiPSysMeshEmitter", "NiPSysBoundUpdateModifier", 160, 40, true),
        };

        Assert.True(hosts.Length >= 10);

        foreach (var host in hosts)
        {
            var blocks = new List<NifParticleBlockInfo>
            {
                Block(0, host.Master ? "BSMasterParticleSystem" : "NiParticleSystem", "FxRoot",
                    ("world_space", new[] { 1d }),
                    ("translation", new[] { 1.5, 2.0, -0.5 }),
                    ("scale", new[] { 1.25 }),
                    ("data", new[] { 1d }),
                    ("modifiers", new[] { 3d, 2d }),
                    ("particle_systems", host.Master ? new[] { 4d } : Array.Empty<double>())),
                Block(1, "NiPSysData", "FxData",
                    ("max_vertices", new double[] { host.MaxVertices }),
                    ("active_count", new double[] { host.ActiveCount })),
                Block(2, host.EmitterType, "Emitter",
                    ("order", new[] { 100d }),
                    ("active", new[] { 1d }),
                    ("speed", new[] { 12.5 }),
                    ("life_span", new[] { 2.5 }),
                    ("initial_radius", new[] { 0.4 }),
                    ("initial_color", new[] { 1d, 0.6, 0.2, 1d }),
                    ("width", new[] { 2d }),
                    ("height", new[] { 3d }),
                    ("depth", new[] { 1.5 }),
                    ("radius", new[] { 0.8 })),
                Block(3, host.ModifierType, "PrimaryMod",
                    ("order", new[] { 2500d }),
                    ("active", new[] { 1d }),
                    ("strength", new[] { 9.8 }),
                    ("scales", new[] { 0.2, 1.0, 0.0 })),
            };

            if (host.Master)
            {
                blocks.Add(Block(4, "NiParticleSystem", "ChildSpore",
                    ("world_space", new[] { 0d }),
                    ("data", new[] { -1d }),
                    ("modifiers", Array.Empty<double>())));
            }

            var converted = FxSystemConverter.ConvertBlocks(blocks, host.Path);
            var json = FxSystemConverter.Serialize(converted);
            var roundTripped = FxSystemConverter.Deserialize(json);

            Assert.Equal(host.Path, roundTripped.SourcePath);
            Assert.NotEmpty(roundTripped.Systems);
            var sys = roundTripped.Systems[0];
            Assert.Equal(host.MaxVertices, sys.MaxVertices);
            Assert.Equal(host.ActiveCount, sys.ActiveCount);
            Assert.True(sys.WorldSpace);
            Assert.Single(sys.Emitters);
            Assert.Equal(host.EmitterType, sys.Emitters[0].Type);
            Assert.Single(sys.Modifiers);
            Assert.Equal(host.ModifierType, sys.Modifiers[0].Type);
            if (host.Master) Assert.Equal(new[] { 4 }, sys.MasterChildSystems);
        }
    }

    [Fact]
    public void ConvertAddOnNodeAndEffectRecordsUseNativeAbi7650Bindings()
    {
        var impactData = F32(0.25f).Concat(U32(2)).Concat(F32(15f, 8f)).Concat(U32(4)).Concat(new byte[] { 1, 3, 0, 0 }).ToArray();
        var hazardData = U32(5).Concat(F32(10f, 20f, 30f, 40f)).Concat(U32(2, 0x801, 0, 0x801, 0)).Concat(F32(0.5f, 0.75f, 1.5f)).ToArray();

        var pluginBytes = BuildPlugin(
            ("ADDN", 0x800, new[]
            {
                ("DATA", U32(283)),
                ("LNAM", U32(0x801)),
                ("MODL", Z("Effects\\FireAddOn.nif")),
                ("DNAM", U32(0x0002011B)),
            }),
            ("IPCT", 0x801, new[]
            {
                ("EDID", Z("ImpactFx")),
                ("MODL", Z("Effects\\Hit.nif")),
                ("DATA", impactData),
                ("DNAM", U32(0x802)),
            }),
            ("IPDS", 0x802, new[]
            {
                ("EDID", Z("ImpactSetFx")),
                ("PNAM", U32(0x801, 0)),
            }),
            ("ARTO", 0x803, new[]
            {
                ("EDID", Z("ArtObjFx")),
                ("MODL", Z("Effects\\Art.nif")),
                ("DNAM", U32(1)),
            }),
            ("HAZD", 0x804, new[]
            {
                ("EDID", Z("HazardFx")),
                ("DNAM", hazardData),
            }),
            ("STAT", 0x805, new[]
            {
                ("EDID", Z("NonEffectRock")),
            }));

        var dir = Path.Combine(Path.GetTempPath(), "fx_m8_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var espPath = Path.Combine(dir, "FxHost.esp");
            File.WriteAllBytes(espPath, pluginBytes);
            using var env = RadicleEnvironment.Load(new[] { espPath });

            var nifBytes = BuildParticleNifFixture();
            var addn = FxSystemConverter.ConvertAddOnNode(
                env,
                env.Winner(new FormKey("FxHost.esp", 0x800))!.Value,
                path => path == "Effects\\FireAddOn.nif" ? nifBytes : null);

            Assert.Equal(283u, addn.NodeIndex);
            Assert.Equal(new FormKey("FxHost.esp", 0x801), addn.Light);
            Assert.Equal("Effects\\FireAddOn.nif", addn.ModelPath);
            Assert.Equal((ushort)283, addn.MasterParticleCap);
            Assert.Equal((ushort)2, addn.Flags);
            Assert.NotNull(addn.Particles);
            Assert.Equal(3, addn.Particles!.RawBlockCount);

            var ipct = FxSystemConverter.ConvertEffectRecord(env, env.Winner(new FormKey("FxHost.esp", 0x801))!.Value);
            Assert.Equal("IPCT", ipct.Signature);
            Assert.Equal("ImpactFx", ipct.EditorId);
            Assert.Equal("Effects\\Hit.nif", ipct.ModelPath);
            Assert.Equal(0.25, ipct.Fields["effect_duration"][0]);

            var ipds = FxSystemConverter.ConvertEffectRecord(env, env.Winner(new FormKey("FxHost.esp", 0x802))!.Value);
            Assert.Equal("IPDS", ipds.Signature);
            Assert.Contains(ipds.Links, l => l.Name == "first" && l.Key == new FormKey("FxHost.esp", 0x801));

            var arto = FxSystemConverter.ConvertEffectRecord(env, env.Winner(new FormKey("FxHost.esp", 0x803))!.Value);
            Assert.Equal("ARTO", arto.Signature);
            Assert.Equal("Effects\\Art.nif", arto.ModelPath);

            var hazd = FxSystemConverter.ConvertEffectRecord(env, env.Winner(new FormKey("FxHost.esp", 0x804))!.Value);
            Assert.Equal("HAZD", hazd.Signature);
            Assert.Equal(5d, hazd.Fields["limit"][0]);

            var nonEffect = env.Winner(new FormKey("FxHost.esp", 0x805))!.Value;
            var ex = Assert.Throws<RadicleException>(() => FxSystemConverter.ConvertEffectRecord(env, nonEffect));
            Assert.Equal(Radicle.Interop.Native.Status.InvalidArgument, ex.Status);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
}
