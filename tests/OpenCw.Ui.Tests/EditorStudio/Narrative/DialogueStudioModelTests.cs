using OpenCommonwealth.Editor.Narrative;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Editor.Tests.Narrative;

public sealed class DialogueStudioModelTests
{
    [Fact]
    public void DialogueStudioModel_HierarchyCrudAndDraftExport_WorkEndToEnd()
    {
        var model = new DialogueStudioModel();
        var branch = model.AddBranch("DLBR_Greeting", category: 0, flags: 1, formKey: new FormKey("MyMod.esp", 0x0100));
        var topic = model.AddTopic(branch.Id, "DIAL_GreetPlayer", "Hello", priority: 75f);
        var info = model.AddResponse(
            branch.Id,
            topic.Id,
            prompt: "Need anything?",
            responseText: "Stay sharp out there.",
            emotion: SceneEmotionType.Neutral,
            cameraTargetAlias: 2,
            formKey: new FormKey("MyMod.esp", 0x0205));

        var condition = new CtdaConditionRow
        {
            Function = 58,
            FunctionName = "GetStage",
            Operator = CtdaComparisonOperator.GreaterOrEqual,
            Value = 10f,
            Param1 = 100,
            UseOr = true,
        };
        Assert.True(model.AddCondition(branch.Id, topic.Id, info.Id, condition));
        Assert.True(model.IsDirty);

        var bundle = model.ExportDrafts();
        Assert.Single(bundle.Branches);
        Assert.Single(bundle.Topics);
        Assert.Single(bundle.Infos);
        Assert.Equal("DLBR_Greeting", bundle.Branches[0].EditorId);
        Assert.Equal("DIAL_GreetPlayer", bundle.Topics[0].Topic.EditorId);
        Assert.Equal("Stay sharp out there.", bundle.Infos[0].Info.Responses[0].Text);
        Assert.Equal(2, bundle.Infos[0].Info.Responses[0].CameraTargetAlias);
        Assert.NotNull(bundle.Infos[0].Info.Conditions);
        Assert.Single(bundle.Infos[0].Info.Conditions!);

        // Round-trip CTDA condition
        var roundTripped = CtdaConditionRow.FromDialogueCondition(bundle.Infos[0].Info.Conditions![0], "GetStage");
        Assert.Equal(58, roundTripped.Function);
        Assert.Equal(CtdaComparisonOperator.GreaterOrEqual, roundTripped.Operator);
        Assert.Equal(10f, roundTripped.Value);
        Assert.Equal(100, roundTripped.Param1);
        Assert.True(roundTripped.UseOr);

        // Voice / FUZ preview path
        string fuzPath = DialogueStudioModel.BuildFuzPreviewPath("MyMod.esp", "MaleGuard", info.FormKey, 1);
        Assert.Equal("Sound/Voice/MyMod.esp/MaleGuard/00000205_1.fuz", fuzPath);

        // Removals
        Assert.True(model.RemoveCondition(branch.Id, topic.Id, info.Id, 0));
        Assert.True(model.RemoveResponse(branch.Id, topic.Id, info.Id));
        Assert.True(model.RemoveTopic(branch.Id, topic.Id));
        Assert.True(model.RemoveBranch(branch.Id));
        Assert.Empty(model.Branches);
    }
}
