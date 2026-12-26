using OpenCommonwealth.Editor.Narrative;
using Xunit;

namespace OpenCw.Editor.Tests.Narrative;

public sealed class SceneTimelineModelTests
{
    [Fact]
    public void SceneTimelineModel_DetectsOverlapsPerActorOnlyAndSupportsCrud()
    {
        var scene = new SceneTimelineModel("SCEN_GateIntro", flags: 2, index: 1);
        scene.AddActor(0, "Guard");
        scene.AddActor(1, "Settler");
        scene.AddPhase("Approach");
        scene.AddPhase("Talk");
        scene.AddPhase("Exit");

        var a1 = scene.AddAction(0, 0, 1, SceneTimelineActionType.Move, "Walk to gate");
        var a2 = scene.AddAction(0, 2, 2, SceneTimelineActionType.Animation, "Salute");
        var b1 = scene.AddAction(1, 0, 2, SceneTimelineActionType.Dialogue, "Greet guard");

        // Adjacent non-overlapping phases for actor 0 and parallel actor 1 are valid
        Assert.Empty(scene.ValidateOverlaps());
        Assert.False(scene.HasOverlapForAction(a1.Id));
        Assert.False(scene.HasOverlapForAction(b1.Id));

        // Add overlapping action on actor 0 spanning phase 1..2 (overlaps both a1 and a2)
        var a3 = scene.AddAction(0, 1, 2, SceneTimelineActionType.Timer, "Pause");
        var overlaps = scene.ValidateOverlaps();
        Assert.Equal(2, overlaps.Count);
        Assert.True(scene.HasOverlapForAction(a1.Id));
        Assert.True(scene.HasOverlapForAction(a2.Id));
        Assert.True(scene.HasOverlapForAction(a3.Id));
        Assert.False(scene.HasOverlapForAction(b1.Id));

        // Removing conflicting action clears overlaps
        Assert.True(scene.RemoveAction(a3.Id));
        Assert.Empty(scene.ValidateOverlaps());

        // Draft export
        var draft = scene.ToDraft();
        Assert.Equal("SCEN_GateIntro", draft.EditorId);
        Assert.Equal(2u, draft.Flags);
        Assert.Equal(1u, draft.Index);
    }

    [Fact]
    public void SceneTimelineModel_RejectsOutOfBoundsPhasesAndMissingActor()
    {
        var scene = new SceneTimelineModel("SCEN_Bounds");
        scene.AddActor(0, "Speaker");
        scene.AddPhase("OnlyPhase");

        Assert.Throws<InvalidOperationException>(() =>
            scene.AddAction(99, 0, 0, SceneTimelineActionType.Dialogue, "Ghost"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            scene.AddAction(0, 0, 2, SceneTimelineActionType.Dialogue, "Too wide"));
    }
}
