using OpenCommonwealth.Services.Papyrus.Host;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class UnwrittenPropertyReadTests
{
    [Fact]
    public void AQuestVariableNoScriptHasWrittenReadsItsStartingValue()
    {
        using var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(), new ScriptSpec("MirrorFlags",
            "Scriptname MirrorFlags\n" +
            "Int Property var_MirrorSequenceDone Auto Conditional\n" +
            "Int Property Started = 3 Auto Conditional\n" +
            "Float Property Weight Auto\nBool Property Seen Auto\n" +
            "Function Finish()\n  var_MirrorSequenceDone = 1\nEndFunction\n"));
        var instance = host.Attach("MirrorFlags");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        Assert.True(host.TryReadScalarProperty(instance, "var_MirrorSequenceDone", out var done));
        Assert.Equal(0, done);
        Assert.True(host.TryReadScalarProperty(instance, "Started", out var started));
        Assert.Equal(3, started);
        Assert.True(host.TryReadScalarProperty(instance, "Weight", out var weight));
        Assert.Equal(0f, weight);
        Assert.True(host.TryReadScalarProperty(instance, "Seen", out var seen));
        Assert.Equal(false, seen);
        Assert.False(host.TryReadScalarProperty(instance, "NotDeclared", out _));

        Assert.True(host.RunEvent(instance, "Finish").Completed, instance.Failure);

        Assert.True(host.TryReadScalarProperty(instance, "var_MirrorSequenceDone", out done));
        Assert.Equal(1, done);
    }
}
