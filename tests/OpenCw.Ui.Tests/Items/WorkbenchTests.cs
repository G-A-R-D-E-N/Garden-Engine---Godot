using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests
{

public class WorkbenchControllerTests
{
    static (WorkbenchController Ctrl, FakeWorkbenchRecipes Recipes) Make()
    {
        var recipes = FakeWorkbenchRecipes.ForController();
        return (new WorkbenchController(recipes), recipes);
    }

    static void ToOptions(WorkbenchController ctrl) =>
        Assert.True(ctrl.Handle(MenuInputAction.Accept) && ctrl.Handle(MenuInputAction.Accept));

    [Fact]
    public void The_bench_walks_targets_then_slots_then_options_with_state_words()
    {
        var (ctrl, _) = Make();
        Assert.Equal(new[] { "Rifle" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal("A long rifle.", WorkshopTestHelpers.Texts(ctrl).Single());

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(WorkbenchView.Slots, ctrl.View);
        Assert.Equal("Now: Standard", WorkshopTestHelpers.Texts(ctrl).Single());

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(new[] { "Long", "Short - Installed", "Heavy - Lacking materials" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal("Rifle > Barrel", ctrl.Header);
    }

    [Fact]
    public void An_option_that_is_not_available_says_its_state_and_does_not_open_the_confirmation()
    {
        var (ctrl, _) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("Installed.", ctrl.Message);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
    }

    [Fact]
    public void Options_detail_shows_requirements_with_have_and_need()
    {
        var (ctrl, _) = Make();
        ToOptions(ctrl);

        var texts = WorkshopTestHelpers.Texts(ctrl);

        Assert.Contains("Longer barrel.", texts);
        Assert.Contains("Steel 2/4 short", texts);
    }

    [Fact]
    public void The_confirm_verb_defaults_to_apply_and_follows_the_bench()
    {
        var (ctrl, recipes) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(WorkbenchView.Confirm, ctrl.View);
        Assert.Equal("Apply", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);

        recipes.ApplyVerb = "Craft";
        Assert.Equal("Craft", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);
        Assert.Equal("Craft Long?", WorkshopTestHelpers.Texts(ctrl)[0]);
    }

    [Fact]
    public void Confirming_crafts_once_reports_completion_and_returns_to_the_options()
    {
        var (ctrl, recipes) = Make();
        var done = new List<string>();
        ctrl.CraftCompleted += done.Add;
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "o1" }, recipes.Crafts);
        Assert.Equal(new[] { "o1" }, done);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(WorkbenchController.DoneText, ctrl.Message);
    }

    [Fact]
    public void A_rejected_craft_reports_the_reason_and_not_completion()
    {
        var (ctrl, recipes) = Make();
        recipes.Result = new ActionResult(false, "Bench is busy.");
        var done = 0;
        var rejected = new List<string>();
        ctrl.CraftCompleted += _ => done++;
        ctrl.CraftRejected += rejected.Add;
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(0, done);
        Assert.Equal(new[] { "Bench is busy." }, rejected);
        Assert.Equal("Bench is busy.", ctrl.Message);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
    }

    [Fact]
    public void Choosing_an_option_the_player_lacks_the_materials_for_raises_the_build_fail_cue()
    {
        var (ctrl, _) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "bench.build_fail" }, sounds);
    }

    [Fact]
    public void Choosing_an_installed_option_keeps_the_shared_blocked_cue()
    {
        var (ctrl, _) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Down);
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "menu.blocked" }, sounds);
    }

    [Fact]
    public void Input_during_a_craft_cannot_start_a_second_one()
    {
        var (ctrl, recipes) = Make();
        recipes.OnCraft = () =>
        {
            ctrl.Handle(MenuInputAction.Accept);
            ctrl.Handle(MenuInputAction.Accept);
        };
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Single(recipes.Crafts);
    }

    [Fact]
    public void A_stamp_change_while_confirming_returns_to_the_options_when_the_option_is_no_longer_available()
    {
        var (ctrl, recipes) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Accept);

        recipes.States["o1"] = WorkbenchOptionState.LackingMaterials;
        recipes.Stamp = "2";
        ctrl.Tick(0.1);

        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(WorkbenchController.ChangedText, ctrl.Message);
        Assert.Equal("Long - Lacking materials", ctrl.List.RowText(0));
        Assert.Empty(recipes.Crafts);
    }

    [Fact]
    public void An_unchanged_stamp_does_not_rebuild_and_a_changed_one_refreshes_rows_keeping_the_selection()
    {
        var (ctrl, recipes) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Down);
        recipes.States["o2"] = WorkbenchOptionState.Available;
        ctrl.Tick(0.1);
        Assert.Equal("Short - Installed", ctrl.List.RowText(1));

        recipes.Stamp = "2";
        ctrl.Tick(0.1);

        Assert.Equal("Short", ctrl.List.RowText(1));
        Assert.Equal("o2", ctrl.Rows.Selected!.Key);
    }

    [Fact]
    public void A_confirm_that_goes_stale_between_the_tick_and_the_press_is_rechecked_before_crafting()
    {
        var (ctrl, recipes) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Accept);
        recipes.States["o1"] = WorkbenchOptionState.PerkRequired;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Empty(recipes.Crafts);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(WorkbenchController.ChangedText, ctrl.Message);
    }

    [Fact]
    public void When_the_target_disappears_the_menu_falls_back_to_the_targets()
    {
        var (ctrl, recipes) = Make();
        ToOptions(ctrl);

        recipes.TargetList.Clear();
        recipes.Stamp = "2";
        ctrl.Tick(0.1);

        Assert.Equal(WorkbenchView.Targets, ctrl.View);
        Assert.Equal(WorkbenchController.EmptyText, ctrl.DetailLines.Single().Text);
    }

    [Fact]
    public void Back_steps_up_view_by_view_and_finishes_from_the_targets()
    {
        var (ctrl, _) = Make();
        ToOptions(ctrl);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Back);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        ctrl.Handle(MenuInputAction.Back);
        Assert.Equal(WorkbenchView.Slots, ctrl.View);
        ctrl.Handle(MenuInputAction.Back);
        Assert.Equal(WorkbenchView.Targets, ctrl.View);
        Assert.False(ctrl.IsFinished);
        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void The_title_comes_from_the_bench()
    {
        var (ctrl, _) = Make();

        Assert.Equal("Weapon bench", ctrl.Title);
    }
}

public class WorkbenchRenameTests
{
    sealed class FakeRename : IWorkbenchRename
    {
        private readonly FakeWorkbenchRecipes _recipes;

        public FakeRename(FakeWorkbenchRecipes recipes)
        {
            _recipes = recipes;
        }

        public int MaxNameLength => 12;

        public ActionResult Result { get; set; } = new(true);

        public bool Throw { get; set; }

        public bool ThrowCurrent { get; set; }

        public List<(string Id, string Name)> Renames { get; } = new();

        public bool CanRename(string targetId) => Throw ? throw new InvalidOperationException("boom") : targetId != "t2";

        public string CurrentName(string targetId) => ThrowCurrent ? throw new InvalidOperationException("boom") : _recipes.TargetList.First(t => t.Id == targetId).Name;

        public string? Validate(string name) => Throw ? throw new InvalidOperationException("boom") : name.Contains('!') ? "No bangs." : null;

        public ActionResult Rename(string targetId, string name)
        {
            if (Throw) throw new InvalidOperationException("boom");
            Renames.Add((targetId, name));
            if (!Result.Ok) return Result;
            var index = _recipes.TargetList.FindIndex(t => t.Id == targetId);
            _recipes.TargetList[index] = _recipes.TargetList[index] with { Name = name };
            _recipes.Stamp += "x";
            return Result;
        }
    }

    static (WorkbenchController Ctrl, FakeWorkbenchRecipes Recipes, FakeRename Rename, List<RenameRequest> Requests) Make()
    {
        var recipes = FakeWorkbenchRecipes.ForRename();
        var rename = new FakeRename(recipes);
        var ctrl = new WorkbenchController(recipes, rename);
        var requests = new List<RenameRequest>();
        ctrl.RenameRequested += requests.Add;
        return (ctrl, recipes, rename, requests);
    }

    [Fact]
    public void Favourite_on_an_item_asks_the_host_for_a_prompt_seeded_with_the_current_name()
    {
        var (ctrl, _, _, requests) = Make();

        Assert.True(ctrl.Handle(MenuInputAction.Favourite));

        var request = Assert.Single(requests);
        Assert.Equal(WorkbenchController.RenameTitle, request.Title);
        Assert.Equal(WorkbenchController.RenamePrompt, request.Prompt);
        Assert.Equal("Rifle", request.Model.Value);
        Assert.Equal(12, request.Model.MaxLength);
    }

    [Fact]
    public void The_prompt_model_applies_the_rename_validator()
    {
        var (ctrl, _, _, requests) = Make();
        ctrl.Handle(MenuInputAction.Favourite);
        var model = requests.Single().Model;

        Assert.True(model.Validity.IsValid);
        model.Insert("!");

        Assert.False(model.Validity.IsValid);
        Assert.Equal("No bangs.", model.Validity.Message);
    }

    [Fact]
    public void The_rename_hint_shows_only_while_the_selected_item_can_be_renamed()
    {
        var (ctrl, _, _, _) = Make();

        Assert.Equal("Rename", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Favourite).Label);

        ctrl.Handle(MenuInputAction.Down);

        Assert.False(ctrl.CanRenameSelected);
        Assert.DoesNotContain(ctrl.Hints, hint => hint.Action == MenuInputAction.Favourite);
    }

    [Fact]
    public void An_item_that_cannot_be_renamed_raises_no_request()
    {
        var (ctrl, _, _, requests) = Make();
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Empty(requests);
    }

    [Fact]
    public void A_confirmed_name_is_trimmed_applied_and_shown_in_the_list()
    {
        var (ctrl, _, rename, requests) = Make();
        ctrl.Handle(MenuInputAction.Favourite);

        requests.Single().Complete("  Blaster ");

        Assert.Equal(("t1", "Blaster"), Assert.Single(rename.Renames));
        Assert.Equal(new[] { "Blaster", "Pistol" }, WorkshopTestHelpers.RowTexts(ctrl.List));
        Assert.Equal(WorkbenchController.RenamedText, ctrl.Message);
    }

    [Fact]
    public void Cancelling_an_empty_name_or_the_same_name_changes_nothing()
    {
        var (ctrl, _, rename, requests) = Make();
        ctrl.Handle(MenuInputAction.Favourite);
        requests.Single().Complete(null);

        ctrl.Handle(MenuInputAction.Favourite);
        requests.Last().Complete("   ");

        ctrl.Handle(MenuInputAction.Favourite);
        requests.Last().Complete(" Rifle ");

        Assert.Empty(rename.Renames);
        Assert.Equal(string.Empty, ctrl.Message);
    }

    [Fact]
    public void A_prompt_result_counts_once()
    {
        var (ctrl, _, rename, requests) = Make();
        ctrl.Handle(MenuInputAction.Favourite);
        var request = requests.Single();

        request.Complete("First");
        request.Complete("Second");

        Assert.Equal(("t1", "First"), Assert.Single(rename.Renames));
    }

    [Fact]
    public void A_failed_rename_shows_the_reason_and_keeps_the_old_name()
    {
        var (ctrl, _, rename, requests) = Make();
        rename.Result = new ActionResult(false, "Name taken.");
        ctrl.Handle(MenuInputAction.Favourite);

        requests.Single().Complete("Blaster");

        Assert.Equal("Name taken.", ctrl.Message);
        Assert.Equal(new[] { "Rifle", "Pistol" }, WorkshopTestHelpers.RowTexts(ctrl.List));
    }

    [Fact]
    public void A_failed_rename_without_a_reason_uses_the_standard_failure_text()
    {
        var (ctrl, _, rename, requests) = Make();
        rename.Result = new ActionResult(false);
        ctrl.Handle(MenuInputAction.Favourite);

        requests.Single().Complete("Blaster");

        Assert.Equal(WorkbenchController.FailedText, ctrl.Message);
    }

    [Fact]
    public void An_item_that_vanished_before_the_prompt_closed_says_it_changed()
    {
        var (ctrl, recipes, rename, requests) = Make();
        ctrl.Handle(MenuInputAction.Favourite);
        recipes.TargetList.RemoveAt(0);

        requests.Single().Complete("Blaster");

        Assert.Empty(rename.Renames);
        Assert.Equal(WorkbenchController.ChangedText, ctrl.Message);
    }

    [Fact]
    public void Without_a_rename_service_there_is_no_hint_and_no_request()
    {
        var ctrl = new WorkbenchController(FakeWorkbenchRecipes.ForRename());
        var requests = new List<RenameRequest>();
        ctrl.RenameRequested += requests.Add;

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.False(ctrl.CanRenameSelected);
        Assert.DoesNotContain(ctrl.Hints, hint => hint.Action == MenuInputAction.Favourite);
        Assert.Empty(requests);
    }

    [Fact]
    public void Rename_is_not_offered_once_inside_an_item()
    {
        var (ctrl, _, _, requests) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Equal(WorkbenchView.Slots, ctrl.View);
        Assert.False(ctrl.CanRenameSelected);
        Assert.Empty(requests);
    }

    [Fact]
    public void With_no_host_listening_the_request_is_refused_with_a_blocked_sound()
    {
        var recipes = FakeWorkbenchRecipes.ForRename();
        var ctrl = new WorkbenchController(recipes, new FakeRename(recipes));
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;

        Assert.True(ctrl.Handle(MenuInputAction.Favourite));

        Assert.Equal(new[] { "menu.blocked" }, sounds);
    }

    [Fact]
    public void A_rename_service_that_throws_on_the_can_rename_check_hides_the_hint()
    {
        var (ctrl, _, rename, requests) = Make();
        rename.Throw = true;

        Assert.False(ctrl.CanRenameSelected);
        Assert.DoesNotContain(ctrl.Hints, hint => hint.Action == MenuInputAction.Favourite);
        ctrl.Handle(MenuInputAction.Favourite);

        Assert.Empty(requests);
    }

    [Fact]
    public void A_rename_service_that_throws_when_reading_the_name_reports_a_failure_and_raises_no_request()
    {
        var (ctrl, _, rename, requests) = Make();
        rename.ThrowCurrent = true;

        Assert.True(ctrl.Handle(MenuInputAction.Favourite));

        Assert.Empty(requests);
        Assert.Equal(WorkbenchController.FailedText, ctrl.Message);
    }

    [Fact]
    public void A_rename_service_that_throws_on_rename_reports_a_failure_and_keeps_the_old_name()
    {
        var (ctrl, _, rename, requests) = Make();
        ctrl.Handle(MenuInputAction.Favourite);
        rename.Throw = true;

        requests.Single().Complete("Blaster");

        Assert.Equal(WorkbenchController.FailedText, ctrl.Message);
        Assert.Equal(new[] { "Rifle", "Pistol" }, WorkshopTestHelpers.RowTexts(ctrl.List));
    }

    [Fact]
    public void A_validator_that_throws_makes_the_prompt_invalid_instead_of_crashing()
    {
        var (ctrl, _, rename, requests) = Make();
        ctrl.Handle(MenuInputAction.Favourite);
        var model = requests.Single().Model;
        rename.Throw = true;

        Assert.False(model.Validity.IsValid);
        Assert.Equal(WorkbenchController.FailedText, model.Validity.Message);
    }
}

public class WorkbenchControllerEdgeTests
{
    static (WorkbenchController Ctrl, FakeWorkbenchRecipes Recipes) Make()
    {
        var recipes = FakeWorkbenchRecipes.ForEdge();
        return (new WorkbenchController(recipes), recipes);
    }

    static void Press(WorkbenchController ctrl, params MenuInputAction[] actions)
    {
        foreach (var action in actions) ctrl.Handle(action);
    }

    static (string, LineTone)[] Lines(WorkbenchController ctrl) => ctrl.DetailLines.Select(line => (line.Text, line.Tone)).ToArray();

    [Fact]
    public void A_craft_that_replaces_the_target_returns_to_the_target_list_instead_of_an_empty_options_list()
    {
        var (ctrl, recipes) = Make();
        recipes.OnCraft = () =>
        {
            recipes.TargetList.Clear();
            recipes.TargetList.Add(new WorkbenchTarget("t2", "Rifle (long)"));
            recipes.Stamp = "2";
        };
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(WorkbenchView.Targets, ctrl.View);
        Assert.Equal("Rifle (long)", ctrl.List.RowText(0));
        Assert.Equal(WorkbenchController.DoneText, ctrl.Message);
    }

    [Theory]
    [InlineData(WorkbenchOptionState.Available, "")]
    [InlineData(WorkbenchOptionState.Installed, "Installed")]
    [InlineData(WorkbenchOptionState.LackingMaterials, "Lacking materials")]
    [InlineData(WorkbenchOptionState.PerkRequired, "Perk required")]
    [InlineData(WorkbenchOptionState.Unavailable, "Unavailable")]
    public void Every_option_state_has_its_word_and_available_has_none(WorkbenchOptionState state, string expected)
    {
        Assert.Equal(expected, WorkbenchController.StateWord(state));
    }

    [Fact]
    public void The_header_grows_with_each_level()
    {
        var (ctrl, _) = Make();
        var headers = new List<string> { ctrl.Header };

        foreach (var _ in new[] { 1, 2, 3 })
        {
            ctrl.Handle(MenuInputAction.Accept);
            headers.Add(ctrl.Header);
        }

        Assert.Equal(new[] { string.Empty, "Rifle", "Rifle > Barrel", "Rifle > Barrel > Long" }, headers);
    }

    [Fact]
    public void The_hints_change_with_the_level()
    {
        var (ctrl, _) = Make();
        var targets = ctrl.Hints.ToArray();
        ctrl.Handle(MenuInputAction.Accept);
        var slots = ctrl.Hints.ToArray();
        ctrl.Handle(MenuInputAction.Accept);
        var options = ctrl.Hints.ToArray();
        ctrl.Handle(MenuInputAction.Accept);
        var confirm = ctrl.Hints.ToArray();

        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Select"), new MenuHint(MenuInputAction.Back, "Close") }, targets);
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Select"), new MenuHint(MenuInputAction.Back, "Back") }, slots);
        Assert.Equal(
            new[] { new MenuHint(MenuInputAction.Accept, "Select"), new MenuHint(MenuInputAction.Compare, "Tag for search"), new MenuHint(MenuInputAction.Back, "Back") },
            options);
        Assert.Equal(new[] { new MenuHint(MenuInputAction.Accept, "Apply"), new MenuHint(MenuInputAction.Back, "Cancel") }, confirm);
    }

    [Fact]
    public void A_blank_apply_verb_falls_back_to_apply()
    {
        var (ctrl, recipes) = Make();
        recipes.ApplyVerb = "   ";

        Assert.Equal(WorkbenchController.DefaultVerb, ctrl.Verb);
    }

    [Fact]
    public void A_rejected_craft_with_no_reason_says_it_failed()
    {
        var (ctrl, recipes) = Make();
        recipes.Result = new ActionResult(false);
        var rejected = new List<string>();
        ctrl.CraftRejected += rejected.Add;
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(new[] { WorkbenchController.FailedText }, rejected);
        Assert.Equal(WorkbenchController.FailedText, ctrl.Message);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
    }

    [Fact]
    public void A_craft_that_throws_does_not_leave_the_bench_locked()
    {
        var (ctrl, recipes) = Make();
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept);
        recipes.CraftThrows = true;

        Assert.Throws<InvalidOperationException>(() => ctrl.Handle(MenuInputAction.Accept));
        recipes.CraftThrows = false;
        ctrl.Handle(MenuInputAction.Back);

        Assert.Equal(WorkbenchView.Options, ctrl.View);
    }

    [Fact]
    public void Moving_in_the_confirmation_is_not_handled()
    {
        var (ctrl, _) = Make();
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.False(ctrl.Handle(MenuInputAction.Down));
    }

    [Fact]
    public void Going_back_from_the_confirmation_keeps_the_option_selected_and_a_finished_bench_ignores_input()
    {
        var (ctrl, _) = Make();
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Down, MenuInputAction.Accept, MenuInputAction.Back);

        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal("o2", ctrl.Rows.Selected!.Key);

        Press(ctrl, MenuInputAction.Back, MenuInputAction.Back, MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
        Assert.False(ctrl.Handle(MenuInputAction.Accept));
    }

    [Fact]
    public void A_slot_that_disappears_sends_the_bench_back_to_the_slots()
    {
        var (ctrl, recipes) = Make();
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept);
        recipes.SlotList.Clear();
        recipes.Stamp = "2";

        ctrl.Tick(0.1);

        Assert.Equal(WorkbenchView.Slots, ctrl.View);
        Assert.Equal(new[] { (WorkbenchController.EmptyText, LineTone.Muted) }, Lines(ctrl));
    }

    [Fact]
    public void An_option_that_disappears_while_confirming_sends_the_bench_back_to_the_options()
    {
        var (ctrl, recipes) = Make();
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept);
        recipes.OptionList.RemoveAt(0);
        recipes.Stamp = "2";

        ctrl.Tick(0.1);

        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(WorkbenchController.ChangedText, ctrl.Message);
        Assert.Equal(new[] { "Short" }, WorkshopTestHelpers.RowTexts(ctrl.List));
    }

    [Fact]
    public void An_option_with_no_requirements_has_no_needs_heading()
    {
        var (ctrl, recipes) = Make();
        recipes.Needs.Clear();
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(new[] { ("Long", LineTone.Heading) }, Lines(ctrl));
    }

    [Fact]
    public void An_installed_option_shows_its_state_in_the_detail_before_the_needs()
    {
        var (ctrl, recipes) = Make();
        recipes.States["o1"] = WorkbenchOptionState.Installed;
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(
            new[] { ("Long", LineTone.Heading), ("Installed", LineTone.Bad), ("Needs", LineTone.Heading), ("Steel 2/4 short", LineTone.Bad) },
            Lines(ctrl));
    }

    [Fact]
    public void Having_exactly_enough_of_a_material_is_not_short_and_reads_normal()
    {
        var (ctrl, recipes) = Make();
        recipes.Have = 4;
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(
            new[] { ("Apply Long?", LineTone.Heading), ("Needs", LineTone.Heading), ("Steel 4/4", LineTone.Normal) },
            Lines(ctrl));
    }

    [Fact]
    public void A_slot_with_nothing_installed_shows_no_detail()
    {
        var (ctrl, _) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Empty(ctrl.DetailLines);
    }

    [Fact]
    public void A_successful_craft_keeps_the_crafted_option_selected()
    {
        var (ctrl, _) = Make();
        Press(ctrl, MenuInputAction.Accept, MenuInputAction.Accept, MenuInputAction.Down, MenuInputAction.Accept, MenuInputAction.Accept);

        Assert.Equal(WorkbenchController.DoneText, ctrl.Message);
        Assert.Equal("o2", ctrl.Rows.Selected!.Key);
    }

    [Fact]
    public void The_bench_needs_its_recipes()
    {
        Assert.Throws<ArgumentNullException>(() => new WorkbenchController(null!));
    }
}

public class AttachParentSlotsRowsTests
{
    const string Item = "000800:Fallout4.esm";
    const string Barrel = "000B01:Fallout4.esm";
    const string Sight = "000B02:Fallout4.esm";

    static FakeRecordReader Reader(string signature, string path, params string[] slots)
    {
        var reader = new FakeRecordReader();
        reader.Add(Item, signature).Lists[path] = slots;
        return reader;
    }

    [Fact]
    public void AWeaponReadsItsSlotsFromTheWeaponRowInStoredOrder()
    {
        Assert.Equal(new[] { Sight, Barrel }, RecordRows.AttachParentSlots(Reader("WEAP", "WEAP\\AttachParentSlots", Sight, Barrel), Item));
    }

    [Fact]
    public void ArmorReadsItsSlotsFromTheArmorRow()
    {
        Assert.Equal(new[] { Barrel }, RecordRows.AttachParentSlots(Reader("ARMO", "ARMO\\AttachParentSlots", Barrel), Item));
    }

    [Fact]
    public void ARowOfTheOtherSignatureIsNotRead()
    {
        Assert.Empty(RecordRows.AttachParentSlots(Reader("WEAP", "ARMO\\AttachParentSlots", Barrel), Item));
    }

    [Fact]
    public void NullAndEmptyLinksAreDropped()
    {
        Assert.Equal(new[] { Barrel }, RecordRows.AttachParentSlots(Reader("WEAP", "WEAP\\AttachParentSlots", "", "000000:Fallout4.esm", Barrel), Item));
    }

    [Fact]
    public void AnotherSignatureAnEmptyRowOrAMissingRecordHasNoSlots()
    {
        Assert.Empty(RecordRows.AttachParentSlots(Reader("NPC_", "NPC_\\AttachParentSlots", Barrel), Item));
        Assert.Empty(RecordRows.AttachParentSlots(Reader("WEAP", "WEAP\\AttachParentSlots"), Item));
        Assert.Empty(RecordRows.AttachParentSlots(new FakeRecordReader(), Item));
    }

    [Fact]
    public void ModSlotsResolveRawWordsAndDropNullUnparsableAndUnresolved()
    {
        const string Mod = "000900:Fallout4.esm";
        var reader = new FakeRecordReader();
        var record = reader.Add(Mod, "OMOD");
        record.Lists["OMOD\\AttachParentSlot"] = ["2817", "0", "x", "-1", "9999", "2818"];
        record.RawForms[2817] = Barrel;
        record.RawForms[2818] = Sight;
        record.RawForms[0] = "000000:Fallout4.esm";
        Assert.Equal(new[] { Barrel, Sight }, RecordRows.ModAttachParentSlots(reader, Mod));
        Assert.Empty(RecordRows.ModAttachParentSlots(reader, "000901:Fallout4.esm"));
        Assert.Empty(RecordRows.ModAttachParentSlots(new FakeRecordReader { Records = { [Mod] = new FakeRecord { Signature = "OMOD" } } }, Mod));
    }
}

public class BenchRulesTests
{
    const string IgnoreKeyword = "000100:Fallout4.esm";
    const string PieceKeyword = "000101:Fallout4.esm";
    const string ChemKeyword = "000102:Fallout4.esm";
    const string CookingKeyword = "000103:Fallout4.esm";
    const string OtherKeyword = "000104:Fallout4.esm";
    const string Torso = "000A01:Fallout4.esm";
    const string Vest = "000A02:Fallout4.esm";
    const string Mod = "000B01:Fallout4.esm";
    const string Slot = "000C01:Fallout4.esm";
    const string Steel = "000D01:Fallout4.esm";
    const string Wire = "000D02:Fallout4.esm";
    const string Recipe = "000E01:Fallout4.esm";
    const string Examine = "000F01:Fallout4.esm";
    const string ChemLoop = "000F02:Fallout4.esm";
    const string CookLoop = "000F03:Fallout4.esm";
    const string SteelSound = "000F04:Fallout4.esm";
    const string WireSound = "000F05:Fallout4.esm";
    const string Armor = "1330467393";

    static void DefaultObject(FakeRecordReader reader, string id, string editorId, string target) =>
        reader.Add(id, "DFOB", editorId).Scalars["DFOB\\Object"] = target;

    static FakeRecordReader Data()
    {
        var reader = new FakeRecordReader();
        DefaultObject(reader, "001001:Fallout4.esm", "IgnoreWorkbenchDataKeyword_DO", IgnoreKeyword);
        DefaultObject(reader, "001002:Fallout4.esm", "PowerArmorArmorKeyword_DO", PieceKeyword);
        DefaultObject(reader, "001003:Fallout4.esm", "WorkbenchChemlabKeyword_DO", ChemKeyword);
        DefaultObject(reader, "001004:Fallout4.esm", "WorkbenchCookingKeyword_DO", CookingKeyword);
        DefaultObject(reader, "001005:Fallout4.esm", "CraftingLoopSound_Examine_DO", Examine);
        DefaultObject(reader, "001006:Fallout4.esm", "CraftingLoopSound_Chemlab_DO", ChemLoop);
        DefaultObject(reader, "001007:Fallout4.esm", "CraftingLoopSound_Cooking_DO", CookLoop);
        reader.Add(Examine, "SNDR", "UIModsBuildPartLPM");
        reader.Add(ChemLoop, "SNDR", "UICookingChemsLPM");
        reader.Add(CookLoop, "SNDR", "UICookingCookLPM");
        reader.Add(SteelSound, "SNDR", "SteelCraft");
        reader.Add(WireSound, "SNDR", "WireCraft");
        reader.Add(Steel, "CMPO", "c_Steel").Links["CUSD"] = [SteelSound];
        reader.Add(Wire, "CMPO", "c_Wire").Links["CUSD"] = [WireSound];
        return reader;
    }

    static (FakeRecordReader Reader, PlayerItems Items) PowerArmorWorld()
    {
        var reader = Data();
        reader.Add(Torso, "ARMO", name: "Torso").Links["KWDA"] = [PieceKeyword];
        reader.Add(Vest, "ARMO", name: "Vest").Links["KWDA"] = [OtherKeyword];
        reader.Add(Slot, "KYWD", "ap_Torso");
        var mod = reader.Add(Mod, "OMOD", name: "Plating");
        mod.Scalars["OMOD\\FormType"] = Armor;
        mod.Scalars["OMOD\\AttachPoint"] = Slot;
        var cobj = reader.AddRecipe(Recipe, Mod, "000F01:Fallout4.esm", [], (Steel, 1));
        cobj.Recipe = cobj.Recipe! with { Bench = null };
        reader.Records[Torso].Lists["ARMO\\AttachParentSlots"] = [Slot];
        reader.Records[Vest].Lists["ARMO\\AttachParentSlots"] = [Slot];
        var items = new PlayerItems();
        items.Add(Steel, 5);
        items.Add(Torso, 1);
        items.Add(Vest, 1);
        return (reader, items);
    }

    [Fact]
    public void The_ignore_keyword_makes_a_furniture_a_non_bench()
    {
        var reader = Data();
        Assert.Null(BenchRules.EffectiveType(reader, BenchKinds.PowerArmor, [IgnoreKeyword], false));
        Assert.Null(BenchRules.EffectiveType(reader, BenchKinds.Weapons, [OtherKeyword, IgnoreKeyword], false));
        Assert.Equal(BenchKinds.PowerArmor, BenchRules.EffectiveType(reader, BenchKinds.PowerArmor, [OtherKeyword], false));
    }

    [Fact]
    public void A_power_armor_frame_is_not_a_bench_but_a_frame_flagged_armor_bench_is_unchanged()
    {
        var reader = Data();
        Assert.Null(BenchRules.EffectiveType(reader, BenchKinds.PowerArmor, [], true));
        Assert.Equal(BenchKinds.Armor, BenchRules.EffectiveType(reader, BenchKinds.Armor, [], true));
        Assert.Null(BenchRules.EffectiveType(reader, null, [], false));
    }

    [Fact]
    public void An_unresolved_ignore_object_changes_nothing()
    {
        var reader = new FakeRecordReader();
        Assert.Equal(BenchKinds.PowerArmor, BenchRules.EffectiveType(reader, BenchKinds.PowerArmor, [IgnoreKeyword], false));
    }

    [Fact]
    public void Only_a_power_armor_bench_has_a_piece_keyword_and_an_unresolved_one_fails_closed()
    {
        Assert.Equal(PieceKeyword, BenchRules.PieceKeyword(Data(), BenchKinds.PowerArmor));
        Assert.Null(BenchRules.PieceKeyword(Data(), BenchKinds.Armor));
        Assert.Null(BenchRules.PieceKeyword(Data(), null));
        Assert.Equal(string.Empty, BenchRules.PieceKeyword(new FakeRecordReader(), BenchKinds.PowerArmor));
    }

    [Fact]
    public void A_power_armor_bench_targets_only_pieces_with_the_keyword_and_mods_them()
    {
        var (reader, items) = PowerArmorWorld();
        var bench = new RecordBenchRecipes(reader, items, [], "Power Armor Station", null, BenchKinds.PowerArmor, BenchRules.PieceKeyword(reader, BenchKinds.PowerArmor));
        Assert.Equal(["Torso"], bench.Targets.Select(t => t.Name));
        var torso = bench.Targets.Single().Id;
        Assert.True(bench.Craft(torso, "ap_Torso", Recipe).Ok);
        Assert.Equal(1, items.CountOf(Torso, new ItemState(new[] { Mod })));
    }

    [Fact]
    public void An_armor_bench_still_targets_every_armor_item()
    {
        var (reader, items) = PowerArmorWorld();
        var bench = new RecordBenchRecipes(reader, items, [], "Armor Workbench", null, BenchKinds.Armor, BenchRules.PieceKeyword(reader, BenchKinds.Armor));
        Assert.Equal(["Torso", "Vest"], bench.Targets.Select(t => t.Name));
    }

    [Fact]
    public void A_power_armor_bench_with_an_unresolved_piece_keyword_lists_no_targets()
    {
        var (reader, items) = PowerArmorWorld();
        var bench = new RecordBenchRecipes(reader, items, [], "Power Armor Station", null, BenchKinds.PowerArmor, string.Empty);
        Assert.Empty(bench.Targets);
    }

    [Fact]
    public void A_robot_bench_has_a_notice_and_no_other_type_does()
    {
        Assert.Equal(BenchKinds.RobotNotice, BenchRules.Notice(BenchKinds.RobotMod));
        foreach (var other in new int?[] { null, 0, 1, 2, 5, 7, 8 }) Assert.Null(BenchRules.Notice(other));
    }

    [Theory]
    [InlineData(BenchKinds.Weapons)]
    [InlineData(BenchKinds.Armor)]
    [InlineData(BenchKinds.PowerArmor)]
    public void A_weapon_armor_or_power_armor_bench_plays_the_examine_loop(int type) =>
        Assert.Equal(["UIModsBuildPartLPM"], BenchSounds.Resolve(Data(), type, [OtherKeyword], []));

    [Fact]
    public void A_chem_or_cooking_keyword_picks_its_own_loop_before_the_type()
    {
        var reader = Data();
        Assert.Equal(["UICookingChemsLPM"], BenchSounds.Resolve(reader, BenchKinds.Weapons, [ChemKeyword], []));
        Assert.Equal(["UICookingCookLPM"], BenchSounds.Resolve(reader, null, [CookingKeyword], []));
    }

    [Fact]
    public void A_bench_that_matches_nothing_and_a_robot_bench_stay_silent()
    {
        var reader = Data();
        Assert.Empty(BenchSounds.Resolve(reader, null, [OtherKeyword], []));
        Assert.Empty(BenchSounds.Resolve(reader, 1, [], []));
        Assert.Empty(BenchSounds.Resolve(reader, BenchKinds.RobotMod, [], []));
    }

    [Fact]
    public void A_loop_object_that_does_not_resolve_to_a_sound_is_silent()
    {
        var reader = Data();
        reader.Records[Examine] = new FakeRecord { Signature = "MISC", EditorId = "NotASound" };
        Assert.Empty(BenchSounds.Resolve(reader, BenchKinds.Armor, [], []));
        Assert.Empty(BenchSounds.Resolve(new FakeRecordReader(), BenchKinds.Armor, [], []));
    }

    [Fact]
    public void The_craft_sound_can_be_turned_off()
    {
        var settings = new BenchSettings { PlayCraftSound = false };
        Assert.Empty(BenchSounds.Resolve(Data(), BenchKinds.Armor, [], [], settings));
        Assert.Equal(["SteelCraft"], BenchSounds.Resolve(Data(), BenchKinds.Armor, [], [Steel], settings));
    }

    [Fact]
    public void By_default_only_the_first_component_use_sound_plays_after_the_craft_sound()
    {
        Assert.Equal(["UIModsBuildPartLPM", "SteelCraft"], BenchSounds.Resolve(Data(), BenchKinds.Armor, [], [Steel, Wire]));
    }

    [Fact]
    public void The_component_sound_count_is_a_setting_and_repeats_and_non_sounds_are_skipped()
    {
        var reader = Data();
        var settings = new BenchSettings { MaxComponentSounds = 2 };
        Assert.Equal(["UIModsBuildPartLPM", "SteelCraft", "WireCraft"], BenchSounds.Resolve(reader, BenchKinds.Armor, [], [Steel, Steel, Wire], settings));
        reader.Records[Steel].Links["CUSD"] = [Torso];
        Assert.Equal(["UIModsBuildPartLPM", "WireCraft"], BenchSounds.Resolve(reader, BenchKinds.Armor, [], [Steel, Wire], new BenchSettings { MaxComponentSounds = 2 }));
        Assert.Equal(["UIModsBuildPartLPM"], BenchSounds.Resolve(reader, BenchKinds.Armor, [], [Steel, Wire], new BenchSettings { MaxComponentSounds = 0 }));
    }

    [Fact]
    public void A_craft_rewards_xp_from_the_component_values_and_nothing_without_the_settings()
    {
        var (reader, items) = PowerArmorWorld();
        reader.Records[Steel].Scalars["CMPO\\AutoCalcValue"] = "100";
        var bench = new RecordBenchRecipes(reader, items, [], "Power Armor Station", null, BenchKinds.PowerArmor, PieceKeyword);
        var rewards = new List<int>();
        bench.Rewarded += rewards.Add;
        Assert.True(bench.Craft(bench.Targets.Single().Id, "ap_Torso", Recipe).Ok);
        Assert.Empty(rewards);

        Setting(reader, "000E10:Fallout4.esm", "fWorkbenchExperienceBase", "2");
        Setting(reader, "000E11:Fallout4.esm", "fWorkbenchExperienceMult", "0.1");
        Setting(reader, "000E12:Fallout4.esm", "fWorkbenchExperienceMax", "50");
        Assert.True(bench.Craft(bench.Targets.Single().Id, RecordBenchRecipes.DetachSlot, RecordBenchRecipes.DetachPrefix + Mod).Ok);
        Assert.Empty(rewards);
        Assert.True(bench.Craft(bench.Targets.Single().Id, "ap_Torso", Recipe).Ok);
        Assert.Equal([12], rewards);
        Assert.Equal(1, CraftingXp.Of(1, 0f, 0.001f, 10f, 1));
    }

    static void Setting(FakeRecordReader reader, string id, string editorId, string value) =>
        reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, 2)]
    [InlineData(1, 1, 2)]
    [InlineData(1000, 1, 10)]
    [InlineData(1000, 0, 10)]
    public void Xp_is_clamped_and_a_worthless_bench_craft_gives_none(long value, int floor, int expected) =>
        Assert.Equal(expected, CraftingXp.Of(value, 2f, 0.15f, 10f, floor));

    [Fact]
    public void A_craft_reports_its_component_ids_once_and_a_detach_or_failed_craft_reports_nothing()
    {
        var (reader, items) = PowerArmorWorld();
        var bench = new RecordBenchRecipes(reader, items, [], "Power Armor Station", null, BenchKinds.PowerArmor, PieceKeyword);
        var crafted = new List<IReadOnlyList<string>>();
        bench.Crafted += crafted.Add;
        var torso = bench.Targets.Single().Id;
        Assert.True(bench.Craft(torso, "ap_Torso", Recipe).Ok);
        Assert.Equal([[Steel]], crafted);
        var modded = bench.Targets.Single().Id;
        Assert.True(bench.Craft(modded, RecordBenchRecipes.DetachSlot, RecordBenchRecipes.DetachPrefix + Mod).Ok);
        Assert.False(bench.Craft(bench.Targets.Single().Id, "ap_Torso", "missing").Ok);
        Assert.Single(crafted);
    }
}

public class BenchTypeTests
{
    const string Rifle = "000A01:Fallout4.esm";
    const string Vest = "000A02:Fallout4.esm";
    const string Pistol = "000A03:Fallout4.esm";
    const string Barrel = "000B01:Fallout4.esm";
    const string Sight = "000B02:Fallout4.esm";
    const string Plate = "000B03:Fallout4.esm";
    const string Grip = "000B04:Fallout4.esm";
    const string BarrelSlot = "000C01:Fallout4.esm";
    const string SightSlot = "000C02:Fallout4.esm";
    const string Steel = "000D01:Fallout4.esm";
    const string BarrelRecipe = "000E01:Fallout4.esm";
    const string SightRecipe = "000E02:Fallout4.esm";
    const string PlateRecipe = "000E03:Fallout4.esm";
    const string GripRecipe = "000E04:Fallout4.esm";
    const string BarrelLoose = "000B11:Fallout4.esm";
    const string GripLoose = "000B12:Fallout4.esm";
    const string ReceiverSlot = "000C03:Fallout4.esm";
    const string Receiver = "000B05:Fallout4.esm";
    const string ReceiverRecipe = "000E05:Fallout4.esm";
    const string SlotsPath = "OMOD\\AttachParentSlot";
    const uint BarrelSlotWord = 0xC01;
    const string Weapon = "1346454871";
    const string Armor = "1330467393";

    static void Mod(FakeRecordReader reader, string mod, string recipe, string formType, string? slot, string? bench = null)
    {
        var record = reader.Add(mod, "OMOD", name: "Mod " + mod);
        record.Scalars["OMOD\\FormType"] = formType;
        if (slot is not null) record.Scalars["OMOD\\AttachPoint"] = slot;
        var cobj = reader.AddRecipe(recipe, mod, bench ?? "000F01:Fallout4.esm", [], (Steel, 1));
        if (bench is null) cobj.Recipe = cobj.Recipe! with { Bench = null };
    }

    static void Loose(FakeRecordReader reader, string mod, string loose)
    {
        reader.Records[mod].Scalars["OMOD\\LooseMod"] = loose;
        if (!loose.StartsWith("000000")) reader.Add(loose, "MISC", name: "Loose " + mod);
    }

    static (FakeRecordReader Reader, PlayerItems Items) World()
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Rifle").Lists["WEAP\\AttachParentSlots"] = [BarrelSlot, SightSlot];
        reader.Add(Pistol, "WEAP", name: "Pistol").Lists["WEAP\\AttachParentSlots"] = [SightSlot];
        reader.Add(Vest, "ARMO", name: "Vest").Lists["ARMO\\AttachParentSlots"] = [BarrelSlot];
        reader.Add(Steel, "MISC", name: "Steel");
        reader.Add(BarrelSlot, "KYWD", "ap_Gun_Barrel");
        reader.Add(SightSlot, "KYWD", "ap_Gun_Sights");
        Mod(reader, Barrel, BarrelRecipe, Weapon, BarrelSlot);
        Mod(reader, Sight, SightRecipe, Weapon, SightSlot);
        Mod(reader, Plate, PlateRecipe, Armor, BarrelSlot);
        var items = new PlayerItems();
        items.Add(Steel, 5);
        items.Add(Rifle, 1);
        items.Add(Pistol, 1);
        items.Add(Vest, 1);
        return (reader, items);
    }

    static string Target(RecordBenchRecipes bench, string id) => bench.Targets.Single(t => t.Id.StartsWith("item:" + id)).Id;

    [Fact]
    public void Only_weapons_armor_and_power_armor_benches_name_an_item_signature()
    {
        Assert.Equal("WEAP", BenchKinds.ItemSignature(2));
        Assert.Equal("ARMO", BenchKinds.ItemSignature(7));
        Assert.Equal("ARMO", BenchKinds.ItemSignature(8));
        foreach (var other in new int?[] { null, 0, 1, 3, 4, 5, 6, 9 }) Assert.Null(BenchKinds.ItemSignature(other));
    }

    [Fact]
    public void Mod_recipes_without_a_bench_keyword_are_listed_only_at_a_weapons_or_armor_bench()
    {
        var (reader, items) = World();
        Assert.Equal(0, new RecordBenchRecipes(reader, items, ["000F01:Fallout4.esm"], "Bench").RecipeCount);
        Assert.Equal(0, new RecordBenchRecipes(reader, items, [], "Bench", null, BenchKinds.RobotMod).RecipeCount);
        Assert.Equal(2, new RecordBenchRecipes(reader, items, [], "Bench", null, BenchKinds.Weapons).RecipeCount);
        Assert.Equal(1, new RecordBenchRecipes(reader, items, [], "Bench", null, BenchKinds.Armor).RecipeCount);
    }

    [Fact]
    public void A_weapons_bench_targets_only_weapons_and_omits_the_empty_bench_target()
    {
        var (reader, items) = World();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.Equal(["Rifle", "Pistol"], bench.Targets.Select(t => t.Name));
        Assert.DoesNotContain(bench.Targets, t => t.Id == RecordBenchRecipes.TargetId);
        var armor = new RecordBenchRecipes(reader, items, [], "Armor Workbench", null, BenchKinds.Armor);
        Assert.Equal(["Vest"], armor.Targets.Select(t => t.Name));
    }

    [Fact]
    public void A_mod_is_offered_only_for_items_whose_attach_slots_include_its_attach_point()
    {
        var (reader, items) = World();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        var rifle = Target(bench, Rifle);
        var pistol = Target(bench, Pistol);
        Assert.Equal(["ap_Gun_Barrel", "ap_Gun_Sights"], bench.SlotsOf(rifle).Select(s => s.Name));
        Assert.Equal(["ap_Gun_Sights"], bench.SlotsOf(pistol).Select(s => s.Name));
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(pistol, "ap_Gun_Barrel", BarrelRecipe));
        Assert.False(bench.Craft(pistol, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(5, items.CountOf(Steel));
    }

    [Fact]
    public void Crafting_a_mod_at_a_weapons_bench_attaches_it_to_one_copy_and_spends_the_components()
    {
        var (reader, items) = World();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        var rifle = Target(bench, Rifle);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(rifle, "ap_Gun_Barrel", BarrelRecipe));
        Assert.True(bench.Craft(rifle, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(4, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Barrel })));
    }

    [Fact]
    public void An_item_whose_attach_slots_cannot_be_read_gets_no_attach_point_mods()
    {
        var (reader, items) = World();
        reader.Records[Rifle].Lists.Clear();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.Empty(bench.SlotsOf(Target(bench, Rifle)));
    }

    [Fact]
    public void A_mod_with_no_attach_point_keeps_the_type_only_check()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, null);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        var pistol = Target(bench, Pistol);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(pistol, "Other", GripRecipe));
    }

    [Fact]
    public void A_keyword_bench_keeps_its_category_slots_and_the_type_only_mod_check()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot, bench: "000F01:Fallout4.esm");
        var bench = new RecordBenchRecipes(reader, items, ["000F01:Fallout4.esm"], "Keyword Bench");
        var pistol = Target(bench, Pistol);
        Assert.Equal(1, bench.RecipeCount);
        Assert.Equal(["Other"], bench.SlotsOf(pistol).Select(s => s.Name));
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(pistol, "Other", GripRecipe));
        Assert.Equal(["Rifle", "Pistol", "Vest"], bench.Targets.Skip(1).Select(t => t.Name));
    }

    [Fact]
    public void A_second_mod_for_the_same_attach_point_replaces_the_first()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        var modded = Target(bench, Rifle);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(modded, "ap_Gun_Barrel", GripRecipe));
        Assert.True(bench.Craft(modded, "ap_Gun_Barrel", GripRecipe).Ok);
        Assert.Equal(3, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Rifle));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Grip })));
    }

    [Fact]
    public void A_mod_for_another_attach_point_keeps_the_first()
    {
        var (reader, items) = World();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Sights", SightRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Barrel, Sight })));
    }

    [Fact]
    public void A_mod_with_no_attach_point_replaces_nothing()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, null);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.True(bench.Craft(Target(bench, Rifle), "Other", GripRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Barrel, Grip })));
    }

    [Fact]
    public void Removing_a_mod_returns_its_loose_item_and_a_replaced_mod_returns_its_own()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, BarrelLoose);
        Loose(reader, Grip, GripLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(0, items.CountOf(BarrelLoose));
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe).Ok);
        Assert.Equal(1, items.CountOf(BarrelLoose));
        Assert.Equal(0, items.CountOf(GripLoose));
        Assert.True(bench.Craft(Target(bench, Rifle), RecordBenchRecipes.DetachSlot, RecordBenchRecipes.DetachPrefix + Grip).Ok);
        Assert.Equal(1, items.CountOf(GripLoose));
        Assert.Equal(1, items.CountOf(BarrelLoose));
        Assert.Equal(1, items.CountOf(Rifle, ItemState.Plain));
    }

    [Fact]
    public void A_mod_with_no_loose_item_or_a_loose_item_that_does_not_exist_returns_nothing()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, "000000:Fallout4.esm");
        Loose(reader, Grip, GripLoose);
        reader.Records.Remove(GripLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.True(bench.Craft(Target(bench, Rifle), RecordBenchRecipes.DetachSlot, RecordBenchRecipes.DetachPrefix + Barrel).Ok);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe).Ok);
        Assert.True(bench.Craft(Target(bench, Rifle), RecordBenchRecipes.DetachSlot, RecordBenchRecipes.DetachPrefix + Grip).Ok);
        Assert.Equal(3, items.CountOf(Steel));
        Assert.Equal(4, items.Entries.Count);
        Assert.Equal(1, items.CountOf(Rifle, ItemState.Plain));
    }

    [Fact]
    public void A_recipe_with_another_bench_keyword_is_not_pulled_in_by_the_bench_type()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, SightSlot, bench: "000F02:Fallout4.esm");
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(Target(bench, Pistol), "ap_Gun_Sights", GripRecipe));
        Assert.Equal(2, bench.RecipeCount);
    }

    [Fact]
    public void A_failed_consume_reverses_the_transform_and_returns_no_loose_item()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, BarrelLoose);
        Loose(reader, Grip, GripLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        items.Remove(Steel, 4);
        var result = bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe);
        Assert.False(result.Ok);
        Assert.Equal(RecordBenchRecipes.LackingText, result.Reason);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Barrel })));
        Assert.Equal(0, items.CountOf(Rifle, new ItemState(new[] { Grip })));
        Assert.Equal(0, items.CountOf(BarrelLoose));
        Assert.Equal(0, items.CountOf(GripLoose));
    }

    [Fact]
    public void A_full_loose_mod_stack_keeps_the_installed_mod_and_materials()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, BarrelLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        var steel = items.CountOf(Steel);
        items.Add(BarrelLoose, int.MaxValue);

        var result = bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe);

        Assert.False(result.Ok);
        Assert.Equal(RecordBenchRecipes.NoRoomText, result.Reason);
        Assert.Equal(steel, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Barrel])));
        Assert.Equal(int.MaxValue, items.CountOf(BarrelLoose));
    }

    [Fact]
    public void A_replacing_craft_returns_the_replaced_loose_mod_once()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, BarrelLoose);
        Loose(reader, Grip, GripLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(0, items.CountOf(BarrelLoose));
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe).Ok);
        Assert.Equal(1, items.CountOf(BarrelLoose));
        Assert.Equal(0, items.CountOf(GripLoose));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Grip })));
        Assert.Equal(3, items.CountOf(Steel));
    }

    [Fact]
    public void A_replacing_craft_returns_the_previous_mod_loose_item_not_the_new_one()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, BarrelLoose);
        Loose(reader, Grip, GripLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe).Ok);
        Assert.Equal(1, items.CountOf(BarrelLoose));
        Assert.Equal(0, items.CountOf(GripLoose));
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(0, items.CountOf(BarrelLoose));
        Assert.Equal(1, items.CountOf(GripLoose));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Barrel })));
    }

    [Fact]
    public void A_failed_craft_leaves_every_item_count_unchanged()
    {
        var (reader, items) = World();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        items.Remove(Steel, 5);
        var before = (items.CountOf(Steel), items.CountOf(Rifle), items.CountOf(Pistol), items.CountOf(Vest), items.Entries.Count);
        Assert.False(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(before, (items.CountOf(Steel), items.CountOf(Rifle), items.CountOf(Pistol), items.CountOf(Vest), items.Entries.Count));
        Assert.Equal(1, items.CountOf(Rifle, ItemState.Plain));
        Assert.Equal(0, items.CountOf(Rifle, new ItemState(new[] { Barrel })));
    }

    static void Offers(FakeRecordReader reader, string mod, params string[] words)
    {
        var record = reader.Records[mod];
        record.Lists[SlotsPath] = words;
        record.RawForms[BarrelSlotWord] = BarrelSlot;
    }

    static (FakeRecordReader Reader, PlayerItems Items) ReceiverWorld()
    {
        var (reader, items) = World();
        reader.Records[Rifle].Lists["WEAP\\AttachParentSlots"] = [ReceiverSlot];
        reader.Add(ReceiverSlot, "KYWD", "ap_Gun_Receiver");
        Mod(reader, Receiver, ReceiverRecipe, Weapon, ReceiverSlot);
        Offers(reader, Receiver, BarrelSlotWord.ToString());
        return (reader, items);
    }

    [Fact]
    public void A_mod_on_a_slot_only_another_mod_offers_needs_that_mod_attached()
    {
        var (reader, items) = ReceiverWorld();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        var rifle = Target(bench, Rifle);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(rifle, "ap_Gun_Barrel", BarrelRecipe));
        Assert.False(bench.Craft(rifle, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(5, items.CountOf(Steel));
        Assert.Equal(["ap_Gun_Receiver"], bench.SlotsOf(rifle).Select(s => s.Name));
        Assert.True(bench.Craft(rifle, "ap_Gun_Receiver", ReceiverRecipe).Ok);
        var modded = Target(bench, Rifle);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(modded, "ap_Gun_Barrel", BarrelRecipe));
        Assert.Contains("ap_Gun_Barrel", bench.SlotsOf(modded).Select(s => s.Name));
        Assert.True(bench.Craft(modded, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState(new[] { Barrel, Receiver })));
    }

    [Fact]
    public void A_mod_that_offers_its_own_attach_point_does_not_make_it_reachable_for_a_replacement()
    {
        var (reader, items) = World();
        reader.Records[Rifle].Lists["WEAP\\AttachParentSlots"] = [SightSlot];
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Offers(reader, Barrel, BarrelSlotWord.ToString());
        Assert.True(items.Transform(Rifle, ItemState.Plain, new ItemState(new[] { Barrel })));
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe));
    }

    [Fact]
    public void An_unreadable_slot_row_on_an_attached_mod_adds_no_slot()
    {
        var (reader, items) = ReceiverWorld();
        Assert.True(items.Transform(Rifle, ItemState.Plain, new ItemState(new[] { Receiver })));
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        reader.Records[Receiver].Lists.Remove(SlotsPath);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe));
        var unresolved = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Offers(reader, Receiver, "0", "x", "2818");
        Assert.Equal(WorkbenchOptionState.Unavailable, unresolved.StateOf(Target(unresolved, Rifle), "ap_Gun_Barrel", BarrelRecipe));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void FailedReplacementReadKeepsInstalledModAndPaymentUntilRetry(int failure)
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, BarrelLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        var steel = items.CountOf(Steel);
        reader.Failing.Add(failure switch
        {
            0 => Barrel + "|OMOD\\LooseMod",
            1 => BarrelLoose,
            _ => Barrel + "|OMOD\\AttachPoint",
        });

        Assert.False(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Barrel])));
        Assert.Equal(steel, items.CountOf(Steel));
        Assert.Equal(0, items.CountOf(BarrelLoose));

        reader.Failing.Clear();
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", GripRecipe).Ok);
        Assert.Equal(1, items.CountOf(BarrelLoose));
    }

    [Fact]
    public void FailedAttachedSlotReadDoesNotHideRecoveredSlotInTheSameMenu()
    {
        var (reader, items) = ReceiverWorld();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Receiver", ReceiverRecipe).Ok);
        var rifle = Target(bench, Rifle);
        reader.Failing.Add(Receiver + "|" + SlotsPath);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(rifle, "ap_Gun_Barrel", BarrelRecipe));
        reader.Failing.Clear();
        Assert.True(bench.Craft(rifle, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Barrel, Receiver])));
    }

    [Fact]
    public void Attaching_a_loose_mod_consumes_the_loose_item_without_spending_materials()
    {
        var (reader, items) = World();
        Loose(reader, Barrel, BarrelLoose);
        items.Add(BarrelLoose, 1);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        var rifle = Target(bench, Rifle);
        Assert.Contains(RecordBenchRecipes.AttachSlot, bench.SlotsOf(rifle).Select(s => s.Id));
        var option = Assert.Single(bench.OptionsOf(rifle, RecordBenchRecipes.AttachSlot));
        Assert.Equal(RecordBenchRecipes.AttachPrefix + BarrelLoose, option.Id);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(rifle, RecordBenchRecipes.AttachSlot, option.Id));
        Assert.Empty(bench.Requirements(rifle, RecordBenchRecipes.AttachSlot, option.Id));
        Assert.True(bench.Craft(rifle, RecordBenchRecipes.AttachSlot, option.Id).Ok);
        Assert.Equal(5, items.CountOf(Steel));
        Assert.Equal(0, items.CountOf(BarrelLoose));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Barrel])));
    }

    [Fact]
    public void Attaching_a_loose_mod_replaces_the_installed_mod_and_returns_its_loose_item()
    {
        var (reader, items) = World();
        Mod(reader, Grip, GripRecipe, Weapon, BarrelSlot);
        Loose(reader, Barrel, BarrelLoose);
        Loose(reader, Grip, GripLoose);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        items.Add(GripLoose, 1);
        var modded = Target(bench, Rifle);
        Assert.True(bench.Craft(modded, RecordBenchRecipes.AttachSlot, RecordBenchRecipes.AttachPrefix + GripLoose).Ok);
        Assert.Equal(4, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(BarrelLoose));
        Assert.Equal(0, items.CountOf(GripLoose));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Grip])));
    }

    [Fact]
    public void A_loose_mod_in_the_workshop_stash_can_be_attached_without_spending_materials()
    {
        var (reader, items) = World();
        Loose(reader, Barrel, BarrelLoose);
        var stash = new PlayerItems();
        stash.Add(BarrelLoose, 1);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", new RecordBenchOptions { BenchType = BenchKinds.Weapons, Stash = [stash] });
        Assert.True(bench.Craft(Target(bench, Rifle), RecordBenchRecipes.AttachSlot, RecordBenchRecipes.AttachPrefix + BarrelLoose).Ok);
        Assert.Equal(5, items.CountOf(Steel));
        Assert.Equal(0, stash.CountOf(BarrelLoose));
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Barrel])));
    }

    [Fact]
    public void Crafting_draws_materials_from_the_linked_workshop_stash_after_the_player_items()
    {
        var (reader, items) = World();
        items.Remove(Steel, 5);
        var stash = new PlayerItems();
        stash.Add(Steel, 2);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", new RecordBenchOptions { BenchType = BenchKinds.Weapons, Stash = [stash] });
        Assert.True(bench.Craft(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(0, items.CountOf(Steel));
        Assert.Equal(1, stash.CountOf(Steel));
    }

    [Fact]
    public void Renaming_an_item_shows_the_custom_name_and_survives_attach_and_detach()
    {
        var (reader, items) = World();
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons);
        var rifle = Target(bench, Rifle);
        Assert.True(bench.CanRename(rifle));
        Assert.Equal("Rifle", bench.CurrentName(rifle));
        Assert.Equal(RecordBenchRecipes.EmptyNameText, bench.Validate("  "));
        Assert.Equal(RecordBenchRecipes.LongNameText, bench.Validate(new string('x', RecordBenchRecipes.MaxCustomNameLength + 1)));
        Assert.False(bench.Rename(rifle, " ").Ok);
        Assert.True(bench.Rename(rifle, " Blaster ").Ok);
        var renamed = Target(bench, Rifle);
        Assert.Equal("Blaster", bench.CurrentName(renamed));
        Assert.StartsWith("Blaster", bench.Targets.Single(t => t.Id == renamed).Name);
        Assert.True(bench.Craft(renamed, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Barrel], customName: "Blaster")));
        var modded = Target(bench, Rifle);
        Assert.True(bench.Craft(modded, RecordBenchRecipes.DetachSlot, RecordBenchRecipes.DetachPrefix + Barrel).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([], customName: "Blaster")));
    }
}

public class ComponentPoolTests
{
    const string Steel = "000002:Fallout4.esm";
    const string Screws = "000003:Fallout4.esm";
    const string ScrapSteel = "000009:Fallout4.esm";
    const string ScrapScrews = "00000A:Fallout4.esm";
    const string Tin = "000011:Fallout4.esm";
    const string Wrench = "000013:Fallout4.esm";
    const string Gear = "000012:Fallout4.esm";
    const string Chem = "000A01:Fallout4.esm";
    const string Stim = "000B01:Fallout4.esm";
    const string Cat = "000D01:Fallout4.esm";

    static (string Id, uint Count) Part(string id, uint count) => (id, count);

    static void Junk(FakeRecordReader reader, string id, string name, params (string Id, uint Count)[] parts) =>
        reader.Add(id, "MISC", name, name).Parts(parts);

    static void Component(FakeRecordReader reader, string id, string name, string scrap)
    {
        reader.Add(id, "CMPO", name, name).Scalars[RecordRows.ComponentScrapItemPath] = scrap;
        reader.Add(scrap, "MISC", "Scrap" + name, "Scrap " + name);
    }

    static FakeRecordReader Data()
    {
        var reader = new FakeRecordReader();
        Component(reader, Steel, "Steel", ScrapSteel);
        Component(reader, Screws, "Screws", ScrapScrews);
        Junk(reader, Tin, "Tin can", Part(Steel, 2));
        Junk(reader, Gear, "Gear", Part(Steel, 5), Part(Screws, 1));
        return reader;
    }

    static WorkshopMaterial Need(string id, int count) => new(id, id, count);

    [Fact]
    public void CountAddsDirectUnitsAndTheComponentsOfHeldJunk()
    {
        var items = new PlayerItems();
        items.Add(Tin, 3);
        items.Add(Gear, 1);
        items.Add(Steel, 1);
        var pool = new ComponentPool(Data(), items);

        Assert.Equal(12, pool.CountOf(Steel));
        Assert.Equal(1, pool.CountOf(Screws));
        Assert.Equal(0, pool.CountOf("0000FF:Fallout4.esm"));
    }

    [Fact]
    public void ConsumePrefersJunkWithTheFewestComponentsAndRefundsNothingWhenItFitsExactly()
    {
        var items = new PlayerItems();
        items.Add(Tin, 2);
        items.Add(Gear, 1);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.Consume([Need(Steel, 4)]));

        Assert.Equal(0, items.CountOf(Tin));
        Assert.Equal(1, items.CountOf(Gear));
        Assert.Equal(0, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void ConsumedJunkSurplusComesBackAsTheComponentsScrapItem()
    {
        var items = new PlayerItems();
        items.Add(Tin, 2);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.Consume([Need(Steel, 3)]));

        Assert.Equal(0, items.CountOf(Tin));
        Assert.Equal(1, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void SurplusOfOneComponentPaysALaterMaterialOfTheSameTransaction()
    {
        var items = new PlayerItems();
        items.Add(Gear, 1);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.Consume([Need(Steel, 1), Need(Screws, 1)]));

        Assert.Equal(0, items.CountOf(Gear));
        Assert.Equal(4, items.CountOf(ScrapSteel));
        Assert.Equal(0, items.CountOf(ScrapScrews));
    }

    [Fact]
    public void DirectUnitsAreSpentBeforeJunk()
    {
        var items = new PlayerItems();
        items.Add(Steel, 2);
        items.Add(Tin, 5);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.Consume([Need(Steel, 3)]));

        Assert.Equal(0, items.CountOf(Steel));
        Assert.Equal(4, items.CountOf(Tin));
    }

    [Fact]
    public void ConsumeIsAllOrNothingAcrossMaterials()
    {
        var items = new PlayerItems();
        items.Add(Tin, 2);
        items.Add(Gear, 1);
        var pool = new ComponentPool(Data(), items);

        Assert.False(pool.Consume([Need(Steel, 4), Need(Screws, 2)]));

        Assert.Equal(2, items.CountOf(Tin));
        Assert.Equal(1, items.CountOf(Gear));
        Assert.Equal(0, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void AvailableComponentsSaturateAcrossLargeJunkStacks()
    {
        var reader = Data();
        var items = new PlayerItems();
        foreach (var id in new[] { Tin, Gear, "000013:Fallout4.esm" })
        {
            Junk(reader, id, "Bulk steel", Part(Steel, 2_000_000_000));
            items.Add(id, int.MaxValue);
        }

        Assert.Equal(int.MaxValue, new ComponentPool(reader, items).CountOf(Steel));
    }

    [Fact]
    public void RepeatedRequirementsChargeTheFullTotalAcrossDirectItemsAndJunk()
    {
        var items = new PlayerItems();
        items.Add(Steel, int.MaxValue);
        var pool = new ComponentPool(Data(), items);
        WorkshopMaterial[] needs = [Need(Steel, int.MaxValue), Need(Steel, 1)];

        Assert.False(pool.Consume(needs));
        Assert.Equal(int.MaxValue, items.CountOf(Steel));

        items.Add(Tin, 1);
        Assert.True(pool.Consume(needs));
        Assert.Equal(0, items.CountOf(Steel));
        Assert.Equal(0, items.CountOf(Tin));
        Assert.Equal(1, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void BulkJunkPaysTheEntireRequirementAndReturnsTheRemainder()
    {
        var items = new PlayerItems();
        items.Add(Tin, int.MaxValue);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.Consume([Need(Steel, int.MaxValue)]));
        Assert.Equal(int.MaxValue / 2, items.CountOf(Tin));
        Assert.Equal(1, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void RefundThatWouldOverflowHeldScrapLeavesTheJunkIntact()
    {
        var items = new PlayerItems();
        items.Add(ScrapSteel, int.MaxValue);
        items.Add(Tin, 1);
        var pool = new ComponentPool(Data(), items);

        Assert.False(pool.Consume([Need(Steel, 1)]));
        Assert.Equal(1, items.CountOf(Tin));
        Assert.Equal(int.MaxValue, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void RepeatedRequirementsSpendAcrossStatesWhenTheirCombinedCountExceedsIntMax()
    {
        var items = new PlayerItems();
        var modified = new ItemState([Gear]);
        items.Add(Tin, modified, 3);
        items.Add(Tin, int.MaxValue);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.Consume([Need(Tin, int.MaxValue), Need(Tin, 1)]));
        Assert.Equal(0, items.CountOf(Tin, ItemState.Plain));
        Assert.Equal(2, items.CountOf(Tin, modified));
    }

    [Fact]
    public void SpendingScrapInTheSameRecipeMakesRoomForItsRefund()
    {
        var items = new PlayerItems();
        items.Add(ScrapSteel, int.MaxValue);
        items.Add(Tin, 1);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.Consume([Need(Steel, 1), Need(ScrapSteel, 1)]));
        Assert.Equal(0, items.CountOf(Tin));
        Assert.Equal(int.MaxValue, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void ABenchCraftsFromJunkAndTheRecipeShowsAsAvailable()
    {
        var reader = Data();
        reader.Add(Stim, "ALCH", name: "Stimpak");
        reader.Add(Chem, "KYWD", "WorkbenchChemlab");
        reader.Add(Cat, "KYWD", "WorkshopRecipeFilterChemsHealing");
        reader.AddRecipe("000E01:Fallout4.esm", Stim, Chem, [Cat], (Steel, 3));
        var items = new PlayerItems();
        items.Add(Tin, 2);
        var bench = new RecordBenchRecipes(reader, items, [Chem], "Chem Station");

        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf("bench", "", "000E01:Fallout4.esm"));
        Assert.Equal(4, bench.AvailableCount(Steel));
        Assert.True(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);

        Assert.Equal(1, items.CountOf(Stim));
        Assert.Equal(0, items.CountOf(Tin));
        Assert.Equal(1, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void ASearchFindsThePlanWhenGreedyScrapsTheItemALaterMaterialNeedsDirectly()
    {
        var reader = Data();
        Junk(reader, Wrench, "Wrench", Part(Steel, 3));
        var items = new PlayerItems();
        items.Add(Wrench, 1);
        items.Add(Tin, 1);
        var pool = new ComponentPool(reader, items);
        WorkshopMaterial[] needs = [Need(Steel, 1), Need(Wrench, 1)];

        Assert.True(pool.CanConsume(needs));
        Assert.True(pool.Consume(needs));

        Assert.Equal(0, items.CountOf(Wrench));
        Assert.Equal(0, items.CountOf(Tin));
        Assert.Equal(1, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void ASearchScrapsFewerUnitsOfEachJunkWhenLaterMaterialsNeedTheRest()
    {
        var reader = Data();
        Junk(reader, Wrench, "Wrench", Part(Steel, 3));
        var items = new PlayerItems();
        items.Add(Wrench, 2);
        items.Add(Tin, 2);
        var pool = new ComponentPool(reader, items);
        WorkshopMaterial[] needs = [Need(Steel, 5), Need(Wrench, 1), Need(Tin, 1)];

        Assert.True(pool.CanConsume(needs));
        Assert.True(pool.Consume(needs));

        Assert.Equal(0, items.CountOf(Wrench));
        Assert.Equal(0, items.CountOf(Tin));
        Assert.Equal(0, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void ASearchFindsThePlanAcrossManyInterchangeableJunkTypesWithinItsBudget()
    {
        var reader = Data();
        Junk(reader, Wrench, "Wrench", Part(Steel, 3));
        var items = new PlayerItems();
        items.Add(Wrench, 1);
        for (var i = 0; i < 11; i++)
        {
            var id = $"0001{i:X2}:Fallout4.esm";
            Junk(reader, id, "Scrap " + i, Part(Steel, 2));
            items.Add(id, 1);
        }
        var pool = new ComponentPool(reader, items);
        WorkshopMaterial[] needs = [Need(Steel, 13), Need(Wrench, 1)];

        Assert.True(pool.CanConsume(needs));
        Assert.True(pool.Consume(needs));

        Assert.Equal(0, items.CountOf(Wrench));
        Assert.Equal(1, items.CountOf(ScrapSteel));
        Assert.Equal(4, Enumerable.Range(0, 11).Sum(i => items.CountOf($"0001{i:X2}:Fallout4.esm")));
    }

    [Fact]
    public void ASearchStillRefusesWhenNoCombinationSatisfiesEveryMaterial()
    {
        var reader = Data();
        Junk(reader, Wrench, "Wrench", Part(Steel, 3));
        var items = new PlayerItems();
        items.Add(Wrench, 1);
        var pool = new ComponentPool(reader, items);
        WorkshopMaterial[] needs = [Need(Steel, 1), Need(Wrench, 1)];

        Assert.False(pool.CanConsume(needs));
        Assert.False(pool.Consume(needs));
        Assert.Equal(1, items.CountOf(Wrench));
    }

    [Fact]
    public void AFullPlayerRefundStackProtectsJunkInTheStash()
    {
        var held = new PlayerItems();
        held.Add(ScrapSteel, int.MaxValue);
        var stash = new PlayerItems();
        stash.Add(Tin, 1);
        var pool = new ComponentPool(Data(), held, [stash]);

        Assert.False(pool.CanConsume([Need(Steel, 1)]));
        Assert.False(pool.Consume([Need(Steel, 1)]));
        Assert.Equal(1, stash.CountOf(Tin));
        Assert.True(pool.Consume([Need(Steel, 1), Need(ScrapSteel, 1)]));
        Assert.Equal(int.MaxValue, held.CountOf(ScrapSteel));
    }

    [Fact]
    public void HugeJunkYieldsRefundEveryUnitAfterPayingTheRecipe()
    {
        var reader = Data();
        Junk(reader, Wrench, "Wrench", Part(Steel, int.MaxValue - 1));
        var held = new PlayerItems();
        held.Add(Wrench, 2);
        var pool = new ComponentPool(reader, held);

        Assert.True(pool.Consume([Need(Steel, int.MaxValue)]));
        Assert.Equal(int.MaxValue - 2, held.CountOf(ScrapSteel));
    }

    [Fact]
    public void AnOversizeJunkRecordCannotBeConsumedForATruncatedYield()
    {
        var reader = Data();
        Junk(reader, Wrench, "Wrench", Part(Steel, uint.MaxValue));
        var held = new PlayerItems();
        held.Add(Wrench, 1);
        var pool = new ComponentPool(reader, held);

        Assert.False(pool.Consume([Need(Steel, 1)]));
        Assert.Equal(1, held.CountOf(Wrench));
    }

    [Fact]
    public void ABenchCannotCraftAnOversizeRecipeAtATruncatedPrice()
    {
        var reader = Data();
        reader.Add(Stim, "ALCH", name: "Stimpak");
        reader.Add(Chem, "KYWD", "WorkbenchChemlab");
        reader.AddRecipe("000E01:Fallout4.esm", Stim, Chem, [], (Steel, int.MaxValue), (Steel, 1));
        var held = new PlayerItems();
        held.Add(Steel, int.MaxValue);
        var bench = new RecordBenchRecipes(reader, held, [Chem], "Chem Station");

        Assert.False(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
        Assert.Equal(int.MaxValue, held.CountOf(Steel));
        Assert.Equal(0, held.CountOf(Stim));
    }

    [Fact]
    public void WorkshopKeepsOversizeMaterialDisplayButRefusesPlacementAndScrap()
    {
        const string recipe = "000E01:Fallout4.esm";
        var reader = Data();
        reader.AddRecipe(recipe, Stim, Chem, [], (Steel, int.MaxValue), (Steel, 1));
        var held = new PlayerItems();
        held.Add(Steel, int.MaxValue);
        var catalog = new RecordWorkshopCatalog(reader, new ComponentPool(reader, held), [Chem]);
        var rules = new WorkshopScrapRules(reader, [Chem]);

        Assert.Equal(0, catalog.BuildableCount(recipe));
        Assert.Equal(WorkshopItemStatus.LackingMaterials, catalog.StatusOf(recipe));
        Assert.Null(rules.TargetFor("target", Stim));
    }

    [Fact]
    public void CraftOutputAndScrapRefundMustFitTogether()
    {
        var reader = Data();
        reader.AddRecipe("000E01:Fallout4.esm", ScrapSteel, Chem, [], (Steel, 1));
        var held = new PlayerItems();
        held.Add(ScrapSteel, int.MaxValue - 1);
        held.Add(Tin, 1);
        var bench = new RecordBenchRecipes(reader, held, [Chem], "Chem Station");

        Assert.False(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
        Assert.Equal(int.MaxValue - 1, held.CountOf(ScrapSteel));
        Assert.Equal(1, held.CountOf(Tin));

        Junk(reader, Wrench, "Wrench", Part(Steel, 1));
        held.Add(Wrench, 1);
        Assert.True(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
        Assert.Equal(int.MaxValue, held.CountOf(ScrapSteel));
        Assert.Equal(1, held.CountOf(Tin));
        Assert.Equal(0, held.CountOf(Wrench));
    }

    [Fact]
    public void WorkshopBuildCountUsesTheSameSeparatePaymentsAsPlacement()
    {
        var reader = Data();
        const string recipe = "000E01:Fallout4.esm";
        reader.AddRecipe(recipe, Stim, Chem, [], (Steel, 1));
        var held = new PlayerItems();
        held.Add(Tin, 3);
        held.Add(ScrapSteel, int.MaxValue);
        var catalog = new RecordWorkshopCatalog(reader, new ComponentPool(reader, held), [Chem]);

        Assert.Equal(0, catalog.BuildableCount(recipe));
        held.Remove(ScrapSteel, 1);
        Assert.Equal(1, catalog.BuildableCount(recipe));
        Assert.Equal(3, held.CountOf(Tin));
        Assert.Equal(int.MaxValue - 1, held.CountOf(ScrapSteel));
    }

    [Fact]
    public void WorkshopCountsRepeatedExactJunkPaymentsAcrossPlayerAndStash()
    {
        var reader = Data();
        const string recipe = "000E01:Fallout4.esm";
        reader.AddRecipe(recipe, Stim, Chem, [], (Steel, 2));
        var held = new PlayerItems();
        held.Add(Tin, 400);
        var stash = new PlayerItems();
        stash.Add(Tin, 598);
        var catalog = new RecordWorkshopCatalog(reader, new ComponentPool(reader, held, [stash]), [Chem]);

        Assert.Equal(998, catalog.BuildableCount(recipe));
        stash.Add(Tin, 1);
        Assert.Equal(999, catalog.BuildableCount(recipe));
        Assert.Equal(400, held.CountOf(Tin));
        Assert.Equal(599, stash.CountOf(Tin));
    }

    [Fact]
    public void WorkshopCountMatchesSeparatePaymentsWhenThePreferredDonorRunsOut()
    {
        var reader = Data();
        const string recipe = "000E01:Fallout4.esm";
        Junk(reader, Wrench, "Wrench", Part(Steel, 4));
        reader.AddRecipe(recipe, Stim, Chem, [], (Steel, 4));
        var held = new PlayerItems();
        held.Add(Wrench, 2);
        held.Add(Tin, 4);
        var stash = new PlayerItems();
        stash.Add(Wrench, 1);
        stash.Add(Tin, 3);
        var pool = new ComponentPool(reader, held, [stash]);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Chem]);
        WorkshopMaterial[] cost = [Need(Steel, 4)];

        var displayed = catalog.BuildableCount(recipe);
        var placed = 0;
        while (pool.Consume(cost))
        {
            placed++;
            if (placed == 3)
            {
                Assert.Equal(0, held.CountOf(Wrench) + stash.CountOf(Wrench));
                Assert.Equal(7, held.CountOf(Tin) + stash.CountOf(Tin));
            }
        }

        Assert.Equal(6, placed);
        Assert.Equal(placed, displayed);
        Assert.Equal(1, stash.CountOf(Tin));
    }

    [Fact]
    public void WorkshopBatchCanWithdrawMoreThanOneIntAcrossPlayerAndStash()
    {
        var reader = Data();
        const string recipe = "000E01:Fallout4.esm";
        const int cost = 1_500_000_000;
        reader.AddRecipe(recipe, Stim, Chem, [], (Steel, cost));
        var held = new PlayerItems();
        held.Add(Steel, 2_100_000_000);
        var stash = new PlayerItems();
        stash.Add(Steel, 2_100_000_000);
        var pool = new ComponentPool(reader, held, [stash]);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Chem]);

        Assert.Equal(2, catalog.BuildableCount(recipe));
        Assert.True(pool.Consume([Need(Steel, cost)]));
        Assert.True(pool.Consume([Need(Steel, cost)]));
        Assert.False(pool.Consume([Need(Steel, cost)]));
        Assert.Equal(0, held.CountOf(Steel));
        Assert.Equal(1_200_000_000, stash.CountOf(Steel));
    }

    [Fact]
    public void CanConsumeSpendsNothing()
    {
        var items = new PlayerItems();
        items.Add(Tin, 2);
        var pool = new ComponentPool(Data(), items);

        Assert.True(pool.CanConsume([Need(Steel, 3)]));

        Assert.Equal(2, items.CountOf(Tin));
    }

    [Fact]
    public void ABenchRecipeShowsAvailableOnlyWhenConsumeCanSatisfyIt()
    {
        var reader = Data();
        Junk(reader, Wrench, "Wrench", Part(Steel, 3));
        reader.Add(Stim, "ALCH", name: "Stimpak");
        reader.Add(Chem, "KYWD", "WorkbenchChemlab");
        reader.Add(Cat, "KYWD", "WorkshopRecipeFilterChemsHealing");
        reader.AddRecipe("000E01:Fallout4.esm", Stim, Chem, [Cat], (Steel, 1), (Wrench, 1));
        var items = new PlayerItems();
        items.Add(Wrench, 1);
        var bench = new RecordBenchRecipes(reader, items, [Chem], "Chem Station");

        Assert.Equal(WorkbenchOptionState.LackingMaterials, bench.StateOf("bench", "", "000E01:Fallout4.esm"));

        items.Add(Tin, 1);

        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf("bench", "", "000E01:Fallout4.esm"));
        Assert.True(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TransientReadFailureKeepsStashJunkAndAllowsRetry(bool failYield)
    {
        var reader = Data();
        var held = new PlayerItems();
        var stash = new PlayerItems();
        stash.Add(Tin, 1);
        var pool = new ComponentPool(reader, held, [stash]);
        reader.Failing.Add(failYield ? Tin + "|" + ScrapYield.CountPath : Steel + "|" + RecordRows.ComponentScrapItemPath);

        Assert.False(pool.Consume([Need(Steel, 1)]));
        Assert.Equal(1, stash.CountOf(Tin));
        Assert.Empty(held.Entries);

        reader.Failing.Clear();
        Assert.True(pool.Consume([Need(Steel, 1)]));
        Assert.Empty(stash.Entries);
        Assert.Equal(1, held.CountOf(ScrapSteel));
    }

    [Fact]
    public void AnUnreadableJunkRecordIsSkippedAsADonorInsteadOfBlockingTheCraft()
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Tin, 1);
        items.Add(Gear, 1);
        var pool = new ComponentPool(reader, items);
        reader.Failing.Add(Tin + "|" + ScrapYield.CountPath);

        Assert.True(pool.CanConsume([Need(Steel, 1)]));
        Assert.Equal(1, pool.CountPlacements([Need(Steel, 1)], 5));
        Assert.True(pool.Consume([Need(Steel, 1)]));

        Assert.Equal(1, items.CountOf(Tin));
        Assert.Equal(0, items.CountOf(Gear));
        Assert.Equal(4, items.CountOf(ScrapSteel));
    }
}

public class RecipeConditionTests
{
    const string Bench = "000A01:Fallout4.esm";
    const string Recipe = "000E01:Fallout4.esm";
    const string Stim = "000C01:Fallout4.esm";
    const string Leather = "000B01:Fallout4.esm";

    sealed class Facts : IRecipeFacts
    {
        public double? Level { get; set; }
        public HashSet<FormKey> Perks { get; } = new();
        public int Items { get; set; }
        public double? GlobalValue { get; set; }

        public bool? HasPerk(FormKey perk) => Perks.Contains(perk);
        public bool? HasKeyword(FormKey keyword) => null;
        public double? Global(FormKey global) => GlobalValue;
        public int ItemCount(FormKey item) => Items;
    }

    static FormKey Perk => FakeRecordReader.Key("000F01:Fallout4.esm");

    static RecordCondition Row(string function, FormKey? param1, float value, byte flags = 0, uint runOn = 0, uint reference = 0) =>
        new(new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, runOn, reference, 0, null, null),
            null, param1, null, null);

    static RecordBenchRecipes Bench1(IReadOnlyList<RecordCondition>? conditions, IRecipeFacts? facts, PlayerItems? items = null)
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "bench");
        reader.Add(Leather, "MISC", "Leather", "Leather");
        reader.Add(Stim, "ALCH", "Stimpak", "Stimpak");
        var record = reader.AddRecipe(Recipe, Stim, Bench, [], (Leather, 1));
        record.Recipe = record.Recipe! with { Conditions = conditions };
        return new RecordBenchRecipes(reader, items ?? new PlayerItems(), [Bench], "Chem Station", facts);
    }

    [Fact]
    public void A_recipe_without_conditions_is_listed()
    {
        Assert.Equal(1, Bench1([], new Facts()).RecipeCount);
        Assert.Equal(1, Bench1([], null).RecipeCount);
    }

    [Fact]
    public void A_perk_condition_keeps_unmet_perk_recipes_visible_as_perk_required()
    {
        var rows = new[] { Row("HasPerk", Perk, 1f) };
        var without = new Facts();
        var with = new Facts();
        with.Perks.Add(Perk);
        var items = new PlayerItems();
        items.Add(Leather, 1);
        var locked = Bench1(rows, without, items);
        var unlocked = Bench1(rows, with, items);
        Assert.Equal(1, locked.RecipeCount);
        Assert.Equal(WorkbenchOptionState.PerkRequired, locked.StateOf(RecordBenchRecipes.TargetId, "Other", Recipe));
        Assert.False(locked.OptionsOf(RecordBenchRecipes.TargetId, "Other")[0].Perks[0].Met);
        Assert.Equal(1, unlocked.RecipeCount);
        Assert.Equal(WorkbenchOptionState.Available, unlocked.StateOf(RecordBenchRecipes.TargetId, "Other", Recipe));
        Assert.True(unlocked.OptionsOf(RecordBenchRecipes.TargetId, "Other")[0].Perks[0].Met);
    }

    [Fact]
    public void A_level_condition_compares_against_the_player_level()
    {
        var rows = new[] { Row("GetLevel", null, 5f, flags: 0x60) };
        Assert.Equal(0, Bench1(rows, new Facts { Level = 4 }).RecipeCount);
        Assert.Equal(1, Bench1(rows, new Facts { Level = 5 }).RecipeCount);
    }

    [Fact]
    public void Unreadable_or_unanswerable_conditions_hide_the_recipe()
    {
        var perkRow = new[] { Row("HasPerk", Perk, 1f) };
        Assert.Equal(0, Bench1(null, new Facts()).RecipeCount);
        Assert.Equal(0, Bench1(perkRow, null).RecipeCount);
        Assert.Equal(0, Bench1([Row("GetLevel", null, 0f, flags: 0x60)], new Facts()).RecipeCount);
        Assert.Equal(0, Bench1([Row("HasPerk", null, 1f)], new Facts()).RecipeCount);
        Assert.Equal(0, Bench1([Row("HasPerk", Perk, 1f, runOn: 1)], new Facts()).RecipeCount);
    }

    [Fact]
    public void A_perk_row_written_against_the_player_reference_is_evaluated_for_the_player()
    {
        var rows = new[] { Row("HasPerk", Perk, 1f, runOn: 2, reference: 0x14) };
        var with = new Facts();
        with.Perks.Add(Perk);
        var items = new PlayerItems();
        items.Add(Leather, 1);
        var locked = Bench1(rows, new Facts(), items);
        var unlocked = Bench1(rows, with, items);
        Assert.Equal(WorkbenchOptionState.PerkRequired, locked.StateOf(RecordBenchRecipes.TargetId, "Other", Recipe));
        Assert.Equal(WorkbenchOptionState.Available, unlocked.StateOf(RecordBenchRecipes.TargetId, "Other", Recipe));
    }

    [Fact]
    public void A_row_against_any_other_reference_or_target_stays_hidden_even_for_a_player_with_the_perk()
    {
        var with = new Facts();
        with.Perks.Add(Perk);
        Assert.Equal(0, Bench1([Row("HasPerk", Perk, 1f, runOn: 2, reference: 0x15)], with).RecipeCount);
        Assert.Equal(0, Bench1([Row("HasPerk", Perk, 1f, runOn: 2, reference: 0)], with).RecipeCount);
        Assert.Equal(0, Bench1([Row("HasPerk", Perk, 1f, runOn: 1, reference: 0x14)], with).RecipeCount);
        Assert.Equal(0, Bench1([Row("HasPerk", Perk, 1f, runOn: 3)], with).RecipeCount);
    }

    [Fact]
    public void The_player_level_source_feeds_a_level_condition()
    {
        var rows = new[] { Row("GetLevel", null, 5f, flags: 0x60) };
        Assert.Equal(0, Bench1(rows, new PlayerRecipeFacts(new PlayerItems())).RecipeCount);
        Assert.Equal(0, Bench1(rows, new PlayerRecipeFacts(new PlayerItems(), () => 4)).RecipeCount);
        Assert.Equal(1, Bench1(rows, new PlayerRecipeFacts(new PlayerItems(), () => 5)).RecipeCount);
    }

    [Fact]
    public void An_item_count_condition_reads_the_player_stock()
    {
        var rows = new[] { Row("GetItemCount", FakeRecordReader.Key(Leather), 1f, flags: 0x60) };
        Assert.Equal(0, Bench1(rows, new Facts { Items = 0 }).RecipeCount);
        Assert.Equal(1, Bench1(rows, new Facts { Items = 1 }).RecipeCount);
        var items = new PlayerItems();
        Assert.Equal(0, Bench1(rows, new PlayerRecipeFacts(items)).RecipeCount);
        items.Add(Leather, 1);
        Assert.Equal(1, Bench1(rows, new PlayerRecipeFacts(items)).RecipeCount);
    }

    [Fact]
    public void A_global_value_that_fails_after_opening_refuses_craft_without_consuming_materials()
    {
        var items = new PlayerItems();
        items.Add(Leather, 2);
        var facts = new Facts { GlobalValue = 1 };
        var rows = new[] { Row("GetGlobalValue", FakeRecordReader.Key("000F02:Fallout4.esm"), 1f, flags: 0x60) };
        var bench = Bench1(rows, facts, items);
        var stamp = bench.Stamp;
        var crafted = false;
        bench.Crafted += _ => crafted = true;

        Assert.Equal(1, bench.RecipeCount);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(RecordBenchRecipes.TargetId, "", Recipe));

        facts.GlobalValue = 0;
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(RecordBenchRecipes.TargetId, "", Recipe));
        var refused = bench.Craft(RecordBenchRecipes.TargetId, "", Recipe);
        Assert.False(refused.Ok);
        Assert.Equal(RecordBenchRecipes.ConditionsNotMetText, refused.Reason);
        Assert.Equal(2, items.CountOf(Leather));
        Assert.Equal(0, items.CountOf(Stim));
        Assert.Equal(stamp, bench.Stamp);
        Assert.False(crafted);

        facts.GlobalValue = null;
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(RecordBenchRecipes.TargetId, "", Recipe));
        var unknown = bench.Craft(RecordBenchRecipes.TargetId, "", Recipe);
        Assert.False(unknown.Ok);
        Assert.Equal(RecordBenchRecipes.ConditionsNotMetText, unknown.Reason);
        Assert.Equal(2, items.CountOf(Leather));
        Assert.Equal(0, items.CountOf(Stim));
        Assert.Equal(stamp, bench.Stamp);
        Assert.False(crafted);

        facts.GlobalValue = 1;
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(RecordBenchRecipes.TargetId, "", Recipe));
        Assert.True(bench.Craft(RecordBenchRecipes.TargetId, "", Recipe).Ok);
        Assert.Equal(1, items.CountOf(Leather));
        Assert.Equal(1, items.CountOf(Stim));
        Assert.True(crafted);
    }

    [Fact]
    public void An_item_count_condition_that_fails_after_opening_refuses_craft_without_consuming_materials()
    {
        var items = new PlayerItems();
        items.Add(Leather, 2);
        var rows = new[] { Row("GetItemCount", FakeRecordReader.Key(Leather), 2f, flags: 0x60) };
        var bench = Bench1(rows, new PlayerRecipeFacts(items), items);
        var stamp = bench.Stamp;

        Assert.Equal(1, bench.RecipeCount);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(RecordBenchRecipes.TargetId, "", Recipe));

        items.Remove(Leather, 1);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(RecordBenchRecipes.TargetId, "", Recipe));
        var refused = bench.Craft(RecordBenchRecipes.TargetId, "", Recipe);
        Assert.False(refused.Ok);
        Assert.Equal(RecordBenchRecipes.ConditionsNotMetText, refused.Reason);
        Assert.Equal(1, items.CountOf(Leather));
        Assert.Equal(0, items.CountOf(Stim));
        Assert.Equal(stamp, bench.Stamp);
    }

    [Fact]
    public void A_condition_that_recovers_after_confirm_refusal_refreshes_the_option_row_on_tick()
    {
        var items = new PlayerItems();
        items.Add(Leather, 2);
        var facts = new Facts { GlobalValue = 1 };
        var rows = new[] { Row("GetGlobalValue", FakeRecordReader.Key("000F02:Fallout4.esm"), 1f, flags: 0x60) };
        var bench = Bench1(rows, facts, items);
        var ctrl = new WorkbenchController(bench);

        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal("Stimpak", ctrl.List.RowText(0));

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(WorkbenchView.Confirm, ctrl.View);

        facts.GlobalValue = 0;
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(WorkbenchController.ChangedText, ctrl.Message);
        Assert.Equal("Stimpak - Unavailable", ctrl.List.RowText(0));
        Assert.Equal(0, items.CountOf(Stim));

        facts.GlobalValue = 1;
        ctrl.Tick(0.1);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(Recipe, ctrl.Rows.Selected!.Key);
        Assert.Equal("Stimpak", ctrl.List.RowText(0));

        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(1, items.CountOf(Stim));
        Assert.Equal(1, items.CountOf(Leather));
    }

    [Fact]
    public void A_condition_only_tick_that_leaves_confirm_keeps_the_confirmed_second_option_selected()
    {
        const string firstRecipe = "000E02:Fallout4.esm";
        const string bandage = "000C02:Fallout4.esm";
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "bench");
        reader.Add(Leather, "MISC", "Leather", "Leather");
        reader.Add(bandage, "ALCH", "Bandage", "Bandage");
        reader.Add(Stim, "ALCH", "Stimpak", "Stimpak");
        reader.AddRecipe(firstRecipe, bandage, Bench, [], (Leather, 1));
        var second = reader.AddRecipe(Recipe, Stim, Bench, [], (Leather, 1));
        second.Recipe = second.Recipe! with
        {
            Conditions = [Row("GetGlobalValue", FakeRecordReader.Key("000F02:Fallout4.esm"), 1f, flags: 0x60)],
        };
        var items = new PlayerItems();
        items.Add(Leather, 2);
        var facts = new Facts { GlobalValue = 1 };
        var bench = new RecordBenchRecipes(reader, items, [Bench], "Chem Station", facts);
        var stamp = bench.Stamp;
        var ctrl = new WorkbenchController(bench);

        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(new[] { "Bandage", "Stimpak" }, WorkshopTestHelpers.RowTexts(ctrl.List));

        ctrl.Handle(MenuInputAction.Down);
        Assert.Equal(Recipe, ctrl.Rows.Selected!.Key);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(WorkbenchView.Confirm, ctrl.View);

        facts.GlobalValue = 0;
        ctrl.Tick(0.1);

        Assert.Equal(stamp, bench.Stamp);
        Assert.Equal(WorkbenchView.Options, ctrl.View);
        Assert.Equal(WorkbenchController.ChangedText, ctrl.Message);
        Assert.Equal(Recipe, ctrl.Rows.Selected!.Key);
        Assert.Equal("Bandage", ctrl.List.RowText(0));
        Assert.Equal("Stimpak - Unavailable", ctrl.List.RowText(1));
        Assert.Equal(0, items.CountOf(Stim));
    }
}

public class ScrapYieldTests
{
    const string Item = "000001:Fallout4.esm";
    const string Steel = "000002:Fallout4.esm";
    const string Screws = "000003:Fallout4.esm";

    static FakeRecordReader Reader(string signature = "MISC")
    {
        var reader = new FakeRecordReader();
        reader.Add(Item, signature, "Wrench", "Wrench");
        reader.Add(Steel, "CMPO", "c_Steel", "Steel");
        reader.Add(Screws, "CMPO", "c_Screws", "Screws");
        return reader;
    }

    static void Misc(FakeRecordReader reader, params (string Id, string Count)[] parts)
    {
        reader.Records[Item].Lists[ScrapYield.ObjectPath] = parts.Select(part => part.Id).ToArray();
        reader.Records[Item].Lists[ScrapYield.CountPath] = parts.Select(part => part.Count).ToArray();
    }

    static (string Id, string Count) Part(string id, uint count) => (id, count.ToString());

    [Fact]
    public void A_misc_item_yields_its_named_components_with_duplicates_merged()
    {
        var reader = Reader();
        Misc(reader, Part(Steel, 2), Part(Screws, 1), Part(Steel, 1));
        var yield = ScrapYield.Of(reader, Item)!;
        Assert.Equal([("Steel", 3), ("Screws", 1)], yield.Select(m => (m.Name, m.Needed)).ToArray());
    }

    [Fact]
    public void Junk_with_an_oversized_component_cannot_pay_for_crafting()
    {
        var reader = Reader();
        Misc(reader, Part(Screws, 1), Part(Steel, int.MaxValue - 1), Part(Steel, 1));
        Assert.Equal(int.MaxValue, ScrapYield.Of(reader, Item)!.Single(part => part.Id == Steel).Needed);

        Misc(reader, Part(Screws, 1), Part(Steel, int.MaxValue), Part(Steel, 1));
        var items = new PlayerItems();
        items.Add(Item, 1);
        var pool = new ComponentPool(reader, items);
        Assert.Null(ScrapYield.Of(reader, Item));
        Assert.Equal(0, pool.CountOf(Screws));
        Assert.False(pool.Consume([new(Screws, "Screws", 1)]));
        Assert.Equal(1, items.CountOf(Item));
    }

    [Fact]
    public void A_misc_item_with_no_components_yields_nothing_but_is_known()
    {
        var reader = Reader();
        Misc(reader);
        Assert.Empty(ScrapYield.Of(reader, Item)!);
    }

    [Fact]
    public void Unreadable_data_is_unknown_not_empty()
    {
        var reader = Reader();
        Assert.Null(ScrapYield.Of(reader, Item));
        Assert.Null(ScrapYield.Of(reader, "000999:Fallout4.esm"));
    }

    [Fact]
    public void A_bad_count_or_mismatched_rows_are_unknown_and_an_empty_link_is_dropped()
    {
        var reader = Reader();
        reader.Records[Item].Lists[ScrapYield.ObjectPath] = [Steel, ""];
        reader.Records[Item].Lists[ScrapYield.CountPath] = ["2", "9"];
        Assert.Equal(["Steel"], ScrapYield.Of(reader, Item)!.Select(m => m.Name).ToArray());
        reader.Records[Item].Lists[ScrapYield.CountPath] = ["many", "9"];
        Assert.Null(ScrapYield.Of(reader, Item));
        reader.Records[Item].Lists[ScrapYield.CountPath] = ["2"];
        Assert.Null(ScrapYield.Of(reader, Item));
    }

    [Fact]
    public void Only_misc_items_have_a_verified_scrap_rule()
    {
        var reader = Reader("WEAP");
        Misc(reader, Part(Steel, 2));
        Assert.Null(ScrapYield.Of(reader, Item));
    }

    [Fact]
    public void Zero_count_parts_are_dropped()
    {
        var reader = Reader();
        Misc(reader, Part(Steel, 0), Part(Screws, 2));
        Assert.Equal(["Screws"], ScrapYield.Of(reader, Item)!.Select(m => m.Name).ToArray());
    }

    [Fact]
    public void The_bench_exposes_the_breakdown()
    {
        var reader = Reader();
        Misc(reader, Part(Steel, 2));
        var bench = new RecordBenchRecipes(reader, new PlayerItems(), ["000A01:Fallout4.esm"], "Bench");
        Assert.Equal(2, bench.Scrap(Item)!.Single().Needed);
    }

    [Fact]
    public void A_bench_whose_recipes_are_all_gated_says_so()
    {
        var reader = Reader();
        reader.Add("000A01:Fallout4.esm", "KYWD", "bench");
        reader.Add("000C01:Fallout4.esm", "ALCH", "Stimpak", "Stimpak");
        var gated = new[] { new RecordCondition(new RadicleCondition(0, 0, Radicle.Interop.ConditionFunctions.Id("GetLevel")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, null, null, null) };
        var record = reader.AddRecipe("000E01:Fallout4.esm", "000C01:Fallout4.esm", "000A01:Fallout4.esm", [], (Steel, 1));
        record.Recipe = record.Recipe! with { Conditions = gated };
        var bench = new RecordBenchRecipes(reader, new PlayerItems(), ["000A01:Fallout4.esm"], "Bench", null);
        Assert.Equal(0, bench.RecipeCount);
        Assert.Equal(1, bench.HiddenCount);
        Assert.Equal(RecordBenchRecipes.NothingToCraftText, bench.Notice);
    }

    [Fact]
    public void A_bench_with_no_recipes_at_all_has_no_notice()
    {
        var bench = new RecordBenchRecipes(Reader(), new PlayerItems(), ["000A01:Fallout4.esm"], "Bench");
        Assert.Null(bench.Notice);
    }

    [Fact]
    public void A_bench_with_some_recipes_listed_has_no_notice()
    {
        var reader = Reader();
        reader.Add("000A01:Fallout4.esm", "KYWD", "bench");
        reader.Add("000C01:Fallout4.esm", "ALCH", "Stimpak", "Stimpak");
        reader.AddRecipe("000E01:Fallout4.esm", "000C01:Fallout4.esm", "000A01:Fallout4.esm", [], (Steel, 1));
        var gated = new[] { new RecordCondition(new RadicleCondition(0, 0, Radicle.Interop.ConditionFunctions.Id("GetLevel")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, null, null, null) };
        reader.AddRecipe("000E02:Fallout4.esm", "000C01:Fallout4.esm", "000A01:Fallout4.esm", [], (Steel, 1)).Recipe = reader.Records["000E02:Fallout4.esm"].Recipe! with { Conditions = gated };
        var bench = new RecordBenchRecipes(reader, new PlayerItems(), ["000A01:Fallout4.esm"], "Bench", null);
        Assert.Equal(1, bench.RecipeCount);
        Assert.Equal(1, bench.HiddenCount);
        Assert.Null(bench.Notice);
    }
}

public class TargetKeywordTests
{
    const string Rifle = "000A01:Fallout4.esm";
    const string Pistol = "000A03:Fallout4.esm";
    const string Barrel = "000B01:Fallout4.esm";
    const string BarrelSlot = "000C01:Fallout4.esm";
    const string RifleKeyword = "000AA1:Fallout4.esm";
    const string PistolKeyword = "000AA2:Fallout4.esm";
    const string OtherKeyword = "000AA3:Fallout4.esm";
    const string Steel = "000D01:Fallout4.esm";
    const string BarrelRecipe = "000E01:Fallout4.esm";
    const string Weapon = "1346454871";

    static (FakeRecordReader Reader, PlayerItems Items) World(string[]? rifleKeywords, string[]? pistolKeywords, params string[] targets)
    {
        var reader = new FakeRecordReader();
        var rifle = reader.Add(Rifle, "WEAP", name: "Rifle");
        rifle.Lists["WEAP\\AttachParentSlots"] = [BarrelSlot];
        if (rifleKeywords is not null) rifle.Lists["WEAP\\Keywords"] = rifleKeywords;
        var pistol = reader.Add(Pistol, "WEAP", name: "Pistol");
        pistol.Lists["WEAP\\AttachParentSlots"] = [BarrelSlot];
        if (pistolKeywords is not null) pistol.Lists["WEAP\\Keywords"] = pistolKeywords;
        reader.Add(Steel, "MISC", name: "Steel");
        reader.Add(BarrelSlot, "KYWD", "ap_Gun_Barrel");
        var mod = reader.Add(Barrel, "OMOD", name: "Barrel");
        mod.Scalars["OMOD\\FormType"] = Weapon;
        mod.Scalars["OMOD\\AttachPoint"] = BarrelSlot;
        if (targets.Length > 0) mod.Lists["OMOD\\TargetOMODKeywords"] = targets;
        var cobj = reader.AddRecipe(BarrelRecipe, Barrel, "000F01:Fallout4.esm", [], (Steel, 1));
        cobj.Recipe = cobj.Recipe! with { Bench = null };
        var items = new PlayerItems();
        items.Add(Steel, 5);
        items.Add(Rifle, 1);
        items.Add(Pistol, 1);
        return (reader, items);
    }

    static RecordBenchRecipes Bench(FakeRecordReader reader, PlayerItems items, ObjectModRules? rules = null) =>
        new(reader, items, [], "Weapons Workbench", new RecordBenchOptions { BenchType = BenchKinds.Weapons, Rules = rules });

    static string Target(RecordBenchRecipes bench, string id) => bench.Targets.Single(t => t.Id.StartsWith("item:" + id)).Id;

    [Fact]
    public void A_mod_is_offered_only_for_items_that_carry_one_of_its_target_keywords()
    {
        var (reader, items) = World([RifleKeyword, OtherKeyword], [PistolKeyword], RifleKeyword);
        var bench = Bench(reader, items);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe));
        var pistol = Target(bench, Pistol);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(pistol, "ap_Gun_Barrel", BarrelRecipe));
        Assert.Empty(bench.SlotsOf(pistol));
        Assert.False(bench.Craft(pistol, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(5, items.CountOf(Steel));
    }

    [Fact]
    public void All_target_keywords_must_be_present_on_the_item()
    {
        var (reader, items) = World([RifleKeyword, PistolKeyword], [PistolKeyword], RifleKeyword, PistolKeyword);
        var bench = Bench(reader, items);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe));
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(Target(bench, Pistol), "ap_Gun_Barrel", BarrelRecipe));
    }

    [Fact]
    public void An_item_with_no_keywords_does_not_match_a_mod_that_names_some()
    {
        var (reader, items) = World([], [PistolKeyword], RifleKeyword);
        var bench = Bench(reader, items);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe));
    }

    [Fact]
    public void Turning_the_rule_off_offers_the_mod_for_every_item_with_the_slot()
    {
        var (reader, items) = World([RifleKeyword], [PistolKeyword], RifleKeyword);
        var bench = Bench(reader, items, new ObjectModRules(MatchTargetKeywords: false));
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(Target(bench, Pistol), "ap_Gun_Barrel", BarrelRecipe));
    }

    [Fact]
    public void A_mod_with_no_target_keywords_is_offered_for_every_item_with_the_slot()
    {
        var (reader, items) = World([RifleKeyword], [PistolKeyword]);
        var bench = Bench(reader, items);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(Target(bench, Pistol), "ap_Gun_Barrel", BarrelRecipe));
    }

    [Fact]
    public void An_unreadable_item_keyword_row_never_hides_the_mod()
    {
        var (reader, items) = World(null, null, RifleKeyword);
        var bench = Bench(reader, items);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe));
        Assert.True(bench.Craft(Target(bench, Pistol), "ap_Gun_Barrel", BarrelRecipe).Ok);
    }

    [Fact]
    public void Keyword_comparison_ignores_plugin_name_case()
    {
        var (reader, items) = World(["000AA1:FALLOUT4.ESM"], [], RifleKeyword);
        var bench = Bench(reader, items);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(Target(bench, Rifle), "ap_Gun_Barrel", BarrelRecipe));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrowsingDuringAKeywordFailureCannotPermitAnIncompatibleCraftAfterRecovery(bool failMod)
    {
        var (reader, items) = World([RifleKeyword], [PistolKeyword], RifleKeyword);
        var bench = Bench(reader, items);
        var pistol = Target(bench, Pistol);
        reader.Failing.Add(failMod ? Barrel + "|OMOD\\TargetOMODKeywords" : Pistol + "|WEAP\\Keywords");

        _ = bench.OptionsOf(pistol, "ap_Gun_Barrel");
        reader.Failing.Clear();
        Assert.False(bench.Craft(pistol, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(5, items.CountOf(Steel));
        Assert.Equal(1, items.CountOf(Pistol, ItemState.Plain));
    }

    [Fact]
    public void ARecoveredPieceFilterAndItemSlotPermitCraftingInTheSameMenu()
    {
        var (reader, items) = World([RifleKeyword], [], RifleKeyword);
        reader.Records[Rifle].Links["KWDA"] = [RifleKeyword];
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench", null, BenchKinds.Weapons, pieceKeyword: RifleKeyword);
        reader.Failing.Add(Rifle + "|KWDA");
        Assert.DoesNotContain(bench.Targets, target => target.Id.StartsWith("item:" + Rifle));
        reader.Failing.Clear();
        var rifle = Target(bench, Rifle);
        reader.Failing.Add(Rifle + "|WEAP\\AttachParentSlots");
        Assert.Empty(bench.SlotsOf(rifle));
        reader.Failing.Clear();

        Assert.True(bench.Craft(rifle, "ap_Gun_Barrel", BarrelRecipe).Ok);
        Assert.Equal(1, items.CountOf(Rifle, new ItemState([Barrel])));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Xunit;


public class RecordBenchRecipesTests
{
    const string Chem = "000A01:Fallout4.esm";
    const string Weapon = "000A02:Fallout4.esm";
    const string Stim = "000B01:Fallout4.esm";
    const string Mod = "000B02:Fallout4.esm";
    const string Other = "000B03:Fallout4.esm";
    const string Leather = "000C01:Fallout4.esm";
    const string Cat = "000D01:Fallout4.esm";

    static (RecordBenchRecipes Bench, PlayerItems Items) Make(uint count = 2)
    {
        var reader = new FakeRecordReader();
        reader.Add(Stim, "ALCH", name: "Stimpak");
        reader.Add(Mod, "OMOD", name: "Long Barrel");
        reader.Add(Other, "ALCH", name: "Grenade");
        reader.Add(Leather, "MISC", name: "Leather");
        reader.Add(Cat, "KYWD", "WorkshopRecipeFilterChemsHealing");
        reader.AddRecipe("000E01:Fallout4.esm", Stim, Chem, [Cat], (Leather, count));
        reader.AddRecipe("000E02:Fallout4.esm", Mod, Chem, [], (Leather, 1));
        reader.AddRecipe("000E03:Fallout4.esm", Other, Weapon, [], (Leather, 1));
        var items = new PlayerItems();
        return (new RecordBenchRecipes(reader, items, [Chem], "Chem Station"), items);
    }

    [Fact]
    public void OnlyRecipesOfTheBenchKeywordsAreListed()
    {
        var (bench, _) = Make();
        Assert.Equal(2, bench.RecipeCount);
        Assert.Equal(["Chems Healing"], bench.SlotsOf(RecordBenchRecipes.TargetId).Select(s => s.Id));
        Assert.Equal(["Stimpak"], bench.OptionsOf(RecordBenchRecipes.TargetId, "Chems Healing").Select(o => o.Name));
    }

    [Fact]
    public void CraftConsumesComponentsAndAddsTheCreatedItem()
    {
        var (bench, items) = Make();
        items.Add(Leather, 5);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf("bench", "", "000E01:Fallout4.esm"));
        Assert.True(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
        Assert.Equal(3, items.CountOf(Leather));
        Assert.Equal(1, items.CountOf(Stim));
    }

    [Fact]
    public void ShortStackRefusesAndRemovesNothing()
    {
        var (bench, items) = Make();
        items.Add(Leather, 1);
        Assert.Equal(WorkbenchOptionState.LackingMaterials, bench.StateOf("bench", "", "000E01:Fallout4.esm"));
        var result = bench.Craft("bench", "", "000E01:Fallout4.esm");
        Assert.False(result.Ok);
        Assert.Equal(RecordBenchRecipes.LackingText, result.Reason);
        Assert.Equal(1, items.CountOf(Leather));
        Assert.Equal(0, items.CountOf(Stim));
    }

    [Fact]
    public void ModRecipesAreNotCraftableFromTheBenchTargetItself()
    {
        var (bench, items) = Make();
        items.Add(Leather, 5);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf("bench", "", "000E02:Fallout4.esm"));
        Assert.Equal(RecordBenchRecipes.ModText, bench.Craft("bench", "", "000E02:Fallout4.esm").Reason);
        Assert.Equal(5, items.CountOf(Leather));
    }

    [Fact]
    public void MenuFlowCraftsThroughTheController()
    {
        var (bench, items) = Make();
        items.Add(Leather, 2);
        var controller = new WorkbenchController(bench);
        foreach (var _ in new[] { 1, 2, 3, 4 }) controller.Handle(MenuInputAction.Accept);
        Assert.Equal(1, items.CountOf(Stim));
        Assert.Equal(0, items.CountOf(Leather));
    }

    [Fact]
    public void DuplicateComponentRowsAreSummedAndCreatedCountApplies()
    {
        var reader = new FakeRecordReader();
        reader.Add(Stim, "ALCH", name: "Stimpak");
        reader.Add(Leather, "MISC", name: "Leather");
        reader.AddRecipe("000E01:Fallout4.esm", Stim, Chem, [], (Leather, 2), (Leather, 2));
        reader.Records["000E01:Fallout4.esm"].Recipe = reader.Records["000E01:Fallout4.esm"].Recipe! with { CreatedCount = 3 };
        var items = new PlayerItems();
        var bench = new RecordBenchRecipes(reader, items, [Chem.ToLowerInvariant()], "Chem Station");
        items.Add(Leather, 3);
        Assert.Equal(WorkbenchOptionState.LackingMaterials, bench.StateOf("bench", "", "000E01:Fallout4.esm"));
        Assert.False(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
        Assert.Equal(3, items.CountOf(Leather));
        items.Add(Leather, 1);
        Assert.True(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
        Assert.Equal(0, items.CountOf(Leather));
        Assert.Equal(3, items.CountOf(Stim));
    }

    [Fact]
    public void UnknownOptionIsRefusedAndAnEmptyBenchHasNoRecipes()
    {
        var (bench, _) = Make();
        Assert.False(bench.Craft("bench", "", "nope").Ok);
        Assert.Equal(0, new RecordBenchRecipes(new FakeRecordReader(), new PlayerItems(), [Chem], "x").RecipeCount);
    }

    [Fact]
    public void ItemsPickedUpThroughThePlayerStoreAreCraftable()
    {
        var (bench, items) = Make();
        items.Add(Leather, 2);
        Assert.True(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);
        Assert.Equal(1, items.CountOf(Stim));
    }
}

public class WorkbenchServiceTests
{
    const string Bench = "000A01:Fallout4.esm";
    const string Chem = "000B01:Fallout4.esm";
    const string Stim = "000C01:Fallout4.esm";
    const string Steel = "000D01:Fallout4.esm";
    const string Recipe = "000E01:Fallout4.esm";
    const string Settlement = "000F01:Fallout4.esm";

    static (FakeRecordReader Reader, PlayerItems Items) World(int? benchType, bool frame, string[] keywords)
    {
        var reader = new FakeRecordReader();
        reader.Add(Settlement, "KYWD", "WorkshopWorkbenchTypeSettlement");
        var furniture = reader.Add(Bench, "FURN", name: "Chem Station");
        furniture.BenchType = benchType;
        furniture.PowerArmorFrame = frame;
        furniture.Links["KWDA"] = keywords;
        reader.Add(Chem, "KYWD", "BenchChem");
        reader.Add(Stim, "ALCH", name: "Stimpak");
        reader.AddRecipe(Recipe, Stim, Chem, [], (Steel, 1));
        reader.Add(Steel, "MISC", name: "Steel");
        var items = new PlayerItems();
        items.Add(Steel, 2);
        return (reader, items);
    }

    [Fact]
    public void OpenBuildsABenchFromTheFurnitureKeywordsAndType()
    {
        var (reader, items) = World(BenchKinds.Alchemy, false, [Chem]);
        var open = Assert.IsType<WorkbenchOpenResult>(new WorkbenchService(reader, items).Open(Bench));
        Assert.NotNull(open.Bench);
        Assert.Equal("Chem Station", open.Bench!.Title);
        Assert.Equal(BenchKinds.Alchemy, open.Type);
        Assert.Equal([Chem], open.Keywords);
        Assert.True(open.Bench.Craft(RecordBenchRecipes.TargetId, "", Recipe).Ok);
        Assert.Equal(1, items.CountOf(Stim));
    }

    [Fact]
    public void OpenRefusesANonBenchABenchWithNoRecipesAndAWorkshopBench()
    {
        var wrong = World(BenchKinds.Alchemy, false, [Chem]);
        wrong.Reader.Add(Bench, "WEAP", name: "Chem Station");
        Assert.Null(new WorkbenchService(wrong.Reader, wrong.Items).Open(Bench));
        var empty = World(BenchKinds.Alchemy, false, []);
        Assert.Null(new WorkbenchService(empty.Reader, empty.Items).Open(Bench));
        var settlement = World(BenchKinds.Alchemy, false, [Settlement]);
        Assert.Null(new WorkbenchService(settlement.Reader, settlement.Items).Open(Bench));
    }

    [Fact]
    public void OpenReturnsTheRobotNoticeAndHonoursTheIgnoreKeyword()
    {
        var robot = World(BenchKinds.RobotMod, false, [Chem]);
        var open = Assert.IsType<WorkbenchOpenResult>(new WorkbenchService(robot.Reader, robot.Items).Open(Bench));
        Assert.Null(open.Bench);
        Assert.Equal(BenchKinds.RobotNotice, open.Notice);
        var frame = World(BenchKinds.PowerArmor, true, [Chem]);
        Assert.Null(new WorkbenchService(frame.Reader, frame.Items).Open(Bench));
        var ignored = World(BenchKinds.Alchemy, false, [Chem, "000100:Fallout4.esm"]);
        ignored.Reader.Add("001001:Fallout4.esm", "DFOB", "IgnoreWorkbenchDataKeyword_DO").Scalars["DFOB\\Object"] = "000100:Fallout4.esm";
        var byKeywords = Assert.IsType<WorkbenchOpenResult>(new WorkbenchService(ignored.Reader, ignored.Items).Open(Bench));
        Assert.NotNull(byKeywords.Bench);
        Assert.Null(byKeywords.Type);
    }

    [Fact]
    public void OpenWithStashSpendsLinkedWorkshopStockOnCraftsAndLooseMods()
    {
        var (reader, items) = World(BenchKinds.Alchemy, false, [Chem]);
        items.Remove(Steel, 2);
        var stash = new PlayerItems();
        stash.Add(Steel, 2);
        var open = Assert.IsType<WorkbenchOpenResult>(new WorkbenchService(reader, items, stash: [stash]).Open(Bench));
        Assert.NotNull(open.Bench);
        Assert.Equal(2, open.Bench!.AvailableCount(Steel));
        Assert.True(open.Bench.Craft(RecordBenchRecipes.TargetId, "", Recipe).Ok);
        Assert.Equal(0, items.CountOf(Steel));
        Assert.Equal(1, stash.CountOf(Steel));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;


internal sealed class FakeWorkbenchRecipes : IWorkbenchRecipes
{
    public string Title { get; set; } = "Bench";
    public string ApplyVerb { get; set; } = string.Empty;
    public string Stamp { get; set; } = "1";
    public int Have { get; set; } = 2;
    public bool MatchT1Only { get; set; }
    public bool CraftThrows { get; set; }
    public ActionResult Result { get; set; } = new(true);
    public Action? OnCraft { get; set; }
    public List<string> Crafts { get; } = new();
    public List<WorkbenchTarget> TargetList { get; } = new();
    public List<WorkbenchSlot> SlotList { get; } = new();
    public List<WorkbenchOption> OptionList { get; } = new();
    public Dictionary<string, WorkbenchOptionState> States { get; } = new();
    public List<WorkshopMaterial> Needs { get; } = new();

    public IReadOnlyList<WorkbenchTarget> Targets => TargetList;

    public IReadOnlyList<WorkbenchSlot> SlotsOf(string targetId) =>
        !MatchT1Only || targetId == "t1" ? SlotList.ToArray() : Array.Empty<WorkbenchSlot>();

    public IReadOnlyList<WorkbenchOption> OptionsOf(string targetId, string slotId) =>
        !MatchT1Only || (targetId == "t1" && slotId == "s1") ? OptionList.ToArray() : Array.Empty<WorkbenchOption>();

    public WorkbenchOptionState StateOf(string targetId, string slotId, string optionId) =>
        States.GetValueOrDefault(optionId, WorkbenchOptionState.Available);

    public IReadOnlyList<WorkshopMaterial> Requirements(string targetId, string slotId, string optionId) => Needs.ToArray();

    public int AvailableCount(string materialId) => Have;

    public ActionResult Craft(string targetId, string slotId, string optionId)
    {
        if (CraftThrows) throw new InvalidOperationException("boom");
        Crafts.Add(optionId);
        OnCraft?.Invoke();
        return Result;
    }

    public static FakeWorkbenchRecipes ForController()
    {
        var r = new FakeWorkbenchRecipes { Title = "Weapon bench", MatchT1Only = true };
        r.TargetList.Add(new WorkbenchTarget("t1", "Rifle") { Description = "A long rifle." });
        r.SlotList.Add(new WorkbenchSlot("s1", "Barrel") { Current = "Standard" });
        r.OptionList.AddRange(new[]
        {
            new WorkbenchOption("o1", "Long") { Description = "Longer barrel." },
            new WorkbenchOption("o2", "Short"),
            new WorkbenchOption("o3", "Heavy"),
        });
        r.States["o2"] = WorkbenchOptionState.Installed;
        r.States["o3"] = WorkbenchOptionState.LackingMaterials;
        r.Needs.Add(new WorkshopMaterial("steel", "Steel", 4));
        return r;
    }

    public static FakeWorkbenchRecipes ForRename()
    {
        var r = new FakeWorkbenchRecipes { Have = 0 };
        r.TargetList.AddRange(new[] { new WorkbenchTarget("t1", "Rifle"), new WorkbenchTarget("t2", "Pistol") });
        r.SlotList.Add(new WorkbenchSlot("s1", "Barrel"));
        return r;
    }

    public static FakeWorkbenchRecipes ForEdge()
    {
        var r = new FakeWorkbenchRecipes();
        r.TargetList.Add(new WorkbenchTarget("t1", "Rifle"));
        r.SlotList.Add(new WorkbenchSlot("s1", "Barrel"));
        r.OptionList.AddRange(new[] { new WorkbenchOption("o1", "Long"), new WorkbenchOption("o2", "Short") });
        r.Needs.Add(new WorkshopMaterial("steel", "Steel", 4));
        return r;
    }
}



}
