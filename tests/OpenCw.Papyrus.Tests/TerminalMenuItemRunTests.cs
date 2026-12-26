using System.Collections.Generic;
using Xunit;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCw.Papyrus.Tests;

public sealed class TerminalMenuItemRunTests : HostFixture
{
    const string Terminal = "000800:Fallout4.esm";
    const string Placed = "000900:Fallout4.esm";

    static readonly ScriptSpec[] Scripts =
    {
        TestHosts.Stub("ScriptObject"),
        TestHosts.Stub("Form"),
        TestHosts.Stub("ObjectReference", "Form"),
        TestHosts.Stub("Recorder", null, "Function Hit(Int tag) global native", "Function See(ObjectReference target) global native"),
        TestHosts.Stub("TerminalScript", null,
            "Event OnMenuItemRun(Int auiMenuItemID, ObjectReference akTerminalRef)\n  Recorder.Hit(auiMenuItemID)\n  Recorder.See(akTerminalRef)\nEndEvent"),
    };

    [Fact]
    public void TheTerminalScriptReceivesTheItemNumberAndThePlacedTerminal()
    {
        var gate = QuestStartupBindingTests.Gate();
        var session = new GameSession(Track(TestHosts.Create(HostKind.Radicle, gate, Scripts)), gate);
        var items = new List<long>();
        string? terminal = null;
        session.Host.RegisterNative(new NativeId("Recorder", "Hit"), args =>
        {
            items.Add(args[0].Integer);
            return PapyrusValue.None;
        });
        session.Host.RegisterNative(new NativeId("Recorder", "See"), args =>
        {
            terminal = Assert.IsType<EngineObjectReference>(args[0].Reference).Identity;
            return PapyrusValue.None;
        });

        var result = session.RunTerminalMenuItem(Terminal, [new ScriptAttachment("TerminalScript", [])], 3, Placed);

        Assert.True(result.Completed, result.Detail);
        Assert.Equal([3L], items);
        Assert.Equal(Placed, terminal);
    }
}
