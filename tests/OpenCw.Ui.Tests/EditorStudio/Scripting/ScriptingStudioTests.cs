using System;
using OpenCommonwealth.Editor.Scripting;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Editor.Tests.Scripting;

public sealed class ScriptingStudioTests
{
    [Fact]
    public void PapyrusStudioModel_ValidateSyntax_ValidScript_HasNoErrors()
    {
        var doc = new PapyrusDocument(
            "MyQuest",
            "Quest",
            """
            Scriptname MyQuest extends Quest
            ; Line comment with "quote" and (paren
            Event OnInit()
                If true
                    Debug.Notification("Hello")
                EndIf
            EndEvent
            """);

        var diagnostics = PapyrusStudioModel.ValidateSyntax(doc);
        Assert.DoesNotContain(diagnostics, d => d.Severity == PapyrusDiagnosticSeverity.Error);
    }

    [Fact]
    public void PapyrusStudioModel_ValidateSyntax_FlagsMissingHeaderAndUnclosedBlock()
    {
        var doc = new PapyrusDocument(
            "Broken",
            "ScriptObject",
            """
            Event OnInit()
                If true
            """);

        var diagnostics = PapyrusStudioModel.ValidateSyntax(doc);
        Assert.Contains(diagnostics, d => d.Code == "PAP101");
        Assert.Contains(diagnostics, d => d.Code == "PAP120");
    }

    [Fact]
    public void PapyrusStudioModel_CompileActive_DelegatesToNativeAdapterAndClearsDirty()
    {
        var model = new PapyrusStudioModel();
        var doc = model.AddDocument(new PapyrusDocument(
            "TestScript",
            "ScriptObject",
            "Scriptname TestScript extends ScriptObject\nEvent OnInit()\nEndEvent\n",
            isDirty: true));

        // Without adapter -> RAD000 error
        var noAdapter = model.CompileActive();
        Assert.False(noAdapter.Succeeded);
        Assert.Contains(noAdapter.Diagnostics, d => d.Code == "RAD000");

        // With native Radicle adapter -> succeeds and marks clean
        bool adapterCalled = false;
        model.CompileAdapter = (name, src, imports) =>
        {
            adapterCalled = true;
            Assert.Equal("TestScript", name);
            Assert.Contains("Scriptname TestScript", src);
            return new PapyrusCompileResult(true, [], [0x01, 0x02], "OK");
        };

        var result = model.CompileActive();
        Assert.True(adapterCalled);
        Assert.True(result.Succeeded);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void PapyrusStudioModel_DecompileVmadAndSeqWorkCorrectly()
    {
        var model = new PapyrusStudioModel();
        model.DecompileAdapter = (bytes, name) =>
            new PapyrusDecompileResult(true, $"Scriptname {name} extends Quest\n", []);

        var decomp = model.DecompilePex([0xDE, 0xAD], "RecoveredQuest");
        Assert.True(decomp.Succeeded);
        Assert.Equal("RecoveredQuest", model.ActiveDocument?.ScriptName);
        Assert.Equal("Quest", model.ActiveDocument?.ExtendsType);

        var fk1 = new FormKey("Main.esm", 0x000100);
        var fk2 = new FormKey("DLC.esm", 0x000200);
        var fk3 = new FormKey("Main.esm", 0x000050);

        var att = model.GetOrCreateAttachment("RecoveredQuest");
        att.SetProperty(new VmadPropertyBinding("StageRef", "ObjectReference", "None", fk1));
        att.SetProperty(new VmadPropertyBinding("StageRef", "ObjectReference", "Updated", fk3));
        Assert.Single(att.Properties);
        Assert.Equal("Updated", att.Properties[0].Value);
        Assert.True(att.RemoveProperty("StageRef"));
        Assert.Empty(att.Properties);

        model.AddOrUpdateSeqEntry(new SeqExportEntry(fk1, "MQ101", StartGameEnabled: true));
        model.AddOrUpdateSeqEntry(new SeqExportEntry(fk2, "DLC_Disabled", StartGameEnabled: false));
        model.AddOrUpdateSeqEntry(new SeqExportEntry(fk3, "MQ001", StartGameEnabled: true));

        var exported = model.BuildSeqExportFormKeys();
        Assert.Equal(2, exported.Count);
        Assert.Equal(fk3, exported[0]);
        Assert.Equal(fk1, exported[1]);

        string manifest = model.BuildSeqManifestText();
        Assert.Contains("MQ001", manifest);
        Assert.Contains("MQ101", manifest);
        Assert.DoesNotContain("DLC_Disabled", manifest);

        Assert.True(PapyrusStudioModel.TryParseFormKey("000100:Main.esm", out var parsedStd));
        Assert.Equal(fk1, parsedStd);
        Assert.True(PapyrusStudioModel.TryParseFormKey("Main.esm:0x000100", out var parsedAlt));
        Assert.Equal(fk1, parsedAlt);
        Assert.False(PapyrusStudioModel.TryParseFormKey("invalid", out _));
    }

    [Fact]
    public void BlueprintGraphModel_PinCompatibilityAndTryConnectValidation()
    {
        var graph = new BlueprintGraphModel();
        var ev = graph.AddNode(BlueprintNode.CreateEvent("ev1", "OnInit"));
        var br = graph.AddNode(BlueprintNode.CreateBranch("br1"));
        var litInt = graph.AddNode(BlueprintNode.CreateLiteral("lit1", BlueprintPinType.Int, "42"));
        var litFloat = graph.AddNode(BlueprintNode.CreateSetProperty("setF", "Health", BlueprintPinType.Float));

        Assert.True(BlueprintGraphModel.AreTypesCompatible(BlueprintPinType.Int, BlueprintPinType.Float));
        Assert.False(BlueprintGraphModel.AreTypesCompatible(BlueprintPinType.Exec, BlueprintPinType.Bool));
        Assert.True(BlueprintGraphModel.AreTypesCompatible(BlueprintPinType.Form, BlueprintPinType.Object));

        Assert.True(graph.TryConnect(ev.Id, "exec_out", br.Id, "exec_in", out var edge, out var err));
        Assert.NotNull(edge);
        Assert.Null(err);

        // Duplicate rejected
        Assert.False(graph.TryConnect(ev.Id, "exec_out", br.Id, "exec_in", out _, out _));

        // Self-loop rejected
        Assert.False(graph.TryConnect(br.Id, "true", br.Id, "exec_in", out _, out _));

        // Incompatible Exec -> Bool rejected
        Assert.False(graph.TryConnect(ev.Id, "exec_out", br.Id, "cond", out _, out _));

        // Int -> Float widening allowed
        Assert.True(graph.TryConnect(litInt.Id, "value", litFloat.Id, "value", out _, out _));
    }

    [Fact]
    public void BlueprintGraphModel_ValidateDetectsCycleAndOrphan()
    {
        var graph = new BlueprintGraphModel();
        var br1 = graph.AddNode(BlueprintNode.CreateBranch("br1"));
        var br2 = graph.AddNode(BlueprintNode.CreateBranch("br2"));
        graph.AddNode(BlueprintNode.CreateCallFunction("orphan", "Debug.Trace"));

        Assert.True(graph.TryConnect(br1.Id, "true", br2.Id, "exec_in", out _, out _));
        Assert.True(graph.TryConnect(br2.Id, "true", br1.Id, "exec_in", out _, out _));

        var diags = graph.Validate();
        Assert.Contains(diags, d => d.Code == "BP020"); // Exec cycle
        Assert.Contains(diags, d => d.Code == "BP010" && d.NodeId == "orphan"); // Orphan
    }

    [Fact]
    public void BlueprintGraphModel_GeneratePapyrusSource_IsDeterministic()
    {
        var graph = new BlueprintGraphModel();
        var ev = graph.AddNode(BlueprintNode.CreateEvent("ev1", "OnInit"));
        var br = graph.AddNode(BlueprintNode.CreateBranch("br1"));
        var cond = graph.AddNode(BlueprintNode.CreateLiteral("litBool", BlueprintPinType.Bool, "true"));
        var setProp = graph.AddNode(BlueprintNode.CreateSetProperty("sp1", "Counter", BlueprintPinType.Int));
        var litInt = graph.AddNode(BlueprintNode.CreateLiteral("litInt", BlueprintPinType.Int, "5"));
        var call = graph.AddNode(BlueprintNode.CreateCallFunction("call1", "Debug.Notification"));

        graph.TryConnect(ev.Id, "exec_out", br.Id, "exec_in", out _, out _);
        graph.TryConnect(cond.Id, "value", br.Id, "cond", out _, out _);
        graph.TryConnect(br.Id, "true", setProp.Id, "exec_in", out _, out _);
        graph.TryConnect(litInt.Id, "value", setProp.Id, "value", out _, out _);
        graph.TryConnect(br.Id, "false", call.Id, "exec_in", out _, out _);

        string expected =
            "Scriptname DemoScript extends Quest\n\n" +
            "Int Property Counter Auto\n\n" +
            "Event OnInit()\n" +
            "    If true\n" +
            "        Counter = 5\n" +
            "    Else\n" +
            "        Debug.Notification()\n" +
            "    EndIf\n" +
            "EndEvent\n";

        string first = graph.GeneratePapyrusSource("DemoScript", "Quest");
        string second = graph.GeneratePapyrusSource("DemoScript", "Quest");
        Assert.Equal(expected, first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void BehaviorGraphStudioModel_LoadFilterAndStagedEdits()
    {
        var model = new BehaviorGraphStudioModel();
        model.LoadFromNodes([
            new BehaviorGraphNode(
                "root_01",
                "RootBehavior",
                "hkbBehaviorGraph",
                children: ["sm_01"],
                properties: [new("name", "RootBehavior"), new("enable", "true")]),
            new BehaviorGraphNode(
                "sm_01",
                "LocomotionStateMachine",
                "hkbStateMachine",
                children: ["clip_01"],
                properties: [new("startStateId", "0")]),
            new BehaviorGraphNode(
                "clip_01",
                "WalkForwardClip",
                "hkbClipGenerator",
                properties: [new("playbackSpeed", "1.0")]),
        ]);

        Assert.Single(model.GetRootNodes());
        Assert.Equal("root_01", model.GetRootNodes()[0].Id);
        Assert.Equal(2, model.Edges.Count);
        Assert.Equal("sm_01", model.GetChildren("root_01")[0].Id);
        Assert.Equal("root_01", model.GetParents("sm_01")[0].Id);

        // Fuzzy filter
        var byClass = model.Filter("hkbClip");
        Assert.Single(byClass);
        Assert.Equal("clip_01", byClass[0].Id);

        var fuzzy = model.Filter("wfc");
        Assert.Contains(fuzzy, n => n.Id == "clip_01");

        // Staged edits
        model.StagePropertyEdit("clip_01", "playbackSpeed", "1.5");
        Assert.True(model.HasStagedEdits);
        Assert.Equal("1.5", model.GetEffectivePropertyValue("clip_01", "playbackSpeed"));
        Assert.Equal("1.0", model.GetNode("clip_01")!.Properties["playbackSpeed"]);

        // Reverting to original removes staged edit
        model.StagePropertyEdit("clip_01", "playbackSpeed", "1.0");
        Assert.False(model.HasStagedEdits);

        // Apply staged edit commits change
        model.StagePropertyEdit("clip_01", "playbackSpeed", "2.0");
        int applied = model.ApplyStagedEdits();
        Assert.Equal(1, applied);
        Assert.False(model.HasStagedEdits);
        Assert.Equal("2.0", model.GetNode("clip_01")!.Properties["playbackSpeed"]);

        // Revert discards staged edits
        model.StagePropertyEdit("sm_01", "startStateId", "4");
        model.RevertStagedEdits();
        Assert.False(model.HasStagedEdits);
        Assert.Equal("0", model.GetNode("sm_01")!.Properties["startStateId"]);
    }
}
