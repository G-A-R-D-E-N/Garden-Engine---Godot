using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class LazyVmPexLoadingTests
{
    private static IReadOnlyDictionary<string, byte[]> CompileAll(params (string Name, string Source)[] sources) =>
        ConformanceScripts.Compile(sources);

    [Fact]
    public void StartupOnlyLoadsUsedScriptsAndParentChainsIntoVmLeavingUnusedScriptsUnloaded()
    {
        var compiled = CompileAll(
            ("BaseScript", "ScriptName BaseScript\nInt Function BaseValue()\nReturn 10\nEndFunction"),
            ("ChildScript", "ScriptName ChildScript extends BaseScript\nInt Function Total()\nReturn BaseValue() + 5\nEndFunction"),
            ("UnusedQuestA", "ScriptName UnusedQuestA\nFunction NeverCalled()\nEndFunction"),
            ("UnusedQuestB", "ScriptName UnusedQuestB extends BaseScript\nFunction AlsoUnused()\nEndFunction"));

        using var host = new RadicleScriptHost(TestHosts.Gate(), compiled.Values);

        Assert.Equal(4, host.IndexedPexCount);
        Assert.Equal(0, host.LoadedPexCount);
        Assert.True(host.HasScript("ChildScript"));
        Assert.True(host.HasScript("UnusedQuestA"));
        Assert.Equal(0, host.LoadedPexCount);
        Assert.True(((IHostTypeMetadata)host).ScriptInherits("ChildScript", "BaseScript"));
        Assert.True(((IHostTypeMetadata)host).ScriptInherits("UnusedQuestB", "BaseScript"));
        Assert.Equal(0, host.LoadedPexCount);

        var instance = host.Attach("ChildScript");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Total");

        Assert.True(result.Completed, result.Message);
        Assert.Equal(PapyrusValue.FromInt(15), result.Value);
        Assert.True(host.IsScriptLoadedInVm("BaseScript"));
        Assert.True(host.IsScriptLoadedInVm("ChildScript"));
        Assert.False(host.IsScriptLoadedInVm("UnusedQuestA"));
        Assert.False(host.IsScriptLoadedInVm("UnusedQuestB"));
        Assert.Equal(2, host.LoadedPexCount);
    }

    [Fact]
    public void ModOverrideScriptExtendingVanillaParentLoadsWinningModAndParentOnDemand()
    {
        var vanilla = CompileAll(
            ("VanillaBase", "ScriptName VanillaBase\nInt Function Seed()\nReturn 40\nEndFunction"),
            ("ModChild", "ScriptName ModChild extends VanillaBase\nInt Function Answer()\nReturn Seed() + 1\nEndFunction"));
        var modOverride = CompileAll(
            ("VanillaBase", "ScriptName VanillaBase\nInt Function Seed()\nReturn 40\nEndFunction"),
            ("ModChild", "ScriptName ModChild extends VanillaBase\nInt Function Answer()\nReturn Seed() + 2\nEndFunction"));

        var loadOrder = new[]
        {
            vanilla["VanillaBase"],
            vanilla["ModChild"],
            modOverride["ModChild"],
        };

        using var host = new RadicleScriptHost(TestHosts.Gate(), loadOrder);
        Assert.Equal(0, host.LoadedPexCount);

        var instance = host.Attach("ModChild");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Answer");

        Assert.True(result.Completed, result.Message);
        Assert.Equal(PapyrusValue.FromInt(42), result.Value);
        Assert.True(host.IsScriptLoadedInVm("VanillaBase"));
        Assert.True(host.IsScriptLoadedInVm("ModChild"));
    }

    [Fact]
    public void LazyAndEagerHostsMatchOnHasScriptInheritanceAndExecution()
    {
        var compiled = CompileAll(
            ("RootType", "ScriptName RootType\nInt Function Compute()\nReturn 7\nEndFunction"),
            ("SubType", "ScriptName SubType extends RootType\nInt Function Doubled()\nReturn Compute() * 2\nEndFunction"),
            ("DormantType", "ScriptName DormantType\nFunction Idle()\nEndFunction"));

        using var lazy = new RadicleScriptHost(TestHosts.Gate(), compiled.Values, OnInitArrivalPolicy.Refuse, PapyrusHostDefaults.StepBudget, lazyLoad: true);
        using var eager = new RadicleScriptHost(TestHosts.Gate(), compiled.Values, OnInitArrivalPolicy.Refuse, PapyrusHostDefaults.StepBudget, lazyLoad: false);

        Assert.Equal(eager.HasScript("SubType"), lazy.HasScript("SubType"));
        Assert.Equal(eager.HasScript("DormantType"), lazy.HasScript("DormantType"));
        Assert.Equal(eager.HasScript("MissingType"), lazy.HasScript("MissingType"));
        Assert.Equal(eager.ChainEndsInLoadedRoot("SubType"), lazy.ChainEndsInLoadedRoot("SubType"));
        Assert.Equal(eager.HasInvalidParentChain("SubType"), lazy.HasInvalidParentChain("SubType"));
        Assert.Equal(3, eager.LoadedPexCount);
        Assert.Equal(0, lazy.LoadedPexCount);

        var lazyInst = lazy.Attach("SubType");
        var eagerInst = eager.Attach("SubType");
        Assert.True(lazy.Initialize(lazyInst).Completed);
        Assert.True(eager.Initialize(eagerInst).Completed);
        Assert.Equal(
            eager.RunEvent(eagerInst, "Doubled").Value,
            lazy.RunEvent(lazyInst, "Doubled").Value);
        Assert.Equal(2, lazy.LoadedPexCount);
    }

    [Fact]
    public void NativeReturningCoreEngineSubtypeLoadsSubtypeOnFirstUseWithoutTypeMismatch()
    {
        var compiled = CompileAll(
            ("Form", "ScriptName Form"),
            ("ObjectReference", "ScriptName ObjectReference extends Form"),
            ("Actor", "ScriptName Actor extends ObjectReference"),
            ("Probe", "ScriptName Probe\nObjectReference Function Spawn() global native\nFunction Accept(ObjectReference r) global native"),
            ("Caller", "ScriptName Caller\nFunction Go()\n  Probe.Accept(Probe.Spawn())\nEndFunction"));

        using var host = new RadicleScriptHost(TestHosts.Gate(), compiled.Values);
        Assert.Equal(0, host.LoadedPexCount);

        string? receivedType = null;
        host.RegisterNative(new NativeId("Probe", "Spawn"), _ =>
            PapyrusValue.FromObject(new EngineObjectReference("000A01:Test.esp") { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Accept"), args =>
        {
            receivedType = (args[0].Reference as EngineObjectReference)?.ScriptType;
            return PapyrusValue.None;
        });

        var inst = host.Attach("Caller");
        Assert.True(host.Initialize(inst).Completed);
        var result = host.RunEvent(inst, "Go");
        Assert.True(result.Completed, result.Message);
        Assert.Equal("Actor", receivedType);
        Assert.True(host.IsScriptLoadedInVm("Actor"));
    }

    [Fact]
    public void StartQuestOnDisposedLazyHostReturnsRefusalInsteadOfThrowing()
    {
        var compiled = CompileAll(
            ("QuestScript", "ScriptName QuestScript\nEvent OnInit()\nEndEvent"));

        var host = new RadicleScriptHost(TestHosts.Gate(), compiled.Values);
        host.Dispose();

        var start = host.StartQuest("000100:Test.esp", new[] { "QuestScript" }, System.Array.Empty<HostQuestProperty>(), 0, 0,
            new Dictionary<string, Dictionary<string, PapyrusValue>>());
        Assert.False(start.Applied);
        Assert.Contains("PapyrusRuntime", start.Reason, System.StringComparison.Ordinal);
    }
}
