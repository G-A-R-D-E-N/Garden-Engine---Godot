using System;
using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests
{

public class SettlementPanelTests
{
    static (SettlementPanelController Panel, FakeSettlements Provider) Make(bool embedded = false, string? start = null)
    {
        var provider = new FakeSettlements();
        return (new SettlementPanelController(provider, embedded, start), provider);
    }

    static void Press(SettlementPanelController panel, params MenuInputAction[] actions)
    {
        foreach (var action in actions) panel.Handle(action);
    }

    static string[] Rows(SettlementPanelController panel) => WorkshopTestHelpers.RowTexts(panel.List);

    static (SettlementPanelController Panel, FakeSettlements Provider) AtActions(string settler = "a")
    {
        var (panel, provider) = Make();
        Press(panel, MenuInputAction.Accept, MenuInputAction.TabNext);
        if (settler == "b") panel.Handle(MenuInputAction.Down);
        panel.Handle(MenuInputAction.Accept);
        Assert.Equal(PanelLevel.Actions, panel.Level);
        return (panel, provider);
    }

    [Fact]
    public void The_first_level_lists_settlements_and_marks_one_under_attack()
    {
        var (panel, _) = Make();

        Assert.Equal(new[] { "Sanctuary", "Hill - Under attack" }, Rows(panel));
        Assert.Equal(PanelLevel.Settlements, panel.Level);
    }

    [Fact]
    public void Opening_a_settlement_shows_its_overview_metrics_and_a_missing_value_reads_as_dashes()
    {
        var (panel, _) = Make();

        panel.Handle(MenuInputAction.Accept);

        Assert.Equal(PanelLevel.Pane, panel.Level);
        Assert.Equal(new[] { "Food: 12.5", "Water: --" }, Rows(panel));
        Assert.Equal("Sanctuary - Overview", panel.Header);
    }

    [Fact]
    public void Tabs_cycle_through_overview_settlers_and_routes_and_wrap()
    {
        var (panel, _) = Make();
        panel.Handle(MenuInputAction.Accept);

        panel.Handle(MenuInputAction.TabNext);
        Assert.Equal(SettlementTab.Settlers, panel.Tab);
        Assert.Equal(new[] { "Ann - Farming", "Bob - Unassigned" }, Rows(panel));

        panel.Handle(MenuInputAction.Right);
        Assert.Equal(new[] { "Sanctuary to Hill" }, Rows(panel));

        panel.Handle(MenuInputAction.TabNext);
        Assert.Equal(SettlementTab.Overview, panel.Tab);

        panel.Handle(MenuInputAction.Left);
        Assert.Equal(SettlementTab.Routes, panel.Tab);
    }

    [Fact]
    public void Empty_lists_say_so()
    {
        var (panel, provider) = Make();
        provider.SettlerList.Clear();
        Press(panel, MenuInputAction.Accept, MenuInputAction.TabNext);

        Assert.Equal(SettlementPanelController.NoSettlersText, panel.DetailLines.Single().Text);

        var empty = new FakeSettlements();
        empty.SettlementList.Clear();
        var none = new SettlementPanelController(empty);

        Assert.Equal(SettlementPanelController.NoSettlementsText, none.DetailLines.Single().Text);
    }

    [Fact]
    public void A_settler_opens_an_action_list_and_unassign_is_disabled_when_there_is_nothing_to_unassign()
    {
        var (panel, _) = AtActions("b");

        Assert.Equal(new[] { "Move to another settlement", "Assign caravan route", "Assign job", "Unassign" }, Rows(panel));

        Press(panel, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.Equal("Nothing to unassign.", panel.Message);
        Assert.False(panel.IsConfirming);
    }

    [Fact]
    public void A_disabled_action_says_the_providers_reason()
    {
        var (panel, provider) = Make();
        provider.SettlerList[0] = provider.SettlerList[0] with { CanMove = false, MoveReason = "Ann is in combat." };
        Press(panel, MenuInputAction.Accept, MenuInputAction.TabNext, MenuInputAction.Accept);

        panel.Handle(MenuInputAction.Accept);

        Assert.Equal("Ann is in combat.", panel.Message);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void Moving_a_settler_goes_through_a_picker_that_excludes_the_current_home_and_reports_the_change()
    {
        var (panel, provider) = AtActions();
        DestinationPickerController? picker = null;
        var changes = new List<(string, SettlerChange)>();
        panel.PickerRequested += p => picker = p;
        panel.SettlerChanged += (id, change) => changes.Add((id, change));

        panel.Handle(MenuInputAction.Accept);

        Assert.NotNull(picker);
        Assert.Equal(new[] { "Hill" }, WorkshopTestHelpers.RowTexts(picker!.List));
        picker.Handle(MenuInputAction.Accept);
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "home:a>s2" }, provider.Calls);
        Assert.Equal(new[] { ("a", SettlerChange.Home) }, changes);
        Assert.Equal(SettlementPanelController.DoneText, panel.Message);
        Assert.True(picker.IsConfirmed);
    }

    [Theory]
    [InlineData("Tower", true)]
    [InlineData("Bed", false)]
    public void An_occupied_target_names_its_owner_before_confirming_a_transfer(string name, bool needsWorker)
    {
        var (panel, provider) = AtActions();
        provider.JobTargets[1] = new JobTarget("t2", name, needsWorker, "Cy");
        provider.Next = new(true, "Cy was unassigned.");
        DestinationPickerController? picker = null;
        panel.PickerRequested += p => picker = p;

        Press(panel, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);
        Assert.NotNull(picker);
        picker!.Handle(MenuInputAction.Down);
        picker.Handle(MenuInputAction.Accept);

        Assert.Contains(name + " (in use by Cy)", picker.Header);
        Assert.Empty(provider.Calls);
        picker.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { "job:a>t2" }, provider.Calls);
        Assert.Contains("Cy was unassigned.", panel.Message);
    }

    [Fact]
    public void Unassign_asks_inline_cancel_does_nothing_and_confirm_calls_the_provider_once()
    {
        var (panel, provider) = AtActions();
        var changes = new List<SettlerChange>();
        panel.SettlerChanged += (_, change) => changes.Add(change);
        Press(panel, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.True(panel.IsConfirming);
        panel.Handle(MenuInputAction.Back);
        Assert.False(panel.IsConfirming);
        Assert.Empty(provider.Calls);

        Press(panel, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(new[] { "unassign:a" }, provider.Calls);
        Assert.Equal(new[] { SettlerChange.Unassigned }, changes);
        Assert.False(panel.IsConfirming);
        Assert.Equal(PanelLevel.Actions, panel.Level);
    }

    [Fact]
    public void A_failed_command_shows_the_reason_and_raises_no_change()
    {
        var (panel, provider) = AtActions();
        var changes = 0;
        panel.SettlerChanged += (_, _) => changes++;
        provider.Next = new ActionResult(false, "Not now.");
        Press(panel, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal("Not now.", panel.Message);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Removing_a_route_confirms_calls_the_provider_and_returns_to_the_pane_when_the_route_is_gone()
    {
        var (panel, provider) = Make();
        Press(panel, MenuInputAction.Accept, MenuInputAction.TabNext, MenuInputAction.TabNext, MenuInputAction.Accept);
        Assert.Equal(new[] { "Remove route" }, Rows(panel));

        Press(panel, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(new[] { "remove:r1" }, provider.Calls);
        Assert.Equal(PanelLevel.Pane, panel.Level);
        Assert.Equal(SettlementPanelController.NoRoutesText, panel.DetailLines.Single().Text);
    }

    [Fact]
    public void A_provider_change_that_removes_the_settler_returns_the_panel_to_the_pane()
    {
        var (panel, provider) = AtActions();

        provider.SettlerList.RemoveAt(0);
        provider.Raise();

        Assert.Equal(PanelLevel.Pane, panel.Level);
        Assert.Equal(new[] { "Bob - Unassigned" }, Rows(panel));
    }

    [Fact]
    public void A_provider_change_keeps_the_selection_by_key()
    {
        var (panel, provider) = Make();
        Press(panel, MenuInputAction.Accept, MenuInputAction.TabNext, MenuInputAction.Down);
        Assert.Equal("b", panel.Rows.Selected!.Key);

        provider.SettlerList.Insert(0, new SettlerInfo("z", "Zed", "s1"));
        provider.Raise();

        Assert.Equal("b", panel.Rows.Selected!.Key);
    }

    [Fact]
    public void Back_steps_up_one_level_at_a_time_and_closes_from_the_top()
    {
        var (panel, _) = AtActions();

        panel.Handle(MenuInputAction.Back);
        Assert.Equal(PanelLevel.Pane, panel.Level);
        Assert.Equal("a", panel.Rows.Selected!.Key);
        panel.Handle(MenuInputAction.Back);
        Assert.Equal(PanelLevel.Settlements, panel.Level);
        Assert.False(panel.IsFinished);
        panel.Handle(MenuInputAction.Back);

        Assert.True(panel.IsFinished);
    }

    [Fact]
    public void An_embedded_panel_asks_its_host_to_exit_instead_of_finishing()
    {
        var (panel, _) = Make(embedded: true);
        var exits = 0;
        panel.ExitRequested += () => exits++;

        panel.Handle(MenuInputAction.Back);

        Assert.Equal(1, exits);
        Assert.False(panel.IsFinished);
    }

    [Fact]
    public void Opening_for_one_settlement_starts_in_its_pane_and_back_closes_from_there()
    {
        var (panel, _) = Make(start: "s2");

        Assert.Equal(PanelLevel.Pane, panel.Level);
        Assert.Equal("Hill - Overview", panel.Header);

        panel.Handle(MenuInputAction.Back);

        Assert.True(panel.IsFinished);
    }

    [Fact]
    public void Finishing_stops_listening_to_provider_changes()
    {
        var (panel, provider) = Make();
        panel.Handle(MenuInputAction.Back);
        var raised = 0;
        panel.Changed += () => raised++;

        provider.Raise();

        Assert.Equal(0, raised);
    }
}

public class SettlerCommandControllerTests
{
    static (SettlerCommandController Ctrl, FakeSettlements Provider) Make(string? settler = null)
    {
        var provider = new FakeSettlements();
        return (new SettlerCommandController(provider, settler), provider);
    }

    static void Press(SettlerCommandController ctrl, params MenuInputAction[] actions)
    {
        foreach (var action in actions) ctrl.Handle(action);
    }

    static string[] Rows(SettlerCommandController ctrl) => WorkshopTestHelpers.RowTexts(ctrl.List);

    static (SettlerCommandController Ctrl, FakeSettlements Provider) AtTargets()
    {
        var (ctrl, provider) = Make("a");
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(CommandLevel.Targets, ctrl.Level);
        return (ctrl, provider);
    }

    [Fact]
    public void The_first_level_lists_settlers_with_their_home_and_a_card_for_the_selected_one()
    {
        var (ctrl, _) = Make();

        Assert.Equal(CommandLevel.Settlers, ctrl.Level);
        Assert.Equal(new[] { "Ann - Sanctuary", "Bob - Sanctuary" }, Rows(ctrl));
        Assert.Equal(new[] { "Ann", "Farming - Crop" }, WorkshopTestHelpers.Texts(ctrl));
        Assert.Equal("Settler orders", ctrl.Title);
    }

    [Fact]
    public void Choosing_a_settler_opens_the_command_list_named_for_them()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(CommandLevel.Commands, ctrl.Level);
        Assert.Equal("b", ctrl.SettlerId);
        Assert.Equal("Bob", ctrl.Header);
        Assert.Equal(new[] { "Command", "Move", "Caravan", "Clear work", "Clear bed" }, Rows(ctrl));
    }

    [Fact]
    public void Starting_on_a_known_settler_skips_the_settler_list_and_back_closes()
    {
        var (ctrl, _) = Make("a");

        Assert.Equal(CommandLevel.Commands, ctrl.Level);
        Assert.Equal("Close", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Back).Label);

        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
        Assert.False(ctrl.IsConfirmed);
    }

    [Fact]
    public void An_unknown_starting_settler_falls_back_to_the_settler_list()
    {
        var (ctrl, _) = Make("zzz");

        Assert.Equal(CommandLevel.Settlers, ctrl.Level);
    }

    [Fact]
    public void Back_steps_out_one_level_at_a_time_and_returns_to_the_same_settler()
    {
        var (ctrl, _) = Make();
        Press(ctrl, MenuInputAction.Down, MenuInputAction.Accept);
        Assert.Equal("Back", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Back).Label);

        ctrl.Handle(MenuInputAction.Back);

        Assert.Equal(CommandLevel.Settlers, ctrl.Level);
        Assert.Equal("Bob", ctrl.Rows.Selected!.Text.Split(' ')[0]);
        Assert.False(ctrl.IsFinished);

        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void A_command_the_settler_cannot_take_is_disabled_with_the_providers_reason()
    {
        var (ctrl, provider) = Make("a");
        provider.SettlerList[0] = provider.SettlerList[0] with { CanMove = false, MoveReason = "Ann is in combat." };
        provider.Raise();
        ctrl.Handle(MenuInputAction.Down);

        Assert.Contains(ctrl.DetailLines, line => line.Text == "Ann is in combat." && line.Tone == LineTone.Bad);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("Ann is in combat.", ctrl.Message);
        Assert.Empty(provider.Calls);
        Assert.Equal(CommandLevel.Commands, ctrl.Level);
    }

    [Fact]
    public void A_disabled_command_without_a_reason_uses_a_default_sentence()
    {
        var (ctrl, provider) = Make("a");
        provider.SettlerList[0] = provider.SettlerList[0] with { CanCaravan = false };
        provider.Raise();
        Press(ctrl, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.Equal("Ann can't be sent on a caravan route.", ctrl.Message);
    }

    [Fact]
    public void The_command_choice_lists_work_objects_and_marks_one_in_use()
    {
        var (ctrl, _) = AtTargets();

        Assert.Equal(new[] { "Field", "Tower - in use" }, Rows(ctrl));
        Assert.Equal("Choose a task for Ann.", ctrl.Header);
        Assert.Equal("Assign", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);
        Assert.Contains(ctrl.DetailLines, line => line.Text == "Needs a worker: yes");
    }

    [Fact]
    public void A_work_object_in_use_can_be_taken_over_and_the_card_says_from_whom()
    {
        var (ctrl, provider) = AtTargets();
        ctrl.Handle(MenuInputAction.Down);

        Assert.Contains(ctrl.DetailLines, line => line.Text == "In use by Cy" && line.Tone == LineTone.Bad);
        Assert.Contains(ctrl.DetailLines, line => line.Text == "Assigning it takes it from Cy.");
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "job:a>t2" }, provider.Calls);
        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void Clearing_work_asks_the_provider_reports_the_change_and_finishes()
    {
        var (ctrl, provider) = Make("a");
        var changes = new List<(string, SettlerChange)>();
        ctrl.SettlerChanged += (id, change) => changes.Add((id, change));
        Press(ctrl, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down);
        Assert.Equal(SettlerCommandController.UnassignKey, ctrl.Rows.Selected!.Key);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "unassign:a" }, provider.Calls);
        Assert.Equal(new[] { ("a", SettlerChange.Unassigned) }, changes);
        Assert.Equal("Ann is no longer on the job.", ctrl.Message);
        Assert.True(ctrl.IsConfirmed);
        Assert.Equal(string.Empty, provider.SettlerList[0].WorkObject);
    }

    [Fact]
    public void Clearing_a_bed_leaves_the_work_object_alone()
    {
        var (ctrl, provider) = Make("a");
        provider.SettlerList[0] = provider.SettlerList[0] with { BedObject = "Bunk" };
        provider.Raise();
        Press(ctrl, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down);
        Assert.Equal(SettlerCommandController.UnassignBedKey, ctrl.Rows.Selected!.Key);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "unassignbed:a" }, provider.Calls);
        Assert.Equal("Ann no longer has a bed.", ctrl.Message);
        Assert.Equal(string.Empty, provider.SettlerList[0].BedObject);
        Assert.Equal("Crop", provider.SettlerList[0].WorkObject);
    }

    [Fact]
    public void Clearing_what_the_settler_does_not_have_is_disabled_with_a_reason()
    {
        var (ctrl, provider) = Make("a");
        Press(ctrl, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down);

        Assert.Contains(ctrl.DetailLines, line => line.Text == "Ann has no bed assigned." && line.Tone == LineTone.Bad);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("Ann has no bed assigned.", ctrl.Message);
        Assert.Empty(provider.Calls);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void A_failed_clear_shows_the_reason_and_stays_open()
    {
        var (ctrl, provider) = Make("a");
        provider.Next = new ActionResult(false, "Nothing to unassign.");
        Press(ctrl, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.Equal("Nothing to unassign.", ctrl.Message);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Assigning_a_work_object_calls_the_provider_reports_the_change_and_finishes()
    {
        var (ctrl, provider) = AtTargets();
        var changes = new List<(string, SettlerChange)>();
        var sounds = new List<string>();
        var results = new List<bool>();
        ctrl.SettlerChanged += (id, change) => changes.Add((id, change));
        ctrl.SoundRequested += sounds.Add;
        ctrl.Finished += results.Add;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "job:a>t1" }, provider.Calls);
        Assert.Equal(new[] { ("a", SettlerChange.Job) }, changes);
        Assert.Contains("settler.assign", sounds);
        Assert.Equal("Ann is on the job.", ctrl.Message);
        Assert.Equal(new[] { true }, results);
        Assert.True(ctrl.IsConfirmed);
    }

    [Fact]
    public void A_failed_assignment_shows_the_reason_and_stays_open()
    {
        var (ctrl, provider) = AtTargets();
        var changes = 0;
        ctrl.SettlerChanged += (_, _) => changes++;
        provider.Next = new ActionResult(false, "Not now.");

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("Not now.", ctrl.Message);
        Assert.Equal(0, changes);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Back_from_the_work_objects_returns_to_the_commands()
    {
        var (ctrl, _) = AtTargets();

        ctrl.Handle(MenuInputAction.Back);

        Assert.Equal(CommandLevel.Commands, ctrl.Level);
        Assert.Equal("Command", ctrl.Rows.Selected!.Text);
    }

    [Fact]
    public void No_work_objects_says_there_is_nothing_to_work_on()
    {
        var (ctrl, provider) = Make("a");
        provider.JobTargets.Clear();

        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(SettlerCommandController.NoTargetsText, ctrl.DetailLines.Single().Text);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void No_settlers_says_so()
    {
        var (ctrl, provider) = Make();
        provider.SettlerList.Clear();
        provider.Raise();

        Assert.Equal(SettlerCommandController.NoSettlersText, ctrl.DetailLines.Single().Text);
    }

    [Fact]
    public void Move_hands_a_picker_to_the_host_that_leaves_out_the_current_home_and_reports_the_change()
    {
        var (ctrl, provider) = Make("a");
        DestinationPickerController? picker = null;
        var changes = new List<(string, SettlerChange)>();
        ctrl.PickerRequested += p => picker = p;
        ctrl.SettlerChanged += (id, change) => changes.Add((id, change));
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.NotNull(picker);
        Assert.Equal(new[] { "Hill" }, WorkshopTestHelpers.RowTexts(picker!.List));
        picker.Handle(MenuInputAction.Accept);
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "home:a>s2" }, provider.Calls);
        Assert.Equal(new[] { ("a", SettlerChange.Home) }, changes);
    }

    [Fact]
    public void Caravan_hands_a_picker_to_the_host_and_assigns_the_route()
    {
        var (ctrl, provider) = Make("a");
        DestinationPickerController? picker = null;
        var changes = new List<SettlerChange>();
        ctrl.PickerRequested += p => picker = p;
        ctrl.SettlerChanged += (_, change) => changes.Add(change);
        Press(ctrl, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.NotNull(picker);
        picker!.Handle(MenuInputAction.Accept);
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "route:a>s2" }, provider.Calls);
        Assert.Equal(new[] { SettlerChange.Route }, changes);
    }

    [Fact]
    public void Moving_a_settler_says_what_the_move_dropped()
    {
        var (ctrl, provider) = Make("a");
        provider.Next = new(true, "Their supply route was removed.");
        DestinationPickerController? picker = null;
        ctrl.PickerRequested += p => picker = p;
        while (ctrl.Rows.Selected?.Key != SettlerCommandController.MoveKey && ctrl.Handle(MenuInputAction.Down)) { }
        Press(ctrl, MenuInputAction.Accept);

        picker!.Handle(MenuInputAction.Accept);
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal("Their supply route was removed.", ctrl.Message);
    }

    [Fact]
    public void A_picker_command_with_no_host_listening_is_refused()
    {
        var (ctrl, provider) = Make("a");

        Press(ctrl, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.Equal(SettlerCommandController.NotAvailableText, ctrl.Message);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void Losing_the_settler_while_open_ends_the_flow()
    {
        var (ctrl, provider) = Make("a");
        var results = new List<bool>();
        ctrl.Finished += results.Add;

        provider.SettlerList.RemoveAt(0);
        provider.Raise();

        Assert.True(ctrl.IsFinished);
        Assert.Equal(new[] { false }, results);
    }

    [Fact]
    public void A_provider_change_refreshes_the_settler_list()
    {
        var (ctrl, provider) = Make();
        provider.SettlerList.Add(new SettlerInfo("c", "Cy", "s2"));

        provider.Raise();

        Assert.Equal(new[] { "Ann - Sanctuary", "Bob - Sanctuary", "Cy - Hill" }, Rows(ctrl));
    }

    [Fact]
    public void A_finished_flow_stops_listening_to_the_provider()
    {
        var (ctrl, provider) = Make();
        ctrl.Handle(MenuInputAction.Back);
        var before = Rows(ctrl);

        provider.SettlerList.Add(new SettlerInfo("c", "Cy", "s2"));
        provider.Raise();

        Assert.Equal(before, Rows(ctrl));
    }

    [Fact]
    public void Disposing_the_flow_stops_it_listening_to_the_provider_even_when_it_never_finished()
    {
        var (ctrl, provider) = Make();

        ctrl.Dispose();
        provider.SettlerList.Add(new SettlerInfo("c", "Cy", "s2"));
        provider.Raise();

        Assert.False(ctrl.IsFinished);
        Assert.Equal(new[] { "Ann - Sanctuary", "Bob - Sanctuary" }, Rows(ctrl));
    }

    [Fact]
    public void A_provider_that_throws_on_assign_reports_a_failure_and_stays_usable()
    {
        var (ctrl, provider) = AtTargets();
        var changes = 0;
        ctrl.SettlerChanged += (_, _) => changes++;
        provider.Throw = true;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(SettlerCommandController.FailedText, ctrl.Message);
        Assert.Equal(0, changes);
        Assert.False(ctrl.IsFinished);

        provider.Throw = false;
        ctrl.Handle(MenuInputAction.Accept);

        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void A_provider_that_throws_when_listing_work_objects_keeps_the_command_list()
    {
        var (ctrl, provider) = Make("a");
        provider.Throw = true;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(CommandLevel.Commands, ctrl.Level);
        Assert.Equal(SettlerCommandController.FailedText, ctrl.Message);
    }

    [Fact]
    public void A_provider_that_throws_on_move_fails_inside_the_picker()
    {
        var (ctrl, provider) = Make("a");
        DestinationPickerController? picker = null;
        ctrl.PickerRequested += p => picker = p;
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);
        provider.Throw = true;

        picker!.Handle(MenuInputAction.Accept);
        picker.Handle(MenuInputAction.Accept);

        Assert.Equal(SettlerCommandController.FailedText, picker.Message);
        Assert.False(picker.IsFinished);
    }
}

public sealed class WorkshopArtTests
{
    private static (WorkshopBuildController Controller, FakeCatalog Catalog, FakeWorld World, WorkshopArtView View) Make(bool openFurniture)
    {
        var catalog = FakeCatalog.Sample();
        var world = new FakeWorld();
        var controller = new WorkshopBuildController(catalog, world);
        if (openFurniture)
            controller.Handle(MenuInputAction.Accept);
        return (controller, catalog, world, new WorkshopArtView(controller, world, catalog, "BUILD WITH"));
    }

    private static string[] Labels(WorkshopArtView view) => view.Slots().Select(slot => slot.Label).ToArray();

    [Fact]
    public void An_item_row_draws_its_upper_cased_name_path_and_description_and_leaves_the_unsourced_count_blank()
    {
        var (_, _, _, view) = Make(true);

        var b = view.Build();

        Assert.Equal("CHAIR", b.Text[WorkshopArt.ItemName]);
        Assert.Equal("FURNITURE", b.Text[WorkshopArt.DisplayPath]);
        Assert.Equal("Somewhere to sit.", b.Text[WorkshopArt.DescriptionText]);
        Assert.Equal("", b.Text[WorkshopArt.ItemCount]);
        Assert.Equal("A >  B", WorkshopArt.JoinPath(new[] { "A", "B" }));
    }

    [Fact]
    public void Requirement_rows_are_cloned_at_the_ported_pitch_and_the_block_moves_to_y160()
    {
        var (_, _, _, view) = Make(true);

        var b = view.Build();

        var row = Assert.Single(b.Sprites);
        Assert.Equal(WorkshopArt.EntryTemplate, row.Template);
        Assert.Equal("Wood", row.Overrides![WorkshopArt.EntryText].Text);
        Assert.Equal("5", row.Overrides[WorkshopArt.EntryCount].Text);
        Assert.Equal("BUILD WITH", b.Text[WorkshopArt.RequirementsHeader]);
        Assert.Equal(160 - 224.6, b.Place[WorkshopArt.Requirements].Ty, 6);
        Assert.Equal(31.5 + 23.3 - 27, b.Place[WorkshopArt.LowerBracket].Ty, 6);
        Assert.Equal("123456789012345678", WorkshopArt.Truncate("123456789012345678"));
        Assert.Equal("123456789012345...", WorkshopArt.Truncate("1234567890123456789"));
    }

    [Fact]
    public void More_than_eight_requirements_draw_eight_rows_and_report_the_rows_that_were_cut()
    {
        var materials = Enumerable.Range(0, 10).Select(i => new WorkshopMaterial("m" + i, "Part " + i, 1)).ToArray();
        var catalog = new FakeCatalog { Roots = new[] { WorkshopNode.Leaf(new WorkshopItem("big", "Big") { Materials = materials }) } };
        var world = new FakeWorld();
        var view = new WorkshopArtView(new WorkshopBuildController(catalog, world), world, catalog, null);

        var b = view.Build();

        Assert.Equal(8, b.Sprites.Count);
        Assert.Equal(2, view.Cut);
        Assert.Equal(7 * 23.3, b.Sprites[^1].Y, 6);
        Assert.Equal(31.5 + 8 * 23.3 - 27, b.Place[WorkshopArt.LowerBracket].Ty, 6);
    }

    [Fact]
    public void A_category_hides_requirements_and_the_dead_arrows_and_keeps_the_sibling_arrow()
    {
        var (_, _, _, view) = Make(false);

        var b = view.Build();

        Assert.Contains(WorkshopArt.Requirements, b.Hide);
        Assert.Contains(WorkshopArt.Description, b.Hide);
        Assert.Contains(WorkshopArt.Bracket + "Left_mc", b.Hide);
        Assert.DoesNotContain(WorkshopArt.Bracket + "Right_mc", b.Hide);
        Assert.Contains(WorkshopArt.Bracket + "Up_mc", b.Hide);
        Assert.Contains(WorkshopArt.Bracket + "Down_mc", b.Hide);
    }

    [Fact]
    public void The_wheel_and_held_keys_keep_moving_the_selection_and_never_enter_or_leave_a_category()
    {
        var (_, _, _, view) = Make(false);

        Assert.Equal(MenuInputAction.Up, view.Translate(MenuInputAction.Up));
        Assert.Equal(MenuInputAction.Down, view.Translate(MenuInputAction.Down));
        Assert.Equal(MenuInputAction.Up, view.Translate(MenuInputAction.Left));
        Assert.Equal(MenuInputAction.Down, view.Translate(MenuInputAction.Right));
        Assert.Equal(MenuInputAction.Accept, view.Translate(MenuInputAction.Accept));
    }

    [Fact]
    public void The_hint_bar_carries_the_real_slot_labels_for_browsing_ghost_holding_and_wire()
    {
        var (_, catalog, world, view) = Make(true);

        Assert.Equal(new[] { "$BUILD", "$CANCEL", "$EXIT" }, Labels(view));
        Assert.Equal(MenuInputAction.Sort, view.Translate(MenuInputAction.Search));
        Assert.Null(view.Translate(MenuInputAction.Favourite));

        world.Aim = WorkshopAim.Ghost;
        Assert.Equal(new[] { "$PLACE", "$CANCEL", "$EXIT" }, Labels(view));
        catalog.Stock["wood"] = 1;
        view.Invalidate();
        Assert.Equal(new[] { "$PLACE", "$CANCEL", "$TAG FOR SEARCH", "$EXIT" }, Labels(view));
        Assert.Equal(MenuInputAction.TabPrev, view.Translate(MenuInputAction.TabNext));

        world.Aim = WorkshopAim.Holding;
        world.Target = new WorkshopTarget("t", "Table") { Scrappable = true };
        Assert.Equal(new[] { "$PLACE", "$CANCEL", "$SCRAP", "$EXIT" }, Labels(view));
        Assert.Equal(MenuInputAction.Compare, view.Translate(MenuInputAction.Favourite));

        world.Aim = WorkshopAim.WireHeld;
        Assert.Equal(new[] { "$CANCEL", "$ATTACH WIRE", "$EXIT" }, Labels(view));
        Assert.Equal(MenuInputAction.Accept, view.Translate(MenuInputAction.Compare));
    }

    [Fact]
    public void The_hint_bar_for_a_target_object_and_a_settler_follows_the_real_slots()
    {
        var (_, _, world, view) = Make(true);
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("t", "Table") { Selectable = true, Storable = true, Scrappable = true, Repairable = true };

        Assert.Equal(new[] { "$REPAIR", "$STORE", "$SCRAP", "$EXIT" }, Labels(view));
        Assert.Equal(MenuInputAction.Search, view.Translate(MenuInputAction.Accept));
        Assert.Equal(MenuInputAction.Favourite, view.Translate(MenuInputAction.Back));
        Assert.Equal(MenuInputAction.Compare, view.Translate(MenuInputAction.Favourite));

        world.Aim = WorkshopAim.TargetSettler;
        world.Settler = new WorkshopSettlerCard("a", "Ann") { CanCaravan = true };
        Assert.Equal(new[] { "$WNPC_Command", "$WNPC_Move", "$WNPC_Caravan", "$EXIT" }, Labels(view));
        Assert.Equal(MenuInputAction.Favourite, view.Translate(MenuInputAction.TabNext));
        Assert.Equal("ANN", view.Build().Text[WorkshopArt.ItemName]);
    }

    [Fact]
    public void The_status_lines_keep_the_placement_reason_on_screen_while_the_drawn_labels_are_hidden()
    {
        var (_, _, world, view) = Make(true);
        world.Aim = WorkshopAim.Ghost;
        world.Placement = PlacementStatus.Blocked;

        var line = Assert.Single(view.Status());

        Assert.Equal(WorkshopBuildController.PlacementText(PlacementStatus.Blocked), line.Text);
        Assert.Equal(LineTone.Bad, line.Tone);
        var sprite = view.Build().Sprites[^1];
        Assert.Equal(WorkshopArt.HintBar, sprite.Parent);
        Assert.Equal(-WorkshopArt.StatusPitch, sprite.Y);
        Assert.Equal(line.Text, sprite.Label!.Text);
    }

    [Fact]
    public void Stored_item_count_badge_shows_only_when_browsing_a_stored_item()
    {
        var (_, catalog, world, view) = Make(true);
        Assert.Equal("", view.Build().Text[WorkshopArt.ItemCount]);

        catalog.Stored["chair"] = 3;
        Assert.Equal("3", view.Build().Text[WorkshopArt.ItemCount]);

        world.Aim = WorkshopAim.Ghost;
        Assert.Equal("3", view.Build().Text[WorkshopArt.ItemCount]);

        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("t", "Table");
        Assert.Equal("", view.Build().Text[WorkshopArt.ItemCount]);
    }

    [Fact]
    public void Requirement_tagged_icon_reflects_controller_tracking_and_catalog_tags()
    {
        var (controller, catalog, world, view) = Make(true);
        Assert.Equal(0.0, Assert.Single(view.Build().Sprites).Overrides![WorkshopArt.EntryTagged].Alpha);

        catalog.Stock["wood"] = 1;
        world.Aim = WorkshopAim.Ghost;
        Assert.True(controller.Handle(MenuInputAction.TabPrev));
        Assert.Equal(1.0, Assert.Single(view.Build().Sprites, s => s.Template == WorkshopArt.EntryTemplate).Overrides![WorkshopArt.EntryTagged].Alpha);

        Assert.True(controller.Handle(MenuInputAction.TabPrev));
        Assert.Equal(0.0, Assert.Single(view.Build().Sprites, s => s.Template == WorkshopArt.EntryTemplate).Overrides![WorkshopArt.EntryTagged].Alpha);

        catalog.Tagged.Add("wood");
        Assert.Equal(1.0, Assert.Single(view.Build().Sprites, s => s.Template == WorkshopArt.EntryTemplate).Overrides![WorkshopArt.EntryTagged].Alpha);
    }

    [Fact]
    public void Untracking_one_item_keeps_shared_material_tags_and_persists_through_catalog()
    {
        var (controller, catalog, world, view) = Make(true);
        catalog.Stock["wood"] = 1;
        world.Aim = WorkshopAim.Ghost;

        Assert.True(controller.Handle(MenuInputAction.TabPrev));
        Assert.True(controller.Handle(MenuInputAction.Down));
        Assert.True(controller.Handle(MenuInputAction.TabPrev));

        Assert.True(controller.Handle(MenuInputAction.TabPrev));
        Assert.True(controller.IsTagged("wood"));
        Assert.Equal(1.0, Assert.Single(view.Build().Sprites, s => s.Template == WorkshopArt.EntryTemplate).Overrides![WorkshopArt.EntryTagged].Alpha);

        var reopened = new WorkshopBuildController(catalog, world);
        Assert.True(reopened.IsTagged("wood"));

        Assert.True(controller.Handle(MenuInputAction.Up));
        Assert.True(controller.Handle(MenuInputAction.TabPrev));
        Assert.False(controller.IsTagged("wood"));
        Assert.False(reopened.IsTagged("wood"));
    }
}

public class WorkshopBuildTests
{
    static (WorkshopBuildController Ctrl, FakeCatalog Catalog, FakeWorld World, List<WorkshopIntent> Intents) Make(
        string? last = null, FakeSettlements? settlers = null, WorkshopSettlement? strip = null)
    {
        var catalog = FakeCatalog.Sample();
        var world = new FakeWorld { Settlement = strip };
        var ctrl = new WorkshopBuildController(catalog, world, settlers, last);
        return (ctrl, catalog, world, WorkshopTestHelpers.Capture(ctrl));
    }

    static void OpenFurniture(WorkshopBuildController ctrl)
    {
        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.Equal("Build > Furniture", ctrl.Header);
    }

    static WorkshopSettlement Strip(double size, int people = 3) => new()
    {
        BuildSize = size,
        Values = new Dictionary<SettlementStat, int> { [SettlementStat.People] = people },
    };

    [Fact]
    public void The_root_lists_categories_with_counts_and_a_category_opens_with_a_breadcrumb()
    {
        var (ctrl, _, _, _) = Make();

        Assert.Equal(new[] { "Furniture (2)", "Empty (0)" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal("Build", ctrl.Header);

        OpenFurniture(ctrl);

        Assert.Equal(new[] { "Chair x 3", "Bed - Lacking materials" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal("Furniture", ctrl.Path.Single().Name);
    }

    [Fact]
    public void An_empty_category_says_so_instead_of_showing_a_blank_pane()
    {
        var (ctrl, _, _, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(0, ctrl.List.RowCount);
        Assert.Equal(WorkshopBuildController.EmptyText, ctrl.DetailLines[0].Text);
    }

    [Fact]
    public void Accept_on_a_buildable_item_asks_for_one_ghost_and_not_a_second_for_the_same_item()
    {
        var (ctrl, _, _, intents) = Make();
        OpenFurniture(ctrl);

        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new GhostRequested("chair"), intents.Single());
    }

    [Fact]
    public void Moving_to_an_item_that_cannot_be_built_clears_the_ghost()
    {
        var (ctrl, _, world, intents) = Make();
        OpenFurniture(ctrl);
        ctrl.Handle(MenuInputAction.Accept);
        world.Aim = WorkshopAim.Ghost;

        ctrl.Handle(MenuInputAction.Down);

        Assert.Equal(new WorkshopIntent[] { new GhostRequested("chair"), new GhostCleared() }, intents);
    }

    [Fact]
    public void Aiming_away_from_the_ghost_clears_it_and_tells_the_world()
    {
        var (ctrl, _, world, intents) = Make();
        OpenFurniture(ctrl);
        ctrl.Handle(MenuInputAction.Accept);
        world.Aim = WorkshopAim.Ghost;
        ctrl.Tick(0.016);
        world.Aim = WorkshopAim.Browsing;

        ctrl.Tick(0.016);

        Assert.Equal(new WorkshopIntent[] { new GhostRequested("chair"), new GhostCleared() }, intents);
    }

    [Fact]
    public void Accept_on_a_lacking_item_says_why_and_sends_no_ghost()
    {
        var (ctrl, _, _, intents) = Make();
        OpenFurniture(ctrl);
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("You don't have the materials for that.", ctrl.Message);
        Assert.Empty(intents);
    }

    [Fact]
    public void Back_with_a_ghost_clears_it_and_goes_up_and_never_stores_or_scraps()
    {
        var (ctrl, _, world, intents) = Make();
        OpenFurniture(ctrl);
        ctrl.Handle(MenuInputAction.Accept);
        world.Aim = WorkshopAim.Ghost;

        ctrl.Handle(MenuInputAction.Back);

        Assert.Equal("Build", ctrl.Header);
        Assert.False(ctrl.IsFinished);
        Assert.Equal(2, intents.Count);
        Assert.IsType<GhostCleared>(intents[1]);
        Assert.DoesNotContain(intents, intent => intent is StoreRequested or ScrapRequested);
    }

    [Fact]
    public void Placing_is_refused_with_the_reason_until_the_spot_is_valid()
    {
        var (ctrl, _, world, intents) = Make();
        world.Aim = WorkshopAim.Ghost;
        world.Placement = PlacementStatus.Blocked;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(WorkshopBuildController.PlacementText(PlacementStatus.Blocked), ctrl.Message);
        Assert.DoesNotContain(intents, intent => intent is PlaceRequested);
        Assert.Contains(WorkshopBuildController.PlacementText(PlacementStatus.Blocked), WorkshopTestHelpers.Texts(ctrl));

        world.Placement = PlacementStatus.Valid;
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Single(intents.OfType<PlaceRequested>());
    }

    [Fact]
    public void Store_scrap_and_repair_open_an_inline_panel_and_only_accept_sends_the_intent()
    {
        var (ctrl, _, world, intents) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("t1", "Lamp")
        {
            Storable = true,
            Scrappable = true,
            Repairable = true,
            RepairAffordable = true,
            Yield = new[] { new WorkshopMaterial("steel", "Steel", 2) },
        };

        ctrl.Handle(MenuInputAction.Favourite);
        Assert.True(ctrl.IsConfirming);
        ctrl.Handle(MenuInputAction.Back);
        Assert.False(ctrl.IsConfirming);
        Assert.Empty(intents);

        ctrl.Handle(MenuInputAction.Compare);
        Assert.Contains("Steel x 2", WorkshopTestHelpers.Texts(ctrl));
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(new ScrapRequested("t1"), intents.Single());

        ctrl.Handle(MenuInputAction.Search);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(new RepairRequested("t1"), intents.Last());
        Assert.False(ctrl.IsConfirming);
    }

    [Fact]
    public void A_repair_that_cannot_be_afforded_shows_information_with_only_a_close_hint()
    {
        var (ctrl, _, world, intents) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("t1", "Lamp") { Repairable = true };

        ctrl.Handle(MenuInputAction.Search);

        Assert.True(ctrl.IsConfirming);
        Assert.Equal(new[] { MenuInputAction.Back }, ctrl.Hints.Select(hint => hint.Action).ToArray());
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Empty(intents);
    }

    [Fact]
    public void Aiming_at_something_else_closes_an_open_panel_without_an_intent()
    {
        var (ctrl, _, world, intents) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("t1", "Lamp") { Scrappable = true };
        ctrl.Handle(MenuInputAction.Compare);
        Assert.True(ctrl.IsConfirming);

        world.Target = new WorkshopTarget("t2", "Crate") { Scrappable = true };
        ctrl.Tick(0.1);

        Assert.False(ctrl.IsConfirming);
        Assert.Empty(intents);
    }

    [Fact]
    public void A_blocked_scrap_says_so_and_opens_no_panel()
    {
        var (ctrl, _, world, _) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("t1", "Lamp") { Scrappable = true, ScrapBlocked = true };

        ctrl.Handle(MenuInputAction.Compare);

        Assert.False(ctrl.IsConfirming);
        Assert.Equal("This can't be scrapped right now.", ctrl.Message);
    }

    [Fact]
    public void The_build_limit_message_is_said_once_when_the_meter_reaches_full()
    {
        var (ctrl, _, world, _) = Make(strip: Strip(0.5));

        ctrl.Tick(0.1);
        Assert.Equal(string.Empty, ctrl.Message);

        world.Settlement = Strip(1.0);
        ctrl.Tick(0.1);
        Assert.Equal(WorkshopBuildController.LimitText, ctrl.Message);

        ctrl.Tick(ListDetailController<WorkshopNode>.MessageSeconds + 0.1);
        Assert.Equal(string.Empty, ctrl.Message);
        ctrl.Tick(0.1);
        Assert.Equal(string.Empty, ctrl.Message);

        world.Settlement = Strip(0.5);
        ctrl.Tick(0.1);
        world.Settlement = Strip(1.0);
        ctrl.Tick(0.1);
        Assert.Equal(WorkshopBuildController.LimitText, ctrl.Message);
    }

    [Fact]
    public void A_menu_that_opens_on_a_full_settlement_does_not_announce_the_limit()
    {
        var (ctrl, _, _, _) = Make(strip: Strip(1.0));

        ctrl.Tick(0.1);

        Assert.Equal(string.Empty, ctrl.Message);
    }

    [Fact]
    public void Leaving_the_build_area_counts_five_to_one_then_closes_once()
    {
        var (ctrl, _, world, _) = Make();
        var finished = 0;
        ctrl.Finished += _ => finished++;
        world.OutsideBuildArea = true;

        ctrl.Tick(0.1);
        var seen = new List<string> { ctrl.Message };
        for (var i = 0; i < 4; i++)
        {
            ctrl.Tick(1.0);
            seen.Add(ctrl.Message);
        }

        Assert.Equal(
            new[]
            {
                "Build mode closing in 5 s", "Build mode closing in 4 s", "Build mode closing in 3 s",
                "Build mode closing in 2 s", "Build mode closing in 1 s",
            },
            seen);
        Assert.False(ctrl.IsFinished);

        ctrl.Tick(1.0);
        ctrl.Tick(1.0);

        Assert.True(ctrl.IsFinished);
        Assert.Equal(1, finished);
    }

    [Fact]
    public void Coming_back_inside_cancels_the_countdown()
    {
        var (ctrl, _, world, _) = Make();
        world.OutsideBuildArea = true;
        ctrl.Tick(0.1);
        ctrl.Tick(1.0);

        world.OutsideBuildArea = false;
        ctrl.Tick(0.1);

        Assert.Equal("Build mode stays open", ctrl.Message);
        world.OutsideBuildArea = true;
        ctrl.Tick(0.1);
        Assert.Equal("Build mode closing in 5 s", ctrl.Message);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Exit_cancels_a_held_object_then_finishes_once()
    {
        var (ctrl, _, world, intents) = Make();
        world.Aim = WorkshopAim.Holding;
        var finished = 0;
        ctrl.Finished += _ => finished++;

        ctrl.Handle(MenuInputAction.Sort);
        ctrl.Exit();

        Assert.Equal(new WorkshopIntent[] { new CancelRequested() }, intents);
        Assert.Equal(1, finished);
        Assert.False(ctrl.IsConfirmed);
    }

    [Fact]
    public void Exit_discards_an_unplaced_ghost()
    {
        var (ctrl, _, world, intents) = Make();
        OpenFurniture(ctrl);
        ctrl.Handle(MenuInputAction.Accept);
        world.Aim = WorkshopAim.Ghost;

        ctrl.Handle(MenuInputAction.Sort);

        Assert.True(ctrl.IsFinished);
        Assert.IsType<GhostCleared>(intents.Last());
    }

    [Fact]
    public void Back_at_the_root_exits_and_back_in_a_category_only_goes_up()
    {
        var (ctrl, _, _, _) = Make();
        OpenFurniture(ctrl);

        ctrl.Handle(MenuInputAction.Back);
        Assert.False(ctrl.IsFinished);
        Assert.Equal("furn", ctrl.LastNodeId);

        ctrl.Handle(MenuInputAction.Back);
        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void The_last_node_is_remembered_and_reopened_with_its_path_and_an_unknown_one_is_ignored()
    {
        var (ctrl, _, _, _) = Make("bed");

        Assert.Equal("Build > Furniture", ctrl.Header);
        Assert.Equal("bed", ctrl.LastNodeId);

        var (fresh, _, _, _) = Make("nothing");

        Assert.Equal("Build", fresh.Header);
    }

    [Fact]
    public void Detail_shows_materials_with_have_and_need_and_marks_the_short_ones()
    {
        var (ctrl, _, _, _) = Make();
        OpenFurniture(ctrl);

        var texts = WorkshopTestHelpers.Texts(ctrl);

        Assert.Contains("Wood 7/5", texts);
        ctrl.Handle(MenuInputAction.Down);
        Assert.Contains("Wood 7/10 short", WorkshopTestHelpers.Texts(ctrl));
        Assert.Contains("Status: Lacking materials", WorkshopTestHelpers.Texts(ctrl));
    }

    [Fact]
    public void Free_build_shows_unlimited_materials_and_a_free_tag()
    {
        var (ctrl, catalog, _, _) = Make();
        catalog.FreeBuild = true;
        ctrl.Refresh();
        OpenFurniture(ctrl);

        Assert.Equal("Chair free", ctrl.List.RowText(0));
        Assert.Contains("Wood Unlimited/5", WorkshopTestHelpers.Texts(ctrl));
    }

    [Fact]
    public void Track_materials_toggles_only_when_something_is_short()
    {
        var (ctrl, _, world, intents) = Make();
        OpenFurniture(ctrl);
        world.Aim = WorkshopAim.Ghost;

        ctrl.Handle(MenuInputAction.TabPrev);
        Assert.Equal("Nothing is short.", ctrl.Message);

        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.TabPrev);
        ctrl.Handle(MenuInputAction.TabPrev);

        Assert.Equal(new[] { true, false }, intents.OfType<TrackRequested>().Select(track => track.Tracked).ToArray());
    }

    [Fact]
    public void The_settlement_strip_clamps_values_shows_missing_ones_and_warns_when_nearly_full()
    {
        var strip = new WorkshopSettlement
        {
            Values = new Dictionary<SettlementStat, int>
            {
                [SettlementStat.People] = 1500,
                [SettlementStat.Food] = -4,
                [SettlementStat.Happiness] = 55,
            },
            Alerts = new HashSet<SettlementStat> { SettlementStat.Food },
            HappinessTrend = -1,
            BuildSize = 0.92,
        };
        var (ctrl, _, _, _) = Make(strip: strip);

        var texts = WorkshopTestHelpers.Texts(ctrl);

        Assert.Contains("People: 999", texts);
        Assert.Contains("Food: 0 alert", texts);
        Assert.Contains("Water: --", texts);
        Assert.Contains("Happiness: 55 falling", texts);
        Assert.Contains("Build size: 92% Nearly full", texts);
    }

    [Fact]
    public void A_hidden_readout_draws_no_strip()
    {
        var (ctrl, _, _, _) = Make(strip: new WorkshopSettlement { ReadoutVisible = false });

        Assert.DoesNotContain("Settlement", WorkshopTestHelpers.Texts(ctrl));
    }

    [Fact]
    public void A_settler_move_opens_a_picker_without_the_home_settlement_and_says_why_when_refused()
    {
        var settlers = new FakeSettlements();
        var (ctrl, _, world, _) = Make(settlers: settlers);
        DestinationPickerController? picker = null;
        ctrl.PickerRequested += p => picker = p;
        world.Aim = WorkshopAim.TargetSettler;
        world.Settler = new WorkshopSettlerCard("a", "Ann") { HomeId = "s1", CanMove = true };

        ctrl.Handle(MenuInputAction.Compare);

        Assert.NotNull(picker);
        Assert.Equal(new[] { "Hill" }, WorkshopTestHelpers.RowTexts(picker!.List));

        picker = null;
        world.Settler = new WorkshopSettlerCard("a", "Ann") { HomeId = "s1", MoveReason = "Ann is busy." };
        ctrl.Handle(MenuInputAction.Compare);

        Assert.Null(picker);
        Assert.Equal("Ann is busy.", ctrl.Message);
    }

    [Fact]
    public void A_settler_move_without_a_provider_is_not_available()
    {
        var (ctrl, _, world, _) = Make();
        world.Aim = WorkshopAim.TargetSettler;
        world.Settler = new WorkshopSettlerCard("a", "Ann") { CanMove = true };

        ctrl.Handle(MenuInputAction.Compare);

        Assert.Equal("Not available yet.", ctrl.Message);
    }

    [Fact]
    public void Commanding_a_settler_sends_the_intent_or_says_why_not()
    {
        var (ctrl, _, world, intents) = Make();
        world.Aim = WorkshopAim.TargetSettler;
        world.Settler = new WorkshopSettlerCard("a", "Ann");

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal("Ann won't take orders from you.", ctrl.Message);

        world.Settler = new WorkshopSettlerCard("a", "Ann") { CanCommand = true };
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(new SettlerCommandRequested("a"), intents.Single());
    }

    [Fact]
    public void Hints_follow_the_aim_and_mark_a_blocked_placement()
    {
        var (ctrl, _, world, _) = Make();
        world.Aim = WorkshopAim.Ghost;
        world.Placement = PlacementStatus.Blocked;

        Assert.Equal("Place (blocked)", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);

        world.Placement = PlacementStatus.Valid;
        Assert.Equal("Place", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);

        world.Aim = WorkshopAim.Holding;
        Assert.Equal("Put down", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);
    }

    [Fact]
    public void Changes_in_the_world_raise_the_changed_event_on_tick()
    {
        var (ctrl, _, world, _) = Make();
        var raised = 0;
        ctrl.Changed += () => raised++;

        ctrl.Tick(0.1);
        Assert.Equal(0, raised);

        world.Placement = PlacementStatus.Blocked;
        ctrl.Tick(0.1);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void A_placement_the_session_did_not_commit_says_so_instead_of_playing_the_success_cue()
    {
        var (ctrl, _, world, _) = Make();
        world.Aim = WorkshopAim.Ghost;
        world.Placement = PlacementStatus.Valid;
        world.PlacedCount = 0;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(WorkshopBuildController.PlaceFailedText, ctrl.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScrapConfirmationPlaysTheCueForTheCommittedResult(bool removed)
    {
        var (ctrl, _, world, intents) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("t1", "Lamp") { Scrappable = true };
        world.ScrappedCount = 0;
        ctrl.IntentRaised += intent =>
        {
            if (removed && intent is ScrapRequested) world.ScrappedCount++;
        };
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;

        ctrl.Handle(MenuInputAction.Compare);
        sounds.Clear();
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new ScrapRequested("t1"), intents.Single());
        Assert.Contains(removed ? "build.scrap" : "build.fail", sounds);
        Assert.DoesNotContain(removed ? "build.fail" : "build.scrap", sounds);
        if (!removed) Assert.Equal(WorkshopBuildController.ScrapFailedText, ctrl.Message);
    }
}

public class SettlerAssignmentsTests
{
    [Fact]
    public void Save_restore_and_reset_only_invalidate_packages_when_assignments_change()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop", false);
        var snapshot = store.Sections();
        var revision = store.Revision;
        store.Apply(snapshot);
        Assert.Equal(revision, store.Revision);
        store.Clear();
        Assert.NotEqual(revision, store.Revision);
        revision = store.Revision;
        store.Clear();
        Assert.Equal(revision, store.Revision);
        store.Apply(snapshot);
        Assert.NotEqual(revision, store.Revision);
        Assert.Equal("crop", store.WorkObjectOf("ann"));
    }

    [Fact]
    public void AssigningAWorkObjectGivesTheSettlerExactlyOneAndTheObjectOneOwner()
    {
        var store = new SettlerAssignments();

        Assert.Null(store.Assign("ann", "crop1", false));
        Assert.Null(store.Assign("ann", "post1", false));

        Assert.Equal("post1", store.WorkObjectOf("ann"));
        Assert.Null(store.OwnerOf("crop1"));
        Assert.Equal("ann", store.OwnerOf("post1"));
    }

    [Fact]
    public void AssigningAnOwnedObjectDisplacesThePreviousOwner()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);

        Assert.Equal("ann", store.Assign("bob", "crop1", false));

        Assert.Null(store.WorkObjectOf("ann"));
        Assert.Equal("bob", store.OwnerOf("crop1"));
    }

    [Fact]
    public void AssigningTheSameObjectAgainDisplacesNobody()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);

        Assert.Null(store.Assign("ann", "crop1", false));
        Assert.Equal("crop1", store.WorkObjectOf("ann"));
    }

    [Fact]
    public void ABedIsKeptApartFromWorkAndAClaimedBedReleasesTheOldOne()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);
        store.Assign("ann", "bed1", true);
        store.Assign("ann", "bed2", true);

        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Equal("bed2", store.BedOf("ann"));
        Assert.Null(store.OwnerOf("bed1"));
    }

    [Fact]
    public void UnassignClearsWorkButKeepsTheBedAndReportsWhetherAnythingChanged()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);
        store.Assign("ann", "bed1", true);

        Assert.True(store.Unassign("ann"));
        Assert.False(store.Unassign("ann"));

        Assert.Null(store.WorkObjectOf("ann"));
        Assert.Equal("bed1", store.BedOf("ann"));
    }

    [Fact]
    public void AScrappedObjectOrADeadSettlerLosesTheirAssignments()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);
        store.Assign("bob", "bed1", true);
        store.Assign("bob", "post1", false);

        Assert.True(store.ObjectGone("crop1"));
        Assert.False(store.ObjectGone("crop1"));
        Assert.True(store.SettlerGone("bob"));

        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void AnEmptyStoreWritesNoSection()
    {
        Assert.Empty(new SettlerAssignments().Sections());
    }

    [Fact]
    public void AssignmentsRoundTripThroughASaveSection()
    {
        var saved = new SettlerAssignments();
        saved.Assign("ann", "crop1", false);
        saved.Assign("ann", "bed1", true);
        saved.Assign("bob", "post1", false);

        var loaded = new SettlerAssignments();
        loaded.Apply(saved.Sections());

        Assert.Equal("crop1", loaded.WorkObjectOf("ann"));
        Assert.Equal("bed1", loaded.BedOf("ann"));
        Assert.Equal("bob", loaded.OwnerOf("post1"));
    }

    [Fact]
    public void LoadingASaveWithoutTheSectionClearsAssignments()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);

        store.Apply(new Dictionary<string, byte[]>());

        Assert.True(store.IsEmpty);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[{\"settler\":\"ann\"}]")]
    [InlineData("[{\"settler\":\"\",\"object\":\"crop1\"}]")]
    [InlineData("[{\"settler\":\"ann\",\"object\":\"a\"},{\"settler\":\"bob\",\"object\":\"a\"}]")]
    [InlineData("[{\"settler\":\"ann\",\"object\":\"a\"},{\"settler\":\"ann\",\"object\":\"b\"}]")]
    [InlineData("[{\"settler\":\"ann\",\"object\":\"a\",\"bed\":\"yes\"}]")]
    [InlineData("[{\"settler\":\"ann\",\"object\":\"a\"},{\"settler\":\"bob\",\"object\":\"a\",\"bed\":true}]")]
    [InlineData("not json")]
    public void AMalformedSectionThrowsAndLeavesTheStoreUntouched(string json)
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);
        var sections = new Dictionary<string, byte[]> { [SettlerAssignments.SectionName] = Encoding.UTF8.GetBytes(json) };

        Assert.Throws<FormatException>(() => store.Apply(sections));

        Assert.Equal("crop1", store.WorkObjectOf("ann"));
    }

    [Fact]
    public void AnObjectHeldAsWorkCannotAlsoBeAssignedAsABedOrTheOtherWayRound()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);
        store.Assign("bob", "bed1", true);

        Assert.True(store.Conflicts("crop1", true));
        Assert.True(store.Conflicts("bed1", false));
        Assert.False(store.Conflicts("crop1", false));
        Assert.Throws<InvalidOperationException>(() => store.Assign("bob", "crop1", true));
        Assert.Throws<InvalidOperationException>(() => store.Assign("ann", "bed1", false));

        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Equal("bed1", store.BedOf("bob"));
        Assert.Null(store.BedOf("ann"));
    }

    [Fact]
    public void SectionRowsAreSortedByObjectIdWhateverTheAssignmentOrder()
    {
        var first = new SettlerAssignments();
        first.Assign("bob", "z-post", false);
        first.Assign("ann", "m-bed", true);
        first.Assign("cy", "a-crop", false);
        var second = new SettlerAssignments();
        second.Assign("cy", "a-crop", false);
        second.Assign("ann", "m-bed", true);
        second.Assign("bob", "z-post", false);

        var text = Encoding.UTF8.GetString(first.Sections()[SettlerAssignments.SectionName]);

        Assert.Equal(text, Encoding.UTF8.GetString(second.Sections()[SettlerAssignments.SectionName]));
        Assert.True(text.IndexOf("a-crop", StringComparison.Ordinal) < text.IndexOf("m-bed", StringComparison.Ordinal));
        Assert.True(text.IndexOf("m-bed", StringComparison.Ordinal) < text.IndexOf("z-post", StringComparison.Ordinal));
    }

    [Fact]
    public void AssignRejectsEmptyIds()
    {
        var store = new SettlerAssignments();

        Assert.Throws<ArgumentException>(() => store.Assign("", "crop1", false));
        Assert.Throws<ArgumentException>(() => store.Assign("ann", "", false));
    }

    [Fact]
    public void ClearEmptiesBothTablesAndTheSavedSection()
    {
        var store = new SettlerAssignments();
        store.Assign("ann", "crop1", false);
        store.Assign("bob", "bed1", true);

        store.Clear();

        Assert.True(store.IsEmpty);
        Assert.Null(store.OwnerOf("crop1"));
        Assert.Null(store.BedOf("bob"));
        Assert.Empty(store.Sections());
    }
}

public class SettlerAssignmentsProviderTests
{
    sealed class Roster : ISettlerRoster
    {
        public event Action? Changed;
        public int Subscribers => Changed?.GetInvocationList().Length ?? 0;

        public IReadOnlyList<SettlementInfo> Settlements { get; } = new[] { new SettlementInfo("s1", "Sanctuary", Array.Empty<SettlementMetric>()) };

        public IReadOnlyList<SettlerInfo> Settlers { get; } = new[]
        {
            new SettlerInfo("ann", "Ann", "s1"),
            new SettlerInfo("bob", "Bob", "s1", SettlerJob.Food),
        };

        public IReadOnlyList<WorkObject> Items { get; } = new[]
        {
            new WorkObject("crop1", "Crop", true, false),
            new WorkObject("bed1", "Bed", false, true),
            new WorkObject("post1", "Post", true, false, false),
            new WorkObject("lamp1", "Lamp", false, false),
        };

        public IReadOnlyList<WorkObject> Objects(string settlerId) => Items;

        public void Raise() => Changed?.Invoke();
    }

    static (SettlerAssignmentsProvider Provider, SettlerAssignments Store, Roster Roster) Make()
    {
        var roster = new Roster();
        var store = new SettlerAssignments();
        return (new SettlerAssignmentsProvider(roster, store), store, roster);
    }

    [Fact]
    public void RosterSubscriptionFollowsProviderListeners()
    {
        var (provider, _, roster) = Make();
        var calls = 0;
        Action listener = () => calls++;
        Assert.Equal(0, roster.Subscribers);
        provider.Changed += listener;
        roster.Raise();
        Assert.Equal(1, calls);
        provider.Changed -= listener;
        Assert.Equal(0, roster.Subscribers);
        roster.Raise();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void JobTargetsAreTheWorkObjectsAndBedsWithTheirOwnerNamedUnlessItIsTheAskingSettler()
    {
        var (provider, store, _) = Make();
        store.Assign("bob", "crop1", false);

        var forAnn = provider.ListJobTargets("ann");
        var forBob = provider.ListJobTargets("bob");

        Assert.Equal(new[] { "crop1", "bed1" }, forAnn.Select(target => target.ObjectId).ToArray());
        Assert.Equal("Bob", forAnn.Single(target => target.ObjectId == "crop1").TakenBy);
        Assert.Equal(string.Empty, forBob.Single(target => target.ObjectId == "crop1").TakenBy);
        Assert.False(forAnn.Single(target => target.ObjectId == "bed1").NeedsWorker);
    }

    [Fact]
    public void AnObjectThatDoesNotAllowAssignmentIsNotAJobTarget()
    {
        var (provider, _, _) = Make();

        Assert.DoesNotContain("post1", provider.ListJobTargets("ann").Select(target => target.ObjectId));
    }

    [Fact]
    public void AssigningAJobStoresItReportsTheWorkAndRaisesChanged()
    {
        var (provider, store, _) = Make();
        var raised = 0;
        provider.Changed += () => raised++;

        var result = provider.AssignJob("ann", "crop1");

        Assert.True(result.Ok);
        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Equal(1, raised);
        var ann = provider.Settlers.Single(settler => settler.Id == "ann");
        Assert.Equal("Crop", ann.WorkObject);
        Assert.Equal(SettlerJob.Other, ann.Job);
        Assert.Equal(SettlerJob.Food, provider.Settlers.Single(settler => settler.Id == "bob").Job);
    }

    [Fact]
    public void ABedIsAssignedToTheBedTableAndNotShownAsWork()
    {
        var (provider, store, _) = Make();

        Assert.True(provider.AssignJob("ann", "bed1").Ok);

        Assert.Equal("bed1", store.BedOf("ann"));
        Assert.Equal(string.Empty, provider.Settlers.Single(settler => settler.Id == "ann").WorkObject);
    }

    [Theory]
    [InlineData("post1")]
    [InlineData("lamp1")]
    [InlineData("gone")]
    public void ForbiddenNonWorkAndUnknownObjectsFailWithoutChangingAnything(string objectId)
    {
        var (provider, store, _) = Make();

        Assert.False(provider.AssignJob("ann", objectId).Ok);

        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void AnObjectHeldInTheOtherTableFails()
    {
        var (provider, store, _) = Make();
        store.Assign("bob", "crop1", true);

        Assert.False(provider.AssignJob("ann", "crop1").Ok);

        Assert.Equal("bob", store.OwnerOf("crop1"));
        Assert.Null(store.WorkObjectOf("ann"));
    }

    [Fact]
    public void UnassignReportsWhetherThereWasWork()
    {
        var (provider, store, _) = Make();
        store.Assign("ann", "crop1", false);

        Assert.True(provider.Unassign("ann").Ok);
        Assert.False(provider.Unassign("ann").Ok);
    }

    [Fact]
    public void UnassignBedClearsOnlyTheBedAndUnassignClearsOnlyTheWork()
    {
        var (provider, store, _) = Make();
        store.Assign("ann", "crop1", false);
        store.Assign("ann", "bed1", true);
        var raised = 0;
        provider.Changed += () => raised++;
        var ann = provider.Settlers.Single(settler => settler.Id == "ann");
        Assert.Equal("Bed", ann.BedObject);

        Assert.True(provider.UnassignBed("ann").Ok);

        Assert.Null(store.BedOf("ann"));
        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Equal(string.Empty, provider.Settlers.Single(settler => settler.Id == "ann").BedObject);
        Assert.False(provider.UnassignBed("ann").Ok);
        Assert.True(provider.Unassign("ann").Ok);
        Assert.Null(store.WorkObjectOf("ann"));
        Assert.Equal(2, raised);
    }

    [Fact]
    public void TheCommandControllerClearsAWorkAssignmentAndABedWithoutRemovingTheObjects()
    {
        var (provider, store, _) = Make();
        store.Assign("ann", "crop1", false);
        store.Assign("ann", "bed1", true);
        var work = new SettlerCommandController(provider, "ann");
        Press(work, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);
        Assert.Null(store.WorkObjectOf("ann"));
        Assert.Equal("bed1", store.BedOf("ann"));

        var bed = new SettlerCommandController(provider, "ann");
        Press(bed, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.Null(store.BedOf("ann"));
        Assert.True(store.IsEmpty);
        Assert.Equal(new[] { "crop1", "bed1" }, provider.ListJobTargets("ann").Select(target => target.ObjectId));
    }

    [Fact]
    public void ThePickerReassignsAnOccupiedWorkObjectAndBedAndNamesTheDisplacedSettler()
    {
        var (provider, store, _) = Make();
        store.Assign("bob", "crop1", false);
        store.Assign("bob", "bed1", true);

        var work = new SettlerCommandController(provider, "ann");
        Press(work, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal("ann", store.OwnerOf("crop1"));
        Assert.Contains("Bob was unassigned.", work.Message);

        var bed = new SettlerCommandController(provider, "ann");
        Press(bed, MenuInputAction.Accept, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.Equal("ann", store.OwnerOf("bed1"));
        Assert.Contains("Bob was unassigned.", bed.Message);
        Assert.Null(store.BedOf("bob"));
    }

    static void Press(SettlerCommandController controller, params MenuInputAction[] actions)
    {
        foreach (var action in actions) controller.Handle(action);
    }

    [Fact]
    public void MovingAndCaravanRoutesPersistAgainstKnownSettlements()
    {
        var routes = new SettlementRoutes();
        var home = new SettlementInfo("s1", "Sanctuary", Array.Empty<SettlementMetric>());
        var roster = new WorkshopRoster(home,
            () => new[] { new SettlerInfo("ann", "Ann", "s1"), new SettlerInfo("bob", "Bob", "s1", SettlerJob.Food) },
            () => new[] { new WorkObject("crop1", "Crop", true, false), new WorkObject("bed1", "Bed", false, true) },
            () => new[] { new SettlementInfo("s2", "Hill", Array.Empty<SettlementMetric>()) });
        var provider = new SettlerAssignmentsProvider(roster, new SettlerAssignments(), routes);
        var previous = PlayerSettlements.Current.All.Select(known => (known.Id, known.Name)).ToArray();
        try
        {
            PlayerSettlements.Current.Clear();
            PlayerSettlements.Current.Note("s1", "Sanctuary");
            PlayerSettlements.Current.Note("s2", "Hill");

            Assert.True(provider.Settlements.Any(settlement => settlement.Id == "s2"));
            Assert.All(provider.Settlers, settler =>
            {
                Assert.True(settler.CanMove);
                Assert.True(settler.CanCaravan);
            });

            Assert.False(provider.MoveHome("ann", "unknown").Ok);
            Assert.True(provider.MoveHome("ann", "s2").Ok);
            Assert.Equal("s2", provider.Settlers.Single(settler => settler.Id == "ann").HomeId);
            Assert.True(routes.Sections().ContainsKey(SettlementRoutes.HomesSectionName));

            Assert.True(provider.AssignCaravan("ann", "s1").Ok);
            var route = Assert.Single(provider.Routes);
            Assert.Equal(("s2", "s1"), (route.EndA, route.EndB));
            Assert.Equal(SettlerJob.Provisioner, provider.Settlers.Single(settler => settler.Id == "ann").Job);
            Assert.True(routes.Sections().ContainsKey(SettlementRoutes.SectionName));

            Assert.True(provider.RemoveRoute(route.Id).Ok);
            Assert.Empty(provider.Routes);
            Assert.False(provider.RemoveRoute(route.Id).Ok);
        }
        finally
        {
            PlayerSettlements.Current.Clear();
            foreach (var (id, name) in previous) PlayerSettlements.Current.Note(id, name);
        }
    }

    [Fact]
    public void ProviderSettlementsComeOnlyFromTheRoster()
    {
        var home = new SettlementInfo("s1", "Sanctuary", Array.Empty<SettlementMetric>());
        var roster = new WorkshopRoster(home,
            () => new[] { new SettlerInfo("ann", "Ann", "s1") },
            () => Array.Empty<WorkObject>());
        var previous = PlayerSettlements.Current.All.Select(known => (known.Id, known.Name)).ToArray();
        try
        {
            PlayerSettlements.Current.Clear();
            PlayerSettlements.Current.Note("s9", "Elsewhere");
            var provider = new SettlerAssignmentsProvider(roster, new SettlerAssignments(), new SettlementRoutes());

            Assert.Equal("s1", Assert.Single(provider.Settlements).Id);
            Assert.False(provider.MoveHome("ann", "s9").Ok);
        }
        finally
        {
            PlayerSettlements.Current.Clear();
            foreach (var (id, name) in previous) PlayerSettlements.Current.Note(id, name);
        }
    }

    [Fact]
    public void SettlementRoutesSurviveSaveLoadRoundTrip()
    {
        var routes = new SettlementRoutes();
        Assert.True(routes.NoteHome("ann", "s1"));
        Assert.True(routes.MoveHome("ann", "s2", true));
        Assert.True(routes.AssignCaravan("ann", "s2", "s1", true));
        var sections = routes.Sections();
        Assert.Contains(SettlementRoutes.SectionName, sections.Keys);
        Assert.Contains(SettlementRoutes.HomesSectionName, sections.Keys);
        var loaded = new SettlementRoutes();
        loaded.Apply(sections);
        Assert.Equal("s2", loaded.HomeOf("ann"));
        var route = Assert.Single(loaded.AllRoutes);
        Assert.Equal("ann", route.SettlerId);
        Assert.Equal("s2", route.EndA);
        Assert.Equal("s1", route.EndB);
        Assert.Equal(loaded.Sections().Keys.OrderBy(key => key, StringComparer.Ordinal), sections.Keys.OrderBy(key => key, StringComparer.Ordinal));
        foreach (var section in sections.Keys)
            Assert.Equal(Encoding.UTF8.GetString(sections[section]), Encoding.UTF8.GetString(loaded.Sections()[section]));
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[{\"id\":\"r1\",\"from\":\"s1\",\"to\":\"s1\",\"settler\":\"ann\"}]")]
    [InlineData("[{\"id\":\"r1\",\"from\":\"s1\",\"to\":\"s2\",\"settler\":\"ann\"},{\"id\":\"r1\",\"from\":\"s1\",\"to\":\"s2\",\"settler\":\"bob\"}]")]
    [InlineData("[{\"id\":\"r1\",\"from\":\"s1\",\"to\":\"s2\"}]")]
    [InlineData("[{\"id\":\" \",\"from\":\"s1\",\"to\":\"s2\",\"settler\":\"ann\"}]")]
    [InlineData("[{\"id\":7,\"from\":\"s1\",\"to\":\"s2\",\"settler\":\"ann\"}]")]
    public void MalformedRoutePayloadsAreRejected(string payload)
    {
        var routes = new SettlementRoutes();
        routes.AssignCaravan("ann", "s1", "s2", true);
        Assert.Throws<FormatException>(() => routes.Apply(new Dictionary<string, byte[]> { [SettlementRoutes.SectionName] = Encoding.UTF8.GetBytes(payload) }));
        Assert.NotNull(routes.RouteOf("ann"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[{\"settler\":\"ann\",\"home\":\"s1\"},{\"settler\":\"ann\",\"home\":\"s2\"}]")]
    [InlineData("[{\"settler\":\"ann\"}]")]
    [InlineData("[{\"settler\":\" \",\"home\":\"s1\"}]")]
    [InlineData("[{\"settler\":\"ann\",\"home\":7}]")]
    public void MalformedHomePayloadsAreRejected(string payload)
    {
        var routes = new SettlementRoutes();
        routes.MoveHome("ann", "s1", true);
        Assert.Throws<FormatException>(() => routes.Apply(new Dictionary<string, byte[]> { [SettlementRoutes.HomesSectionName] = Encoding.UTF8.GetBytes(payload) }));
        Assert.Equal("s1", routes.HomeOf("ann"));
    }

    [Fact]
    public void MoveHomeRebasesRouteOffTheOldHome()
    {
        var routes = new SettlementRoutes();
        routes.MoveHome("ann", "s1", true);
        routes.AssignCaravan("ann", "s1", "s2", true);
        Assert.True(routes.MoveHome("ann", "s3", true));
        var route = Assert.Single(routes.AllRoutes);
        Assert.Equal("s3", route.EndA);
        Assert.Equal("s2", route.EndB);
        Assert.Equal("s3", routes.HomeOf("ann"));
    }

    [Fact]
    public void MoveHomeClearsRouteThatBecomesSelfToSelf()
    {
        var routes = new SettlementRoutes();
        routes.MoveHome("ann", "s1", true);
        routes.AssignCaravan("ann", "s1", "s2", true);
        Assert.True(routes.MoveHome("ann", "s2", true));
        Assert.Empty(routes.AllRoutes);
        Assert.Null(routes.RouteOf("ann"));
        Assert.False(routes.Sections().ContainsKey(SettlementRoutes.SectionName));
    }

    [Fact]
    public void MoveHomeClearsStaleOriginRouteWhenHomeWasUnknown()
    {
        var routes = new SettlementRoutes();
        routes.AssignCaravan("ann", "s1", "s2", true);
        Assert.True(routes.MoveHome("ann", "s2", true));
        Assert.Empty(routes.AllRoutes);
    }

    [Fact]
    public void UnmovedSettlersKeepTheirHomeId()
    {
        var routes = new SettlementRoutes();
        Assert.Equal("s1", routes.HomeOr("ann", "s1"));
        var home = new SettlementInfo("s1", "Sanctuary", Array.Empty<SettlementMetric>());
        var roster = new WorkshopRoster(home,
            () => new[] { new SettlerInfo("ann", "Ann", routes.HomeOr("ann", home.Id)), new SettlerInfo("bob", "Bob", string.Empty) },
            () => Array.Empty<WorkObject>(),
            () => new[] { new SettlementInfo("s2", "Hill", Array.Empty<SettlementMetric>()) });
        var previous = PlayerSettlements.Current.All.Select(known => (known.Id, known.Name)).ToArray();
        try
        {
            PlayerSettlements.Current.Clear();
            PlayerSettlements.Current.Note("s1", "Sanctuary");
            PlayerSettlements.Current.Note("s2", "Hill");
            var provider = new SettlerAssignmentsProvider(roster, new SettlerAssignments(), routes);
            Assert.All(provider.Settlers, settler => Assert.Equal("s1", settler.HomeId));
            Assert.Equal("s1", routes.HomeOf("ann"));
            Assert.Equal("s1", routes.HomeOf("bob"));
            Assert.True(provider.AssignCaravan("ann", "s2").Ok);
        }
        finally
        {
            PlayerSettlements.Current.Clear();
            foreach (var (id, name) in previous) PlayerSettlements.Current.Note(id, name);
        }
    }

    [Fact]
    public void RosterChangesAreForwarded()
    {
        var (provider, _, roster) = Make();
        var raised = 0;
        provider.Changed += () => raised++;

        roster.Raise();

        Assert.Equal(1, raised);
    }

    [Fact]
    public void TheCommandControllerCanDriveItEndToEnd()
    {
        var (provider, store, _) = Make();
        var controller = new SettlerCommandController(provider, "ann");

        Assert.Equal(CommandLevel.Commands, controller.Level);
        controller.Handle(MenuInputAction.Accept);
        Assert.Equal(CommandLevel.Targets, controller.Level);
        Assert.Equal("crop1", controller.Rows.Selected?.Key);
        controller.Handle(MenuInputAction.Accept);

        Assert.Equal("crop1", store.WorkObjectOf("ann"));
    }

    [Fact]
    public void AnOwnerOutsideTheRosterIsNamedByTheResolverOrTheFallbackNeverByItsKey()
    {
        var roster = new Roster();
        var store = new SettlerAssignments();
        store.Assign("key:far", "crop1", false);
        store.Assign("key:lost", "bed1", true);
        var provider = new SettlerAssignmentsProvider(roster, store, key => key == "key:far" ? "Far Farmer" : null);

        var targets = provider.ListJobTargets("ann");

        Assert.Equal("Far Farmer", targets.Single(target => target.ObjectId == "crop1").TakenBy);
        Assert.Equal(SettlerCommandText.UnknownSettlerText, targets.Single(target => target.ObjectId == "bed1").TakenBy);
    }

    [Fact]
    public void AssigningOverAnotherOwnerSucceedsAndSaysWhoWasUnassigned()
    {
        var (provider, store, _) = Make();
        store.Assign("bob", "crop1", false);

        var result = provider.AssignJob("ann", "crop1");

        Assert.True(result.Ok);
        Assert.Equal("Bob was unassigned.", result.Reason);
        Assert.Equal("ann", store.OwnerOf("crop1"));
        Assert.Null(store.WorkObjectOf("bob"));
    }

    [Fact]
    public void AssigningAFreeObjectOrReassigningTheSameOneHasNoDisplacedNotice()
    {
        var (provider, _, _) = Make();

        Assert.Equal(string.Empty, provider.AssignJob("ann", "crop1").Reason);
        Assert.Equal(string.Empty, provider.AssignJob("ann", "crop1").Reason);
    }

    [Fact]
    public void ACommandPickerThatWentStaleStillNamesTheSettlerItDisplaced()
    {
        var (provider, store, _) = Make();
        var controller = new SettlerCommandController(provider, "ann");
        controller.Handle(MenuInputAction.Accept);
        store.Assign("bob", "crop1", false);

        controller.Handle(MenuInputAction.Accept);

        Assert.Equal("ann", store.OwnerOf("crop1"));
        Assert.Contains("Bob was unassigned.", controller.Message);
    }
}

public class SettlerCommandActivationTests
{
    static ActivationTarget Target(string key) => new(key, "base", "FURN", new HashSet<string>());

    static readonly Dictionary<string, CommandTarget> Objects = new()
    {
        ["crop1"] = new CommandTarget("crop1", true, true, false),
        ["bed1"] = new CommandTarget("bed1", true, false, true),
        ["post1"] = new CommandTarget("post1", false, true, false),
        ["chair1"] = new CommandTarget("chair1", true, false, false),
    };

    static (SettlerCommandActivation Handler, SettlerCommandSession Session, SettlerAssignments Store, List<CommandResult> Reports) Make()
    {
        var store = new SettlerAssignments();
        var session = new SettlerCommandSession(store);
        var reports = new List<CommandResult>();
        var handler = new SettlerCommandActivation(session, target => Objects.GetValueOrDefault(target.RefKey), reports.Add);
        return (handler, session, store, reports);
    }

    [Fact]
    public void ItHandlesNothingUntilASettlerIsInTheCommandState()
    {
        var (handler, session, _, _) = Make();

        Assert.False(handler.HandlesTarget(Target("crop1")));
        session.Start("ann", new SettlerFacts(true));
        Assert.True(handler.HandlesTarget(Target("crop1")));
    }

    [Fact]
    public void ItLeavesAnObjectThatIsNeitherWorkNorABedToTheOtherHandlers()
    {
        var (handler, session, _, _) = Make();
        session.Start("ann", new SettlerFacts(true));

        Assert.False(handler.HandlesTarget(Target("lamp1")));
    }

    [Fact]
    public void ItNeverHandlesForACompanion()
    {
        var (handler, session, _, _) = Make();
        session.Start("piper", new SettlerFacts(true, true, true));

        Assert.False(handler.HandlesTarget(Target("crop1")));
    }

    [Fact]
    public void ActivatingAWorkObjectOrABedAssignsAndReports()
    {
        var (handler, session, store, reports) = Make();
        session.Start("ann", new SettlerFacts(true));

        var work = handler.ActivateTarget(Target("crop1"));
        session.Start("ann", new SettlerFacts(true));
        var bed = handler.ActivateTarget(Target("bed1"));

        Assert.Equal(ActivationStatus.Handled, work.Status);
        Assert.Equal(ActivationStatus.Handled, bed.Status);
        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Equal("bed1", store.BedOf("ann"));
        Assert.Equal(new[] { CommandOutcome.Assigned, CommandOutcome.Assigned }, reports.Select(report => report.Outcome).ToArray());
    }

    [Fact]
    public void ARefusedObjectBlocksWithoutANoticeAndKeepsTheState()
    {
        var (handler, session, store, _) = Make();
        session.Start("ann", new SettlerFacts(true));

        var result = handler.ActivateTarget(Target("post1"));

        Assert.Equal(ActivationStatus.Blocked, result.Status);
        Assert.False(result.NeedsNotice);
        Assert.Equal("ann", session.Active);
        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void OnlyAnAssignedOrEndedSettlerOutcomeCountsAsASettlerResult()
    {
        var (handler, session, _, _) = Make();
        session.Start("ann", new SettlerFacts(true));
        var ended = handler.ActivateTarget(Target("chair1"));
        session.Start("ann", new SettlerFacts(true));
        var assigned = handler.ActivateTarget(Target("crop1"));
        session.Start("ann", new SettlerFacts(true));
        var refused = handler.ActivateTarget(Target("post1"));

        Assert.True(SettlerCommandActivation.IsSettlerOutcome(ended));
        Assert.True(SettlerCommandActivation.IsSettlerOutcome(assigned));
        Assert.False(SettlerCommandActivation.IsSettlerOutcome(refused));
        Assert.False(SettlerCommandActivation.IsSettlerOutcome(new ActivationResult(ActivationStatus.Handled, "other")));
    }

    [Fact]
    public void TheDispatcherAsksTheSettlerHandlerBeforeEveryOtherHandler()
    {
        var (handler, session, store, _) = Make();
        var other = new DelegateActivationHandler(_ => true, _ => new ActivationResult(ActivationStatus.Handled, "other"));
        var dispatcher = ActivationDispatcher.Build(null, null, new ActivationHandlers(other, other, other, other, other, other, other, other, other, other) { Settler = handler });

        Assert.Equal("other", dispatcher.Dispatch(Target("crop1")).Detail);
        session.Start("ann", new SettlerFacts(true));
        Assert.Equal("Assigned", dispatcher.Dispatch(Target("crop1")).Detail);
        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Equal("other", dispatcher.Dispatch(Target("crop1")).Detail);
    }
}

public class SettlerCommandTextTests
{
    [Fact]
    public void AnAssignmentWithNobodyDisplacedIsJustTheAssignedText()
    {
        Assert.Equal(SettlerCommandText.AssignedText, SettlerCommandText.Toast(new CommandResult(CommandOutcome.Assigned), _ => "Bob"));
    }

    [Fact]
    public void ADisplacedSettlerIsNamedInTheToast()
    {
        var text = SettlerCommandText.Toast(new CommandResult(CommandOutcome.Assigned, "key:bob"), key => key == "key:bob" ? "Bob" : null);

        Assert.Equal("Settler assigned. Bob was unassigned.", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ADisplacedSettlerThatCannotBeNamedGetsTheFallbackAndNeverItsKey(string? name)
    {
        var text = SettlerCommandText.Toast(new CommandResult(CommandOutcome.Assigned, "key:bob"), _ => name);

        Assert.Equal("Settler assigned. Another settler was unassigned.", text);
        Assert.DoesNotContain("key:bob", text);
    }

    [Fact]
    public void ARefusalSaysSoAndEveryOtherOutcomeIsSilent()
    {
        Assert.Equal(SettlerCommandText.RefusedText, SettlerCommandText.Toast(new CommandResult(CommandOutcome.Refused), _ => null));
        Assert.Null(SettlerCommandText.Toast(new CommandResult(CommandOutcome.Ended), _ => null));
        Assert.Null(SettlerCommandText.Toast(new CommandResult(CommandOutcome.Ignored), _ => null));
    }
}

public class SettlerWiringTests
{
    [Theory]
    [InlineData(AreaShape.Box, 2.0, 1.0, 3.0, 1.9, 0.9, -2.9, true)]
    [InlineData(AreaShape.Box, 2.0, 1.0, 3.0, 2.1, 0.0, 0.0, false)]
    [InlineData(AreaShape.Box, 2.0, 1.0, 3.0, 0.0, 0.0, 3.1, false)]
    [InlineData(AreaShape.Sphere, 5.0, 0.0, 0.0, 3.0, 4.0, 0.0, true)]
    [InlineData(AreaShape.Sphere, 5.0, 0.0, 0.0, 3.0, 4.0, 0.1, false)]
    [InlineData(AreaShape.Ellipsoid, 4.0, 2.0, 1.0, 0.0, 1.9, 0.0, true)]
    [InlineData(AreaShape.Ellipsoid, 4.0, 2.0, 1.0, 3.0, 1.5, 0.0, false)]
    [InlineData(AreaShape.Ellipsoid, 4.0, 0.0, 1.0, 0.0, 0.0, 0.0, false)]
    public void AVolumeContainsAPointByItsShape(AreaShape shape, double hx, double hy, double hz, double x, double y, double z, bool inside)
    {
        Assert.Equal(inside, WorkshopArea.InVolume(shape, hx, hy, hz, x, y, z));
    }

    [Fact]
    public void ABuildAreaCheckRunsOnlyWhenTheFiveSecondsAreUp()
    {
        var store = new SettlerAssignments();
        var session = new SettlerCommandSession(store);
        session.Start("ann", new SettlerFacts(true));
        var asked = 0;

        Assert.False(session.Tick(4.0, () => { asked++; return false; }));
        Assert.Equal(0, asked);
        Assert.True(session.Tick(1.0, () => { asked++; return false; }));
        Assert.Equal(1, asked);
        Assert.Null(session.Active);
    }

    [Fact]
    public void AnInsideSettlerKeepsTheStateAndTheCheckRearms()
    {
        var session = new SettlerCommandSession(new SettlerAssignments());
        session.Start("ann", new SettlerFacts(true));
        var asked = 0;

        Assert.False(session.Tick(5.0, () => { asked++; return true; }));
        Assert.False(session.Tick(4.0, () => { asked++; return false; }));
        Assert.True(session.Tick(1.0, () => { asked++; return false; }));

        Assert.Equal(2, asked);
        Assert.Null(session.Active);
    }

    [Fact]
    public void AWorkshopItemThatIsNeitherWorkNorBedIsATargetThatOnlyEndsTheState()
    {
        Assert.Equal(new CommandTarget("lamp1", true, false, false), WorkshopObjectFacts.Of("lamp1", false, false, workshopItem: true));
        Assert.Equal(new CommandTarget("crop1", true, true, false), WorkshopObjectFacts.Of("crop1", true, false, workshopItem: true));
        Assert.Null(WorkshopObjectFacts.Of("door1", false, false, workshopItem: false));
    }

    [Fact]
    public void ActivatingAnyOtherWorkshopItemEndsTheCommandStateWithoutAssigning()
    {
        var store = new SettlerAssignments();
        var session = new SettlerCommandSession(store);
        var reports = new List<CommandResult>();
        var handler = new SettlerCommandActivation(session, target => WorkshopObjectFacts.Of(target.RefKey, false, false, workshopItem: true), reports.Add);
        session.Start("ann", new SettlerFacts(true));

        var result = handler.ActivateTarget(new ActivationTarget("lamp1", "base", "STAT", new HashSet<string>()));

        Assert.Equal(ActivationStatus.Handled, result.Status);
        Assert.Equal(CommandOutcome.Ended, reports.Single().Outcome);
        Assert.Null(session.Active);
        Assert.Null(store.WorkObjectOf("ann"));
        Assert.Null(store.BedOf("ann"));
    }

    [Fact]
    public void TheRosterReadsOncePerRefreshAndRaisesChangedOnRefresh()
    {
        var home = new SettlementInfo("bench", "Home", Array.Empty<SettlementMetric>());
        var settlerReads = 0;
        var objectReads = 0;
        var roster = new WorkshopRoster(home,
            () => { settlerReads++; return new[] { new SettlerInfo("ann", "Ann", "bench") }; },
            () => { objectReads++; return new[] { new WorkObject("crop1", "Crop", true, false) }; });
        var changed = 0;
        roster.Changed += () => changed++;

        Assert.Equal("bench", roster.Settlements.Single().Id);
        Assert.Equal("ann", roster.Settlers.Single().Id);
        Assert.Equal("ann", roster.Settlers.Single().Id);
        Assert.Equal("crop1", roster.Objects("ann").Single().Id);
        Assert.Equal("crop1", roster.Objects("bob").Single().Id);
        Assert.Equal((1, 1, 0), (settlerReads, objectReads, changed));

        roster.Refresh();
        _ = roster.Settlers;
        _ = roster.Objects("ann");

        Assert.Equal((2, 2, 1), (settlerReads, objectReads, changed));
    }

    [Fact]
    public void AProviderOverTheRosterAssignsARosterObjectToARosterSettler()
    {
        var home = new SettlementInfo("bench", "Home", Array.Empty<SettlementMetric>());
        var roster = new WorkshopRoster(home,
            () => new[] { new SettlerInfo("ann", "Ann", "bench") },
            () => new[] { new WorkObject("crop1", "Crop", true, false) });
        var store = new SettlerAssignments();
        var provider = new SettlerAssignmentsProvider(roster, store);

        Assert.True(provider.AssignJob("ann", "crop1").Ok);

        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Equal("Crop", provider.Settlers.Single().WorkObject);
        Assert.False(provider.AssignJob("ann", "unknown").Ok);
    }

    [Fact]
    public void AnAimedSettlerCardMakesTheSessionAimAtTheSettler()
    {
        const string bench = "000010:a.esm";
        var reader = new FakeRecordReader();
        reader.Add(bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        var pool = new ComponentPool(reader, new PlayerItems());
        var catalog = new RecordWorkshopCatalog(reader, pool, [bench], false);
        WorkshopSettlerCard? card = null;
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks { AimedSettler = () => card });

        Assert.Equal(WorkshopAim.Browsing, session.Aim);
        Assert.Null(session.Settler);

        card = new WorkshopSettlerCard("ann", "Ann") { CanCommand = true };

        Assert.Equal(WorkshopAim.TargetSettler, session.Aim);
        Assert.Equal("ann", session.Settler?.Id);
    }
}

public class SettlerCommandEdgeTests
{
    static (SettlerCommandController Ctrl, FakeSettlements Provider) Make(string? settler = null)
    {
        var provider = new FakeSettlements();
        return (new SettlerCommandController(provider, settler), provider);
    }

    static (string, LineTone)[] Lines(SettlerCommandController ctrl) => ctrl.DetailLines.Select(line => (line.Text, line.Tone)).ToArray();

    [Theory]
    [InlineData(0, "Ann won't take orders from you.")]
    [InlineData(1, "Ann can't be moved from this settlement.")]
    [InlineData(2, "Ann can't be sent on a caravan route.")]
    public void A_blocked_command_with_no_reason_has_its_own_default_sentence_in_the_card_and_on_accept(int downs, string sentence)
    {
        var (ctrl, provider) = Make("a");
        provider.SettlerList[0] = provider.SettlerList[0] with { CanCommand = false, CanMove = false, CanCaravan = false };
        provider.Raise();
        for (var i = 0; i < downs; i++) ctrl.Handle(MenuInputAction.Down);

        Assert.Equal((sentence, LineTone.Bad), Lines(ctrl).Last());

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(sentence, ctrl.Message);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void A_settler_with_no_work_object_shows_only_the_job_word()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Down);

        Assert.Equal(new[] { ("Bob", LineTone.Heading), ("Unassigned", LineTone.Normal) }, Lines(ctrl));
    }

    [Fact]
    public void The_hints_follow_the_level()
    {
        var (ctrl, _) = Make();
        var settlers = ctrl.Hints.ToArray();
        ctrl.Handle(MenuInputAction.Accept);
        var commands = ctrl.Hints.ToArray();
        ctrl.Handle(MenuInputAction.Accept);
        var targets = ctrl.Hints.ToArray();

        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Select"), new MenuHint(MenuInputAction.Back, "Close") }, settlers);
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Choose"), new MenuHint(MenuInputAction.Back, "Back") }, commands);
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Assign"), new MenuHint(MenuInputAction.Back, "Cancel") }, targets);
    }

    [Fact]
    public void A_work_object_card_says_whether_it_needs_a_worker_and_who_has_it()
    {
        var (ctrl, provider) = Make("a");
        provider.JobTargets[0] = new JobTarget("t1", "Field", false);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { ("Field", LineTone.Heading), ("Needs a worker: no", LineTone.Normal) }, Lines(ctrl));

        ctrl.Handle(MenuInputAction.Down);

        Assert.Equal(
            new[]
            {
                ("Tower", LineTone.Heading), ("Needs a worker: yes", LineTone.Normal), ("In use by Cy", LineTone.Bad),
                ("Assigning it takes it from Cy.", LineTone.Muted),
            },
            Lines(ctrl));
    }

    [Fact]
    public void A_failed_assignment_with_no_reason_says_it_failed_and_stays_on_the_work_objects()
    {
        var (ctrl, provider) = Make("a");
        provider.Next = new ActionResult(false);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(DestinationPickerController.FailedText, ctrl.Message);
        Assert.Equal(CommandLevel.Targets, ctrl.Level);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void A_provider_change_on_the_work_objects_refreshes_them_and_keeps_the_selection()
    {
        var (ctrl, provider) = Make("a");
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Down);

        provider.JobTargets.Insert(0, new JobTarget("t0", "Barn", true));
        provider.JobTargets[2] = new JobTarget("t2", "Tower", true);
        provider.Raise();

        Assert.Equal(new[] { "Barn", "Field", "Tower" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal("t2", ctrl.Rows.Selected!.Key);
    }
}

public class WorkshopBuildDetailTests
{
    static (WorkshopBuildController Ctrl, FakeCatalog Catalog, FakeWorld World) Make(FakeCatalog? catalog = null, FakeWorld? world = null)
    {
        catalog ??= FakeCatalog.Sample();
        world ??= new FakeWorld();
        return (new WorkshopBuildController(catalog, world), catalog, world);
    }

    static (WorkshopBuildController Ctrl, FakeCatalog Catalog, FakeWorld World) Single(WorkshopItem item)
    {
        var catalog = new FakeCatalog { Roots = [WorkshopNode.Leaf(item)] };
        return Make(catalog);
    }

    static (string, LineTone)[] Lines(WorkshopBuildController ctrl) => ctrl.DetailLines.Select(line => (line.Text, line.Tone)).ToArray();

    static MenuHint[] HintsOf(WorkshopBuildController ctrl) => ctrl.Hints.ToArray();

    static readonly WorkshopTarget Crate = new("o1", "Crate")
    {
        Storable = true,
        Scrappable = true,
        Repairable = true,
        RepairAffordable = true,
        Yield = [new WorkshopMaterial("wood", "Wood", 2)],
        RepairCost = [new WorkshopMaterial("steel", "Steel", 4)],
    };

    [Theory]
    [InlineData(WorkshopItemStatus.Available, "")]
    [InlineData(WorkshopItemStatus.LackingMaterials, "Lacking materials")]
    [InlineData(WorkshopItemStatus.PerkRequired, "Perk required")]
    [InlineData(WorkshopItemStatus.BudgetFull, "Budget full")]
    public void Every_item_status_has_its_word_and_available_has_none(WorkshopItemStatus status, string expected)
    {
        Assert.Equal(expected, WorkshopBuildController.StatusWord(status));
    }

    [Theory]
    [InlineData(PlacementStatus.Valid, "")]
    [InlineData(PlacementStatus.OutsideArea, "This spot is outside your build area.")]
    [InlineData(PlacementStatus.Blocked, "Something blocks this spot.")]
    [InlineData(PlacementStatus.Unsupported, "This needs something to rest on.")]
    [InlineData(PlacementStatus.NeedsTerrain, "This only fits on open ground.")]
    [InlineData(PlacementStatus.NeedsWater, "This only fits in water.")]
    [InlineData(PlacementStatus.WireTooLong, "That run is too long.")]
    [InlineData(PlacementStatus.WireDuplicate, "These two are already linked.")]
    [InlineData(PlacementStatus.BudgetFull, "Build limit reached.")]
    [InlineData((PlacementStatus)99, "")]
    public void Every_placement_status_has_its_sentence(PlacementStatus status, string expected)
    {
        Assert.Equal(expected, WorkshopBuildController.PlacementText(status));
    }

    [Fact]
    public void A_row_shows_the_buildable_count_free_new_and_status_tags_in_that_order()
    {
        var catalog = new FakeCatalog
        {
            Roots =
            [
                WorkshopNode.Leaf(new WorkshopItem("a", "Chair")),
                WorkshopNode.Leaf(new WorkshopItem("b", "Table")),
                WorkshopNode.Leaf(new WorkshopItem("c", "Lamp") { IsNew = true }),
                WorkshopNode.Leaf(new WorkshopItem("d", "Bed") { IsNew = true }),
            ],
        };
        catalog.Buildable["b"] = 3;
        catalog.Buildable["c"] = 12;
        catalog.Status["a"] = WorkshopItemStatus.LackingMaterials;
        catalog.Status["d"] = WorkshopItemStatus.PerkRequired;

        var (ctrl, _, _) = Make(catalog);

        Assert.Equal(
            new[] { "Chair - Lacking materials", "Table x 3", "Lamp x 12 NEW", "Bed NEW - Perk required" },
            WorkshopTestHelpers.RowTexts(ctrl.List));

        var paidQueries = catalog.BuildableQueries;
        catalog.FreeBuild = true;
        Assert.Equal(new[] { "Chair free - Lacking materials", "Table free", "Lamp free NEW", "Bed free NEW - Perk required" },
            WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal(paidQueries, catalog.BuildableQueries);
    }

    [Fact]
    public void A_category_counts_only_its_valid_entries_and_invalid_nodes_are_not_listed()
    {
        var catalog = new FakeCatalog
        {
            Roots =
            [
                WorkshopNode.Category(
                    "cat", "Cat", WorkshopNode.Leaf(new WorkshopItem("a", "Chair")), new WorkshopNode(" ", "NoId"), new WorkshopNode("x", "  ")),
                new WorkshopNode("", "Blank"),
            ],
        };

        var (ctrl, _, _) = Make(catalog);

        Assert.Equal(new[] { "Cat (1)" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal(new[] { ("Cat", LineTone.Heading), ("1 entries", LineTone.Muted) }, Lines(ctrl));
    }

    [Fact]
    public void An_item_card_lists_needs_power_worker_outputs_perks_and_stored_in_order()
    {
        var item = new WorkshopItem("gen", "Gen")
        {
            Description = "Makes power.",
            Materials = [new WorkshopMaterial("steel", "Steel", 3)],
            PowerRequired = 2,
            RequiresWorker = true,
            Produces = new WorkshopOutput(Food: 0, Water: 4, Power: 5, Safety: -2, Happiness: 1),
            Perks = [new WorkshopPerk("Science", 2, true), new WorkshopPerk("Armorer", 1, false)],
        };
        var (ctrl, catalog, _) = Single(item);
        catalog.Stock["steel"] = 3;
        catalog.Stored["gen"] = 3;
        ctrl.Refresh();

        Assert.Equal(
            new[]
            {
                ("Gen", LineTone.Heading),
                ("Makes power.", LineTone.Normal),
                ("Needs", LineTone.Heading),
                ("Steel 3/3", LineTone.Normal),
                (WorkshopBuildController.PoolText, LineTone.Muted),
                ("Power: 2", LineTone.Normal),
                ("Needs a worker", LineTone.Normal),
                ("Produces", LineTone.Heading),
                ("Water 4", LineTone.Normal),
                ("Power 5", LineTone.Normal),
                ("Reduces defense", LineTone.Normal),
                ("Happiness 1", LineTone.Normal),
                ("Perks", LineTone.Heading),
                ("Science, rank 2 - met", LineTone.Good),
                ("Armorer, rank 1 - locked", LineTone.Bad),
                ("Stored: 3", LineTone.Normal),
            },
            Lines(ctrl));
    }

    [Fact]
    public void A_perk_with_no_known_rank_lists_without_rank_text()
    {
        var (ctrl, _, _) = Single(new WorkshopItem("p", "P") { Perks = [new WorkshopPerk("Armorer", 0, false)] });

        Assert.Contains(("Armorer - locked", LineTone.Bad), Lines(ctrl));
    }

    [Fact]
    public void Positive_safety_reads_as_defense_and_an_item_with_no_outputs_has_no_produces_heading()
    {
        var (defense, _, _) = Single(new WorkshopItem("t", "Turret") { Produces = new WorkshopOutput(Safety: 3) });
        var (plain, _, _) = Single(new WorkshopItem("p", "Plank"));

        Assert.Equal(new[] { ("Turret", LineTone.Heading), ("Produces", LineTone.Heading), ("Defense 3", LineTone.Normal) }, Lines(defense));
        Assert.Equal(new[] { ("Plank", LineTone.Heading) }, Lines(plain));
    }

    [Fact]
    public void An_item_needing_only_power_has_a_needs_heading_but_no_pool_note()
    {
        var (ctrl, _, _) = Single(new WorkshopItem("l", "Lamp") { PowerRequired = 1 });

        Assert.Equal(new[] { ("Lamp", LineTone.Heading), ("Needs", LineTone.Heading), ("Power: 1", LineTone.Normal) }, Lines(ctrl));
    }

    [Fact]
    public void An_item_that_cannot_be_built_leads_with_its_status_line()
    {
        var (ctrl, catalog, _) = Single(new WorkshopItem("l", "Lamp") { Description = "Bright." });
        catalog.Status["l"] = WorkshopItemStatus.BudgetFull;

        Assert.Equal(new[] { ("Lamp", LineTone.Heading), ("Status: Budget full", LineTone.Bad), ("Bright.", LineTone.Normal) }, Lines(ctrl));
    }

    [Theory]
    [InlineData(WorkshopItemStatus.PerkRequired, "You need a perk to build that.")]
    [InlineData(WorkshopItemStatus.BudgetFull, "Build limit reached.")]
    [InlineData(WorkshopItemStatus.LackingMaterials, "You don't have the materials for that.")]
    public void Choosing_an_item_that_cannot_be_built_says_why(WorkshopItemStatus status, string sentence)
    {
        var (ctrl, catalog, _) = Single(new WorkshopItem("l", "Lamp"));
        catalog.Status["l"] = status;
        var intents = WorkshopTestHelpers.Capture(ctrl);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(sentence, ctrl.Message);
        Assert.Empty(intents);
    }

    [Fact]
    public void An_object_card_lists_what_can_be_done_and_what_is_blocked_right_now()
    {
        var target = new WorkshopTarget("o1", "Crate")
        {
            Selectable = true,
            Storable = true,
            Scrappable = true,
            ScrapBlocked = true,
            Repairable = true,
            RepairBlocked = true,
            PowerConnectable = true,
        };
        var (ctrl, _, world) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = target;

        Assert.Equal(
            new[]
            {
                ("Crate", LineTone.Heading),
                ("Can be moved", LineTone.Normal),
                ("Can be stored", LineTone.Normal),
                ("Can't be scrapped right now", LineTone.Bad),
                ("Can't be repaired right now", LineTone.Bad),
                ("Can take a wire", LineTone.Normal),
            },
            Lines(ctrl));

        world.Target = target with { ScrapBlocked = false, RepairBlocked = false };

        Assert.Equal(new[] { ("Can be scrapped", LineTone.Normal), ("Can be repaired", LineTone.Normal) }, Lines(ctrl).Skip(3).Take(2));
    }

    [Fact]
    public void A_settler_card_shows_job_and_home_only_when_known()
    {
        var (ctrl, _, world) = Make();
        world.Aim = WorkshopAim.TargetSettler;
        world.Settler = new WorkshopSettlerCard("a", "Ann") { JobText = "Farming", HomeName = "Sanctuary" };
        Assert.Equal(new[] { ("Ann", LineTone.Heading), ("Job: Farming", LineTone.Normal), ("Home: Sanctuary", LineTone.Normal) }, Lines(ctrl));

        world.Settler = new WorkshopSettlerCard("a", "Ann");

        Assert.Equal(new[] { ("Ann", LineTone.Heading) }, Lines(ctrl));
    }

    [Fact]
    public void The_store_scrap_and_repair_panels_ask_with_the_object_name_and_list_parts_and_costs()
    {
        var (ctrl, catalog, world) = Make();
        catalog.Stock["steel"] = 1;
        world.Aim = WorkshopAim.TargetObject;
        world.Target = Crate;

        ctrl.Handle(MenuInputAction.Favourite);
        Assert.Equal(new[] { ("Keep Crate in storage?", LineTone.Heading) }, Lines(ctrl));
        ctrl.Handle(MenuInputAction.Back);

        ctrl.Handle(MenuInputAction.Compare);
        Assert.Equal(
            new[] { ("Break down Crate for parts?", LineTone.Heading), ("You receive", LineTone.Heading), ("Wood x 2", LineTone.Normal) },
            Lines(ctrl));
        ctrl.Handle(MenuInputAction.Back);

        ctrl.Handle(MenuInputAction.Search);
        Assert.Equal(new[] { ("Restore Crate? Cost:", LineTone.Heading), ("Steel 1/4 short", LineTone.Bad) }, Lines(ctrl));
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Confirm"), new MenuHint(MenuInputAction.Back, "Cancel") }, HintsOf(ctrl));
    }

    [Fact]
    public void A_repair_that_cannot_be_afforded_explains_and_a_scrap_with_no_yield_lists_no_parts()
    {
        var (ctrl, catalog, world) = Make();
        catalog.Stock["steel"] = 1;
        world.Aim = WorkshopAim.TargetObject;
        world.Target = Crate with { RepairAffordable = false, Yield = [] };

        ctrl.Handle(MenuInputAction.Search);
        Assert.Equal(
            new[] { ("Restore Crate?", LineTone.Heading), ("You don't have the materials.", LineTone.Bad), ("Steel 1/4 short", LineTone.Bad) },
            Lines(ctrl));
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Back, "Close") }, HintsOf(ctrl));
        ctrl.Handle(MenuInputAction.Back);

        ctrl.Handle(MenuInputAction.Compare);
        Assert.Equal(new[] { ("Break down Crate for parts?", LineTone.Heading) }, Lines(ctrl));
    }

    [Fact]
    public void Exit_is_ignored_while_a_panel_is_open()
    {
        var (ctrl, _, world) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = Crate;
        ctrl.Handle(MenuInputAction.Favourite);

        Assert.True(ctrl.Handle(MenuInputAction.Sort));

        Assert.True(ctrl.IsConfirming);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void An_object_action_that_is_not_possible_says_so_and_sends_nothing()
    {
        var cases = new (MenuInputAction Action, WorkshopTarget Target, string Message)[]
        {
            (MenuInputAction.Accept, new WorkshopTarget("o1", "Crate"), "This can't be moved."),
            (MenuInputAction.Favourite, new WorkshopTarget("o1", "Crate"), "This can't be stored."),
            (MenuInputAction.Compare, new WorkshopTarget("o1", "Crate"), "This can't be scrapped."),
            (MenuInputAction.Compare, new WorkshopTarget("o1", "Crate") { Scrappable = true, ScrapBlocked = true }, "This can't be scrapped right now."),
            (MenuInputAction.Search, new WorkshopTarget("o1", "Crate"), "This doesn't need repairs."),
            (MenuInputAction.Search, new WorkshopTarget("o1", "Crate") { Repairable = true, RepairBlocked = true }, "This can't be repaired right now."),
            (MenuInputAction.TabNext, new WorkshopTarget("o1", "Crate"), "This can't take a wire."),
        };

        foreach (var (action, target, message) in cases)
        {
            var (ctrl, _, world) = Make();
            world.Aim = WorkshopAim.TargetObject;
            world.Target = target;
            var intents = WorkshopTestHelpers.Capture(ctrl);

            Assert.True(ctrl.Handle(action));

            Assert.Equal(message, ctrl.Message);
            Assert.Empty(intents);
            Assert.False(ctrl.IsConfirming);
        }
    }

    [Fact]
    public void Moving_and_wiring_an_object_send_their_intents()
    {
        var (ctrl, _, world) = Make();
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("o1", "Crate") { Selectable = true, PowerConnectable = true };
        var intents = WorkshopTestHelpers.Capture(ctrl);

        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.TabNext);

        Assert.Equal(new WorkshopIntent[] { new MoveRequested("o1"), new WireRequested("o1") }, intents);
    }

    [Fact]
    public void Scrapping_a_held_object_that_cannot_be_scrapped_says_so()
    {
        var (ctrl, _, world) = Make();
        world.Aim = WorkshopAim.Holding;
        world.Target = null;

        Assert.True(ctrl.Handle(MenuInputAction.Compare));

        Assert.Equal("This can't be scrapped right now.", ctrl.Message);
        Assert.False(ctrl.IsConfirming);
    }

    [Fact]
    public void The_hints_for_a_held_wire_a_held_object_a_targeted_object_and_a_targeted_settler()
    {
        var (ctrl, _, world) = Make();
        world.Aim = WorkshopAim.WireHeld;
        var wire = HintsOf(ctrl);
        world.Placement = PlacementStatus.WireTooLong;
        var wireBlocked = HintsOf(ctrl);
        world.Placement = PlacementStatus.Valid;
        world.Aim = WorkshopAim.Holding;
        world.Target = new WorkshopTarget("o1", "Crate") { Scrappable = true };
        var holding = HintsOf(ctrl);
        world.Aim = WorkshopAim.TargetObject;
        world.Target = new WorkshopTarget("o1", "Crate")
        {
            Selectable = true, Storable = true, Scrappable = true, Repairable = true, PowerConnectable = true,
        };
        var target = HintsOf(ctrl);
        world.Aim = WorkshopAim.TargetSettler;
        world.Settler = new WorkshopSettlerCard("a", "Ann");
        var settler = HintsOf(ctrl);
        var exit = new MenuHint(MenuInputAction.Sort, "Exit");

        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Place wire end"), new MenuHint(MenuInputAction.Back, "Cancel"), exit }, wire);
        Assert.Equal("Place wire end (blocked)", wireBlocked[0].Label);
        Assert.Equal(
            new[] { new MenuHint(MenuInputAction.Accept, "Put down"), new MenuHint(MenuInputAction.Back, "Cancel"), new MenuHint(MenuInputAction.Compare, "Scrap"), exit },
            holding);
        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "Move"),
                new MenuHint(MenuInputAction.Back, "Exit"),
                new MenuHint(MenuInputAction.Compare, "Scrap"),
                new MenuHint(MenuInputAction.Favourite, "Store"),
                new MenuHint(MenuInputAction.Search, "Repair"),
                new MenuHint(MenuInputAction.TabNext, "Attach wire"),
                exit,
            },
            target);
        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "Command"),
                new MenuHint(MenuInputAction.Back, "Exit"),
                new MenuHint(MenuInputAction.Compare, "Move"),
                new MenuHint(MenuInputAction.Favourite, "Caravan"),
                exit,
            },
            settler);
    }

    [Fact]
    public void Browsing_hints_name_the_row_kind_and_back_goes_up_inside_a_category()
    {
        var (ctrl, _, _) = Make();
        var root = HintsOf(ctrl);
        ctrl.Handle(MenuInputAction.Right);
        var inside = HintsOf(ctrl);

        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Open"), new MenuHint(MenuInputAction.Back, "Exit") }, root.Take(2));
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Select"), new MenuHint(MenuInputAction.Back, "Up") }, inside.Take(2));
    }

    [Fact]
    public void The_placement_problem_is_shown_for_a_ghost_a_held_object_and_a_held_wire_only()
    {
        var (ctrl, _, world) = Make();
        world.Placement = PlacementStatus.NeedsWater;
        Assert.Equal(new[] { ("Furniture", LineTone.Heading), ("2 entries", LineTone.Muted) }, Lines(ctrl));

        world.Aim = WorkshopAim.Ghost;
        Assert.Equal(("This only fits in water.", LineTone.Bad), Lines(ctrl).Last());

        world.Aim = WorkshopAim.Holding;
        Assert.Equal(("This only fits in water.", LineTone.Bad), Lines(ctrl).Last());

        world.Aim = WorkshopAim.WireHeld;
        Assert.Equal(("This only fits in water.", LineTone.Bad), Lines(ctrl).Last());
    }

    [Fact]
    public void The_strip_flags_alerts_and_the_happiness_trend_and_reports_a_full_build_meter()
    {
        var (ctrl, _, world) = Make();
        world.Settlement = new WorkshopSettlement
        {
            Values = new Dictionary<SettlementStat, int> { [SettlementStat.Happiness] = 5 },
            Alerts = new HashSet<SettlementStat> { SettlementStat.Happiness, SettlementStat.Food },
            HappinessTrend = 1,
            BuildSize = 1.0,
        };

        Assert.Equal(
            new[]
            {
                ("Settlement", LineTone.Heading),
                ("People: --", LineTone.Normal),
                ("Food: -- alert", LineTone.Bad),
                ("Water: --", LineTone.Normal),
                ("Power: --", LineTone.Normal),
                ("Defense: --", LineTone.Normal),
                ("Beds: --", LineTone.Normal),
                ("Happiness: 5 alert rising", LineTone.Bad),
                ("Build size: 100% Full", LineTone.Bad),
            },
            Lines(ctrl).TakeLast(9));

        world.Settlement = world.Settlement with { HappinessTrend = -1, Alerts = new HashSet<SettlementStat>() };

        Assert.Equal(("Happiness: 5 falling", LineTone.Normal), Lines(ctrl).TakeLast(2).First());
    }

    [Theory]
    [InlineData(1.5, "Build size: 100% Full", LineTone.Bad)]
    [InlineData(0.9, "Build size: 90% Nearly full", LineTone.Bad)]
    [InlineData(0.894, "Build size: 89%", LineTone.Normal)]
    [InlineData(0.0, "Build size: 0%", LineTone.Normal)]
    [InlineData(-1.0, "Build size: 0%", LineTone.Normal)]
    public void The_build_meter_clamps_rounds_and_tones_by_how_full_it_is(double size, string text, LineTone tone)
    {
        var (ctrl, _, world) = Make();
        world.Settlement = new WorkshopSettlement { BuildSize = size };

        Assert.Equal((text, tone), Lines(ctrl).Last());
    }

    [Fact]
    public void A_ghost_that_is_short_of_materials_can_be_tracked_and_the_hint_flips_after_tracking()
    {
        var item = new WorkshopItem("l", "Lamp") { Materials = [new WorkshopMaterial("steel", "Steel", 3)] };
        var (ctrl, catalog, world) = Single(item);
        world.Aim = WorkshopAim.Ghost;
        catalog.Stock["steel"] = 1;
        var intents = WorkshopTestHelpers.Capture(ctrl);
        var before = HintsOf(ctrl)[2];

        ctrl.Handle(MenuInputAction.TabPrev);
        var tracking = HintsOf(ctrl)[2];
        var sentence = ctrl.Message;
        ctrl.Handle(MenuInputAction.TabPrev);

        Assert.Equal(new MenuHint(MenuInputAction.TabPrev, "Track materials"), before);
        Assert.Equal(new MenuHint(MenuInputAction.TabPrev, "Stop tracking"), tracking);
        Assert.Equal("Tracking materials.", sentence);
        Assert.Equal("Stopped tracking.", ctrl.Message);
        Assert.Equal(new WorkshopIntent[] { new TrackRequested("l", true), new TrackRequested("l", false) }, intents);
    }

    [Fact]
    public void Nodes_and_intents_compare_by_value()
    {
        var leaf = WorkshopNode.Leaf(new WorkshopItem("a", "Chair"));
        var twin = WorkshopNode.Leaf(new WorkshopItem("a", "Chair"));
        var category = WorkshopNode.Category("c", "Cat", leaf);

        Assert.NotSame(leaf, twin);
        Assert.Equal(leaf, twin);
        Assert.Equal(leaf.GetHashCode(), twin.GetHashCode());
        Assert.NotEqual(leaf, WorkshopNode.Leaf(new WorkshopItem("a", "Table")));
        Assert.False(leaf.IsCategory);
        Assert.Equal(("a", "Chair"), (leaf.Id, leaf.Name));
        Assert.True(category.IsCategory);
        Assert.Equal(new[] { leaf }, category.Children);
        Assert.Equal(new MoveRequested("a"), new MoveRequested("a"));
        Assert.NotEqual(new TrackRequested("a", true), new TrackRequested("a", false));
        Assert.Equal(new GhostCleared(), new GhostCleared());
    }

    [Fact]
    public void The_controller_needs_its_catalog_and_world()
    {
        Assert.Throws<ArgumentNullException>(() => new WorkshopBuildController(null!, new FakeWorld()));
        Assert.Throws<ArgumentNullException>(() => new WorkshopBuildController(FakeCatalog.Sample(), null!));
    }
}

public class WorkshopObjectFactsTests
{
    [Fact]
    public void AWorkObjectOrABedIsATargetCarryingTheFlagsAndTheAllowance()
    {
        Assert.Equal(new CommandTarget("o1", true, true, false), WorkshopObjectFacts.Of("o1", true, false));
        Assert.Equal(new CommandTarget("o2", true, false, true), WorkshopObjectFacts.Of("o2", false, true));
        Assert.Equal(new CommandTarget("o3", false, true, true), WorkshopObjectFacts.Of("o3", true, true, false));
    }

    [Fact]
    public void AnythingElseIsNotATarget()
    {
        Assert.Null(WorkshopObjectFacts.Of("o1", false, false));
    }
}

public class WorkshopSessionTests
{
    const string Bench = "000010:a.esm";
    const string Recipe = "000050:a.esm";
    const string Built = "000040:a.esm";
    const string Steel = "000030:a.esm";
    const string ScrapSteel = "000032:a.esm";
    const string Tin = "000031:a.esm";

    sealed record Rig(WorkshopSession Session, PlayerItems Items, List<string> Spawned, List<string> Placed);

    static FakeRecordReader Data()
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(Steel, "CMPO", "c_Steel", "Steel").Scalars[RecordRows.ComponentScrapItemPath] = ScrapSteel;
        reader.Add(ScrapSteel, "MISC", "ScrapSteel", "Scrap Steel");
        reader.Add(Built, "STAT", "Gen01", "Generator");
        reader.Add(Tin, "MISC", "Tin", "Tin").Parts((Steel, 3));
        reader.AddRecipe(Recipe, Built, Bench, [], (Steel, 5));
        return reader;
    }

    static Rig Make(int tin, bool spawnWorks = true, PlacementStatus placement = PlacementStatus.Valid, bool freeBuild = false)
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Tin, tin);
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench], freeBuild);
        var spawned = new List<string>();
        var placed = new List<string>();
        var session = new WorkshopSession(catalog, pool, _ => placement, id =>
        {
            spawned.Add(id);
            return spawnWorks;
        });
        session.Placed += placed.Add;
        return new Rig(session, items, spawned, placed);
    }

    [Fact]
    public void OnlyAContainerWhoseEditorIdIsAWorkshopWorkbenchIsTheBench()
    {
        var reader = Data();
        reader.Add("000100:a.esm", "CONT", "WorkshopWorkbench");
        reader.Add("000101:a.esm", "CONT", "WorkshopWorkbenchInterior");
        reader.Add("000102:a.esm", "CONT", "MetalChest");
        reader.Add("000103:a.esm", "FURN", "WorkshopWorkbenchFake");

        Assert.True(WorkshopSession.IsWorkshopBench(reader, "000100:a.esm"));
        Assert.True(WorkshopSession.IsWorkshopBench(reader, "000101:a.esm"));
        Assert.False(WorkshopSession.IsWorkshopBench(reader, "000102:a.esm"));
        Assert.False(WorkshopSession.IsWorkshopBench(reader, "000103:a.esm"));
        Assert.False(WorkshopSession.IsWorkshopBench(reader, "0001FF:a.esm"));
    }

    [Fact]
    public void AGhostFollowsTheCursorAndReportsThePlacementCheck()
    {
        var rig = Make(2, placement: PlacementStatus.Blocked);

        rig.Session.Follow(new GhostRequested(Recipe));

        Assert.Equal(WorkshopAim.Ghost, rig.Session.Aim);
        Assert.Equal(PlacementStatus.Blocked, rig.Session.Placement);
        rig.Session.Follow(new GhostCleared());
        Assert.Equal(WorkshopAim.Browsing, rig.Session.Aim);
        Assert.Equal(PlacementStatus.Valid, rig.Session.Placement);
    }

    [Fact]
    public void PlacingSpawnsTheObjectAndSpendsJunkComponentsWithTheSurplusRefunded()
    {
        var rig = Make(2);
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Equal([Recipe], rig.Spawned);
        Assert.Equal([Recipe], rig.Placed);
        Assert.Equal(0, rig.Items.CountOf(Tin));
        Assert.Equal(1, rig.Items.CountOf(ScrapSteel));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void AStoredObjectPlacesWithoutMaterialsAndStaysStoredWhenTheSpawnFails(bool spawnWorks, int left)
    {
        var reader = Data();
        var items = new PlayerItems();
        var pool = new ComponentPool(reader, items);
        var stored = new PlayerItems();
        stored.Add(Built, 1);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench], new WorkshopCatalogOptions(stored: stored));
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => spawnWorks);
        var paid = 0;
        session.Paid += _ => paid++;
        Assert.Equal(1, catalog.StoredCount(Recipe));
        Assert.Equal(1, catalog.BuildableCount(Recipe));
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf(Recipe));

        session.Follow(new GhostRequested(Recipe));
        session.Follow(new PlaceRequested());

        Assert.Equal(left, stored.CountOf(Built));
        Assert.Equal(spawnWorks ? 1 : 0, session.PlacedCount);
        Assert.Equal(0, paid);
    }

    [Fact]
    public void AThrowingSpawnRestoresMaterials()
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Tin, 2);
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => throw new InvalidOperationException());
        session.Follow(new GhostRequested(Recipe));
        Assert.Throws<InvalidOperationException>(() => session.Follow(new PlaceRequested()));
        Assert.Equal(2, items.CountOf(Tin));
        Assert.Equal(0, session.PlacedCount);
    }

    [Fact]
    public void AFailedSpawnSpendsNothing()
    {
        var rig = Make(2, spawnWorks: false);
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Equal([Recipe], rig.Spawned);
        Assert.Empty(rig.Placed);
        Assert.Equal(2, rig.Items.CountOf(Tin));
    }

    [Theory]
    [InlineData(PlacementStatus.Unsupported)]
    [InlineData(PlacementStatus.OutsideArea)]
    public void ARejectedPlacementNeverSpawnsOrSpends(PlacementStatus placement)
    {
        var rig = Make(2, placement: placement);
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Empty(rig.Spawned);
        Assert.Equal(2, rig.Items.CountOf(Tin));
    }

    [Fact]
    public void LackingMaterialsNeverSpawn()
    {
        var rig = Make(1);
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Empty(rig.Spawned);
        Assert.Equal(1, rig.Items.CountOf(Tin));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void OnlyAPlacementThatSpentMaterialsIsReportedAsPaid(bool freeBuild, int expected)
    {
        var rig = Make(2, freeBuild: freeBuild);
        var paid = 0;
        rig.Session.Paid += _ => paid++;
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Equal(expected, paid);
    }

    [Fact]
    public void FreeBuildPlacesWithoutSpendingAnything()
    {
        var rig = Make(0, freeBuild: true);
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Equal([Recipe], rig.Placed);
        Assert.Equal(0, rig.Items.CountOf(ScrapSteel));
    }

    [Fact]
    public void PlaceWithoutAGhostDoesNothing()
    {
        var rig = Make(2);

        rig.Session.Follow(new PlaceRequested());

        Assert.Empty(rig.Spawned);
    }
}

public class WorkshopScrapTests
{
    const string Bench = "000010:a.esm";
    const string Recipe = "000050:a.esm";
    const string Built = "000040:a.esm";
    const string Steel = "000030:a.esm";
    const string ScrapSteel = "000032:a.esm";
    const string Tin = "000031:a.esm";
    const string Wood = "000033:a.esm";
    const string ScrapWood = "000034:a.esm";
    const string Junk = "000035:a.esm";
    const string Settler = "000020:a.esm";

    static FakeRecordReader Data()
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(Steel, "CMPO", "c_Steel", "Steel").Scalars[RecordRows.ComponentScrapItemPath] = ScrapSteel;
        reader.Add(Wood, "CMPO", "c_Wood", "Wood");
        reader.Add(ScrapSteel, "MISC", "ScrapSteel", "Scrap Steel");
        reader.Add(Built, "STAT", "Gen01", "Generator");
        reader.Add(Junk, "MISC", "Junk", "Junk").Parts((Steel, 2));
        reader.AddRecipe(Recipe, Built, Bench, [], (Steel, 5), (Wood, 1));
        return reader;
    }

    static WorkshopTarget Aimable(string id, IReadOnlyList<WorkshopMaterial> yield, bool blocked = false) =>
        new(id, "Generator") { Scrappable = true, ScrapBlocked = blocked, Yield = yield };

    sealed record Rig(WorkshopSession Session, PlayerItems Items, List<string> Removed, List<string> Scrapped, List<string> Undone);

    static Rig Make(WorkshopTarget? target, bool removeWorks = true, int steel = 0, bool lyingStock = false, bool placeWorks = true, FakeRecordReader? source = null)
    {
        var reader = source ?? Data();
        var items = new PlayerItems();
        if (steel > 0) items.Add(Steel, steel);
        var pool = new ComponentPool(reader, items);
        IItemStock stock = lyingStock ? new FakeStock { Counts = { [Steel] = 99, [Wood] = 99 } } : pool;
        var catalog = new RecordWorkshopCatalog(reader, stock, [Bench]);
        var removed = new List<string>();
        var undone = new List<string>();
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => placeWorks, new WorkshopSessionHooks { Aimed = () => target, Scrap = id => { removed.Add(id); return removeWorks; }, Undo = undone.Add });
        var scrapped = new List<string>();
        session.Scrapped += scrapped.Add;
        return new Rig(session, items, removed, scrapped, undone);
    }

    [Fact]
    public void ScrappingTheAimedObjectRemovesItAndPaysItsPartsAsScrapItems()
    {
        var rig = Make(Aimable("Built:000001", [new WorkshopMaterial(Steel, "Steel", 5), new WorkshopMaterial(Wood, "Wood", 1)]));

        Assert.Equal(WorkshopAim.TargetObject, rig.Session.Aim);
        rig.Session.Follow(new ScrapRequested("Built:000001"));

        Assert.Equal(["Built:000001"], rig.Removed);
        Assert.Equal(["Built:000001"], rig.Scrapped);
        Assert.Equal(5, rig.Items.CountOf(ScrapSteel));
        Assert.Equal(0, rig.Items.CountOf(ScrapWood));
    }

    [Fact]
    public void FullRewardStackKeepsTheAimedObjectInTheWorld()
    {
        var rig = Make(Aimable("Built:000001", [new WorkshopMaterial(Steel, "Steel", 5)]));
        rig.Items.Add(ScrapSteel, int.MaxValue - 4);

        rig.Session.Follow(new ScrapRequested("Built:000001"));

        Assert.Empty(rig.Removed);
        Assert.Empty(rig.Scrapped);
        Assert.Equal(int.MaxValue - 4, rig.Items.CountOf(ScrapSteel));
    }

    [Fact]
    public void AFailedRemovalPaysNothing()
    {
        var rig = Make(Aimable("Built:000001", [new WorkshopMaterial(Steel, "Steel", 5)]), removeWorks: false);

        rig.Session.Follow(new ScrapRequested("Built:000001"));

        Assert.Equal(["Built:000001"], rig.Removed);
        Assert.Empty(rig.Scrapped);
        Assert.Equal(0, rig.Items.CountOf(ScrapSteel));
    }

    [Fact]
    public void ScrappingTheHeldObjectStopsHoldingIt()
    {
        var reader = Data();
        var pool = new ComponentPool(reader, new PlayerItems());
        var target = Aimable("Built:000001", []) with { Selectable = true };
        var session = new WorkshopSession(new RecordWorkshopCatalog(reader, pool, [Bench]), pool, _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks { Aimed = () => target, Move = _ => true, Scrap = _ => true });

        session.Follow(new MoveRequested("Built:000001"));
        Assert.Equal(WorkshopAim.Holding, session.Aim);
        session.Follow(new ScrapRequested("Built:000001"));

        Assert.NotEqual(WorkshopAim.Holding, session.Aim);
    }

    [Fact]
    public void ScrapOnlyActsOnTheObjectCurrentlyAimedAt()
    {
        var rig = Make(Aimable("Built:000001", [new WorkshopMaterial(Steel, "Steel", 5)]));

        rig.Session.Follow(new ScrapRequested("Built:000099"));

        Assert.Empty(rig.Removed);
    }

    [Fact]
    public void ABlockedOrNotScrappableTargetIsNeverRemoved()
    {
        var blocked = Make(Aimable("Built:000001", [new WorkshopMaterial(Steel, "Steel", 5)], blocked: true));
        var plain = Make(new WorkshopTarget("Built:000001", "Generator"));

        blocked.Session.Follow(new ScrapRequested("Built:000001"));
        plain.Session.Follow(new ScrapRequested("Built:000001"));

        Assert.Empty(blocked.Removed);
        Assert.Empty(plain.Removed);
    }

    [Fact]
    public void WithNothingAimedTheSessionBrowses()
    {
        var rig = Make(null);

        Assert.Equal(WorkshopAim.Browsing, rig.Session.Aim);
        rig.Session.Follow(new GhostRequested(Recipe));
        Assert.Equal(WorkshopAim.Ghost, rig.Session.Aim);
    }

    [Fact]
    public void WhenTheMaterialsCannotBeSpentNoObjectIsPlaced()
    {
        var rig = Make(null, lyingStock: true);
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Empty(rig.Undone);
        Assert.Equal(0, rig.Session.PlacedCount);
        Assert.Equal(0, rig.Items.CountOf(Steel));
    }

    [Fact]
    public void ASuccessfulPlacementIsNotUndone()
    {
        var rig = Make(null, steel: 5);
        rig.Items.Add(Wood, 1);
        rig.Session.Follow(new GhostRequested(Recipe));

        rig.Session.Follow(new PlaceRequested());

        Assert.Empty(rig.Undone);
        Assert.Equal(0, rig.Items.CountOf(Steel));
    }

    [Fact]
    public void AThrowingPlacedHandlerRollsBackPlacementAndMaterials()
    {
        var rig = Make(null, steel: 5);
        rig.Items.Add(Wood, 1);
        rig.Session.Placed += _ => throw new InvalidOperationException("listener boom");
        rig.Session.Follow(new GhostRequested(Recipe));

        Assert.Throws<InvalidOperationException>(() => rig.Session.Follow(new PlaceRequested()));

        Assert.Equal([Recipe], rig.Undone);
        Assert.Equal(0, rig.Session.PlacedCount);
        Assert.Equal(5, rig.Items.CountOf(Steel));
        Assert.Equal(1, rig.Items.CountOf(Wood));
    }

    [Fact]
    public void AThrowingUndoDoesNotMaskTheOriginalPlacementException()
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Steel, 5);
        items.Add(Wood, 1);
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true,
            new WorkshopSessionHooks { Undo = _ => throw new InvalidOperationException("undo boom") });
        session.Placed += _ => throw new ArgumentException("original boom");
        session.Follow(new GhostRequested(Recipe));

        var ex = Assert.Throws<ArgumentException>(() => session.Follow(new PlaceRequested()));

        Assert.Equal("original boom", ex.Message);
        Assert.Equal(0, session.PlacedCount);
        Assert.Equal(5, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Wood));
    }

    [Fact]
    public void ARecipeObjectYieldsItsRecipeComponentsAndJunkYieldsItsMiscComponents()
    {
        var rules = new WorkshopScrapRules(Data(), [Bench]);

        var built = rules.TargetFor("000900:a.esm", Built)!;
        var junk = rules.TargetFor("000901:a.esm", Junk)!;

        Assert.True(built.Scrappable);
        Assert.Equal("Generator", built.Name);
        Assert.Equal([(Steel, 5), (Wood, 1)], built.Yield.Select(part => (part.Id, part.Needed)).ToArray());
        Assert.Equal([(Steel, 2)], junk.Yield.Select(part => (part.Id, part.Needed)).ToArray());
    }

    [Fact]
    public void ARecipeYieldIsScaledByEachComponentsScrapGlobalAndJunkIsNot()
    {
        var reader = Data();
        const string Half = "000090:a.esm";
        reader.Add(Half, "GLOB", "ScrapScalarHalf").Scalars["GLOB\\Value"] = "0.5";
        reader.Records[Steel].Scalars["CMPO\\ModScrapScalar"] = Half;
        reader.Records[Wood].Scalars["CMPO\\ModScrapScalar"] = Half;
        var rules = new WorkshopScrapRules(reader, [Bench]);

        var built = rules.TargetFor("000900:a.esm", Built)!;
        var junk = rules.TargetFor("000901:a.esm", Junk)!;

        Assert.True(built.Scrappable);
        Assert.Equal([(Steel, 2)], built.Yield.Select(part => (part.Id, part.Needed)).ToArray());
        Assert.Equal([(Steel, 2)], junk.Yield.Select(part => (part.Id, part.Needed)).ToArray());
    }

    [Fact]
    public void ScrappingAContainerMovesEverythingInItToTheWorkbench()
    {
        var container = new PlayerItems();
        var workbench = new PlayerItems();
        container.Add(Junk, 3);
        workbench.Add(Junk, 1);

        Assert.True(WorkshopScrapRules.MoveContents(container, workbench));

        Assert.Equal(4, workbench.CountOf(Junk));
        Assert.Empty(container.Entries);
    }

    [Fact]
    public void ADroppedStackScrapsForEveryItemInItAndCannotBeStored()
    {
        var token = DroppedItemStates.TokenPrefix + "STACKTEST";
        DroppedItemStates.Current.Place(new DroppedRef(token, "000102:a.esm", Junk, "MiscItem", 3, ItemState.Plain, 0, 0, 0, 0));

        var stack = new WorkshopScrapRules(Data(), [Bench]).TargetFor(token, Junk)!;
        DroppedItemStates.Current.Take(token);

        Assert.Equal([(Steel, 6)], stack.Yield.Select(part => (part.Id, part.Needed)).ToArray());
        Assert.False(stack.Storable);
    }

    [Fact]
    public void AStackTooBigToPayInFullCannotBeScrapped()
    {
        var token = DroppedItemStates.TokenPrefix + "HUGETEST";
        DroppedItemStates.Current.Place(new DroppedRef(token, "000103:a.esm", Junk, "MiscItem", int.MaxValue, ItemState.Plain, 0, 0, 0, 0));

        var stack = new WorkshopScrapRules(Data(), [Bench]).TargetFor(token, Junk)!;
        DroppedItemStates.Current.Take(token);

        Assert.False(stack.Scrappable);
        Assert.Empty(stack.Yield);
    }

    [Fact]
    public void ARecipeAtAChemOrWeaponBenchDoesNotMakeItsObjectScrappable()
    {
        var reader = Data();
        const string Weapon = "000070:a.esm";
        const string Pistol = "000071:a.esm";
        const string PistolRecipe = "000072:a.esm";
        reader.Add(Weapon, "KYWD", "WorkbenchWeapon");
        reader.Add(Pistol, "WEAP", "Pistol", "Pistol");
        reader.AddRecipe(PistolRecipe, Pistol, Weapon, [], (Steel, 3));

        Assert.Null(new WorkshopScrapRules(reader, [Bench]).TargetFor("000901:a.esm", Pistol));
        Assert.NotNull(new WorkshopScrapRules(reader, [Bench, Weapon]).TargetFor("000901:a.esm", Pistol));
    }

    [Fact]
    public void AnObjectWithNoRecipeAndNoJunkComponentsIsNotScrappable()
    {
        var reader = Data();
        reader.Add("000060:a.esm", "STAT", "Wall", "Wall");

        Assert.Null(new WorkshopScrapRules(reader, [Bench]).TargetFor("000901:a.esm", "000060:a.esm"));
        Assert.Null(new WorkshopScrapRules(reader, [Bench]).TargetFor("000901:a.esm", "0000FF:a.esm"));
    }

    [Fact]
    public void AnUnregisteredPowerObjectIsNeitherWireableNorScrappable()
    {
        var reader = Data();
        PowerFixtures.Generator(reader, Built, "20");
        var rules = new WorkshopScrapRules(reader, [Bench]);

        var target = rules.TargetFor("object:unregistered", Built);

        Assert.NotNull(target);
        Assert.True(target!.Scrappable);
        Assert.False(target.PowerConnectable);
        Assert.False(target.Powered);
    }

    [Fact]
    public void AnUnregisteredPowerObjectWithNoRecipeIsNotScrappable()
    {
        var reader = Data();
        reader.Add("000080:a.esm", "STAT", "PoweredWall", "Powered Wall");
        PowerFixtures.Consumer(reader, "000080:a.esm", "3");
        var rules = new WorkshopScrapRules(reader, [Bench]);

        Assert.Null(rules.TargetFor("object:unregistered", "000080:a.esm"));
    }

    [Fact]
    public void CreditPaysTheScrapItemOfEachComponentAndSkipsComponentsWithNone()
    {
        var reader = Data();
        var items = new PlayerItems();
        var pool = new ComponentPool(reader, items);

        pool.Credit([new WorkshopMaterial(Steel, "Steel", 3), new WorkshopMaterial(Wood, "Wood", 4)]);

        Assert.Equal(3, items.CountOf(ScrapSteel));
        Assert.Single(items.Stacks);
    }

    [Fact]
    public void BuiltObjectsRoundTripThroughASaveSectionWithTheirWorkshop()
    {
        var saved = new BuiltObjectLedger();
        var first = saved.Add("000100:a.esm", Recipe, Built, 1.5, 2, -3, 0.25);
        var second = saved.Add("000100:a.esm", Recipe, Built, 4, 5, 6, 0);
        saved.Claim(first.Token, "000200:a.esm");

        var loaded = new BuiltObjectLedger();
        loaded.Apply(saved.Sections());

        Assert.Equal([first with { Workshop = "000200:a.esm" }, second], loaded.All);
        Assert.DoesNotContain(loaded.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0).Token, new[] { first.Token, second.Token });
    }

    [Fact]
    public void ARemovedBuiltObjectIsGoneFromItsCellAndTheSave()
    {
        var ledger = new BuiltObjectLedger();
        var built = ledger.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0);
        ledger.Add("000200:a.esm", Recipe, Built, 0, 0, 0, 0);

        Assert.True(ledger.Remove(built.Token));
        Assert.False(ledger.Remove(built.Token));

        Assert.Empty(ledger.InCell("000100:a.esm"));
        Assert.Single(ledger.InCell("000200:A.ESM"));
    }

    [Fact]
    public void LoadingASaveWithoutTheSectionClearsBuiltObjects()
    {
        var ledger = new BuiltObjectLedger();
        ledger.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0);

        ledger.Apply(new Dictionary<string, byte[]>());

        Assert.True(ledger.IsEmpty);
        Assert.Empty(ledger.Sections());
    }

    [Fact]
    public void ReconcileFreesLiveObjectsTheSaveLacksAndSpawnsSavedOnesThatAreNotLive()
    {
        var ledger = new BuiltObjectLedger();
        var a = ledger.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0);
        var b = ledger.Add("000100:a.esm", Recipe, Built, 1, 0, 0, 0);
        var other = ledger.Add("000200:a.esm", Recipe, Built, 0, 0, 0, 0);
        ledger.Remove(b.Token);

        var plan = ledger.Reconcile("000100:A.ESM", [a.Token, b.Token], _ => false);

        Assert.Equal([b.Token], plan.Free);
        Assert.Empty(plan.Spawn);
        Assert.Equal([a], ledger.Reconcile("000100:a.esm", [], _ => false).Spawn);
        Assert.Equal([other], ledger.Reconcile("000200:a.esm", [], _ => false).Spawn);
    }

    [Fact]
    public void ReconcileNeitherKeepsNorSpawnsATakenToken()
    {
        var ledger = new BuiltObjectLedger();
        var a = ledger.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0);

        Assert.Equal([a.Token], ledger.Reconcile("000100:a.esm", [a.Token], token => token == a.Token).Free);
        Assert.Empty(ledger.Reconcile("000100:a.esm", [], token => token == a.Token).Spawn);
    }

    [Fact]
    public void ReconcileWithAnEmptyLedgerFreesEveryLiveObject()
    {
        var plan = new BuiltObjectLedger().Reconcile("000100:a.esm", ["Built:000001", "Built:000002"], _ => false);

        Assert.Equal(["Built:000001", "Built:000002"], plan.Free);
        Assert.Empty(plan.Spawn);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[{\"token\":\"Dynamic:1\",\"cell\":\"c\",\"recipe\":\"r\",\"base\":\"b\",\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Built:000001\",\"cell\":\"c\",\"recipe\":\"r\",\"base\":\"b\",\"x\":0,\"y\":0,\"z\":0}]")]
    [InlineData("[{\"token\":\"Built:000001\",\"cell\":\"\",\"recipe\":\"r\",\"base\":\"b\",\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("not json")]
    public void AMalformedSectionThrowsAndKeepsTheCurrentBuiltObjects(string payload)
    {
        var ledger = new BuiltObjectLedger();
        ledger.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0);

        Assert.Throws<System.FormatException>(() => ledger.Apply(new Dictionary<string, byte[]> { [BuiltObjectLedger.SectionName] = Encoding.UTF8.GetBytes(payload) }));
        Assert.Single(ledger.All);
    }

    [Fact]
    public void FailedScrapLinkReadKeepsTheWorldObjectUntilRewardsCanBeResolved()
    {
        var reader = Data();
        var rig = Make(Aimable("built", [new WorkshopMaterial(Steel, "Steel", 2)]), source: reader);
        reader.Failing.Add(Steel + "|" + RecordRows.ComponentScrapItemPath);
        rig.Session.Follow(new ScrapRequested("built"));
        Assert.Empty(rig.Removed);
        Assert.Empty(rig.Items.Entries);

        reader.Failing.Clear();
        rig.Session.Follow(new ScrapRequested("built"));
        Assert.Equal(["built"], rig.Removed);
        Assert.Equal(2, rig.Items.CountOf(ScrapSteel));
    }

    [Fact]
    public void AContainerHoldsItemsByItsLedgerCopyOtherwiseByItsSeedAndAnUnreadableSeedFailsClosed()
    {
        var full = new PlayerItems();
        full.Add(Steel, 1);
        var empty = new PlayerItems();
        List<InventoryStack> none = [];
        List<InventoryStack> some = [new InventoryStack(Steel, 2)];

        Assert.True(WorkshopScrapRules.HoldsItems(full, false, () => none));
        Assert.False(WorkshopScrapRules.HoldsItems(empty, false, () => some));
        Assert.True(WorkshopScrapRules.HoldsItems(null, false, () => some));
        Assert.False(WorkshopScrapRules.HoldsItems(null, false, () => none));
        Assert.True(WorkshopScrapRules.HoldsItems(null, false, () => null));
        Assert.False(WorkshopScrapRules.HoldsItems(null, true, () => some));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedOrThrowingRemovalObservesCreditThenRestoresTheWholeInventory(bool throws)
    {
        var reader = Data();
        var held = new PlayerItems();
        held.Add(ScrapSteel, 3);
        var stash = new PlayerItems();
        stash.Add(Wood, 1);
        var pool = new ComponentPool(reader, held, [stash]);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var target = Aimable("built", [new WorkshopMaterial(Steel, "Steel", 2)]);
        var creditedAtRemoval = 0;
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => false, new WorkshopSessionHooks { Aimed = () => target, Scrap = _ => { creditedAtRemoval = held.CountOf(ScrapSteel); stash.Remove(Wood, 1); if (throws) throw new System.InvalidOperationException("removal failed"); return false; } });
        var scrapped = false;
        session.Scrapped += _ => scrapped = true;

        if (throws) Assert.Throws<System.InvalidOperationException>(() => session.Follow(new ScrapRequested("built")));
        else session.Follow(new ScrapRequested("built"));

        Assert.Equal(5, creditedAtRemoval);
        Assert.Equal(3, held.CountOf(ScrapSteel));
        Assert.Equal(1, stash.CountOf(Wood));
        Assert.False(scrapped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AThrowingRemovalLeavesEveryScrapLedgerUntouched(bool built)
    {
        var builtObjects = new BuiltObjectLedger();
        var containers = new ContainerLedger();
        var settlers = new SettlerAssignments();
        var id = built ? builtObjects.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0).Token : Junk;
        settlers.Assign(Settler, id, false);

        Assert.Throws<System.InvalidOperationException>(() =>
            WorkshopScrapRelease.Release(id, built, () => throw new System.InvalidOperationException("removal failed"), builtObjects, containers, settlers));

        if (built) Assert.True(builtObjects.Contains(id));
        else Assert.False(containers.IsTaken(id));
        Assert.Equal(Settler, settlers.OwnerOf(id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompletedRemovalReleasesTheObjectFromEveryScrapLedger(bool built)
    {
        var builtObjects = new BuiltObjectLedger();
        var containers = new ContainerLedger();
        var settlers = new SettlerAssignments();
        var id = built ? builtObjects.Add("000100:a.esm", Recipe, Built, 0, 0, 0, 0).Token : Junk;
        settlers.Assign(Settler, id, false);
        var removed = false;

        WorkshopScrapRelease.Release(id, built, () => removed = true, builtObjects, containers, settlers);

        Assert.True(removed);
        if (built) Assert.False(builtObjects.Contains(id));
        else Assert.True(containers.IsTaken(id));
        Assert.Null(settlers.OwnerOf(id));
    }

    [Fact]
    public void AScrappedDroppedItemDoesNotComeBack()
    {
        var token = DroppedItemStates.TokenPrefix + "SCRAPTEST";
        DroppedItemStates.Current.Place(new DroppedRef(token, "000101:a.esm", Junk, "MiscItem", 1, ItemState.Plain, 0, 0, 0, 0));

        var ledger = new ContainerLedger();
        WorkshopScrapRelease.Release(token, false, () => { }, new BuiltObjectLedger(), ledger, new SettlerAssignments());

        Assert.True(ledger.IsTaken(token));
        Assert.Contains(DroppedItemStates.Current.Placed, drop => drop.Token == token);
        DroppedItemStates.Current.Take(token);
    }
}

public class SettlementPanelEdgeTests
{
    static (SettlementPanelController Panel, FakeSettlements Provider) Make(string? start = null)
    {
        var provider = new FakeSettlements();
        return (new SettlementPanelController(provider, false, start), provider);
    }

    static void Press(SettlementPanelController panel, params MenuInputAction[] actions)
    {
        foreach (var action in actions) panel.Handle(action);
    }

    static (string, LineTone)[] Lines(SettlementPanelController panel) => panel.DetailLines.Select(line => (line.Text, line.Tone)).ToArray();

    static readonly MenuInputAction[] ToSettlers = [MenuInputAction.Accept, MenuInputAction.TabNext];

    static readonly MenuInputAction[] ToRoutes = [MenuInputAction.Accept, MenuInputAction.TabNext, MenuInputAction.TabNext];

    [Theory]
    [InlineData(SettlerJob.Unassigned, "Unassigned")]
    [InlineData(SettlerJob.Food, "Farming")]
    [InlineData(SettlerJob.Defense, "Guarding")]
    [InlineData(SettlerJob.Provisioner, "Provisioner")]
    [InlineData(SettlerJob.Scavenger, "Scavenging")]
    [InlineData(SettlerJob.Vendor, "Vending")]
    [InlineData(SettlerJob.Other, "Working")]
    [InlineData((SettlerJob)99, "Unassigned")]
    public void Every_job_has_its_word(SettlerJob job, string expected)
    {
        Assert.Equal(expected, SettlementPanelController.JobWord(job));
    }

    [Theory]
    [InlineData(2.346, "Food: 2.35")]
    [InlineData(2.0, "Food: 2")]
    [InlineData(0.0, "Food: 0")]
    [InlineData(-1.5, "Food: -1.5")]
    [InlineData(1234.5, "Food: 1234.5")]
    public void A_metric_shows_up_to_two_decimals(double value, string expected)
    {
        Assert.Equal(expected, SettlementPanelController.MetricText(new SettlementMetric("Food", value, 0)));
    }

    [Fact]
    public void A_settlement_card_lists_its_metrics_toned_by_rating_and_flags_an_attack()
    {
        var (panel, _) = Make();
        Assert.Equal(new[] { ("Sanctuary", LineTone.Heading), ("Food: 12.5", LineTone.Good), ("Water: --", LineTone.Normal) }, Lines(panel));

        panel.Handle(MenuInputAction.Down);

        Assert.Equal(new[] { ("Hill", LineTone.Heading), ("Under attack", LineTone.Bad), ("Food: 3", LineTone.Bad) }, Lines(panel));
    }

    [Fact]
    public void The_overview_pane_describes_the_selected_metric_and_an_attack()
    {
        var (panel, _) = Make();
        panel.Handle(MenuInputAction.Accept);
        Assert.Equal(new[] { ("Food: 12.5", LineTone.Good) }, Lines(panel));

        panel.Handle(MenuInputAction.Down);
        Assert.Equal(new[] { ("Water: --", LineTone.Normal) }, Lines(panel));

        var (hill, _) = Make("s2");
        Assert.Equal(new[] { ("Under attack", LineTone.Bad), ("Food: 3", LineTone.Bad) }, Lines(hill));
    }

    [Fact]
    public void Accepting_on_the_overview_does_nothing()
    {
        var (panel, _) = Make();
        panel.Handle(MenuInputAction.Accept);

        panel.Handle(MenuInputAction.Accept);

        Assert.Equal(PanelLevel.Pane, panel.Level);
        Assert.Equal(SettlementTab.Overview, panel.Tab);
    }

    [Fact]
    public void The_hints_follow_the_level_the_tab_and_whether_back_leaves_the_panel()
    {
        var (panel, _) = Make();
        var settlements = panel.Hints.ToArray();
        panel.Handle(MenuInputAction.Accept);
        var overview = panel.Hints.ToArray();
        panel.Handle(MenuInputAction.TabNext);
        var settlers = panel.Hints.ToArray();
        panel.Handle(MenuInputAction.Accept);
        var actions = panel.Hints.ToArray();
        var (hill, _) = Make("s2");

        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Open"), new MenuHint(MenuInputAction.Back, "Close") }, settlements);
        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "Select"),
                new MenuHint(MenuInputAction.TabPrev, "Previous tab"),
                new MenuHint(MenuInputAction.TabNext, "Next tab"),
                new MenuHint(MenuInputAction.Back, "Back"),
            },
            overview);
        Assert.Equal(new MenuHint(MenuInputAction.Accept, "Actions"), settlers[0]);
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Do it"), new MenuHint(MenuInputAction.Back, "Back") }, actions);
        Assert.Equal(new MenuHint(MenuInputAction.Back, "Close"), hill.Hints[3]);
    }

    [Fact]
    public void Tabs_are_ignored_outside_the_pane()
    {
        var (panel, _) = Make();
        Assert.False(panel.Handle(MenuInputAction.TabNext));
        Assert.False(panel.Handle(MenuInputAction.Left));

        Press(panel, ToSettlers);
        panel.Handle(MenuInputAction.Accept);

        Assert.Equal(PanelLevel.Actions, panel.Level);
        Assert.False(panel.Handle(MenuInputAction.TabPrev));
        Assert.False(panel.Handle(MenuInputAction.Right));
        Assert.Equal(SettlementTab.Settlers, panel.Tab);
    }

    [Fact]
    public void The_header_names_the_settler_or_the_route_being_acted_on()
    {
        var (panel, _) = Make();
        Assert.Equal(string.Empty, panel.Header);
        Press(panel, ToSettlers);
        panel.Handle(MenuInputAction.Accept);
        Assert.Equal("Sanctuary - Ann", panel.Header);

        var (routes, _) = Make();
        Press(routes, ToRoutes);
        routes.Handle(MenuInputAction.Accept);

        Assert.Equal("Sanctuary - Sanctuary to Hill", routes.Header);
    }

    [Fact]
    public void The_routes_tab_lists_the_routes_ending_at_the_settlement_either_way_round()
    {
        var (panel, provider) = Make();
        provider.RouteList.Add(new RouteInfo("r2", "s2", "s1", "b"));
        provider.RouteList.Add(new RouteInfo("r3", "x", "y", "b"));
        provider.RouteList.Add(new RouteInfo("r4", "s1", "ghost", "b"));

        Press(panel, ToRoutes);

        Assert.Equal(new[] { "Sanctuary to Hill", "Hill to Sanctuary", "Sanctuary to ghost" }, WorkshopTestHelpers.RowTexts(panel.List));
    }

    [Fact]
    public void A_route_card_names_the_runner_when_there_is_one()
    {
        var (panel, provider) = Make();
        Press(panel, ToRoutes);
        Assert.Equal(new[] { ("Sanctuary to Hill", LineTone.Heading), ("Runs: Ann", LineTone.Normal) }, Lines(panel));

        provider.RouteList[0] = provider.RouteList[0] with { SettlerId = "nobody" };
        provider.Raise();

        Assert.Equal(new[] { ("Sanctuary to Hill", LineTone.Heading) }, Lines(panel));
    }

    [Fact]
    public void A_settler_card_shows_home_job_work_object_and_a_route_that_still_exists()
    {
        var (panel, provider) = Make();
        Press(panel, ToSettlers);
        Assert.Equal(
            new[]
            {
                ("Ann", LineTone.Heading),
                ("Home: Sanctuary", LineTone.Normal),
                ("Job: Farming", LineTone.Normal),
                ("Works at: Crop", LineTone.Normal),
            },
            Lines(panel));

        provider.SettlerList[0] = provider.SettlerList[0] with { RouteId = "r1" };
        provider.Raise();
        Assert.Equal(("Route: Sanctuary to Hill", LineTone.Normal), Lines(panel).Last());

        provider.SettlerList[0] = provider.SettlerList[0] with { RouteId = "gone" };
        provider.Raise();
        Assert.Equal(("Works at: Crop", LineTone.Normal), Lines(panel).Last());
    }

    [Fact]
    public void A_settler_on_a_route_can_be_unassigned_even_with_no_job()
    {
        var (panel, provider) = Make();
        provider.SettlerList[1] = provider.SettlerList[1] with { RouteId = "r1" };
        Press(panel, MenuInputAction.Accept, MenuInputAction.TabNext, MenuInputAction.Down, MenuInputAction.Accept);
        Press(panel, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept);

        Assert.True(panel.IsConfirming);
        Assert.Equal(new[] { ("Take Bob off their current task?", LineTone.Heading) }, Lines(panel));
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Confirm"), new MenuHint(MenuInputAction.Back, "Cancel") }, panel.Hints);
    }

    [Fact]
    public void Other_input_while_confirming_is_swallowed()
    {
        var (panel, provider) = Make();
        Press(panel, ToRoutes);
        Press(panel, MenuInputAction.Accept, MenuInputAction.Accept);
        Assert.Equal(new[] { ("Remove the route Sanctuary to Hill?", LineTone.Heading) }, Lines(panel));

        Assert.True(panel.Handle(MenuInputAction.Down));

        Assert.True(panel.IsConfirming);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void A_failed_unassign_with_no_reason_says_it_failed()
    {
        var (panel, provider) = Make();
        provider.Next = new ActionResult(false);
        Press(panel, MenuInputAction.Accept, MenuInputAction.TabNext, MenuInputAction.Accept);
        Press(panel, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Down, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(DestinationPickerController.FailedText, panel.Message);
        Assert.Equal(new[] { "unassign:a" }, provider.Calls);
    }

    [Fact]
    public void A_disabled_action_without_a_reason_says_not_available_in_the_card_and_on_accept()
    {
        var (panel, provider) = Make();
        provider.SettlerList[0] = provider.SettlerList[0] with { CanMove = false };
        Press(panel, ToSettlers);
        panel.Handle(MenuInputAction.Accept);

        Assert.Equal((DestinationPickerController.NotAvailableText, LineTone.Bad), Lines(panel).Last());

        panel.Handle(MenuInputAction.Accept);

        Assert.Equal(DestinationPickerController.NotAvailableText, panel.Message);
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public void A_settlement_that_vanishes_closes_a_panel_opened_on_it_and_returns_a_full_panel_to_the_list()
    {
        var (hill, hillProvider) = Make("s2");
        hillProvider.SettlementList.RemoveAt(1);
        hillProvider.Raise();
        Assert.True(hill.IsFinished);

        var (panel, provider) = Make();
        panel.Handle(MenuInputAction.Accept);
        provider.SettlementList.RemoveAt(0);
        provider.Raise();

        Assert.False(panel.IsFinished);
        Assert.Equal(PanelLevel.Settlements, panel.Level);
        Assert.Equal(new[] { "Hill - Under attack" }, WorkshopTestHelpers.RowTexts(panel.List));
    }

    [Fact]
    public void An_unknown_start_settlement_opens_the_list()
    {
        var (panel, _) = Make("nope");

        Assert.Equal(PanelLevel.Settlements, panel.Level);
    }

    [Fact]
    public void The_panel_needs_its_provider()
    {
        Assert.Throws<System.ArgumentNullException>(() => new SettlementPanelController(null!));
    }
}

public class DestinationPickerEdgeTests
{
    static readonly DestinationEntry[] Entries = [new("h", "Hill"), new("s", "Sanctuary")];

    [Fact]
    public void Every_name_placeholder_in_the_prompt_is_replaced_and_the_header_shows_it_only_while_confirming()
    {
        var picker = DestinationPickerController.TryCreate("Go", "Go to {name}, {name}?", Entries, null, () => true, _ => new ActionResult(true))!;
        Assert.Equal(string.Empty, picker.Header);

        picker.Handle(MenuInputAction.Accept);
        Assert.Equal("Go to Hill, Hill?", picker.Header);
        Assert.Equal("Go to Hill, Hill?", picker.DetailLines[0].Text);

        picker.Handle(MenuInputAction.Back);
        Assert.Equal(string.Empty, picker.Header);
    }

    [Fact]
    public void A_tick_that_arrives_during_a_commit_does_not_close_the_picker()
    {
        var valid = true;
        DestinationPickerController? picker = null;
        picker = DestinationPickerController.TryCreate("Go", "Go to {name}?", Entries, null, () => valid, _ =>
        {
            valid = false;
            picker!.Tick(0.1);
            return new ActionResult(false, "Nope.");
        })!;
        picker.Handle(MenuInputAction.Accept);

        picker.Handle(MenuInputAction.Accept);

        Assert.False(picker.IsFinished);
        Assert.Equal("Nope.", picker.Message);
        picker.Tick(0.1);
        Assert.True(picker.IsFinished);
    }

    [Fact]
    public void A_duplicate_id_or_a_blank_text_or_a_blank_header_yields_no_picker()
    {
        var duplicate = new List<DestinationEntry> { new("h", "Hill"), new("h", "Hill again") };
        var blank = new List<DestinationEntry> { new("h", " ") };

        Assert.Null(DestinationPickerController.TryCreate("Go", "{name}?", duplicate, null, () => true, _ => new ActionResult(true)));
        Assert.Null(DestinationPickerController.TryCreate("Go", "{name}?", blank, null, () => true, _ => new ActionResult(true)));
        Assert.Null(DestinationPickerController.TryCreate(" ", "{name}?", Entries, null, () => true, _ => new ActionResult(true)));
        Assert.Null(DestinationPickerController.TryCreate("Go", "", Entries, null, () => true, _ => new ActionResult(true)));
    }
}

public class RecordWorkshopCatalogEdgeTests
{
    const string Bench = "000010:a.esm";
    const string Building = "000020:a.esm";
    const string Barn = "000021:a.esm";
    const string Zeta = "000022:a.esm";
    const string Armor = "000023:a.esm";
    const string Steel = "000030:a.esm";
    const string Wood = "000031:a.esm";

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(Building, "KYWD", "WorkshopRecipeFilterBuilding");
        reader.Add(Barn, "KYWD", "WorkshopRecipeFilterBuilding02Barn");
        reader.Add(Zeta, "KYWD", "WorkshopRecipeFilterZeta");
        reader.Add(Armor, "KYWD", "WorkshopRecipeFilterArmor");
        reader.Add(Steel, "CMPO", "c_Steel", "Steel");
        reader.Add(Wood, "CMPO", "c_Wood", "Wood");
        return reader;
    }

    static void Add(FakeRecordReader reader, string recipe, string created, string? createdName, string category, params (string Part, uint Count)[] parts)
    {
        reader.Add(created, "STAT", null, createdName);
        reader.AddRecipe(recipe, created, Bench, [category], parts);
    }

    static RecordWorkshopCatalog Catalog(FakeRecordReader reader, FakeStock? stock = null) => new(reader, stock ?? new FakeStock(), [Bench]);

    [Fact]
    public void A_leaf_is_named_by_the_created_name_then_its_editor_id_then_the_recipe_editor_id_then_the_recipe_id()
    {
        var reader = Reader();
        Add(reader, "000050:a.esm", "000040:a.esm", "Named", Zeta);
        Add(reader, "000051:a.esm", "000041:a.esm", null, Zeta);
        reader.Records["000041:a.esm"] = new FakeRecord { Signature = "STAT", EditorId = "Edited" };
        Add(reader, "000052:a.esm", "000042:a.esm", null, Zeta);
        reader.Records.Remove("000042:a.esm");
        Add(reader, "000053:a.esm", "000043:a.esm", null, Zeta);
        reader.Records.Remove("000043:a.esm");
        reader.Records["000053:a.esm"] = new FakeRecord { Signature = "COBJ", Recipe = reader.Records["000053:a.esm"].Recipe };

        var leaves = Catalog(reader).Roots.Single().Children;

        Assert.Equal(new[] { "000053:a.esm", "Edited", "Named", "co_000052:a.esm" }, leaves.Select(leaf => leaf.Name));
    }

    [Fact]
    public void A_material_is_named_by_its_name_then_its_editor_id_then_its_id_and_its_count_is_capped_at_int_max()
    {
        var reader = Reader();
        reader.Add("000032:a.esm", "CMPO", "c_Glue");
        Add(reader, "000050:a.esm", "000040:a.esm", "Thing", Zeta, (Steel, 2), ("000032:a.esm", uint.MaxValue), ("000033:a.esm", 1));

        var materials = Catalog(reader).Roots.Single().Children.Single().Item!.Materials;

        Assert.Equal(new[] { "Steel", "c_Glue", "000033:a.esm" }, materials.Select(material => material.Name));
        Assert.Equal(new[] { 2, int.MaxValue, 1 }, materials.Select(material => material.Needed));
    }

    [Fact]
    public void Categories_come_before_leaves_names_sort_ordinally_and_category_nodes_are_identified_by_their_path()
    {
        var reader = Reader();
        Add(reader, "000050:a.esm", "000040:a.esm", "Zed", Building);
        Add(reader, "000051:a.esm", "000041:a.esm", "Ant", Building);
        Add(reader, "000052:a.esm", "000042:a.esm", "Hay", Barn);
        Add(reader, "000053:a.esm", "000043:a.esm", "Plate", Zeta);
        Add(reader, "000054:a.esm", "000044:a.esm", "Vest", Armor);

        var roots = Catalog(reader).Roots;
        var building = roots.Single(node => node.Name == "Building");

        Assert.Equal(new[] { "Armor", "Building", "Zeta" }, roots.Select(node => node.Name));
        Assert.Equal("/Building", building.Id);
        Assert.Equal(new[] { "Barn", "Ant", "Zed" }, building.Children.Select(child => child.Name));
        Assert.Equal(new[] { true, false, false }, building.Children.Select(child => child.IsCategory));
        Assert.Equal("/Building/Barn", building.Children[0].Id);
        Assert.Equal("000052:a.esm", building.Children[0].Children.Single().Id);
        Assert.Equal("000051:a.esm", building.Children[1].Id);
    }

    [Fact]
    public void Buildable_count_is_the_smallest_whole_multiple_over_the_materials_that_are_needed()
    {
        var reader = Reader();
        Add(reader, "000050:a.esm", "000040:a.esm", "Thing", Zeta, (Steel, 3), (Wood, 2), ("000032:a.esm", 0));
        var stock = new FakeStock();
        stock.Counts[Steel] = 10;
        stock.Counts[Wood] = 5;

        var catalog = Catalog(reader, stock);

        Assert.Equal(2, catalog.BuildableCount("000050:a.esm"));
        stock.Counts[Wood] = 6;
        Assert.Equal(3, catalog.BuildableCount("000050:a.esm"));
        stock.Counts[Steel] = 2;
        Assert.Equal(0, catalog.BuildableCount("000050:a.esm"));
    }

    [Fact]
    public void A_material_exactly_at_the_needed_count_is_not_lacking_and_one_less_is()
    {
        var reader = Reader();
        Add(reader, "000050:a.esm", "000040:a.esm", "Thing", Zeta, (Steel, 3));
        var stock = new FakeStock();
        stock.Counts[Steel] = 3;
        var catalog = Catalog(reader, stock);
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf("000050:a.esm"));

        stock.Counts[Steel] = 2;

        Assert.Equal(WorkshopItemStatus.LackingMaterials, catalog.StatusOf("000050:a.esm"));
    }

    [Fact]
    public void The_workbench_keyword_is_matched_without_regard_to_case_and_an_empty_list_matches_nothing()
    {
        var reader = Reader();
        Add(reader, "000050:a.esm", "000040:a.esm", "Thing", Zeta);

        Assert.Single(new RecordWorkshopCatalog(reader, new FakeStock(), [Bench.ToUpperInvariant()]).Roots);
        Assert.Empty(new RecordWorkshopCatalog(reader, new FakeStock(), []).Roots);
    }

    [Fact]
    public void The_catalog_needs_its_reader_stock_and_keywords()
    {
        Assert.Throws<ArgumentNullException>(() => new RecordWorkshopCatalog(null!, new FakeStock(), [Bench]));
        Assert.Throws<ArgumentNullException>(() => new RecordWorkshopCatalog(Reader(), null!, [Bench]));
        Assert.Throws<ArgumentNullException>(() => new RecordWorkshopCatalog(Reader(), new FakeStock(), null!));
    }

    [Theory]
    [InlineData("   ", "Other")]
    [InlineData("WorkshopRecipeFilter", "Other")]
    [InlineData("WorkshopRecipeFilter0102", "Other")]
    [InlineData("Power02", "Power")]
    [InlineData("WorkshopRecipeFilterHTMLParser", "HTMLParser")]
    public void The_category_path_falls_back_to_other_when_no_name_is_left(string editorId, string expected)
    {
        Assert.Equal(expected, string.Join("|", RecordWorkshopCatalog.CategoryPath(editorId)));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using System.Text;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;



public class WorkshopPerkTests
{
    const string Bench = "000010:a.esm";
    const string Recipe = "000050:a.esm";
    const string Built = "000040:a.esm";
    const string Steel = "000030:a.esm";
    const string Tin = "000031:a.esm";
    const string ScrapSteel = "000032:a.esm";
    const string PerkId = "000F01:a.esm";

    sealed class Facts : IRecipeFacts
    {
        public double? Level { get; set; }
        public bool Perk { get; set; }

        public bool? HasPerk(FormKey perk) => Perk;
        public bool? HasKeyword(FormKey keyword) => null;
        public double? Global(FormKey global) => null;
        public int ItemCount(FormKey item) => 0;
    }

    static RecordCondition Row(string function, FormKey? param1, float value, byte flags = 0) =>
        new(new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, param1, null, null);

    static FakeRecordReader Data(params RecordCondition[] conditions)
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(Steel, "CMPO", "c_Steel", "Steel");
        reader.Add(Built, "STAT", "Gen01", "Generator");
        reader.Add(PerkId, "PERK", "Scrounger01", "Scrounger");
        var record = reader.AddRecipe(Recipe, Built, Bench, [], (Steel, 2));
        record.Recipe = record.Recipe! with { Conditions = conditions };
        return reader;
    }

    [Fact]
    public void ARecipeGatedOnAPerkListsAsPerkRequiredWhileThePerkIsMissing()
    {
        var catalog = new RecordWorkshopCatalog(Data(Row("HasPerk", FakeRecordReader.Key(PerkId), 1f)), new FakeStock { Counts = { [Steel] = 9 } }, [Bench], false, new Facts());

        var leaf = Assert.Single(catalog.Roots.SelectMany(Leaves));
        Assert.Equal(WorkshopItemStatus.PerkRequired, catalog.StatusOf(Recipe));
        var perk = Assert.Single(leaf.Item!.Perks);
        Assert.Equal("Scrounger", perk.Name);
        Assert.Equal(0, perk.Rank);
        Assert.False(perk.Met);
    }

    [Fact]
    public void TheSameRecipeIsAvailableOnceThePerkIsHeld()
    {
        var catalog = new RecordWorkshopCatalog(Data(Row("HasPerk", FakeRecordReader.Key(PerkId), 1f)), new FakeStock { Counts = { [Steel] = 9 } }, [Bench], false, new Facts { Perk = true });

        Assert.Single(catalog.Roots.SelectMany(Leaves));
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf(Recipe));
    }

    [Fact]
    public void ARecipeGatedOnSomethingElseThePlayerLacksIsHidden()
    {
        var catalog = new RecordWorkshopCatalog(Data(Row("GetLevel", null, 5f, 0x60)), new FakeStock(), [Bench], false, new Facts { Level = 2 });

        Assert.Empty(catalog.Roots);
    }

    [Fact]
    public void AStoredCopyStaysListedAndPlaceableWhenItsRecipeConditionsFail()
    {
        var stored = new PlayerItems();
        stored.Add(Built, 1);
        var options = new WorkshopCatalogOptions(facts: new Facts { Level = 2 }, stored: stored);
        var catalog = new RecordWorkshopCatalog(Data(Row("GetLevel", null, 5f, 0x60)), new FakeStock { Counts = { [Steel] = 9 } }, [Bench], options);

        Assert.Single(catalog.Roots.SelectMany(Leaves));
        Assert.Equal(1, catalog.BuildableCount(Recipe));
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf(Recipe));

        Assert.NotNull(catalog.TakeStored(Recipe));
        Assert.Equal(0, catalog.BuildableCount(Recipe));
        Assert.Equal(WorkshopItemStatus.LackingMaterials, catalog.StatusOf(Recipe));
    }

    [Fact]
    public void TheFirstStoredCopyOfAHiddenRecipeIsAcceptedAndThenListed()
    {
        var stored = new PlayerItems();
        var options = new WorkshopCatalogOptions(facts: new Facts { Level = 2 }, stored: stored);
        var catalog = new RecordWorkshopCatalog(Data(Row("GetLevel", null, 5f, 0x60)), new FakeStock { Counts = { [Steel] = 9 } }, [Bench], options);

        Assert.True(catalog.Places(Built, true));
        Assert.Empty(catalog.Roots);
        Assert.Equal(0, catalog.BuildableCount(Recipe));

        stored.Add(Built, 1);

        Assert.Single(catalog.Roots.SelectMany(Leaves));
        Assert.Equal(1, catalog.BuildableCount(Recipe));
    }

    [Fact]
    public void ARecipeGatedOnAnInputTheFactsCannotAnswerIsHidden()
    {
        var catalog = new RecordWorkshopCatalog(Data(Row("HasKeyword", FakeRecordReader.Key(PerkId), 1f)), new FakeStock { Counts = { [Steel] = 9 } }, [Bench], false, new Facts());

        Assert.Empty(catalog.Roots.SelectMany(Leaves));
    }

    [Fact]
    public void ARecipeWhoseConditionsCouldNotBeDecodedIsHidden()
    {
        var reader = Data();
        reader.Records[Recipe].Recipe = reader.Records[Recipe].Recipe! with { Conditions = null };
        var catalog = new RecordWorkshopCatalog(reader, new FakeStock { Counts = { [Steel] = 9 } }, [Bench], false, new Facts());

        Assert.Empty(catalog.Roots.SelectMany(Leaves));
    }

    [Fact]
    public void WithoutFactsConditionalRecipesAreHidden()
    {
        var catalog = new RecordWorkshopCatalog(Data(Row("HasPerk", FakeRecordReader.Key(PerkId), 1f)), new FakeStock { Counts = { [Steel] = 9 } }, [Bench]);

        Assert.Empty(catalog.Roots.SelectMany(Leaves));
    }

    [Fact]
    public void TheCatalogCountsJunkComponentsThroughTheComponentPool()
    {
        var reader = Data();
        reader.Records[Steel].Scalars[RecordRows.ComponentScrapItemPath] = ScrapSteel;
        reader.Add(ScrapSteel, "MISC", "c_Steel_scrap", "Steel").Parts((Steel, 1));
        reader.Add(Tin, "MISC", "Tin", "Tin").Parts((Steel, 3));
        var items = new PlayerItems();
        items.Add(Tin, 2);
        var catalog = new RecordWorkshopCatalog(reader, new ComponentPool(reader, items), [Bench]);

        Assert.Equal(6, catalog.AvailableCount(Steel));
        Assert.Equal(3, catalog.BuildableCount(Recipe));
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf(Recipe));
    }

    static IEnumerable<WorkshopNode> Leaves(WorkshopNode node) =>
        node.IsCategory ? node.Children.SelectMany(Leaves) : [node];
}


}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;


public class RecordWorkshopCatalogTests
{
    const string Bench = "000010:a.esm";
    const string Other = "000011:a.esm";

    static void Recipe(FakeRecordReader reader, string id, string created, string bench, string? category, params (string Part, int Count)[] parts) =>
        reader.AddRecipe(id, created, bench, category is null ? [] : [category], parts.Select(part => (part.Part, (uint)part.Count)).ToArray());

    static void Edit(FakeRecordReader reader, string id, Func<RecipeRecord, RecipeRecord> change) =>
        reader.Records[id].Recipe = change(reader.Records[id].Recipe!);

    static FakeRecordReader Data()
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(Other, "KYWD", "WorkbenchCooking");
        reader.Add("000020:a.esm", "KYWD", "WorkshopRecipeFilterBuilding02Barn03Doors");
        reader.Add("000021:a.esm", "KYWD", "WorkshopRecipeFilterPower");
        reader.Add("000030:a.esm", "CMPO", "c_Steel", "Steel");
        reader.Add("000031:a.esm", "CMPO", "c_Wood", "Wood");
        reader.Add("000040:a.esm", "STAT", "Door01", "Barn Door");
        reader.Add("000041:a.esm", "STAT", "Gen01", "Generator");
        reader.Add("000042:a.esm", "STAT", "Stove01", "Stove");
        Recipe(reader, "000050:a.esm", "000040:a.esm", Bench, "000020:a.esm", ("000030:a.esm", 3), ("000031:a.esm", 2));
        Recipe(reader, "000051:a.esm", "000041:a.esm", Bench, "000021:a.esm", ("000030:a.esm", 5));
        Recipe(reader, "000052:a.esm", "000042:a.esm", Other, "000021:a.esm");
        Edit(reader, "000050:a.esm", cobj => cobj with { Description = "A door." });
        return reader;
    }

    [Fact]
    public void OnlyWhatARecipeHereBuildsCanBeStored()
    {
        var catalog = new RecordWorkshopCatalog(Data(), new FakeStock(), [Bench]);
        var rules = new WorkshopScrapRules(Data(), [Bench], (_, _) => false);

        Assert.True(catalog.Places("000040:a.esm", true));
        Assert.False(catalog.Places("000042:a.esm", true));
        var target = rules.TargetFor("000900:a.esm", "000040:a.esm")!;
        Assert.False(target.Storable);
        Assert.True(target.Scrappable);
    }

    [Fact]
    public void BuildsTheCategoryTreeFromKeywordEditorIds()
    {
        var catalog = new RecordWorkshopCatalog(Data(), new FakeStock(), [Bench]);

        Assert.Equal(["Building", "Power"], catalog.Roots.Select(node => node.Name));
        var barn = Assert.Single(catalog.Roots[0].Children);
        Assert.Equal("Barn", barn.Name);
        var doors = Assert.Single(barn.Children);
        Assert.Equal("Doors", doors.Name);
        var leaf = Assert.Single(doors.Children);
        Assert.Equal("000050:a.esm", leaf.Id);
        Assert.Equal("Barn Door", leaf.Name);
        Assert.Equal("A door.", leaf.Item!.Description);
        Assert.Equal(["Steel", "Wood"], leaf.Item.Materials.Select(material => material.Name));
        Assert.Equal([3, 2], leaf.Item.Materials.Select(material => material.Needed));
    }

    [Fact]
    public void PopulatesWorkerPowerAndProducesFromRadicle()
    {
        var reader = Data();
        PowerFixtures.Generator(reader, "000041:a.esm", "15");
        reader.Add("000060:a.esm", "KYWD", RecordWorkshopCatalog.WorkObjectKeywordEditorId);
        reader.Records["000040:a.esm"].Links["KWDA"] = ["000060:a.esm"];
        PowerFixtures.Consumer(reader, "000040:a.esm", "4");
        reader.Add("000043:a.esm", "STAT", "Crop01", "Mutfruit Plant");
        Recipe(reader, "000053:a.esm", "000043:a.esm", Bench, "000021:a.esm");
        reader.Records["000043:a.esm"].Links["KWDA"] = ["000060:a.esm"];

        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), [Bench]);
        var items = Flatten(catalog.Roots).ToList();

        static IEnumerable<WorkshopItem> Flatten(IEnumerable<WorkshopNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Item is { } item) yield return item;
                foreach (var child in Flatten(node.Children)) yield return child;
            }
        }

        var door = Assert.Single(items, item => item.Name == "Barn Door");
        Assert.True(door.RequiresWorker);
        Assert.Equal((4, false), (door.PowerRequired, door.PowerDemandUnknown));
        Assert.Equal(new WorkshopOutput(), door.Produces);

        var generator = Assert.Single(items, item => item.Name == "Generator");
        Assert.False(generator.RequiresWorker);
        Assert.Equal((0, false), (generator.PowerRequired, generator.PowerDemandUnknown));
        Assert.Equal(new WorkshopOutput(Power: 15), generator.Produces);

        var crop = Assert.Single(items, item => item.Name == "Mutfruit Plant");
        Assert.True(crop.RequiresWorker);
        Assert.Equal((0, false), (crop.PowerRequired, crop.PowerDemandUnknown));
        Assert.Equal(new WorkshopOutput(), crop.Produces);
    }

    [Fact]
    public void IgnoresRecipesForOtherWorkbenchesOrWithoutAnObject()
    {
        var reader = Data();
        Edit(reader, "000051:a.esm", cobj => cobj with { Created = string.Empty });

        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), [Bench]);

        Assert.Equal(["Building"], catalog.Roots.Select(node => node.Name));
    }

    [Fact]
    public void RecipeWithoutACategoryLandsInOther()
    {
        var reader = Data();
        Edit(reader, "000051:a.esm", cobj => cobj with { Categories = [] });

        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), [Bench]);

        var other = Assert.Single(catalog.Roots, node => node.Name == RecordWorkshopCatalog.OtherCategory);
        Assert.Equal("000051:a.esm", Assert.Single(other.Children).Id);
    }

    [Fact]
    public void DeepestCategoryWinsWhenARecipeListsSeveral()
    {
        var reader = Data();
        reader.Add("000022:a.esm", "KYWD", "WorkshopRecipeFilterBuilding");
        Edit(reader, "000050:a.esm", cobj => cobj with { Categories = ["000022:a.esm", "000020:a.esm"] });

        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), [Bench]);

        var building = Assert.Single(catalog.Roots, node => node.Name == "Building");
        Assert.DoesNotContain(building.Children, child => child.Item is not null);
    }

    [Fact]
    public void CountsAndStatusFollowTheStock()
    {
        var stock = new FakeStock();
        stock.Counts["000030:a.esm"] = 7;
        stock.Counts["000031:a.esm"] = 2;
        var catalog = new RecordWorkshopCatalog(Data(), stock, [Bench]);

        Assert.Equal(7, catalog.AvailableCount("000030:a.esm"));
        Assert.Equal(1, catalog.BuildableCount("000050:a.esm"));
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf("000050:a.esm"));
        Assert.Equal(1, catalog.BuildableCount("000051:a.esm"));

        stock.Counts["000031:a.esm"] = 1;

        Assert.Equal(0, catalog.BuildableCount("000050:a.esm"));
        Assert.Equal(WorkshopItemStatus.LackingMaterials, catalog.StatusOf("000050:a.esm"));
        Assert.Equal(0, catalog.BuildableCount("nope"));
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf("nope"));
    }

    [Fact]
    public void FreeBuildNeverLacksMaterials()
    {
        var catalog = new RecordWorkshopCatalog(Data(), new FakeStock(), [Bench], freeBuild: true);

        Assert.True(catalog.FreeBuild);
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf("000050:a.esm"));
    }

    [Theory]
    [InlineData("WorkshopRecipeFilterBuilding02Barn03Doors", "Building|Barn|Doors")]
    [InlineData("WorkshopRecipeFilterPower", "Power")]
    [InlineData("WorkshopRecipeFilterCreationClub02ccVRWorkshopsMisc", "Creation Club|cc VRWorkshops Misc")]
    [InlineData("SomethingElse", "Something Else")]
    [InlineData("", "Other")]
    [InlineData(null, "Other")]
    public void CategoryPathSplitsEditorIds(string? editorId, string expected) =>
        Assert.Equal(expected, string.Join("|", RecordWorkshopCatalog.CategoryPath(editorId)));

    [Fact]
    public void UiDataSourcesResolvesWorkbenchKeywordsByEditorId()
    {
        var catalog = new UiDataSources(Data()).Workshop(new FakeStock());

        Assert.Equal(["Building", "Power"], catalog.Roots.Select(node => node.Name));
    }

    [Fact]
    public void FreeOrMaterialLessRecipesAreCappedNotIntMax()
    {
        var reader = Data();
        Edit(reader, "000051:a.esm", cobj => cobj with { Components = [] });
        Edit(reader, "000050:a.esm", cobj => cobj with { Components = [new ComponentPart("000030:a.esm", 0)] });
        var catalog = new RecordWorkshopCatalog(reader, new FakeStock(), [Bench]);

        Assert.Equal(RecordWorkshopCatalog.MaxBuildable, catalog.BuildableCount("000051:a.esm"));
        Assert.Equal(RecordWorkshopCatalog.MaxBuildable, catalog.BuildableCount("000050:a.esm"));
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf("000051:a.esm"));
    }

    [Fact]
    public void HugeStockIsCapped()
    {
        var stock = new FakeStock();
        stock.Counts["000030:a.esm"] = int.MaxValue;
        stock.Counts["000031:a.esm"] = int.MaxValue;

        Assert.Equal(RecordWorkshopCatalog.MaxBuildable, new RecordWorkshopCatalog(Data(), stock, [Bench]).BuildableCount("000050:a.esm"));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

public class SettlerCommandSessionTests
{
    static readonly CommandTarget Crop = new("crop1", true, true, false);
    static readonly CommandTarget Bed = new("bed1", true, false, true);
    static readonly CommandTarget Lamp = new("lamp1", true, false, false);
    static readonly CommandTarget Locked = new("post1", false, true, false);

    static (SettlerCommandSession Session, SettlerAssignments Store) Make()
    {
        var store = new SettlerAssignments();
        return (new SettlerCommandSession(store), store);
    }

    [Fact]
    public void ACommandableSettlerInAWorkshopEntersTheCommandState()
    {
        var (session, _) = Make();

        Assert.True(session.Start("ann", new SettlerFacts(true)));

        Assert.Equal("ann", session.Active);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ASettlerThatIsNotCommandableOrHasNoWorkshopNeverEntersIt(bool commandable, bool inWorkshop)
    {
        var (session, _) = Make();

        Assert.False(session.Start("ann", new SettlerFacts(commandable, inWorkshop)));

        Assert.Null(session.Active);
    }

    [Fact]
    public void AWorkObjectGivenWhileCommandingAssignsTheSettlerAndEndsTheState()
    {
        var (session, store) = Make();
        session.Start("ann", new SettlerFacts(true));

        var result = session.Give(Crop);

        Assert.Equal(new CommandResult(CommandOutcome.Assigned), result);
        Assert.Equal("crop1", store.WorkObjectOf("ann"));
        Assert.Null(session.Active);
    }

    [Fact]
    public void ABedGivenWhileCommandingAssignsTheBed()
    {
        var (session, store) = Make();
        session.Start("ann", new SettlerFacts(true));

        Assert.Equal(CommandOutcome.Assigned, session.Give(Bed).Outcome);

        Assert.Equal("bed1", store.BedOf("ann"));
        Assert.Null(store.WorkObjectOf("ann"));
    }

    [Fact]
    public void TakingAnObjectAnotherSettlerHoldsReportsThemDisplaced()
    {
        var (session, store) = Make();
        store.Assign("bob", "crop1", false);
        session.Start("ann", new SettlerFacts(true));

        var result = session.Give(Crop);

        Assert.Equal(new CommandResult(CommandOutcome.Assigned, "bob"), result);
        Assert.Null(store.WorkObjectOf("bob"));
    }

    [Fact]
    public void AnObjectThatIsNeitherWorkNorABedEndsTheStateWithoutAssigning()
    {
        var (session, store) = Make();
        session.Start("ann", new SettlerFacts(true));

        Assert.Equal(CommandOutcome.Ended, session.Give(Lamp).Outcome);

        Assert.True(store.IsEmpty);
        Assert.Null(session.Active);
    }

    [Fact]
    public void AnObjectThatForbidsPlayerAssignmentRefusesAndKeepsTheState()
    {
        var (session, store) = Make();
        session.Start("ann", new SettlerFacts(true));

        Assert.Equal(CommandOutcome.Refused, session.Give(Locked).Outcome);

        Assert.True(store.IsEmpty);
        Assert.Equal("ann", session.Active);
    }

    [Fact]
    public void AnObjectAlreadyHeldInTheOtherTableIsRefusedAndKeepsTheState()
    {
        var (session, store) = Make();
        store.Assign("bob", "bed1", true);
        session.Start("ann", new SettlerFacts(true));

        Assert.Equal(CommandOutcome.Refused, session.Give(new CommandTarget("bed1", true, true, false)).Outcome);

        Assert.Equal("ann", session.Active);
        Assert.Equal("bob", store.OwnerOf("bed1"));
        Assert.Null(store.WorkObjectOf("ann"));
    }

    [Fact]
    public void CommandingIsTrueOnlyForAStartedNonCompanion()
    {
        var (session, _) = Make();

        Assert.False(session.Commanding);
        session.Start("ann", new SettlerFacts(true));
        Assert.True(session.Commanding);
        session.Start("piper", new SettlerFacts(true, true, true));
        Assert.False(session.Commanding);
        session.Cancel();
        Assert.False(session.Commanding);
    }

    [Fact]
    public void GivingWithoutACommandStateIsIgnored()
    {
        var (session, store) = Make();

        Assert.Equal(CommandOutcome.Ignored, session.Give(Crop).Outcome);

        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void ACompanionIsNeverAssigned()
    {
        var (session, store) = Make();
        session.Start("piper", new SettlerFacts(true, true, true));

        Assert.Equal(CommandOutcome.Ignored, session.Give(Crop).Outcome);

        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void ASecondSelfActivationEndsTheStateButTheFirstDoesNot()
    {
        var (session, _) = Make();
        session.Start("ann", new SettlerFacts(true));

        Assert.False(session.SelfActivate());
        Assert.Equal("ann", session.Active);
        Assert.True(session.SelfActivate());
        Assert.Null(session.Active);
    }

    [Fact]
    public void StartingAgainResetsTheSelfActivationCount()
    {
        var (session, _) = Make();
        session.Start("ann", new SettlerFacts(true));
        session.SelfActivate();
        session.Start("ann", new SettlerFacts(true));

        Assert.False(session.SelfActivate());
        Assert.Equal("ann", session.Active);
    }

    [Fact]
    public void LeavingTheBuildAreaEndsTheStateOnlyAtTheNextFiveSecondCheck()
    {
        var (session, _) = Make();
        session.Start("ann", new SettlerFacts(true));

        Assert.False(session.Tick(4.0, false));
        Assert.Equal("ann", session.Active);
        Assert.True(session.Tick(1.0, false));
        Assert.Null(session.Active);
    }

    [Fact]
    public void StayingInTheBuildAreaRearmsTheCheck()
    {
        var (session, _) = Make();
        session.Start("ann", new SettlerFacts(true));

        Assert.False(session.Tick(5.0, true));
        Assert.False(session.Tick(4.0, false));
        Assert.True(session.Tick(1.0, false));
    }

    [Fact]
    public void TickAndSelfActivateDoNothingWithoutACommandState()
    {
        var (session, _) = Make();

        Assert.False(session.Tick(10, false));
        Assert.False(session.SelfActivate());
    }

    [Fact]
    public void CancelEndsTheStateAndALaterGiveIsIgnored()
    {
        var (session, store) = Make();
        session.Start("ann", new SettlerFacts(true));

        session.Cancel();

        Assert.Equal(CommandOutcome.Ignored, session.Give(Crop).Outcome);
        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void ASessionNeedsAStore()
    {
        Assert.Throws<ArgumentNullException>(() => new SettlerCommandSession(null!));
    }
}




}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workshop;


sealed class FakeCatalog : IWorkshopCatalog
{
    public IReadOnlyList<WorkshopNode> Roots { get; set; } = Array.Empty<WorkshopNode>();

    public bool FreeBuild { get; set; }

    public Dictionary<string, int> Stock { get; } = new();

    public Dictionary<string, int> Stored { get; } = new();

    public int StoredCount(string itemId) => Stored.GetValueOrDefault(itemId);

    public HashSet<string> Tagged { get; } = new(StringComparer.Ordinal);

    public bool IsTagged(string materialId) => Tagged.Contains(materialId);

    public void SetTagged(string materialId, bool tagged)
    {
        if (tagged) Tagged.Add(materialId);
        else Tagged.Remove(materialId);
    }

    public Dictionary<string, int> Buildable { get; } = new();

    public Dictionary<string, WorkshopItemStatus> Status { get; } = new();

    public int AvailableCount(string materialId) => Stock.GetValueOrDefault(materialId);

    public int BuildableQueries { get; private set; }

    public int BuildableCount(string itemId)
    {
        BuildableQueries++;
        return Buildable.GetValueOrDefault(itemId);
    }

    public WorkshopItemStatus StatusOf(string itemId) => Status.GetValueOrDefault(itemId, WorkshopItemStatus.Available);

    public static FakeCatalog Sample()
    {
        var wood = new WorkshopMaterial("wood", "Wood", 5);
        var chair = new WorkshopItem("chair", "Chair") { Materials = new[] { wood }, Description = "Somewhere to sit." };
        var bed = new WorkshopItem("bed", "Bed") { Materials = new[] { new WorkshopMaterial("wood", "Wood", 10) } };
        var catalog = new FakeCatalog
        {
            Roots = new[]
            {
                WorkshopNode.Category("furn", "Furniture", WorkshopNode.Leaf(chair), WorkshopNode.Leaf(bed)),
                WorkshopNode.Category("empty", "Empty"),
            },
        };
        catalog.Buildable["chair"] = 3;
        catalog.Status["bed"] = WorkshopItemStatus.LackingMaterials;
        catalog.Stock["wood"] = 7;
        return catalog;
    }
}

sealed class FakeWorld : IWorkshopWorld
{
    public WorkshopAim Aim { get; set; }

    public PlacementStatus Placement { get; set; }

    public int PlacedCount { get; set; } = -1;

    public int ScrappedCount { get; set; } = -1;

    public WorkshopTarget? Target { get; set; }

    public WorkshopSettlerCard? Settler { get; set; }

    public bool OutsideBuildArea { get; set; }

    public WorkshopSettlement? Settlement { get; set; }
}

sealed class FakeSettlements : ISettlementProvider
{
    public event Action? Changed;

    public List<SettlementInfo> SettlementList { get; } = new()
    {
        new SettlementInfo("s1", "Sanctuary", new[] { new SettlementMetric("Food", 12.5, 1), new SettlementMetric("Water", null, 0) }),
        new SettlementInfo("s2", "Hill", new[] { new SettlementMetric("Food", 3, -1) }, 0, true),
    };

    public List<SettlerInfo> SettlerList { get; } = new()
    {
        new SettlerInfo("a", "Ann", "s1", SettlerJob.Food) { WorkObject = "Crop" },
        new SettlerInfo("b", "Bob", "s1"),
    };

    public List<RouteInfo> RouteList { get; } = new() { new RouteInfo("r1", "s1", "s2", "a") };

    public List<JobTarget> JobTargets { get; } = new()
    {
        new JobTarget("t1", "Field", true),
        new JobTarget("t2", "Tower", true, "Cy"),
    };

    public ActionResult Next { get; set; } = new(true);

    public bool Throw { get; set; }

    public List<string> Calls { get; } = new();

    public IReadOnlyList<SettlementInfo> Settlements => SettlementList;
    public IReadOnlyList<SettlementInfo> Destinations => SettlementList;
    public IReadOnlyList<SettlerInfo> Settlers => SettlerList;
    public IReadOnlyList<RouteInfo> Routes => RouteList;
    public SettlementSurplus SurplusFor(string settlementId) => new SettlementSurplus(0, 0);
    public IReadOnlyList<JobTarget> ListJobTargets(string settlerId) => Throw ? throw new InvalidOperationException("boom") : JobTargets;

    public void Raise() => Changed?.Invoke();

    public ActionResult MoveHome(string settlerId, string settlementId)
    {
        if (Throw) throw new InvalidOperationException("boom");
        Calls.Add("home:" + settlerId + ">" + settlementId);
        if (Next.Ok) Edit(settlerId, settler => settler with { HomeId = settlementId });
        return Next;
    }

    public ActionResult AssignCaravan(string settlerId, string settlementId)
    {
        if (Throw) throw new InvalidOperationException("boom");
        Calls.Add("route:" + settlerId + ">" + settlementId);
        return Next;
    }

    public ActionResult AssignJob(string settlerId, string objectId)
    {
        if (Throw) throw new InvalidOperationException("boom");
        Calls.Add("job:" + settlerId + ">" + objectId);
        if (Next.Ok) Edit(settlerId, settler => settler with { Job = SettlerJob.Other, WorkObject = objectId });
        return Next;
    }

    public ActionResult Unassign(string settlerId)
    {
        Calls.Add("unassign:" + settlerId);
        if (Next.Ok) Edit(settlerId, settler => settler with { Job = SettlerJob.Unassigned, WorkObject = string.Empty });
        return Next;
    }

    public ActionResult UnassignBed(string settlerId)
    {
        Calls.Add("unassignbed:" + settlerId);
        if (Next.Ok) Edit(settlerId, settler => settler with { BedObject = string.Empty });
        return Next;
    }

    public ActionResult RemoveRoute(string routeId)
    {
        Calls.Add("remove:" + routeId);
        if (Next.Ok) RouteList.RemoveAll(route => route.Id == routeId);
        return Next;
    }

    void Edit(string settlerId, Func<SettlerInfo, SettlerInfo> change)
    {
        var index = SettlerList.FindIndex(settler => settler.Id == settlerId);
        if (index >= 0) SettlerList[index] = change(SettlerList[index]);
    }
}

static class WorkshopTestHelpers
{
    public static List<WorkshopIntent> Capture(WorkshopBuildController controller)
    {
        var intents = new List<WorkshopIntent>();
        controller.IntentRaised += intents.Add;
        return intents;
    }

    public static string[] Texts(IListDetailController controller) =>
        controller.DetailLines.Select(line => line.Text).ToArray();

    public static string[] RowTexts(IListMenuView list) =>
        Enumerable.Range(0, list.RowCount).Select(list.RowText).ToArray();
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;


public sealed class WorkshopSettlementArtTests
{
    private const string Root = WorkshopArt.Root;

    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes(
        "$PEOPLE\tPpl\n$SIZE\tSz\n$REQUIRES\tNeeds-A\n$PRODUCES\tMakes-B\n$Req:\tNeed\n"));

    private static SwfBindings Build(WorkshopItem item, WorkshopSettlement? settlement = null)
    {
        var catalog = new FakeCatalog { Roots = new[] { WorkshopNode.Leaf(item) } };
        var world = new FakeWorld { Settlement = settlement };
        return new WorkshopArtView(new WorkshopBuildController(catalog, world), world, catalog, null).Build(Words);
    }

    private static WorkshopSettlement Settlement(int trend = 0, double size = 0, params (SettlementStat Stat, int Value)[] values) =>
        new() { Values = values.ToDictionary(v => v.Stat, v => v.Value), HappinessTrend = trend, BuildSize = size };

    private static SwfSprite Icon(SwfBindings b, int index) => b.Sprites.Where(s => s.Parent == WorkshopCardArt.Card).ElementAt(index);

    [Fact]
    public void The_meters_draw_the_clamped_stat_values_and_hide_a_stat_the_settlement_does_not_report()
    {
        var item = new WorkshopItem("a", "A");
        var settlement = Settlement(0, 0.5, (SettlementStat.People, 12), (SettlementStat.Food, 1500), (SettlementStat.Water, -4));

        var b = Build(item, settlement);

        Assert.Equal("12", b.Text[Root + "HappinessPeopleBase_mc/PeopleValue_tf"]);
        Assert.Equal("999", b.Text[Root + "HappinessFoodBase_mc/FoodValue_tf"]);
        Assert.Equal("0", b.Text[Root + "HappinessWaterBase_mc/WaterValue_tf"]);
        Assert.Equal("Ppl", b.Text[Root + "HappinessPeopleBase_mc/PeopleLabel_tf"]);
        Assert.Contains(Root + "HappinessPowerBase_mc", b.Hide);
        Assert.Contains(Root + "HappyBarBackground4_mc", b.Hide);
        Assert.DoesNotContain(Root + "HappinessPeopleBase_mc", b.Hide);
        Assert.Contains(Root + "HappinessBarBrackets_mc", b.Show);
    }

    [Fact]
    public void Defense_is_drawn_in_the_safety_slot_and_a_hidden_readout_hides_every_meter()
    {
        var item = new WorkshopItem("a", "A");

        var shown = Build(item, Settlement(0, 0, (SettlementStat.Defense, 7)));
        var hidden = Build(item, new WorkshopSettlement { ReadoutVisible = false });
        var none = Build(item);

        Assert.Equal("7", shown.Text[Root + "HappinessSafetyBase_mc/SafetyValue_tf"]);
        foreach (var b in new[] { hidden, none })
        {
            Assert.Contains(Root + "HappinessSizeBase_mc", b.Hide);
            Assert.Contains(Root + "HappinessBarBrackets_mc", b.Hide);
            Assert.All(WorkshopSettlementArt.Meters, meter => Assert.Contains(meter.Base, b.Hide));
        }
    }

    [Fact]
    public void The_happiness_arrow_follows_the_trend_with_the_down_frame_cloned_for_a_falling_trend()
    {
        var item = new WorkshopItem("a", "A");

        var up = Build(item, Settlement(1, 0, (SettlementStat.Happiness, 50)));
        var down = Build(item, Settlement(-3, 0, (SettlementStat.Happiness, 50)));
        var flat = Build(item, Settlement(0, 0, (SettlementStat.Happiness, 50)));

        Assert.DoesNotContain(WorkshopSettlementArt.Arrow, up.Hide);
        Assert.Empty(up.Sprites);
        Assert.Contains(WorkshopSettlementArt.Arrow, down.Hide);
        var arrow = Assert.Single(down.Sprites);
        Assert.Equal(WorkshopSettlementArt.ArrowTemplate, arrow.Template);
        Assert.Equal(WorkshopSettlementArt.HappyBase, arrow.Parent);
        Assert.Contains(WorkshopSettlementArt.Arrow, flat.Hide);
        Assert.Empty(flat.Sprites);
    }

    [Fact]
    public void The_size_meter_fills_to_the_ported_maximum_and_hides_the_fill_when_empty()
    {
        var item = new WorkshopItem("a", "A");

        var half = Build(item, Settlement(0, 0.5));
        var over = Build(item, Settlement(0, 2));
        var empty = Build(item, Settlement(0, 0));

        Assert.Equal(0.5 / 1.005, half.FillX[WorkshopSettlementArt.SizeFill], 9);
        Assert.Equal(1, over.FillX[WorkshopSettlementArt.SizeFill], 9);
        Assert.Contains(WorkshopSettlementArt.SizeFill, empty.Hide);
        Assert.Contains(WorkshopSettlementArt.SizeGhost, half.Hide);
        Assert.Equal(0.0, WorkshopSettlementArt.SizeFraction(double.NaN));
        Assert.Equal("Sz", half.Text[WorkshopSettlementArt.SizeLabel]);
    }

    [Fact]
    public void The_icon_card_draws_requires_and_the_first_two_produced_icons_in_the_ported_order()
    {
        var item = new WorkshopItem("gen", "Generator") { PowerRequired = 3, RequiresWorker = true, Produces = new WorkshopOutput(Food: 2, Water: 4, Power: 6, Happiness: 1) };

        var b = Build(item);

        Assert.Equal(new[] { "workshop_icon1", "workshop_icon2", "workshop_icon1", "workshop_icon0" }, b.Sprites.Select(s => s.Template).ToArray());
        Assert.Equal("3", Icon(b, 0).Overrides![WorkshopCardArt.IconCount].Text);
        Assert.Equal("", Icon(b, 1).Overrides![WorkshopCardArt.IconCount].Text);
        Assert.Equal("6", Icon(b, 2).Overrides![WorkshopCardArt.IconCount].Text);
        Assert.Equal("4", Icon(b, 3).Overrides![WorkshopCardArt.IconCount].Text);
        Assert.Equal(43.0 + 41.05, Icon(b, 0).X, 6);
        Assert.Equal(43.0 + 133.05, Icon(b, 1).X, 6);
        Assert.Equal(29.5 + 54.55, Icon(b, 2).X, 6);
        Assert.Equal(29.5 + 146.55, Icon(b, 3).X, 6);
        Assert.Equal(26.35 + 1.25, Icon(b, 0).Y, 6);
        Assert.Equal(92.6 + 1.25, Icon(b, 2).Y, 6);
        Assert.Equal(160 - 229.0, b.Place[WorkshopCardArt.Card].Ty, 6);
        Assert.Equal(130 - 32.75, b.Place[WorkshopCardArt.LowerBracket].Ty, 6);
        Assert.Equal("Needs-A", b.Text[WorkshopCardArt.RequiresText]);
        Assert.Equal("Makes-B", b.Text[WorkshopCardArt.ProducesText]);
        Assert.Contains(WorkshopCardArt.AssignedText, b.Hide);
        Assert.Contains(WorkshopCardArt.Assignment, b.Hide);
    }

    [Fact]
    public void A_produce_only_card_drops_the_requires_row_and_centers_the_single_icon()
    {
        var item = new WorkshopItem("tower", "Tower") { Produces = new WorkshopOutput(Safety: 2) };

        var b = Build(item);

        Assert.Contains(WorkshopCardArt.RequiresText, b.Hide);
        Assert.Equal(65 - 0.1, b.Place[WorkshopCardArt.UpperBracket].Ty, 6);
        Assert.Equal(160 - 65 - 229.0, b.Place[WorkshopCardArt.Card].Ty, 6);
        var icon = Assert.Single(b.Sprites);
        Assert.Equal("workshop_icon4", icon.Template);
        Assert.Equal("2", icon.Overrides![WorkshopCardArt.IconCount].Text);
        Assert.Equal(29.5 + 97.8, icon.X, 6);
    }

    [Fact]
    public void A_requires_only_card_uses_the_short_lower_bracket_and_the_happy_icon_has_no_count()
    {
        var worker = Build(new WorkshopItem("w", "W") { RequiresWorker = true });
        var happy = Build(new WorkshopItem("h", "H") { Produces = new WorkshopOutput(Happiness: 5) });

        Assert.Equal(70 - 32.75, worker.Place[WorkshopCardArt.LowerBracket].Ty, 6);
        Assert.Contains(WorkshopCardArt.ProducesText, worker.Hide);
        Assert.Equal(0 - 0.1, worker.Place[WorkshopCardArt.UpperBracket].Ty, 6);
        Assert.Equal("workshop_icon5", Assert.Single(happy.Sprites).Template);
        Assert.Equal("", Assert.Single(happy.Sprites).Overrides![WorkshopCardArt.IconCount].Text);
    }

    [Fact]
    public void A_card_with_nothing_to_show_is_hidden_and_a_defense_loss_alone_does_not_draw_an_icon()
    {
        var plain = Build(new WorkshopItem("p", "P"));
        var loss = Build(new WorkshopItem("l", "L") { Produces = new WorkshopOutput(Safety: -3) });

        Assert.Contains(WorkshopCardArt.Card, plain.Hide);
        Assert.Contains(WorkshopCardArt.Card, loss.Hide);
        Assert.Empty(loss.Sprites);
    }

    [Fact]
    public void The_card_sits_below_the_requirements_block_with_the_fractional_anchor_floored_back_to_the_stage_card_y()
    {
        var item = new WorkshopItem("m", "M") { Materials = new[] { new WorkshopMaterial("wood", "Wood", 2) }, PowerRequired = 1 };

        var b = Build(item);

        Assert.Equal(0.0, b.Place[WorkshopCardArt.Card].Ty, 6);
    }

    [Fact]
    public void A_full_eight_row_requirements_block_pushes_the_card_to_the_floored_bottom()
    {
        var materials = Enumerable.Range(0, 8).Select(i => new WorkshopMaterial("m" + i, "Part " + i, 1)).ToArray();

        var b = Build(new WorkshopItem("m", "M") { Materials = materials, PowerRequired = 1 });

        Assert.Equal(392 - 229.0, b.Place[WorkshopCardArt.Card].Ty, 6);
    }

    [Fact]
    public void A_perk_with_no_known_rank_draws_its_name_and_a_blank_requires_text()
    {
        var b = Build(new WorkshopItem("p", "P") { Perks = new[] { new WorkshopPerk("Armorer", 0, false) } });

        var panel = WorkshopPerkArt.PanelPath(0);
        Assert.Equal("Armorer", b.Text[panel + WorkshopPerkArt.NameField]);
        Assert.Equal("", b.Text[panel + WorkshopPerkArt.RequiresField]);
        Assert.DoesNotContain(panel + WorkshopPerkArt.LockClip, b.Hide);
    }

    [Fact]
    public void Perk_panels_draw_the_rank_name_and_lock_and_stack_in_the_right_column()
    {
        var item = new WorkshopItem("p", "P") { Perks = new[] { new WorkshopPerk("Gun Nut", 2, false), new WorkshopPerk("Science!", 0, true), new WorkshopPerk("Extra", 1, true) } };

        var b = Build(item);

        var first = WorkshopPerkArt.PanelPath(0);
        var second = WorkshopPerkArt.PanelPath(1);
        Assert.Equal("Need 2", b.Text[first + WorkshopPerkArt.RequiresField]);
        Assert.Equal("Gun Nut", b.Text[first + WorkshopPerkArt.NameField]);
        Assert.Equal("", b.Text[second + WorkshopPerkArt.RequiresField]);
        Assert.DoesNotContain(first + WorkshopPerkArt.LockClip, b.Hide);
        Assert.Contains(second + WorkshopPerkArt.LockClip, b.Hide);
        Assert.Equal(1050 - 821.15, b.Place[first].Tx, 6);
        Assert.Equal(165 - 270, b.Place[first].Ty, 6);
        Assert.Equal(1050 - 821.35, b.Place[second].Tx, 6);
        Assert.Equal(165, WorkshopPerkArt.PanelTop(0));
        Assert.True(WorkshopPerkArt.PanelTop(1) > WorkshopPerkArt.PanelTop(0));
        Assert.Equal(WorkshopPerkArt.PanelTop(1) - WorkshopPerkArt.StagePositions[1].Y, b.Place[second].Ty, 6);
        Assert.False(b.Text.ContainsKey(Root + "PerkPanel2_mc/PerkName_tf"));
    }

    [Fact]
    public void An_item_without_perks_hides_both_panels()
    {
        var b = Build(new WorkshopItem("p", "P"));

        Assert.Contains(WorkshopPerkArt.PanelPath(0), b.Hide);
        Assert.Contains(WorkshopPerkArt.PanelPath(1), b.Hide);
    }
}
}
