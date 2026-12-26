using OpenCommonwealth.Editor.Narrative;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Editor.Tests.Narrative;

public sealed class QuestStudioModelTests
{
    [Fact]
    public void QuestStudioModel_CrudDirtyTrackingAndReset_WorkAsExpected()
    {
        var model = new QuestStudioModel(new QuestHeader { EditorId = "MQ_Test", Name = "Test Quest", Priority = 40 });
        Assert.False(model.IsDirty);

        model.AddStage(0, QuestStageFlags.StartUpStage, "SetStage(10)");
        model.AddStage(10, QuestStageFlags.None, "SetStage(20)", nextStageIndex: 20);
        model.AddStage(20, QuestStageFlags.ShutDownStage);
        model.AddStageLog(10, "Investigate the bunker.");

        model.AddAlias(0, "Guide", QuestAliasFillType.UniqueActor, QuestAliasFlags.Essential, new FormKey("Test.esm", 0x123));
        model.AddObjective(10, "Speak with the guide", new[] { 0 });

        Assert.True(model.IsDirty);
        Assert.Equal(3, model.Stages.Count);
        Assert.Single(model.Objectives);
        Assert.Single(model.Aliases);
        Assert.Empty(model.Validate());

        // Flowchart edges combine inferred SetStage(10) and explicit Next(20)
        Assert.Equal(2, model.FlowchartEdges.Count);
        Assert.Contains(model.FlowchartEdges, e => e.FromStageIndex == 0 && e.ToStageIndex == 10 && e.IsInferred);
        Assert.Contains(model.FlowchartEdges, e => e.FromStageIndex == 10 && e.ToStageIndex == 20 && !e.IsInferred);

        // Removing an alias scrubs it from objective target alias lists
        Assert.True(model.RemoveAlias(0));
        Assert.Empty(model.Objectives[0].TargetAliasIds);

        // Reset restores the clean initial snapshot
        model.Reset();
        Assert.False(model.IsDirty);
        Assert.Empty(model.Stages);
        Assert.Empty(model.Objectives);
        Assert.Empty(model.Aliases);
        Assert.Equal("MQ_Test", model.Header.EditorId);
    }

    [Fact]
    public void NewQuestWizardModel_BuildsValidatedQuestAndAutoMarksStartUpStage()
    {
        var wizard = new NewQuestWizardModel
        {
            EditorId = "SQ_Delivery",
            QuestName = "Supply Delivery",
            Priority = 60,
            StartGameEnabled = true,
            RunOnce = true,
            Aliases =
            {
                new WizardAliasInput(0, "Courier", QuestAliasFillType.UniqueActor, QuestAliasFlags.Essential),
                new WizardAliasInput(1, "Crate", QuestAliasFillType.CreateReferenceToObject, QuestAliasFlags.QuestObject),
            },
            InitialStages =
            {
                new WizardStageInput(0, "Pick up the crate."),
                new WizardStageInput(10, "Deliver to outpost."),
                new WizardStageInput(20, "Delivery complete.", QuestStageFlags.ShutDownStage),
            },
            InitialObjectives =
            {
                new WizardObjectiveInput(10, "Take the crate", new[] { 1 }),
                new WizardObjectiveInput(20, "Meet the courier", new[] { 0 }),
            },
        };

        Assert.Empty(wizard.Validate());

        var quest = wizard.Build();
        Assert.True(quest.IsDirty);
        Assert.Equal("SQ_Delivery", quest.Header.EditorId);
        Assert.Equal("Supply Delivery", quest.Header.Name);
        Assert.True(quest.Stages[0].Flags.HasFlag(QuestStageFlags.StartUpStage));
        Assert.Equal(10, quest.Stages[0].NextStageIndex);
        Assert.Equal(20, quest.Stages[1].NextStageIndex);
        Assert.Null(quest.Stages[2].NextStageIndex);
        Assert.Equal(2, quest.FlowchartEdges.Count);
        Assert.Empty(quest.Validate());
    }

    [Fact]
    public void NewQuestWizardModel_RejectsInvalidInputsAndUnknownAliases()
    {
        var wizard = new NewQuestWizardModel
        {
            EditorId = "Bad Id",
            QuestName = "",
            InitialObjectives = { new WizardObjectiveInput(10, "Broken target", new[] { 99 }) },
        };

        var errors = wizard.Validate();
        Assert.True(errors.Count >= 3);
        Assert.Throws<InvalidOperationException>(() => wizard.Build());
    }
}
