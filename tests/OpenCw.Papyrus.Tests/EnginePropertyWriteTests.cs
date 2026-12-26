using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class EnginePropertyWriteTests
{
    private const string Owner = "0000AA:Fallout4.esm";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnObjectWrittenOnAQuestScriptSticksWhetherOrNotTheQuestHasStarted(bool startedFirst)
    {
        using var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            new ScriptSpec("Quest", "Scriptname Quest\n"),
            new ScriptSpec("LayerThing", "Scriptname LayerThing\n"),
            new ScriptSpec("LayerQuest", "Scriptname LayerQuest extends Quest\n" +
                "LayerThing Property Layer Auto Hidden\nBool Property Held Auto\n" +
                "Function Check()\n  Held = Layer != None\nEndFunction\n"),
            new ScriptSpec("LayerWriter", "Scriptname LayerWriter\n" +
                "LayerQuest Property Other Auto\nLayerThing Property Thing Auto\nBool Property ReadBack Auto\n" +
                "Function Run()\n  Other.Layer = Thing\n  ReadBack = Other.Layer == Thing\nEndFunction\n"));
        var writer = host.Attach("LayerWriter", new Dictionary<string, PapyrusValue>
        {
            ["Other"] = PapyrusValue.FromObject(new EngineObjectReference(Owner)),
            ["Thing"] = PapyrusValue.FromObject(new EngineObjectReference("0000BB:Fallout4.esm")),
        });
        Assert.True(host.Initialize(writer).Completed, writer.Failure);
        var quest = startedFirst ? host.Attach("LayerQuest", owner: PapyrusOwnerId.ForForm(Owner)) : null;
        if (quest is not null) Assert.True(host.Initialize(quest).Completed, quest.Failure);

        var run = host.RunEvent(writer, "Run");
        Assert.True(run.Completed, run.Message);
        Assert.True(host.TryReadScalarProperty(writer, "ReadBack", out var readBack));
        Assert.Equal(true, readBack);

        quest ??= host.Attach("LayerQuest", owner: PapyrusOwnerId.ForForm(Owner));
        if (!startedFirst) Assert.True(host.Initialize(quest).Completed, quest.Failure);
        var check = host.RunEvent(quest, "Check");
        Assert.True(check.Completed, check.Message);
        Assert.True(host.TryReadScalarProperty(quest, "Held", out var held));
        Assert.Equal(true, held);
    }
}
