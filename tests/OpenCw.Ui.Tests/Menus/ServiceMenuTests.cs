using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Service;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class ServiceContentLibraryTests
{
    static ContentItem Item(string name, ContentType type, bool on, string author, string description, params ContentFile[] files) =>
        new(name, type, on, author, description, files);

    static InMemoryContentLibrary Library() => new(new[]
    {
        Item("Alpha.esp", ContentType.Installed, true, "Zoe", "Adds guns", new ContentFile("Data/a.esp", 2048), new ContentFile("Data/a.ba2", 1048576)),
        Item("ccBeta.esl", ContentType.CreationClub, false, "", "", new ContentFile("Data/b.esl", 512)),
        Item("Gamma.esp", ContentType.Installed, true, "Abe", "Big world", new ContentFile("Data/g.ba2", 5000000)),
        Item("Delta.esp", ContentType.Installed, false, "Abe", "", new ContentFile("Data/d.esp", 512)),
    });

    static string[] Visible(ContentLibraryModel model) => model.View.Inner.Rows.Select(i => i.FileName).ToArray();

    [Fact]
    public void Lists_every_item_with_its_state_and_type()
    {
        var model = new ContentLibraryModel(Library());

        Assert.Equal(new[] { "Alpha.esp", "ccBeta.esl", "Gamma.esp", "Delta.esp" }, Visible(model));
        Assert.Equal("[x] Alpha.esp  Installed plugin", model.View.RowText(0));
        Assert.Equal("[ ] ccBeta.esl  Creation Club (manifest)", model.View.RowText(1));
        Assert.Empty(model.View.Tabs);
    }

    [Fact]
    public void Details_say_not_supplied_for_missing_author_and_description()
    {
        var model = new ContentLibraryModel(Library());
        model.View.Select(1);

        var text = model.DetailText;

        Assert.Contains("Type: Creation Club (manifest)", text);
        Assert.Contains("Enabled: No (active profile)", text);
        Assert.Contains("Author: not supplied", text);
        Assert.Contains("Description: not supplied", text);
    }

    [Fact]
    public void Details_list_associated_files_and_their_total_size()
    {
        var model = new ContentLibraryModel(Library());

        var text = model.DetailText;

        Assert.Contains("Associated files: 1.0 MB total (not the package size)", text);
        Assert.Contains("Data/a.esp (2.0 KB, 2048 bytes)", text);
        Assert.Contains("Data/a.ba2 (1.0 MB, 1048576 bytes)", text);
    }

    [Fact]
    public void Details_show_a_read_error()
    {
        var library = new InMemoryContentLibrary(new[] { Item("Bad.esp", ContentType.Installed, true, "", "") with { Error = "header damaged" } });
        var model = new ContentLibraryModel(library);

        Assert.Contains("Error: header damaged", model.DetailText);
        Assert.EndsWith("(error)", model.View.RowText(0));
    }

    [Fact]
    public void Search_matches_name_author_and_description_ignoring_case()
    {
        var model = new ContentLibraryModel(Library());

        model.View.SetSearch("zoe");
        Assert.Equal(new[] { "Alpha.esp" }, Visible(model));

        model.View.SetSearch("BIG WORLD");
        Assert.Equal(new[] { "Gamma.esp" }, Visible(model));

        model.View.SetSearch("ccbeta");
        Assert.Equal(new[] { "ccBeta.esl" }, Visible(model));
    }

    [Fact]
    public void Size_sort_puts_the_largest_first_and_breaks_ties_by_name()
    {
        var model = new ContentLibraryModel(Library());

        model.View.SortBy(2);

        Assert.Equal(new[] { "Gamma.esp", "Alpha.esp", "ccBeta.esl", "Delta.esp" }, Visible(model));
    }

    [Fact]
    public void Author_sort_breaks_ties_by_name_and_next_sort_button_steps_through_the_keys()
    {
        var model = new ContentLibraryModel(Library());

        model.View.Handle(MenuInputAction.TabNext);
        Assert.Equal(0, model.View.SortIndex);
        Assert.Equal(new[] { "Alpha.esp", "ccBeta.esl", "Delta.esp", "Gamma.esp" }, Visible(model));

        model.View.Handle(MenuInputAction.TabNext);
        Assert.True(model.View.SortDescending);

        model.View.Handle(MenuInputAction.TabNext);
        Assert.Equal(1, model.View.SortIndex);
        Assert.False(model.View.SortDescending);
        Assert.Equal(new[] { "ccBeta.esl", "Delta.esp", "Gamma.esp", "Alpha.esp" }, Visible(model));
    }

    [Fact]
    public void Previous_sort_button_starts_a_sort_then_flips_its_direction()
    {
        var model = new ContentLibraryModel(Library());

        model.View.Handle(MenuInputAction.TabPrev);
        Assert.Equal(0, model.View.SortIndex);
        Assert.False(model.View.SortDescending);

        model.View.Handle(MenuInputAction.TabPrev);
        Assert.True(model.View.SortDescending);
        Assert.Equal(new[] { "Gamma.esp", "Delta.esp", "ccBeta.esl", "Alpha.esp" }, Visible(model));
    }

    [Fact]
    public void Selection_follows_the_item_across_sort_and_reload()
    {
        var model = new ContentLibraryModel(Library());
        model.View.Select(2);

        model.View.SortBy(2);
        Assert.Equal("Gamma.esp", model.Selected?.FileName);

        model.Reload();
        Assert.Equal("Gamma.esp", model.Selected?.FileName);
    }

    [Fact]
    public void Accept_and_mouse_activation_ask_to_manage_the_selected_item()
    {
        var model = new ContentLibraryModel(Library());
        var asked = new List<string>();
        model.ManageRequested += item => asked.Add(item.FileName);
        model.View.Select(2);

        Assert.True(model.View.Handle(MenuInputAction.Accept));
        Assert.True(model.View.Activate(1));

        Assert.Equal(new[] { "Gamma.esp", "ccBeta.esl" }, asked);
    }

    [Fact]
    public void Nothing_to_manage_when_the_search_matches_nothing()
    {
        var model = new ContentLibraryModel(Library());
        var asked = 0;
        model.ManageRequested += _ => asked++;
        model.View.SetSearch("no such content");

        Assert.False(model.Manage());

        Assert.Equal(0, asked);
        Assert.Equal("No content matches.", model.DetailText);
    }

    [Fact]
    public void Reload_re_reads_the_library_and_picks_up_the_enabled_state_from_the_profile()
    {
        var enabled = new HashSet<string> { "Alpha.esp" };
        var library = Library();
        library.EnabledOf = name => enabled.Contains(name);
        var model = new ContentLibraryModel(library);
        Assert.Equal("[ ] Gamma.esp  Installed plugin", model.View.RowText(2));
        Assert.Equal(1, library.LoadCount);

        enabled.Add("Gamma.esp");
        Assert.True(model.View.Handle(MenuInputAction.Compare));

        Assert.Equal(2, library.LoadCount);
        Assert.Equal("[x] Gamma.esp  Installed plugin", model.View.RowText(2));
        Assert.Contains("Reloaded.", model.DetailText);
    }

    [Fact]
    public void Hints_label_the_service_actions()
    {
        var model = new ContentLibraryModel(Library());

        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "Manage");
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Compare && h.Label == "Reload");
    }

    [Fact]
    public void Byte_sizes_are_formatted_with_one_decimal_and_invariant_digits()
    {
        Assert.Equal("0 B", ServiceText.Bytes(0));
        Assert.Equal("1023 B", ServiceText.Bytes(1023));
        Assert.Equal("1.0 KB", ServiceText.Bytes(1024));
        Assert.Equal("1.5 MB", ServiceText.Bytes(1572864));
    }

    [Fact]
    public void The_sort_direction_hint_says_name_sort_until_a_sort_is_active()
    {
        var model = new ContentLibraryModel(Library());
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.TabPrev && h.Label == "Sort by name");

        model.View.Handle(MenuInputAction.TabPrev);

        Assert.Equal(0, model.View.SortIndex);
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.TabPrev && h.Label == "Flip sort direction");
    }
}

public class ServiceProfileTests
{
    static (ProfilePickerModel Model, InMemoryProfileStore Store) Make(bool inGame = false)
    {
        var store = new InMemoryProfileStore();
        return (new ProfilePickerModel(store, inGame), store);
    }

    static (ProfilePickerModel Model, InMemoryProfileStore Store) WithWork(bool inGame = false)
    {
        var made = Make(inGame);
        Assert.True(made.Model.Create("Work"));
        return made;
    }

    static string Lines(ProfilePickerModel model) => model.DetailText.Replace("\r\n", "\n");

    static string[] Names(ProfilePickerModel model) => model.View.Inner.Rows.Select(p => p.Name).ToArray();

    [Fact]
    public void Name_rule_trims_and_rejects_empty_long_and_control_names()
    {
        Assert.Equal("Enter a profile name.", ProfileNames.Check(""));
        Assert.Equal("Enter a profile name.", ProfileNames.Check("   "));
        Assert.Equal("Enter a profile name.", ProfileNames.Check(null));
        Assert.Equal("Names cannot contain control characters.", ProfileNames.Check("a\u0001b"));
        Assert.Equal("Names are limited to 64 characters.", ProfileNames.Check(new string('a', 65)));
        Assert.Null(ProfileNames.Check(new string('a', 64)));
        Assert.Null(ProfileNames.Check("  padded  "));
        Assert.Equal("padded", ProfileNames.Normalize("  padded  "));
    }

    [Fact]
    public void Name_length_counts_characters_not_utf16_units()
    {
        Assert.Null(ProfileNames.Check(string.Concat(Enumerable.Repeat("\U0001F600", 64))));
        Assert.Equal("Names are limited to 64 characters.", ProfileNames.Check(string.Concat(Enumerable.Repeat("\U0001F600", 65))));
    }

    [Fact]
    public void Lists_the_default_profile_as_active()
    {
        var (model, _) = Make();

        Assert.Equal(new[] { "Default" }, Names(model));
        Assert.Equal("* Default (default) (active)", model.View.RowText(0));
        Assert.Equal("1 profile(s), active: Default", model.Summary);
        Assert.Contains("This is the default profile and cannot be deleted.", model.DetailText);
    }

    [Fact]
    public void Create_selects_the_new_profile_without_activating_it()
    {
        var (model, store) = Make();

        Assert.True(model.Create("  Work  "));

        Assert.Equal(new[] { "Default", "Work" }, Names(model));
        Assert.Equal("Work", model.Selected?.Name);
        Assert.Equal("default", store.ActiveId);
        Assert.Equal("default", model.ActiveId);
        Assert.Empty(store.ChosenIds);
        Assert.Contains("State: not active", model.DetailText);
        Assert.Contains("not active until you choose it", model.Status);
    }

    [Fact]
    public void Create_with_an_invalid_name_changes_nothing()
    {
        var (model, _) = Make();

        Assert.False(model.Create("   "));

        Assert.Equal(new[] { "Default" }, Names(model));
        Assert.Equal("Enter a profile name.", model.Status);
    }

    [Fact]
    public void A_failing_store_shows_a_status_and_keeps_the_list()
    {
        var (model, store) = Make();
        store.FailWrites = true;

        Assert.False(model.Create("Work"));

        Assert.Equal(new[] { "Default" }, Names(model));
        Assert.StartsWith("Create failed:", model.Status);
    }

    [Fact]
    public void Compare_asks_for_a_new_name_and_favourite_asks_to_rename_the_selection()
    {
        var (model, _) = WithWork();
        var requests = new List<NameRequest>();
        model.NameRequested += requests.Add;

        Assert.True(model.View.Handle(MenuInputAction.Compare));
        Assert.True(model.View.Handle(MenuInputAction.Favourite));

        Assert.Equal(new[] { new NameRequest(NameRequestKind.Create, ""), new NameRequest(NameRequestKind.Rename, "Work") }, requests);
    }

    [Fact]
    public void Rename_changes_the_selected_profile_and_keeps_it_selected()
    {
        var (model, _) = WithWork();
        model.RequestRename();

        Assert.True(model.Rename("  Play  "));

        Assert.Equal(new[] { "Default", "Play" }, Names(model));
        Assert.Equal("Play", model.Selected?.Name);
    }

    [Fact]
    public void Rename_without_a_request_or_with_a_bad_name_is_refused()
    {
        var (model, _) = WithWork();

        Assert.False(model.Rename("Play"));

        model.RequestRename();
        Assert.False(model.Rename(new string('x', 65)));
        Assert.Equal(new[] { "Default", "Work" }, Names(model));
        Assert.Contains("limited to 64", model.Status);
    }

    [Fact]
    public void A_failed_rename_reports_the_store_error()
    {
        var (model, store) = WithWork();
        model.RequestRename();
        store.FailWrites = true;

        Assert.False(model.Rename("Play"));

        Assert.StartsWith("Rename failed:", model.Status);
        Assert.Equal(new[] { "Default", "Work" }, Names(model));
    }

    [Fact]
    public void A_cancelled_name_prompt_leaves_nothing_to_rename()
    {
        var (model, _) = WithWork();
        model.RequestRename();

        model.RequestFailed("Could not open the name prompt.");

        Assert.False(model.Rename("Play"));
        Assert.Equal("Could not open the name prompt.", model.Status);
    }

    [Fact]
    public void The_default_profile_cannot_be_deleted()
    {
        var (model, store) = WithWork();
        model.View.Select(0);

        Assert.False(model.RequestDelete());

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Contains("default profile cannot be deleted", model.Status);
        Assert.Equal(2, store.List().Count);
    }

    [Fact]
    public void The_active_profile_cannot_be_deleted()
    {
        var (model, _) = WithWork();
        model.Choose();

        Assert.False(model.RequestDelete());

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Contains("active profile cannot be deleted", model.Status);
    }

    [Fact]
    public void Delete_waits_for_confirmation_then_moves_the_profile_to_deleted()
    {
        var (model, store) = WithWork();
        var asked = new List<ConfirmRequest>();
        model.ConfirmRequested += asked.Add;

        Assert.True(model.View.Handle(MenuInputAction.TabNext));

        Assert.Equal(ProfilePending.Delete, model.Pending);
        Assert.Equal("Delete profile", Assert.Single(asked).Title);
        Assert.Equal(2, store.List().Count);

        Assert.True(model.View.Handle(MenuInputAction.Accept));

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Equal(new[] { "Default" }, Names(model));
        Assert.Equal(new[] { "Work" }, store.Deleted().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Back_cancels_a_pending_delete_and_other_input_is_swallowed_meanwhile()
    {
        var (model, store) = WithWork();
        model.View.Handle(MenuInputAction.TabNext);

        Assert.True(model.View.Handle(MenuInputAction.Down));
        Assert.True(model.View.Handle(MenuInputAction.Compare));
        Assert.Equal(ProfilePending.Delete, model.Pending);

        Assert.True(model.View.Handle(MenuInputAction.Back));

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Equal("Cancelled.", model.Status);
        Assert.Equal(2, store.List().Count);
        Assert.Empty(store.Deleted());
    }

    [Fact]
    public void Deleted_view_lists_deleted_profiles_and_accept_restores_one()
    {
        var (model, store) = WithWork();
        model.View.Handle(MenuInputAction.TabNext);
        model.View.Handle(MenuInputAction.Accept);

        model.View.Handle(MenuInputAction.TabPrev);

        Assert.True(model.ShowingDeleted);
        Assert.Equal(new[] { "Work" }, Names(model));
        Assert.Equal("Work (deleted)", model.View.RowText(0));

        Assert.True(model.View.Handle(MenuInputAction.Accept));

        Assert.Empty(model.View.Inner.Rows);
        Assert.Empty(store.Deleted());
        Assert.Equal(new[] { "Default", "Work" }, store.List().Select(p => p.Name).ToArray());
        Assert.Equal("No deleted profiles.", model.DetailText.Split('\n')[0].TrimEnd());
    }

    [Fact]
    public void Back_leaves_the_deleted_view_before_it_closes_the_menu()
    {
        var (model, _) = WithWork();
        model.View.Handle(MenuInputAction.TabPrev);
        Assert.True(model.ShowingDeleted);

        Assert.True(model.View.Handle(MenuInputAction.Back));
        Assert.False(model.ShowingDeleted);

        Assert.False(model.View.Handle(MenuInputAction.Back));
    }

    [Fact]
    public void Create_and_delete_are_not_offered_in_the_deleted_view()
    {
        var (model, _) = WithWork();
        model.View.Handle(MenuInputAction.TabPrev);
        var asked = 0;
        model.NameRequested += _ => asked++;

        Assert.False(model.RequestCreate());
        Assert.False(model.RequestRename());
        Assert.False(model.RequestDelete());

        Assert.Equal(0, asked);
    }

    [Fact]
    public void Choosing_a_profile_makes_it_active_and_reports_it()
    {
        var (model, store) = WithWork();
        var chosen = new List<string>();
        model.ProfileChosen += p => chosen.Add(p.Name);

        Assert.True(model.View.Handle(MenuInputAction.Accept));

        Assert.Equal("p1", store.ActiveId);
        Assert.Equal(new[] { "p1" }, store.ChosenIds);
        Assert.Equal(new[] { "Work" }, chosen);
        Assert.Equal("  Default (default)", model.View.RowText(0));
        Assert.Equal("* Work (active)", model.View.RowText(1));
    }

    [Fact]
    public void Choosing_the_already_active_profile_does_nothing()
    {
        var (model, store) = Make();
        var chosen = 0;
        model.ProfileChosen += _ => chosen++;

        Assert.False(model.Choose());

        Assert.Equal(0, chosen);
        Assert.Empty(store.ChosenIds);
        Assert.Contains("already the active profile", model.Status);
    }

    [Fact]
    public void A_store_that_cannot_switch_keeps_the_old_profile_and_says_so()
    {
        var (model, store) = WithWork();
        store.FailWrites = true;
        var chosen = 0;
        model.ProfileChosen += _ => chosen++;

        Assert.False(model.Choose());

        Assert.Equal(0, chosen);
        Assert.Equal("default", store.ActiveId);
        Assert.StartsWith("Could not switch profile:", model.Status);
    }

    [Fact]
    public void Switching_in_game_asks_first_and_cancel_keeps_the_profile()
    {
        var (model, store) = WithWork(inGame: true);
        var asked = new List<ConfirmRequest>();
        model.ConfirmRequested += asked.Add;

        Assert.True(model.Choose());

        Assert.Equal(ProfilePending.Switch, model.Pending);
        Assert.Equal("Switch profile", Assert.Single(asked).Title);
        Assert.Equal("default", store.ActiveId);

        model.View.Handle(MenuInputAction.Back);

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Equal("default", store.ActiveId);
        Assert.Empty(store.ChosenIds);
    }

    [Fact]
    public void Confirming_an_in_game_switch_activates_the_profile_and_reports_it()
    {
        var (model, store) = WithWork(inGame: true);
        var chosen = new List<string>();
        model.ProfileChosen += p => chosen.Add(p.Id);
        model.Choose();

        Assert.True(model.View.Handle(MenuInputAction.Accept));

        Assert.Equal("p1", store.ActiveId);
        Assert.Equal(new[] { "p1" }, chosen);
    }

    [Fact]
    public void A_failed_host_switch_puts_the_previous_profile_back()
    {
        var (model, store) = WithWork();
        model.ProfileChosen += _ => model.SwitchFailed("The game could not load the profile.");

        model.Choose();

        Assert.Equal("default", store.ActiveId);
        Assert.Equal(new[] { "p1", "default" }, store.ChosenIds);
        Assert.Contains("The game could not load the profile.", model.Status);
        Assert.Contains("previous profile is still active", model.Status);
        Assert.Equal("* Default (default) (active)", model.View.RowText(0));
    }

    [Fact]
    public void A_failed_host_switch_reports_when_the_previous_profile_cannot_be_restored()
    {
        var (model, store) = WithWork();
        model.ProfileChosen += _ =>
        {
            store.FailWrites = true;
            model.SwitchFailed("The game could not load the profile.");
        };

        model.Choose();

        Assert.Equal("p1", store.ActiveId);
        Assert.Contains("previous profile could not be restored", model.Status);
    }

    [Fact]
    public void Detail_text_is_the_exact_name_state_and_status_lines()
    {
        var (model, _) = Make();
        Assert.Equal("Default\nState: active\nThis is the default profile and cannot be deleted.", Lines(model));

        model.Create("Work");

        Assert.Equal("Work\nState: not active\n\nCreated \"Work\". It is not active until you choose it.", Lines(model));
    }

    [Fact]
    public void Rows_are_marked_active_default_and_inactive_with_exact_text()
    {
        var (model, _) = WithWork();

        Assert.Equal("* Default (default) (active)", model.View.RowText(0));
        Assert.Equal("  Work", model.View.RowText(1));
        Assert.Equal(string.Empty, model.View.RowText(2));
        Assert.Equal(string.Empty, model.View.RowText(-1));
        Assert.Equal("2 profile(s), active: Default", model.Summary);
    }

    [Fact]
    public void The_deleted_view_has_its_own_summary_detail_and_hints()
    {
        var (model, _) = WithWork();
        model.View.Handle(MenuInputAction.TabNext);
        model.View.Handle(MenuInputAction.Accept);
        model.View.Handle(MenuInputAction.TabPrev);

        Assert.Equal("1 deleted profile(s)", model.Summary);
        Assert.Equal("Work\nState: deleted (can be restored)", Lines(model));
        Assert.Equal(new[]
        {
            (MenuInputAction.Accept, "Restore"),
            (MenuInputAction.Back, "Show profiles"),
            (MenuInputAction.Search, "Search"),
            (MenuInputAction.TabPrev, "Show profiles"),
        }, model.View.Hints.Select(h => (h.Action, h.Label)).ToArray());
    }

    [Fact]
    public void The_normal_and_confirming_hint_lists_are_exact()
    {
        var (model, _) = WithWork();

        Assert.Equal(new[]
        {
            (MenuInputAction.Accept, "Choose"),
            (MenuInputAction.Back, "Back"),
            (MenuInputAction.Search, "Search"),
            (MenuInputAction.Compare, "New profile"),
            (MenuInputAction.Favourite, "Rename"),
            (MenuInputAction.TabNext, "Delete"),
            (MenuInputAction.TabPrev, "Show deleted"),
        }, model.View.Hints.Select(h => (h.Action, h.Label)).ToArray());

        model.RequestDelete();

        Assert.Equal(new[] { (MenuInputAction.Accept, "Confirm"), (MenuInputAction.Back, "Cancel") },
            model.View.Hints.Select(h => (h.Action, h.Label)).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Switching_is_refused_before_any_question_when_no_switch_handler_exists(bool inGame)
    {
        var (model, store) = WithWork(inGame: inGame);
        var asked = 0;
        model.ConfirmRequested += _ => asked++;
        model.CanSwitch = () => false;
        model.View.Handle(MenuInputAction.Down);

        Assert.True(model.View.Handle(MenuInputAction.Accept));

        Assert.Equal(0, asked);
        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Equal(ProfilePickerModel.SwitchUnavailable, model.Status);
        Assert.Equal("default", store.ActiveId);
    }

    [Fact]
    public void The_switch_message_does_not_read_as_a_placeholder()
    {
        Assert.DoesNotContain("yet", ProfilePickerModel.SwitchUnavailable);
        Assert.DoesNotContain("not connected", ProfilePickerModel.SwitchUnavailable);
    }

    [Fact]
    public void A_confirmation_that_cannot_be_queued_says_another_dialog_is_open()
    {
        var (model, _) = WithWork(inGame: true);
        model.ConfirmRequested += _ => model.CancelPending(ServiceText.DialogBusy);
        model.View.Handle(MenuInputAction.Down);

        model.View.Handle(MenuInputAction.Accept);

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Equal("Another dialog is open. Try again.", model.Status);
    }

    [Fact]
    public void The_name_hint_is_built_from_the_name_limit()
    {
        Assert.Equal("Profile names are plain text, 1 to " + ProfileNames.MaxLength + " characters.", ProfileNames.NameHint);
    }
}

public class ServiceSetupTests
{
    static InMemorySetupSteps Steps(params string[] items) =>
        new(items.Length == 0 ? new[] { "a", "b", "c" } : items);

    static void Confirm(SetupModel model, int index)
    {
        Assert.True(model.View.Select(index));
        model.View.Handle(MenuInputAction.Accept);
    }

    static SetupModel Ready(InMemorySetupSteps steps)
    {
        var model = new SetupModel(steps);
        Confirm(model, 0);
        Confirm(model, 1);
        return model;
    }

    static SetupModel Running(InMemorySetupSteps steps)
    {
        var model = Ready(steps);
        Confirm(model, 2);
        Assert.True(model.IsRunning);
        return model;
    }

    static void Drain(SetupModel model)
    {
        var guard = 0;
        while (model.Pump())
            Assert.True(++guard < 10000);
    }

    [Fact]
    public void Lists_the_steps_with_the_detected_values()
    {
        var model = new SetupModel(Steps());

        Assert.Equal(3, model.Rows.Count);
        Assert.Equal("Interface.ba2", model.Rows[0].Value);
        Assert.Equal("Converted", model.Rows[1].Value);
        Assert.Equal("1. Game interface archive - not done", model.View.RowText(0));
        Assert.Equal("0 of 3 steps done", model.Summary);
        Assert.Empty(model.View.Tabs);
    }

    [Fact]
    public void A_step_cannot_start_before_the_earlier_ones_are_done()
    {
        var steps = Steps();
        var model = new SetupModel(steps);

        Assert.True(model.View.Select(2));
        Assert.True(model.View.Handle(MenuInputAction.Accept));

        Assert.False(model.IsRunning);
        Assert.Equal(0, steps.StartCalls);
        Assert.Contains("Finish \"Game interface archive\" first.", model.Status);
    }

    [Fact]
    public void Confirming_a_valid_step_marks_it_done_and_unlocks_the_next()
    {
        var model = new SetupModel(Steps());

        Confirm(model, 0);

        Assert.Equal(SetupStepState.Done, model.Rows[0].State);
        Assert.Equal("1. Game interface archive - done", model.View.RowText(0));
        Assert.Equal("1 of 3 steps done", model.Summary);

        Confirm(model, 1);
        Assert.Equal(SetupStepState.Done, model.Rows[1].State);
    }

    [Fact]
    public void Mouse_activation_confirms_the_clicked_step()
    {
        var model = new SetupModel(Steps());

        Assert.True(model.View.Activate(0));

        Assert.Equal(SetupStepState.Done, model.Rows[0].State);
    }

    [Fact]
    public void An_invalid_detected_path_blocks_the_step_and_everything_after_it()
    {
        var steps = new InMemorySetupSteps(new[] { "a" }) { ArchiveDetected = "Interface.zip" };
        var model = new SetupModel(steps);

        Confirm(model, 0);

        Assert.Equal(SetupStepState.Invalid, model.Rows[0].State);
        Assert.Equal("The archive path must end in .ba2.", model.Rows[0].Message);
        Assert.Equal("1. Game interface archive - needs attention", model.View.RowText(0));

        Confirm(model, 1);
        Assert.Equal(SetupStepState.Pending, model.Rows[1].State);
        Assert.Contains("Finish \"Game interface archive\" first.", model.Status);
    }

    [Fact]
    public void Editing_the_value_fixes_an_invalid_step()
    {
        var steps = new InMemorySetupSteps(new[] { "a" }) { ArchiveDetected = "Interface.zip" };
        var model = new SetupModel(steps);
        Confirm(model, 0);
        var asked = new List<SetupStepRow>();
        model.ValueRequested += asked.Add;
        model.View.Select(0);

        Assert.True(model.View.Handle(MenuInputAction.Compare));
        Assert.Same(model.Rows[0], Assert.Single(asked));

        Assert.True(model.SetValue("  Other.ba2 "));

        Assert.Equal("Other.ba2", model.Rows[0].Value);
        Assert.Equal(SetupStepState.Pending, model.Rows[0].State);
        Confirm(model, 0);
        Assert.Equal(SetupStepState.Done, model.Rows[0].State);
    }

    [Fact]
    public void Entering_a_bad_value_keeps_the_step_invalid()
    {
        var model = new SetupModel(Steps());
        model.View.Select(0);
        model.RequestValue();

        Assert.False(model.SetValue("Interface.zip"));

        Assert.Equal(SetupStepState.Invalid, model.Rows[0].State);
        Assert.Equal("The archive path must end in .ba2.", model.Status);
    }

    [Fact]
    public void A_value_can_only_be_edited_on_editable_steps_and_never_set_unasked()
    {
        var model = new SetupModel(Steps());
        var asked = 0;
        model.ValueRequested += _ => asked++;
        model.View.Select(2);

        Assert.False(model.RequestValue());
        Assert.False(model.SetValue("Other.ba2"));

        Assert.Equal(0, asked);
        Assert.Equal("Interface.ba2", model.Rows[0].Value);
    }

    [Fact]
    public void Changing_an_earlier_value_sends_later_done_steps_back_to_pending()
    {
        var model = Ready(Steps());
        model.View.Select(0);
        model.RequestValue();

        model.SetValue("Other.ba2");

        Assert.Equal(SetupStepState.Pending, model.Rows[0].State);
        Assert.Equal(SetupStepState.Pending, model.Rows[1].State);
    }

    [Fact]
    public void A_run_advances_one_item_per_pump_across_two_phases_of_half_the_bar_each()
    {
        var steps = Steps();
        var model = Running(steps);
        var fractions = new List<double>();

        while (model.Pump())
            fractions.Add(model.Fraction);

        Assert.Equal(5, fractions.Count);
        for (var i = 0; i < fractions.Count; i++)
            Assert.Equal((i + 1) / 6.0, fractions[i], 6);
        Assert.Equal(1.0, model.Fraction, 6);
        Assert.False(model.IsRunning);
        Assert.Equal(SetupStepState.Done, model.Rows[2].State);
        Assert.Equal(6, model.Results.Count);
        Assert.All(model.Results, r => Assert.Equal(SetupItemState.Written, r.State));
        Assert.Equal(1, steps.StartCalls);
    }

    [Fact]
    public void The_phase_name_changes_halfway_through()
    {
        var model = Running(Steps());

        model.Pump();
        Assert.Equal("Extracting movies", model.Progress?.Phase);
        Assert.Equal(0, model.Progress?.PhaseIndex);

        model.Pump();
        model.Pump();
        Assert.Equal("Converting art", model.Progress?.Phase);
        Assert.Equal(1, model.Progress?.PhaseIndex);
        Assert.Equal(0.5, model.Fraction, 6);
    }

    [Fact]
    public void Detail_text_shows_the_phase_item_and_a_text_bar_while_running()
    {
        var model = Running(Steps());

        model.Pump();

        var text = model.DetailText;
        Assert.Contains("Phase 1 of 2: Extracting movies, 1 of 3", text);
        Assert.Contains("Item: a", text);
        Assert.Contains("[###-----------------] 17%", text);
        Assert.Equal("3. Extract and convert - running", model.View.RowText(2));
    }

    [Fact]
    public void Finishing_the_last_step_records_setup_complete_once()
    {
        var steps = Steps();
        var model = Running(steps);

        Drain(model);

        Assert.True(model.AllDone);
        Assert.True(steps.IsComplete);
        Assert.Equal(1, steps.CompleteCalls);
        Assert.Equal("Setup complete.", model.Status);
        Assert.Equal("All steps done", model.Summary);
    }

    [Fact]
    public void An_already_complete_setup_is_not_recorded_again()
    {
        var steps = Steps();
        steps.MarkComplete();
        var model = Running(steps);

        Drain(model);

        Assert.Equal(1, steps.CompleteCalls);
    }

    [Fact]
    public void A_setup_that_cannot_be_recorded_says_so()
    {
        var steps = Steps();
        steps.CompleteResult = ServiceResult.Fail("disk full");
        var model = Running(steps);

        Drain(model);

        Assert.True(model.AllDone);
        Assert.False(steps.IsComplete);
        Assert.Equal("Setup finished but could not be recorded: disk full", model.Status);
    }

    [Fact]
    public void Item_errors_do_not_stop_the_run_and_the_other_items_still_complete()
    {
        var steps = Steps();
        steps.FailItems.Add("b");
        var model = Running(steps);

        Drain(model);

        Assert.Equal(SetupStepState.Done, model.Rows[2].State);
        Assert.Equal(2, model.Results.Count(r => r.State == SetupItemState.Error));
        Assert.Equal(4, model.Results.Count(r => r.State == SetupItemState.Written));
        Assert.Equal("Finished with 2 failed item(s); the others completed.", model.Rows[2].Message);
        Assert.Contains("b: Error - Could not read this item.", model.DetailText);
        Assert.Equal(1, steps.CompleteCalls);
    }

    [Fact]
    public void Cancel_stops_before_the_next_item_and_keeps_the_finished_ones()
    {
        var steps = Steps();
        var model = Running(steps);
        model.Pump();

        Assert.True(model.View.Handle(MenuInputAction.Favourite));
        Assert.True(model.IsStopping);
        Assert.False(model.Pump());

        Assert.False(model.IsRunning);
        Assert.False(model.IsStopping);
        Assert.Equal(SetupStepState.Cancelled, model.Rows[2].State);
        Assert.Equal("Cancelled. Choose this step again to resume.", model.Rows[2].Message);
        Assert.Equal(new[] { "a" }, model.Results.Select(r => r.Item).ToArray());
        Assert.Equal(0, steps.CompleteCalls);
        Assert.Equal("2 of 3 steps done", model.Summary);
    }

    [Fact]
    public void A_second_run_cannot_start_while_the_first_is_stopping()
    {
        var steps = Steps();
        var model = Running(steps);
        model.Cancel();

        model.View.Handle(MenuInputAction.Accept);

        Assert.Equal("Wait for the current run to stop.", model.Status);
        Assert.Equal(1, steps.StartCalls);
        Assert.False(model.Cancel());
    }

    [Fact]
    public void Accept_while_a_step_is_running_is_refused()
    {
        var steps = Steps();
        var model = Running(steps);

        model.View.Handle(MenuInputAction.Accept);

        Assert.Equal("A step is already running.", model.Status);
        Assert.Equal(1, steps.StartCalls);
        Assert.False(model.RequestValue());
    }

    [Fact]
    public void A_cancelled_step_can_be_started_again_and_finish()
    {
        var steps = Steps();
        var model = Running(steps);
        model.Pump();
        model.Cancel();
        model.Pump();
        model.View.Select(2);
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "Resume");

        model.View.Handle(MenuInputAction.Accept);
        Assert.True(model.IsRunning);
        Assert.Equal(2, steps.StartCalls);
        Drain(model);

        Assert.Equal(SetupStepState.Done, model.Rows[2].State);
        Assert.Equal(1, steps.CompleteCalls);
    }

    [Fact]
    public void Back_cancels_a_running_step_and_lets_the_menu_close()
    {
        var model = Running(Steps());
        model.Pump();

        Assert.False(model.View.Handle(MenuInputAction.Back));

        Assert.True(model.IsStopping);
        model.Pump();
        Assert.Equal(SetupStepState.Cancelled, model.Rows[2].State);
    }

    [Fact]
    public void Back_with_nothing_running_just_closes()
    {
        var model = Ready(Steps());

        Assert.False(model.View.Handle(MenuInputAction.Back));

        Assert.False(model.IsStopping);
        Assert.False(model.Cancel());
    }

    [Fact]
    public void Pump_does_nothing_without_a_run()
    {
        var model = new SetupModel(Steps());

        Assert.False(model.Pump());
        Assert.Equal(0, model.Fraction);
    }

    [Fact]
    public void A_run_over_no_items_finishes_on_the_first_pump()
    {
        var steps = new InMemorySetupSteps(new List<string>());
        var model = Running(steps);

        Assert.False(model.Pump());

        Assert.Equal(SetupStepState.Done, model.Rows[2].State);
        Assert.Empty(model.Results);
    }

    [Fact]
    public void A_cancel_after_the_run_finished_does_not_mark_it_cancelled()
    {
        var run = Steps("a").Start(InMemorySetupSteps.RunStep, string.Empty)!;
        while (run.Advance())
        {
        }

        run.Cancel();

        Assert.True(run.Finished);
        Assert.False(run.Cancelled);
    }

    [Fact]
    public void Long_result_lists_show_only_the_newest_lines()
    {
        var items = Enumerable.Range(0, 250).Select(i => "i" + i).ToArray();
        var model = Running(new InMemorySetupSteps(items));

        Drain(model);

        var text = model.DetailText;
        Assert.Contains("Results (500):", text);
        Assert.Contains("... 300 earlier result(s) not shown", text);
        Assert.Contains("  i50: Written", text);
        Assert.DoesNotContain("  i49: Written", text);
        Assert.Equal(500, model.Results.Count);
    }

    [Fact]
    public void Hints_follow_the_selected_step_and_the_run_state()
    {
        var model = new SetupModel(Steps());

        model.View.Select(0);
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "Confirm");
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Compare && h.Label == "Edit value");

        model.View.Select(2);
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "Run");
        Assert.DoesNotContain(model.View.Hints, h => h.Action == MenuInputAction.Compare);

        Confirm(model, 0);
        Confirm(model, 1);
        Confirm(model, 2);
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Favourite && h.Label == "Cancel run");
    }

    [Fact]
    public void Text_bar_clamps_and_rounds()
    {
        Assert.Equal("[--------------------] 0%", SetupModel.Bar(0));
        Assert.Equal("[##########----------] 50%", SetupModel.Bar(0.5));
        Assert.Equal("[####################] 100%", SetupModel.Bar(2));
        Assert.Equal("[--------------------] 0%", SetupModel.Bar(-1));
    }

    [Fact]
    public void Progress_fraction_spreads_the_phases_over_the_whole_bar()
    {
        Assert.Equal(0.5, new SetupProgress("p", 1, 2, 0, 0, "").Fraction, 6);
        Assert.Equal(0.25, new SetupProgress("p", 0, 2, 1, 2, "").Fraction, 6);
        Assert.Equal(1.0, new SetupProgress("p", 1, 2, 9, 3, "").Fraction, 6);
        Assert.Equal(0.0, new SetupProgress("p", 0, 0, 1, 1, "").Fraction, 6);
    }

    sealed class StuckSteps : ISetupSteps
    {
        readonly InMemorySetupSteps _inner = new(new[] { "a" });

        public IReadOnlyList<SetupStepInfo> Steps => _inner.Steps;

        public bool IsComplete => false;

        public string Detect(string stepId) => _inner.Detect(stepId);

        public SetupValidation Validate(string stepId, string value) => _inner.Validate(stepId, value);

        public ISetupRun? Start(string stepId, string value) => new StuckRun();

        public ServiceResult MarkComplete() => _inner.MarkComplete();
    }

    sealed class StuckRun : ISetupRun
    {
        public SetupProgress Progress { get; } = new("Stuck", 0, 1, 0, 1, string.Empty);

        public bool Finished => false;

        public bool Cancelled => false;

        public IReadOnlyList<SetupItemResult> Results { get; } = new List<SetupItemResult>();

        public bool Advance() => true;

        public void Cancel()
        {
        }
    }

    [Fact]
    public void A_completed_setup_starts_every_row_done()
    {
        var steps = Steps();
        steps.MarkComplete();

        var model = new SetupModel(steps);

        Assert.True(model.AllDone);
        Assert.Equal("All steps done", model.Summary);
        Assert.Equal("1. Game interface archive - done", model.View.RowText(0));
        Assert.Equal("3. Extract and convert - done", model.View.RowText(2));
    }

    [Fact]
    public void An_unfinished_setup_still_starts_every_row_pending()
    {
        var model = new SetupModel(Steps());

        Assert.All(model.Rows, r => Assert.Equal(SetupStepState.Pending, r.State));
    }

    [Fact]
    public void Abort_finishes_a_running_setup_without_another_pump()
    {
        var model = Running(Steps());
        model.Pump();

        Assert.True(model.Abort());

        Assert.False(model.IsRunning);
        Assert.False(model.IsStopping);
        Assert.Equal(SetupStepState.Cancelled, model.Rows[2].State);
        Assert.Equal("Stopped. Finished items are kept.", model.Status);
        Assert.Equal(new[] { new SetupItemResult("a", SetupItemState.Written) }, model.Results);
    }

    [Fact]
    public void Abort_ends_a_run_that_ignores_cancel()
    {
        var model = new SetupModel(new StuckSteps());
        Confirm(model, 0);
        Confirm(model, 1);
        Confirm(model, 2);
        Assert.True(model.IsRunning);

        Assert.True(model.Abort());

        Assert.False(model.IsRunning);
        Assert.Equal(SetupStepState.Cancelled, model.Rows[2].State);
    }

    [Fact]
    public void Abort_does_nothing_when_no_run_is_active()
    {
        var model = new SetupModel(Steps());

        Assert.False(model.Abort());
        Assert.Equal(SetupStepState.Pending, model.Rows[0].State);
    }

    [Fact]
    public void A_cancelled_value_request_clears_the_pending_row_and_can_say_why()
    {
        var model = new SetupModel(Steps());
        model.View.Select(0);
        model.ValueRequested += _ => model.CancelValue(ServiceText.DialogBusy);

        Assert.False(model.RequestValue());

        Assert.Equal("Another dialog is open. Try again.", model.Status);
        Assert.False(model.SetValue("Other.ba2"));
        Assert.Equal("Interface.ba2", model.Rows[0].Value);
    }

    [Fact]
    public void Dismissing_the_value_prompt_clears_the_pending_row_silently()
    {
        var model = new SetupModel(Steps());
        model.View.Select(0);
        Assert.True(model.RequestValue());

        model.CancelValue();

        Assert.False(model.SetValue("Other.ba2"));
        Assert.Equal(string.Empty, model.Status);
    }

    [Fact]
    public void Editable_steps_carry_the_value_length_limit()
    {
        var model = new SetupModel(Steps());

        Assert.All(model.Rows.Where(r => r.Info.Editable), r => Assert.Equal(SetupStepInfo.DefaultMaxLength, r.Info.MaxLength));
        Assert.Equal(260, SetupStepInfo.DefaultMaxLength);
    }
}

public class ServiceListViewTests
{
    sealed record Row(string Id, string Name, double Weight);

    static readonly Row[] Rows =
    {
        new("a", "Alpha Rifle", 4),
        new("b", "Bravo Pistol", 2),
        new("c", "Charlie Hat", 1),
    };

    static ListMenuModel<Row> Model() =>
        new(Rows, r => r.Id, r => r.Name, null, r => r.Weight.ToString("0.##"), null,
            new[] { SortKey<Row>.By("Name", r => r.Name), SortKey<Row>.By("Weight", r => r.Weight) },
            new[] { new CompareStat<Row>("Weight", r => r.Weight, false) });

    static ServiceListView<Row> Make(out ListMenuModel<Row> model)
    {
        model = Model();
        return new ServiceListView<Row>(model, r => r.Name + "!");
    }

    static string[] Ids(ListMenuModel<Row> model) => model.Rows.Select(r => r.Id).ToArray();

    [Fact]
    public void Row_text_goes_through_the_display_function_and_detail_through_the_model()
    {
        var view = Make(out _);

        Assert.Equal("Alpha Rifle!", view.RowText(0));
        Assert.Equal("Charlie Hat!", view.RowText(2));
        Assert.Equal("2", view.RowDetail(1));
        Assert.Equal(string.Empty, view.RowText(-1));
        Assert.Equal(string.Empty, view.RowText(3));
        Assert.Equal(string.Empty, view.RowDetail(3));
    }

    [Fact]
    public void The_view_has_no_tabs_and_no_favourites_even_when_the_model_does()
    {
        var view = Make(out var model);
        model.ToggleFavourite();
        Assert.True(model.RowIsFavourite(0));

        view.SelectTab(1);

        Assert.Empty(view.Tabs);
        Assert.Equal(0, view.TabIndex);
        Assert.Equal(0, model.TabIndex);
        Assert.False(view.RowIsFavourite(0));
        Assert.False(view.ToggleFavouriteAt(1));
        Assert.False(model.RowIsFavourite(1));
    }

    [Fact]
    public void Comparing_is_always_off_even_when_the_model_has_a_pin_to_compare_against()
    {
        var view = Make(out var model);
        model.TogglePin();
        model.Select(1);
        Assert.True(model.IsComparing);

        Assert.False(view.IsComparing);
        Assert.Equal(string.Empty, view.CompareHeading);
        Assert.Empty(view.CompareRows);
    }

    [Fact]
    public void Selection_search_sort_and_window_state_come_from_the_model()
    {
        var view = Make(out var model);

        Assert.Equal(3, view.RowCount);
        Assert.True(view.Select(2));
        Assert.Equal(2, view.SelectedIndex);
        Assert.Equal("c", view.Selected!.Id);
        Assert.False(view.Select(3));
        Assert.False(view.Select(-1));

        view.SetViewRows(2);
        Assert.Equal(2, view.ViewRows);
        Assert.Equal(1, view.ScrollTop);

        view.SetSearch("pistol");
        Assert.Equal("pistol", view.SearchText);
        Assert.Equal(new[] { "b" }, Ids(model));
        Assert.Equal(1, view.RowCount);

        Assert.Equal(new[] { "Name", "Weight" }, view.SortNames.ToArray());
        view.SortBy(1);
        Assert.Equal(1, view.SortIndex);
        Assert.False(view.SortDescending);
        view.SortBy(1);
        Assert.True(view.SortDescending);
    }

    [Fact]
    public void The_sort_label_names_the_active_sort_and_direction()
    {
        var view = Make(out _);
        Assert.Equal("Sort", view.SortLabel);

        view.SortBy(0);
        Assert.Equal("Sort: Name ascending", view.SortLabel);

        view.SortBy(0);
        Assert.Equal("Sort: Name descending", view.SortLabel);

        view.SortBy(1);
        Assert.Equal("Sort: Weight ascending", view.SortLabel);
    }

    [Fact]
    public void The_summary_is_the_model_summary_unless_a_summary_text_is_supplied()
    {
        var view = Make(out _);
        Assert.Equal("3 of 3 shown", view.Summary);

        view.SummaryText = () => "custom";
        Assert.Equal("custom", view.Summary);

        view.SummaryText = null;
        Assert.Equal("3 of 3 shown", view.Summary);
    }

    [Fact]
    public void Hints_come_from_the_model_unless_a_hint_supplier_is_set_and_the_view_is_not_searching()
    {
        var view = Make(out _);

        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "Select"),
                new MenuHint(MenuInputAction.Back, "Back"),
                new MenuHint(MenuInputAction.Search, "Search"),
                new MenuHint(MenuInputAction.Sort, "Sort"),
                new MenuHint(MenuInputAction.Compare, "Compare"),
                new MenuHint(MenuInputAction.Favourite, "Favourite"),
                new MenuHint(MenuInputAction.TabPrev, "Previous: Favourites"),
                new MenuHint(MenuInputAction.TabNext, "Next: Favourites"),
            },
            view.Hints.ToArray());

        var custom = new[] { new MenuHint(MenuInputAction.Accept, "Open") };
        view.HintsOf = () => custom;
        Assert.Equal(custom, view.Hints.ToArray());

        view.BeginSearch();
        Assert.True(view.IsSearching);
        Assert.Equal(
            new[] { new MenuHint(MenuInputAction.Accept, "Done"), new MenuHint(MenuInputAction.Back, "Clear search") },
            view.Hints.ToArray());

        view.EndSearch(false);
        Assert.Equal(custom, view.Hints.ToArray());
    }

    [Fact]
    public void Activating_a_row_selects_it_ends_the_search_and_returns_what_the_extra_handler_says_for_accept()
    {
        var view = Make(out var model);
        var seen = new List<MenuInputAction>();
        view.Extra = action =>
        {
            seen.Add(action);
            return true;
        };
        view.BeginSearch();

        Assert.True(view.Activate(1));

        Assert.Equal(1, view.SelectedIndex);
        Assert.False(view.IsSearching);
        Assert.Equal(new[] { MenuInputAction.Accept }, seen);

        view.Extra = _ => false;
        Assert.False(view.Activate(2));
        Assert.Equal(2, model.SelectedIndex);
    }

    [Fact]
    public void Activating_a_missing_row_or_without_an_extra_handler_does_not_accept()
    {
        var view = Make(out _);
        var calls = 0;

        Assert.False(view.Activate(0));

        view.Extra = _ =>
        {
            calls++;
            return true;
        };
        Assert.False(view.Activate(3));
        Assert.False(view.Activate(-1));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void The_extra_handler_sees_a_key_first_and_can_consume_it()
    {
        var view = Make(out _);
        var seen = new List<MenuInputAction>();
        view.Extra = action =>
        {
            seen.Add(action);
            return action == MenuInputAction.Down;
        };

        Assert.True(view.Handle(MenuInputAction.Down));
        Assert.Equal(0, view.SelectedIndex);

        Assert.True(view.Handle(MenuInputAction.Up));
        Assert.Equal(new[] { MenuInputAction.Down, MenuInputAction.Up }, seen);
    }

    [Fact]
    public void A_key_the_extra_handler_declines_falls_through_to_the_model()
    {
        var view = Make(out var model);
        view.Extra = _ => false;
        Accepted(model, out var accepted);

        Assert.True(view.Handle(MenuInputAction.Down));
        Assert.Equal(1, view.SelectedIndex);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.Equal(new[] { "b" }, accepted);

        Assert.False(view.Handle(MenuInputAction.Left));
    }

    [Fact]
    public void Without_an_extra_handler_keys_go_straight_to_the_model()
    {
        var view = Make(out var model);

        Assert.True(view.Handle(MenuInputAction.Down));
        Assert.Equal(1, model.SelectedIndex);

        Assert.True(view.Handle(MenuInputAction.Sort));
        Assert.Equal(0, model.SortIndex);
    }

    [Fact]
    public void Tab_favourite_and_compare_keys_are_offered_to_the_extra_handler_but_never_reach_the_model()
    {
        var view = Make(out var model);
        var seen = new List<MenuInputAction>();
        view.Extra = action =>
        {
            seen.Add(action);
            return false;
        };

        Assert.False(view.Handle(MenuInputAction.TabPrev));
        Assert.False(view.Handle(MenuInputAction.TabNext));
        Assert.False(view.Handle(MenuInputAction.Favourite));
        Assert.False(view.Handle(MenuInputAction.Compare));

        Assert.Equal(
            new[] { MenuInputAction.TabPrev, MenuInputAction.TabNext, MenuInputAction.Favourite, MenuInputAction.Compare },
            seen);
        Assert.Equal(0, model.TabIndex);
        Assert.False(model.RowIsFavourite(0));
        Assert.False(model.HasPin);

        view.Extra = action => action == MenuInputAction.Compare;
        Assert.True(view.Handle(MenuInputAction.Compare));
        Assert.False(model.HasPin);
    }

    [Fact]
    public void While_searching_every_key_goes_to_the_model_and_the_extra_handler_is_not_asked()
    {
        var view = Make(out var model);
        var calls = 0;
        view.Extra = _ =>
        {
            calls++;
            return true;
        };
        view.SetSearch("a");
        view.BeginSearch();

        Assert.True(view.Handle(MenuInputAction.Down));
        Assert.Equal(1, model.SelectedIndex);
        Assert.True(view.Handle(MenuInputAction.TabNext));
        Assert.True(view.IsSearching);

        Assert.True(view.Handle(MenuInputAction.Back));
        Assert.False(view.IsSearching);
        Assert.Equal(string.Empty, view.SearchText);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Back_with_a_search_text_clears_it_without_asking_the_extra_handler()
    {
        var view = Make(out var model);
        var calls = 0;
        view.Extra = _ =>
        {
            calls++;
            return true;
        };
        view.SetSearch("pistol");
        Assert.False(view.IsSearching);
        Assert.Equal(new[] { "b" }, Ids(model));

        Assert.True(view.Handle(MenuInputAction.Back));

        Assert.Equal(string.Empty, view.SearchText);
        Assert.Equal(new[] { "a", "b", "c" }, Ids(model));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Back_with_no_search_text_is_offered_to_the_extra_handler_and_then_left_unhandled()
    {
        var view = Make(out _);
        var seen = new List<MenuInputAction>();
        view.Extra = action =>
        {
            seen.Add(action);
            return false;
        };

        Assert.False(view.Handle(MenuInputAction.Back));
        Assert.Equal(new[] { MenuInputAction.Back }, seen);

        view.Extra = _ => true;
        Assert.True(view.Handle(MenuInputAction.Back));
    }

    [Fact]
    public void The_search_key_starts_a_search_when_the_extra_handler_declines_it()
    {
        var view = Make(out _);
        view.Extra = _ => false;

        Assert.True(view.Handle(MenuInputAction.Search));

        Assert.True(view.IsSearching);
    }

    [Fact]
    public void Changed_is_the_models_event_and_can_be_unsubscribed()
    {
        var view = Make(out _);
        var changes = 0;
        void Count() => changes++;

        view.Changed += Count;
        view.Select(1);
        Assert.Equal(1, changes);

        view.Changed -= Count;
        view.Select(2);
        Assert.Equal(1, changes);
    }

    static void Accepted(ListMenuModel<Row> model, out List<string> accepted)
    {
        var list = new List<string>();
        model.Accepted += row => list.Add(row.Id);
        accepted = list;
    }
}

public class ServiceModManagerTests
{
    static ModEntry E(string name, ModKind kind = ModKind.Plugin, bool on = true, string[]? masters = null,
                      bool mandatory = false, bool missing = false, string error = "") =>
        new(name, kind, on, "Data/" + name, masters ?? Array.Empty<string>(), 10, mandatory, missing, error);

    static InMemoryModLibrary Library() => new(new[]
    {
        E("Base.esm", ModKind.Master, true, mandatory: true),
        E("Mod.esp", masters: new[] { "Base.esm" }),
        E("Alpha.esp", on: false, masters: new[] { "Base.esm" }),
        E("Zed.esl", ModKind.Light),
    });

    static string[] Names(ModManagerModel model) => model.Order.Select(e => e.FileName).ToArray();

    static string[] Visible(ModManagerModel model) => model.View.Inner.Rows.Select(e => e.FileName).ToArray();

    [Fact]
    public void Lists_plugins_in_load_order_with_enabled_state()
    {
        var model = new ModManagerModel(Library());

        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Alpha.esp", "Zed.esl" }, Names(model));
        Assert.Equal("001 [x] Base.esm (required)", model.View.RowText(0));
        Assert.Equal("003 [ ] Alpha.esp", model.View.RowText(2));
        Assert.False(model.Dirty);
    }

    [Fact]
    public void Accept_toggles_the_selected_plugin_in_the_working_copy_only()
    {
        var library = Library();
        var model = new ModManagerModel(library);
        model.View.Select(1);

        Assert.True(model.View.Handle(MenuInputAction.Accept));

        Assert.False(model.Order[1].Enabled);
        Assert.True(model.Dirty);
        Assert.True(library.Entries[1].Enabled);
        Assert.Equal(0, library.ApplyCount);
    }

    [Fact]
    public void Mouse_activation_toggles_the_clicked_row()
    {
        var model = new ModManagerModel(Library());

        Assert.True(model.View.Activate(2));

        Assert.True(model.Order[2].Enabled);
    }

    [Fact]
    public void Mandatory_plugin_cannot_be_disabled_or_moved_and_cannot_be_passed()
    {
        var model = new ModManagerModel(Library());

        model.View.Handle(MenuInputAction.Accept);
        Assert.True(model.Order[0].Enabled);
        Assert.Contains("required", model.Status);

        Assert.False(model.MoveSelected(1));
        model.View.Select(1);
        Assert.False(model.MoveSelected(-1));

        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Alpha.esp", "Zed.esl" }, Names(model));
        Assert.False(model.Dirty);
    }

    [Fact]
    public void Shoulders_move_the_plugin_earlier_or_later_and_selection_follows_it()
    {
        var model = new ModManagerModel(Library());
        model.View.Select(3);

        model.View.Handle(MenuInputAction.TabPrev);

        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Zed.esl", "Alpha.esp" }, Names(model));
        Assert.Equal("Zed.esl", model.Selected?.FileName);
        Assert.True(model.Dirty);

        model.View.Handle(MenuInputAction.TabNext);

        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Alpha.esp", "Zed.esl" }, Names(model));
        Assert.False(model.Dirty);
    }

    [Fact]
    public void Moving_past_either_end_is_refused()
    {
        var model = new ModManagerModel(Library());
        model.View.Select(3);

        Assert.False(model.MoveSelected(1));
        Assert.Contains("last", model.Status);
    }

    [Fact]
    public void Moving_is_refused_while_a_sort_hides_load_order()
    {
        var model = new ModManagerModel(Library());
        model.View.SortBy(0);
        model.View.Select(model.View.Inner.Rows.ToList().FindIndex(e => e.FileName == "Zed.esl"));

        Assert.True(model.View.Handle(MenuInputAction.TabPrev));
        Assert.Contains("sort", model.Status);
        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Alpha.esp", "Zed.esl" }, Names(model));
    }

    [Fact]
    public void Sorting_changes_the_visible_rows_but_keeps_the_load_order_numbers()
    {
        var model = new ModManagerModel(Library());

        model.View.SortBy(0);
        Assert.Equal(new[] { "Alpha.esp", "Base.esm", "Mod.esp", "Zed.esl" }, Visible(model));
        Assert.StartsWith("003", model.View.RowText(0));

        model.View.SortBy(1);
        Assert.Equal(new[] { "Base.esm", "Alpha.esp", "Mod.esp", "Zed.esl" }, Visible(model));

        model.View.SortBy(2);
        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Zed.esl", "Alpha.esp" }, Visible(model));
    }

    [Fact]
    public void Search_filters_by_file_name()
    {
        var model = new ModManagerModel(Library());

        model.View.SetSearch("ZED");

        Assert.Equal(new[] { "Zed.esl" }, Visible(model));
    }

    [Fact]
    public void Apply_refuses_a_load_order_the_library_reports_errors_for()
    {
        var library = new InMemoryModLibrary(new[]
        {
            E("Base.esm", ModKind.Master, mandatory: true),
            E("Parent.esp"),
            E("Child.esp", masters: new[] { "Parent.esp" }),
        });
        var model = new ModManagerModel(library);
        model.View.Select(1);
        model.View.Handle(MenuInputAction.Accept);

        Assert.True(model.Dirty);
        Assert.False(model.Apply());

        Assert.Equal(0, library.ApplyCount);
        Assert.Contains("Cannot apply: Child.esp needs Parent.esp enabled.", model.Status);
        Assert.Contains(model.Problems, p => p.Severity == ProblemSeverity.Error && p.FileName == "Child.esp");
        Assert.True(model.Dirty);

        model.View.Handle(MenuInputAction.Accept);
        Assert.False(model.Dirty);
    }

    [Fact]
    public void Apply_writes_through_the_library_and_asks_for_a_restart()
    {
        var library = Library();
        var model = new ModManagerModel(library);
        model.View.Select(2);
        model.View.Handle(MenuInputAction.Accept);

        Assert.True(model.View.Handle(MenuInputAction.Favourite));

        Assert.Equal(1, library.ApplyCount);
        Assert.True(library.Entries[2].Enabled);
        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Alpha.esp", "Zed.esl" }, library.Applied!.Select(e => e.FileName).ToArray());
        Assert.False(model.Dirty);
        Assert.True(model.RestartRequired);
        Assert.Contains("Restart", model.Status);
    }

    [Fact]
    public void A_failed_apply_keeps_the_edits_and_shows_the_reason()
    {
        var library = Library();
        library.FailApply = true;
        var model = new ModManagerModel(library);
        model.View.Select(2);
        model.View.Handle(MenuInputAction.Accept);

        Assert.False(model.Apply());

        Assert.True(model.Dirty);
        Assert.True(model.Order[2].Enabled);
        Assert.Contains("Apply failed", model.Status);
        Assert.False(library.Entries[2].Enabled);
    }

    [Fact]
    public void Apply_with_no_changes_is_refused()
    {
        var library = Library();
        var model = new ModManagerModel(library);

        Assert.False(model.Apply());

        Assert.Equal(0, library.ApplyCount);
    }

    [Fact]
    public void Discard_restores_the_loaded_order_and_states()
    {
        var model = new ModManagerModel(Library());
        model.View.Select(3);
        model.View.Handle(MenuInputAction.TabPrev);
        model.View.Handle(MenuInputAction.Accept);
        Assert.True(model.Dirty);

        model.View.Handle(MenuInputAction.Compare);

        Assert.False(model.Dirty);
        Assert.Equal(new[] { "Base.esm", "Mod.esp", "Alpha.esp", "Zed.esl" }, Names(model));
        Assert.True(model.Order[3].Enabled);
    }

    [Fact]
    public void Back_with_unsaved_edits_needs_a_second_back_which_discards()
    {
        var model = new ModManagerModel(Library());
        model.View.Select(2);
        model.View.Handle(MenuInputAction.Accept);

        Assert.True(model.View.Handle(MenuInputAction.Back));
        Assert.True(model.Dirty);
        Assert.Contains("Unsaved", model.Status);

        Assert.False(model.View.Handle(MenuInputAction.Back));
        Assert.False(model.Dirty);
    }

    [Fact]
    public void Another_action_between_two_backs_restarts_the_guard()
    {
        var model = new ModManagerModel(Library());
        model.View.Select(2);
        model.View.Handle(MenuInputAction.Accept);

        model.View.Handle(MenuInputAction.Back);
        model.View.Handle(MenuInputAction.Down);

        Assert.True(model.View.Handle(MenuInputAction.Back));
        Assert.True(model.Dirty);
    }

    [Fact]
    public void Back_without_edits_is_left_to_the_menu_stack()
    {
        var model = new ModManagerModel(Library());

        Assert.False(model.View.Handle(MenuInputAction.Back));
    }

    [Fact]
    public void A_missing_plugin_stays_listed_and_cannot_be_enabled()
    {
        var library = new InMemoryModLibrary(new[] { E("Base.esm", ModKind.Master, mandatory: true), E("Gone.esp", on: false, missing: true) });
        var model = new ModManagerModel(library);
        model.View.Select(1);

        model.View.Handle(MenuInputAction.Accept);

        Assert.False(model.Order[1].Enabled);
        Assert.Contains("(missing)", model.View.RowText(1));
        Assert.Contains("missing", model.Status);
    }

    [Fact]
    public void Focus_selects_the_named_plugin_even_after_a_search()
    {
        var model = new ModManagerModel(Library());
        model.View.SetSearch("mod");

        Assert.True(model.Focus("Zed.esl"));

        Assert.Equal("Zed.esl", model.Selected?.FileName);
        Assert.False(model.Focus("Nope.esp"));
    }

    [Fact]
    public void Reload_picks_up_changes_made_outside_the_menu_and_drops_edits()
    {
        var library = Library();
        var model = new ModManagerModel(library);
        model.View.Handle(MenuInputAction.Down);
        model.View.Handle(MenuInputAction.Accept);
        library.Entries[2] = library.Entries[2] with { Enabled = true };

        model.Reload();

        Assert.True(model.Order[2].Enabled);
        Assert.True(model.Order[1].Enabled);
        Assert.False(model.Dirty);
    }

    [Fact]
    public void Hints_name_the_service_actions_for_the_pad_buttons()
    {
        var model = new ModManagerModel(Library());
        model.View.Select(1);

        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Accept && h.Label == "Disable");
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Favourite && h.Label == "Apply");
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Compare && h.Label == "Discard changes");
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.TabPrev && h.Label == "Move earlier");
        Assert.Empty(model.View.Tabs);
    }

    [Fact]
    public void Details_show_path_masters_load_position_and_errors()
    {
        var library = new InMemoryModLibrary(new[]
        {
            E("Base.esm", ModKind.Master, mandatory: true),
            E("Bad.esp", on: false, masters: new[] { "Base.esm" }, error: "header damaged"),
        });
        var model = new ModManagerModel(library);
        model.View.Select(1);

        var text = model.DetailText;

        Assert.Contains("Path: Data/Bad.esp", text);
        Assert.Contains("Masters: Base.esm", text);
        Assert.Contains("Load order: 2 of 2", text);
        Assert.Contains("Error: header damaged", text);
    }

    [Fact]
    public void Focus_on_content_that_is_not_a_plugin_says_so_in_the_status()
    {
        var model = new ModManagerModel(Library());

        Assert.False(model.Focus("Nope.esp"));

        Assert.Equal("Nope.esp is not in the load order.", model.Status);
        Assert.Contains("Nope.esp is not in the load order.", model.DetailText);
    }

    [Fact]
    public void The_back_hint_names_unsaved_changes_instead_of_promising_a_discard()
    {
        var model = new ModManagerModel(Library());
        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Back && h.Label == "Back");
        model.View.Select(1);
        model.View.Handle(MenuInputAction.Accept);

        Assert.Contains(model.View.Hints, h => h.Action == MenuInputAction.Back && h.Label == "Back (unsaved changes)");
    }
}

public class ServiceTextEdgeTests
{
    [Theory]
    [InlineData(-5L, "0 B")]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1.0 KB")]
    [InlineData(1025L, "1.0 KB")]
    [InlineData(1048575L, "1.0 MB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(1048576L, "1.0 MB")]
    [InlineData(1073741824L, "1.0 GB")]
    [InlineData(1099511627776L, "1.0 TB")]
    [InlineData(1125899906842624L, "1024.0 TB")]
    public void Bytes_scales_by_1024_and_stops_at_terabytes(long bytes, string expected)
    {
        Assert.Equal(expected, ServiceText.Bytes(bytes));
    }

    [Theory]
    [InlineData(null, "not supplied")]
    [InlineData("", "not supplied")]
    [InlineData("   ", "not supplied")]
    [InlineData(" kept ", " kept ")]
    public void A_blank_text_is_shown_as_not_supplied(string? text, string expected)
    {
        Assert.Equal(expected, ServiceText.OrNotSupplied(text));
    }

    [Theory]
    [InlineData(ModKind.Master, "ESM")]
    [InlineData(ModKind.Plugin, "ESP")]
    [InlineData(ModKind.Light, "ESL")]
    [InlineData((ModKind)9, "ESP")]
    public void Plugin_kinds_have_their_file_extension_label(ModKind kind, string expected)
    {
        Assert.Equal(expected, ServiceText.KindLabel(kind));
    }

    [Theory]
    [InlineData(ContentType.Installed, "Installed plugin")]
    [InlineData(ContentType.CreationClub, "Creation Club (manifest)")]
    [InlineData((ContentType)7, "Installed plugin")]
    public void Content_types_have_a_display_label(ContentType type, string expected)
    {
        Assert.Equal(expected, ServiceText.TypeLabel(type));
    }
}

public class InMemoryModLibraryEdgeTests
{
    static ModEntry E(string name, bool on = true, string[]? masters = null, bool missing = false, string error = "") =>
        new(name, ModKind.Plugin, on, "Data/" + name, masters ?? Array.Empty<string>(), 1, false, missing, error);

    static string[] Messages(IReadOnlyList<ModProblem> problems) => problems.Select(p => p.Message).ToArray();

    [Fact]
    public void An_enabled_missing_or_unreadable_file_is_an_error_and_a_disabled_one_is_ignored()
    {
        var library = new InMemoryModLibrary(Array.Empty<ModEntry>());

        var problems = library.Validate(new[]
        {
            E("Gone.esp", missing: true),
            E("Bad.esp", error: "truncated"),
            E("Off.esp", on: false, missing: true, masters: new[] { "Nothing.esm" }),
        });

        Assert.Equal(new[] { "Gone.esp is enabled but the file is missing.", "Bad.esp cannot be read: truncated" }, Messages(problems));
        Assert.All(problems, p => Assert.Equal(ProblemSeverity.Error, p.Severity));
        Assert.Equal(new[] { "Gone.esp", "Bad.esp" }, problems.Select(p => p.FileName));
    }

    [Fact]
    public void A_master_must_be_present_enabled_and_earlier()
    {
        var library = new InMemoryModLibrary(Array.Empty<ModEntry>());

        var problems = library.Validate(new[]
        {
            E("Early.esp", masters: new[] { "Late.esm" }),
            E("Late.esm"),
            E("Orphan.esp", masters: new[] { "Absent.esm", "Late.esm" }),
            E("Off.esm", on: false),
            E("NeedsOff.esp", masters: new[] { "Off.esm" }),
        });

        Assert.Equal(new[]
        {
            "Early.esp loads before its master Late.esm.",
            "Orphan.esp needs Absent.esm enabled.",
            "NeedsOff.esp needs Off.esm enabled.",
        }, Messages(problems));
    }

    [Fact]
    public void A_valid_order_has_no_problems()
    {
        var library = new InMemoryModLibrary(Array.Empty<ModEntry>());

        Assert.Empty(library.Validate(new[] { E("Base.esm"), E("Mod.esp", masters: new[] { "Base.esm" }) }));
    }

    [Fact]
    public void A_failed_apply_changes_nothing_and_a_good_one_replaces_the_entries()
    {
        var library = new InMemoryModLibrary(new[] { E("A.esp"), E("B.esp", on: false) });
        var order = new[] { E("B.esp"), E("A.esp", on: false) };
        library.FailApply = true;

        var failed = library.Apply(order);

        Assert.False(failed.Ok);
        Assert.Equal("The load order could not be written.", failed.Message);
        Assert.Equal(0, library.ApplyCount);
        Assert.Null(library.Applied);
        Assert.Equal(new[] { "A.esp", "B.esp" }, library.Entries.Select(e => e.FileName));

        library.FailApply = false;
        Assert.True(library.Apply(order).Ok);
        Assert.Equal(1, library.ApplyCount);
        Assert.Equal(new[] { "B.esp", "A.esp" }, library.Load().Select(e => e.FileName));
        Assert.True(library.IsEnabled("B.esp"));
        Assert.False(library.IsEnabled("A.esp"));
        Assert.False(library.IsEnabled("Nope.esp"));
    }
}

public class ModManagerEdgeTests
{
    sealed class WarnLibrary(params ModEntry[] entries) : IModLibrary
    {
        public IReadOnlyList<ModEntry> Load() => entries;

        public IReadOnlyList<ModProblem> Validate(IReadOnlyList<ModEntry> order) =>
            order.Select(e => new ModProblem(e.FileName, ProblemSeverity.Warning, "slow to load")).ToList();

        public ServiceResult Apply(IReadOnlyList<ModEntry> order) => ServiceResult.Success();
    }

    static ModEntry E(string name, bool on = true, string[]? masters = null, int records = 10, bool missing = false, string error = "") =>
        new(name, ModKind.Plugin, on, "Data/" + name, masters ?? Array.Empty<string>(), records, false, missing, error);

    static string[] Lines(string text) => text.Split(Environment.NewLine);

    [Fact]
    public void The_summary_counts_enabled_plugins_then_unsaved_changes_then_error_problems()
    {
        var model = new ModManagerModel(new InMemoryModLibrary(new[]
        {
            E("A.esp", masters: new[] { "Ghost.esm" }),
            E("B.esp", masters: new[] { "Ghost2.esm" }),
            E("C.esp"),
        }));

        Assert.Equal("3 of 3 shown, 3 enabled, 2 problem(s)", model.Summary);
        Assert.Equal(model.Summary, model.View.Summary);

        Assert.True(model.View.Select(2));
        Assert.True(model.ToggleSelected());
        Assert.Equal("3 of 3 shown, 2 enabled, unsaved changes, 2 problem(s)", model.Summary);
    }

    [Fact]
    public void Applying_with_several_errors_names_the_first_and_counts_the_rest()
    {
        var library = new InMemoryModLibrary(new[]
        {
            E("A.esp", masters: new[] { "Ghost.esm" }),
            E("B.esp", masters: new[] { "Ghost2.esm" }),
            E("C.esp"),
        });
        var model = new ModManagerModel(library);
        model.View.Select(2);
        model.ToggleSelected();

        Assert.False(model.Apply());

        Assert.Equal("Cannot apply: A.esp needs Ghost.esm enabled. (and 1 more)", model.Status);
        Assert.Equal(0, library.ApplyCount);
        Assert.True(model.Dirty);
        Assert.False(model.RestartRequired);
    }

    [Fact]
    public void Warnings_never_block_an_apply_and_show_as_warnings_in_the_details()
    {
        var library = new WarnLibrary(E("A.esp"), E("B.esp"));
        var model = new ModManagerModel(library);
        model.View.Select(1);
        model.ToggleSelected();

        Assert.Equal("2 of 2 shown, 1 enabled, unsaved changes", model.Summary);
        Assert.Equal(new[]
        {
            "B.esp",
            "Type: ESP",
            "State: Disabled",
            "Load order: 2 of 2",
            "Path: Data/B.esp",
            "Masters: none",
            "Records: 10",
            "Warning: slow to load",
        }, Lines(model.Details(model.Order[1])));
        Assert.True(model.Apply());
        Assert.True(model.RestartRequired);
    }

    [Fact]
    public void Details_list_masters_and_flag_unknown_records_missing_files_and_read_errors()
    {
        var model = new ModManagerModel(new InMemoryModLibrary(new[]
        {
            E("Base.esm"),
            E("Odd.esp", masters: new[] { "Base.esm", "Other.esm" }, records: -1, missing: true, error: "bad header"),
        }));

        Assert.Equal(new[]
        {
            "Odd.esp",
            "Type: ESP",
            "State: Enabled",
            "Load order: 2 of 2",
            "Path: Data/Odd.esp",
            "Masters: Base.esm, Other.esm",
            "Records: unknown",
            "The file is missing from the configured folders.",
            "Error: bad header",
            "Problem: Odd.esp is enabled but the file is missing.",
            "Problem: Odd.esp needs Other.esm enabled.",
        }, Lines(model.Details(model.Order[1])));
        Assert.Equal("002 [x] Odd.esp (missing)", model.View.RowText(1));
    }

    [Fact]
    public void An_unreadable_file_that_is_not_missing_is_marked_unreadable_in_its_row()
    {
        var model = new ModManagerModel(new InMemoryModLibrary(new[] { E("Odd.esp", error: "bad header") }));

        Assert.Equal("001 [x] Odd.esp (unreadable)", model.View.RowText(0));
    }
}

public class ContentLibraryEdgeTests
{
    static ContentItem Item(string name, ContentType type, string error = "", params ContentFile[] files) =>
        new(name, type, true, "Au", "", files, error);

    [Fact]
    public void Sorting_by_type_puts_installed_first_and_breaks_ties_by_name()
    {
        var model = new ContentLibraryModel(new InMemoryContentLibrary(new[]
        {
            Item("ccBeta.esl", ContentType.CreationClub),
            Item("Gamma.esp", ContentType.Installed),
            Item("Alpha.esp", ContentType.Installed),
            Item("ccAlpha.esl", ContentType.CreationClub),
        }));

        model.View.SortBy(3);

        Assert.Equal(new[] { "Alpha.esp", "Gamma.esp", "ccAlpha.esl", "ccBeta.esl" }, model.View.Inner.Rows.Select(i => i.FileName));
    }

    [Fact]
    public void An_empty_library_has_nothing_to_manage_and_says_so()
    {
        var model = new ContentLibraryModel(new InMemoryContentLibrary(Array.Empty<ContentItem>()));
        var requested = 0;
        model.ManageRequested += _ => requested++;

        Assert.False(model.Manage());
        Assert.Equal(0, requested);
        Assert.Equal("No content matches.", model.DetailText);
        Assert.Null(model.Selected);
    }

    [Fact]
    public void Details_show_a_load_error_and_one_line_per_associated_file()
    {
        var item = Item("Odd.esp", ContentType.Installed, "bad zip", new ContentFile("Data/a.ba2", 1536), new ContentFile("Data/b.esp", 10));

        Assert.Equal(new[]
        {
            "Odd.esp",
            "Type: Installed plugin",
            "Enabled: Yes (active profile)",
            "Author: Au",
            "Description: not supplied",
            "Error: bad zip",
            "Associated files: 1.5 KB total (not the package size)",
            "  Data/a.ba2 (1.5 KB, 1536 bytes)",
            "  Data/b.esp (10 B, 10 bytes)",
        }, ContentLibraryModel.Details(item).Split(Environment.NewLine));
        Assert.Equal("[x] Odd.esp  Installed plugin (error)", new ContentLibraryModel(new InMemoryContentLibrary(new[] { item })).View.RowText(0));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Service;
using Xunit;






public class SetupEdgeTests
{
    sealed class StubSteps : ISetupSteps
    {
        public IReadOnlyList<SetupStepInfo> Steps { get; } = new[]
        {
            new SetupStepInfo("go", "Go", "Runs.", Runs: true),
        };

        public bool IsComplete => false;

        public string Detect(string stepId) => string.Empty;

        public SetupValidation Validate(string stepId, string value) => new(true, string.Empty);

        public ISetupRun? Start(string stepId, string value) => null;

        public ServiceResult MarkComplete() => ServiceResult.Success();
    }

    static SetupModel Running(InMemorySetupSteps steps)
    {
        var model = new SetupModel(steps);
        foreach (var index in new[] { 0, 1, 2 })
        {
            model.View.Select(index);
            model.View.Handle(MenuInputAction.Accept);
        }
        Assert.True(model.IsRunning);
        return model;
    }

    [Fact]
    public void A_step_whose_run_cannot_start_is_marked_as_needing_attention()
    {
        var model = new SetupModel(new StubSteps());

        Assert.False(model.Activate());

        Assert.Equal(SetupStepState.Invalid, model.Rows[0].State);
        Assert.Equal("This step could not start.", model.Rows[0].Message);
        Assert.Equal("This step could not start.", model.Status);
        Assert.Equal("1. Go - needs attention", model.View.RowText(0));
        Assert.False(model.IsRunning);
    }

    [Fact]
    public void The_summary_follows_the_run_through_stopping_and_the_row_ends_as_cancelled()
    {
        var model = Running(new InMemorySetupSteps(new[] { "a", "b", "c" }));
        Assert.Equal("Running, 0%", model.Summary);

        model.Pump();
        Assert.Equal("Running, 17%", model.Summary);

        Assert.True(model.Cancel());
        Assert.Equal("Stopping after the current item, 17%", model.Summary);
        Assert.False(model.Cancel());

        Assert.False(model.Pump());
        Assert.Equal("2 of 3 steps done", model.Summary);
        Assert.Equal("3. Extract and convert - cancelled", model.View.RowText(2));
        Assert.Equal(new[] { (MenuInputAction.Accept, "Resume"), (MenuInputAction.Back, "Close") }, model.View.Hints.Select(h => (h.Action, h.Label)));
    }

    [Fact]
    public void A_setup_without_steps_has_nothing_to_activate_and_only_offers_close()
    {
        var model = new SetupModel(new EmptySteps());

        Assert.False(model.Activate());
        Assert.False(model.RequestValue());
        Assert.True(model.AllDone);
        Assert.Equal("All steps done", model.Summary);
        Assert.Equal(new[] { (MenuInputAction.Back, "Close") }, model.View.Hints.Select(h => (h.Action, h.Label)));
        Assert.Equal(string.Empty, model.DetailText);
    }

    sealed class EmptySteps : ISetupSteps
    {
        public IReadOnlyList<SetupStepInfo> Steps { get; } = Array.Empty<SetupStepInfo>();

        public bool IsComplete => false;

        public string Detect(string stepId) => string.Empty;

        public SetupValidation Validate(string stepId, string value) => new(true, string.Empty);

        public ISetupRun? Start(string stepId, string value) => null;

        public ServiceResult MarkComplete() => ServiceResult.Success();
    }
}
}
