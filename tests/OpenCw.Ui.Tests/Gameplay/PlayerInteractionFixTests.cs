using System.Text;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;
using CtdaVerdict = global::OpenCommonwealth.Services.Conditions.CtdaVerdict;
using IQuestState = OpenCommonwealth.Services.Dialogue.IQuestState;

namespace OpenCw.Ui.Tests
{
public class PlayerInteractionFixTests
{

    static readonly FormKey Quest = FakeRecordReader.Key("000800:A.esp");

    sealed class Quests : IQuestState
    {
        public QuestState StateOf(FormKey quest) => QuestState.Running;

        public int StageOf(FormKey quest) => 40;

        public bool StageDone(FormKey quest, int stage) => stage == 30;

        public double? Variable(FormKey quest, string name) => name == "paid" ? 1 : null;
    }

    static RecordCondition Condition(string function, float value, FormKey? param = null, int raw1 = 0, int raw2 = 0, uint runOn = 0, uint reference = 0, string? text = null) =>
        new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id(function)!.Value, 0, raw1, raw2, runOn, reference, 0, null, text),
            null, param, null, null);

    static PlayerTerminalConditions Conditions() =>
        new(new PlayerRecipeFacts(new PlayerItems(), global: _ => 3), () => new Quests(), () => 1);

    static CtdaVerdict Verdict(RecordCondition condition) => Conditions().Evaluate(new[] { condition });

    [Fact]
    public void Terminal_items_answer_quest_global_and_sex_conditions()
    {
        Assert.Equal(CtdaVerdict.True, Verdict(Condition("GetStage", 40, Quest)));
        Assert.Equal(CtdaVerdict.True, Verdict(Condition("GetStageDone", 1, Quest, raw2: 30)));
        Assert.Equal(CtdaVerdict.False, Verdict(Condition("GetStageDone", 1, Quest, raw2: 31)));
        Assert.Equal(CtdaVerdict.True, Verdict(Condition("GetQuestRunning", 1, Quest)));
        Assert.Equal(CtdaVerdict.True, Verdict(Condition("GetVMQuestVariable", 1, Quest, text: "paid")));
        Assert.Equal(CtdaVerdict.Unevaluable, Verdict(Condition("GetVMQuestVariable", 1, Quest, text: "other")));
        Assert.Equal(CtdaVerdict.True, Verdict(Condition("GetGlobalValue", 3, Quest)));
        Assert.Equal(CtdaVerdict.True, Verdict(Condition("GetIsSex", 1, raw1: 1, runOn: 2, reference: 0x14)));
        Assert.Equal(CtdaVerdict.Unevaluable, Verdict(Condition("GetIsSex", 1, raw1: 1)));
    }

    [Fact]
    public void The_lockpick_pin_is_looked_up_under_the_game_editor_id()
    {
        var reader = new FakeRecordReader();
        reader.Add("00000A:Fallout4.esm", "MISC", "BobbyPin");

        Assert.Equal("00000A:Fallout4.esm", reader.FindEditorId(BobbyPinSessions.EditorId, BobbyPinSessions.Signature));
    }

    static PowerArmorSession Session() => new(_ => true, _ => false, new PlayerItems());

    [Fact]
    public void Power_armor_is_left_only_after_the_activate_key_is_held()
    {
        var session = Session();
        session.Enter(session.Frame("frame:1", "T-45"));

        Assert.False(session.HoldToExit(0.5, 0.6));
        Assert.False(session.HoldToExit(0.5, 0));
        Assert.True(session.InArmor);
        Assert.True(session.HoldToExit(0.6, 0.6));
        Assert.False(session.InArmor);
        Assert.False(session.HoldToExit(0.6, 0.6));
    }

    [Fact]
    public void Where_a_frame_was_left_survives_a_save_and_entering_it_clears_it()
    {
        var session = Session();
        var frame = session.Frame("frame:1", "T-45");
        frame.Placement = new PowerArmorPlacement("cell:1", 1, 2, 3, 0.5);
        var ledger = new ContainerLedger { PowerArmor = session.Capture() };
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(ContainerStateSave.Sections(ledger, new PlayerItems()), loaded, new PlayerItems());
        var restored = Session();
        restored.Restore(loaded.PowerArmor);

        Assert.Equal(new PowerArmorPlacement("cell:1", 1, 2, 3, 0.5), restored.Find("frame:1")!.Placement);
        restored.Enter(restored.Find("frame:1")!);
        Assert.Null(restored.Find("frame:1")!.Placement);
    }

    [Fact]
    public void A_save_without_frame_positions_still_loads()
    {
        var older = new Dictionary<string, byte[]>
        {
            [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"player\":[],\"containers\":[],\"powerArmor\":{\"frames\":[{\"ref\":\"frame:1\",\"name\":\"T-45\",\"charge\":0}]}}"),
        };
        var loaded = new ContainerLedger();

        ContainerStateSave.Apply(older, loaded, new PlayerItems());

        Assert.Null(Assert.Single(loaded.PowerArmor!.Frames).Placement);
    }

    [Fact]
    public void Chairs_and_beds_are_refused_in_power_armor_with_the_game_message()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", PowerArmorSession.DisallowedMessageSetting).Scalars["GMST\\StringValue"] = "No.";
        var session = Session();

        Assert.Null(session.FurnitureRefusal(FurnitureUse.Sit, reader));
        session.Enter(session.Frame("frame:1"));
        Assert.Equal("No.", session.FurnitureRefusal(FurnitureUse.Sit, reader));
        Assert.Equal("No.", session.FurnitureRefusal(FurnitureUse.Lay, reader));
        Assert.Null(session.FurnitureRefusal(FurnitureUse.Workbench, reader));
    }
}
}
