using System;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class ModSafeOverrideGateTests
{
    private static readonly ScriptSpec SampleScript = new(
        "VanillaFastScript",
        "Scriptname VanillaFastScript extends Quest\n" +
        "Int Function Compute()\n  return 1\nEndFunction\n");

    private static (IScriptHost Host, ScriptInstance Instance, ScriptOverrideRegistry Registry) CreateSetup()
    {
        var gate = TestHosts.DefaultGate();
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"), SampleScript);
        var instance = host.Attach("VanillaFastScript", owner: PapyrusOwnerId.ForForm("000100:Test.esm"));
        var registry = new ScriptOverrideRegistry(gate);
        return (host, instance, registry);
    }

    [Fact]
    public void MatchingVanillaHashAllowsOverrideCaseInsensitively()
    {
        var (_, instance, registry) = CreateSetup();
        var vanillaBytes = Encoding.UTF8.GetBytes("vanilla-pex-v1");
        var vanillaHash = VanillaScriptOverrideGate.ComputeSha256Hex(vanillaBytes);
        var called = 0;

        registry.RegisterVanillaOverride(
            "VanillaFastScript",
            "Compute",
            0,
            [vanillaHash.ToLowerInvariant()],
            _ =>
            {
                called++;
                return OverrideResult.Handled(PapyrusValue.FromInt(99));
            });
        registry.ActiveScriptSha256 = _ => vanillaHash.ToUpperInvariant();

        Assert.True(registry.ShouldUseOverride("VanillaFastScript", "Compute", vanillaBytes));
        var result = registry.TryInvoke(instance, "Compute", Array.Empty<PapyrusValue>());

        Assert.Equal(OverrideOutcome.Handled, result.Outcome);
        Assert.Equal(PapyrusValue.FromInt(99), result.Value);
        Assert.Equal(1, called);
        Assert.Equal(1, registry.HandledCount);
        Assert.Equal(0, registry.BypassedModdedCount);
    }

    [Fact]
    public void ModdedPexHashBypassesOverrideCleanly()
    {
        var (_, instance, registry) = CreateSetup();
        var vanillaBytes = Encoding.UTF8.GetBytes("vanilla-pex-v1");
        var moddedBytes = Encoding.UTF8.GetBytes("user-modded-pex-v1");
        var vanillaHash = VanillaScriptOverrideGate.ComputeSha256Hex(vanillaBytes);
        var moddedHash = VanillaScriptOverrideGate.ComputeSha256Hex(moddedBytes);
        var called = 0;

        registry.RegisterVanillaOverride(
            "VanillaFastScript",
            "Compute",
            0,
            [vanillaHash],
            _ =>
            {
                called++;
                return OverrideResult.Handled(PapyrusValue.FromInt(99));
            });
        registry.ActiveScriptSha256 = _ => moddedHash;

        Assert.False(registry.ShouldUseOverride("VanillaFastScript", "Compute", moddedBytes));
        var result = registry.TryInvoke(instance, "Compute", Array.Empty<PapyrusValue>());

        Assert.Equal(OverrideOutcome.Declined, result.Outcome);
        Assert.Equal(0, called);
        Assert.Equal(0, registry.HandledCount);
        Assert.Equal(1, registry.DeclinedCount);
        Assert.Equal(1, registry.BypassedModdedCount);
    }

    [Fact]
    public void MissingOrUnknownHashWhenGatedBypassesSafely()
    {
        var (_, instance, registry) = CreateSetup();
        var vanillaHash = VanillaScriptOverrideGate.ComputeSha256Hex(Encoding.UTF8.GetBytes("vanilla-pex-v1"));
        var called = 0;

        registry.RegisterVanillaOverride(
            "VanillaFastScript",
            "Compute",
            0,
            [vanillaHash],
            _ =>
            {
                called++;
                return OverrideResult.Handled(PapyrusValue.FromInt(99));
            });

        var withoutProvider = registry.TryInvoke(instance, "Compute", Array.Empty<PapyrusValue>());
        Assert.Equal(OverrideOutcome.Declined, withoutProvider.Outcome);

        registry.ActiveScriptSha256 = _ => null;
        var withNullHash = registry.TryInvoke(instance, "Compute", Array.Empty<PapyrusValue>());
        Assert.Equal(OverrideOutcome.Declined, withNullHash.Outcome);

        Assert.Equal(0, called);
        Assert.Equal(2, registry.BypassedModdedCount);
        Assert.False(registry.ShouldUseOverride("VanillaFastScript", "Compute", ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void MultipleValidVanillaHashesBothAllowOverride()
    {
        var (_, instance, registry) = CreateSetup();
        var preNextGen = Encoding.UTF8.GetBytes("fo4-pre-ng-pex");
        var nextGen = Encoding.UTF8.GetBytes("fo4-next-gen-pex");
        var hashPreNg = VanillaScriptOverrideGate.ComputeSha256Hex(preNextGen);
        var hashNg = VanillaScriptOverrideGate.ComputeSha256Hex(nextGen);

        registry.RegisterVanillaOverride(
            "VanillaFastScript",
            "Compute",
            0,
            [hashPreNg, hashNg],
            _ => OverrideResult.Handled(PapyrusValue.FromInt(77)));

        registry.ActiveScriptSha256 = _ => hashPreNg;
        Assert.Equal(OverrideOutcome.Handled, registry.TryInvoke(instance, "Compute", Array.Empty<PapyrusValue>()).Outcome);

        registry.ActiveScriptSha256 = _ => hashNg;
        Assert.Equal(OverrideOutcome.Handled, registry.TryInvoke(instance, "Compute", Array.Empty<PapyrusValue>()).Outcome);

        Assert.True(registry.ShouldUseOverride("VanillaFastScript", "Compute", preNextGen));
        Assert.True(registry.ShouldUseOverride("VanillaFastScript", "Compute", nextGen));
        Assert.Equal(2, registry.HandledCount);
        Assert.Equal(0, registry.BypassedModdedCount);
    }

    [Fact]
    public void UngatedRegisterRemainsBackwardCompatible()
    {
        var (_, instance, registry) = CreateSetup();
        registry.Register("VanillaFastScript", "Compute", 0, _ => OverrideResult.Handled(PapyrusValue.FromInt(5)));

        var result = registry.TryInvoke(instance, "Compute", Array.Empty<PapyrusValue>());
        Assert.Equal(OverrideOutcome.Handled, result.Outcome);
        Assert.Equal(PapyrusValue.FromInt(5), result.Value);
        Assert.True(registry.ShouldUseOverride("VanillaFastScript", "Compute", Encoding.UTF8.GetBytes("anything")));
    }
}
