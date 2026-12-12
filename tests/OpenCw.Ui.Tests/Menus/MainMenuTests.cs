using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Service;
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class MainMenuModelPromptTests
{
    sealed class NullReasonGate : ICanSaveQuery
    {
        public bool CanSave(out string reason)
        {
            reason = null!;
            return false;
        }
    }

    sealed class SilentFailWriter : ISaveWriter
    {
        public ActionResult SaveNew() => new(false);

        public ActionResult Overwrite(string id) => new(false);

        public ActionResult Quicksave() => new(false);
    }

    sealed class BlankMessageWriter : ISaveWriter
    {
        public ActionResult SaveNew() => throw new InvalidOperationException("");

        public ActionResult Overwrite(string id) => throw new InvalidOperationException("");

        public ActionResult Quicksave() => throw new InvalidOperationException("");
    }

    static SaveSlotInfo Slot(string id, int day, SaveKind kind = SaveKind.Manual) =>
        new(id, id, "Ann", 5, TimeSpan.FromHours(1), "Somewhere", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), "", kind);

    static MainMenuModel Title(params SaveSlotInfo[] slots) => new(new InMemorySaveStore(slots));

    static MainMenuModel Pause(SettableCanSave gate, params SaveSlotInfo[] slots)
    {
        var store = new InMemorySaveStore(slots);
        return new MainMenuModel(store, null, false, MainMenuMode.Pause, gate, store);
    }

    static SettableCanSave Blocked() => new() { Allowed = false, Reason = "Not now." };

    static MainMenuAction[] Actions(MainMenuModel model) => model.Entries.Select(e => e.Action).ToArray();

    static MainMenuEntry Entry(MainMenuModel model, MainMenuAction action) => model.Entries.Single(e => e.Action == action);

    [Fact]
    public void The_title_prompts_name_the_newest_save_and_only_ask_before_new_game_when_saves_exist()
    {
        var empty = Title();
        Assert.False(Entry(empty, MainMenuAction.NewGame).NeedsConfirmation);
        Assert.Equal(MainMenuModel.NewPromptKey, Entry(empty, MainMenuAction.NewGame).ConfirmPrompt);
        Assert.DoesNotContain(MainMenuAction.Continue, Actions(empty));

        var model = Title(Slot("a", 2), Slot("b", 5));
        Assert.True(Entry(model, MainMenuAction.NewGame).NeedsConfirmation);
        Assert.True(Entry(model, MainMenuAction.Continue).NeedsConfirmation);
        Assert.Equal(MainMenuModel.ContinuePromptKey, Entry(model, MainMenuAction.Continue).ConfirmPrompt);
        Assert.False(Entry(model, MainMenuAction.Load).NeedsConfirmation);
        Assert.False(Entry(model, MainMenuAction.Settings).NeedsConfirmation);
        Assert.Equal(MainMenuModel.QuitPromptKey, Entry(model, MainMenuAction.Quit).ConfirmPrompt);
    }

    [Fact]
    public void The_pause_quit_row_uses_the_real_quit_label_and_main_menu_prompt()
    {
        var exit = Entry(Pause(new SettableCanSave()), MainMenuAction.Quit);

        Assert.Equal(MainMenuModel.QuitKey, exit.Label);
        Assert.True(exit.NeedsConfirmation);
        Assert.Equal(MainMenuModel.PauseQuitPromptKey, exit.ConfirmPrompt);
    }

    [Fact]
    public void Extras_then_credits_sit_between_settings_and_quit_and_credits_alone_is_optional()
    {
        Assert.Equal(
            new[]
            {
                MainMenuAction.NewGame, MainMenuAction.Load, MainMenuAction.Settings, MainMenuAction.Extras,
                MainMenuAction.Credits, MainMenuAction.Quit,
            },
            Actions(new MainMenuModel(new InMemorySaveStore(), "Extras", true)));
        Assert.Equal(
            new[]
            {
                MainMenuAction.NewGame, MainMenuAction.Load, MainMenuAction.Settings, MainMenuAction.Credits,
                MainMenuAction.Quit,
            },
            Actions(new MainMenuModel(new InMemorySaveStore(), null, true)));
        Assert.Equal(MainMenuModel.CreditsKey, Entry(new MainMenuModel(new InMemorySaveStore(), null, true), MainMenuAction.Credits).Label);
    }

    [Fact]
    public void An_empty_extras_label_still_adds_the_entry_with_that_label()
    {
        var model = new MainMenuModel(new InMemorySaveStore(), "");

        Assert.Equal("", Entry(model, MainMenuAction.Extras).Label);
        Assert.True(Entry(model, MainMenuAction.Extras).Enabled);
    }

    [Fact]
    public void Two_saves_with_the_same_timestamp_continue_from_the_one_listed_first()
    {
        var model = Title(Slot("first", 4), Slot("second", 4));

        Assert.Equal("first", model.LastSave!.Id);
    }

    [Fact]
    public void Home_and_page_up_select_the_first_enabled_entry_and_end_and_page_down_the_last()
    {
        var model = Title(Slot("a", 2));
        Assert.Equal(MainMenuAction.Continue, model.Selected.Action);

        model.Move(CursorMove.Home);
        Assert.Equal(0, model.SelectedIndex);
        model.Move(CursorMove.End);
        Assert.Equal(4, model.SelectedIndex);
        model.Move(CursorMove.PageUp);
        Assert.Equal(0, model.SelectedIndex);
        model.Move(CursorMove.PageDown);
        Assert.Equal(4, model.SelectedIndex);
    }

    [Fact]
    public void Home_and_page_up_skip_disabled_leading_entries_in_the_pause_menu()
    {
        var model = Pause(Blocked());
        Assert.Equal(MainMenuAction.Settings, model.Selected.Action);

        model.Move(CursorMove.End);
        Assert.Equal(MainMenuAction.Quit, model.Selected.Action);
        model.Move(CursorMove.Home);
        Assert.Equal(3, model.SelectedIndex);
        model.Move(CursorMove.End);
        model.Move(CursorMove.PageUp);
        Assert.Equal(3, model.SelectedIndex);
    }

    [Fact]
    public void Up_from_the_first_enabled_entry_wraps_to_the_last_and_down_wraps_back_over_the_disabled_ones()
    {
        var model = Pause(Blocked());
        Assert.Equal(3, model.SelectedIndex);

        model.Move(CursorMove.Up);
        Assert.Equal(4, model.SelectedIndex);
        model.Move(CursorMove.Down);
        Assert.Equal(3, model.SelectedIndex);
    }

    [Fact]
    public void Next_category_changes_nothing_but_still_clears_the_notice()
    {
        var model = Pause(Blocked());
        model.Quicksave();
        Assert.Equal("Not now.", model.Notice);
        var before = model.SelectedIndex;

        model.Move(CursorMove.NextCategory);

        Assert.Equal(before, model.SelectedIndex);
        Assert.Equal("", model.Notice);
    }

    [Fact]
    public void Selecting_clears_the_notice_even_when_the_entry_is_disabled_and_refused()
    {
        var model = Pause(Blocked());
        model.Quicksave();
        Assert.Equal("Not now.", model.Notice);

        Assert.False(model.Select(MainMenuAction.Quicksave));

        Assert.Equal("", model.Notice);
        Assert.Equal(3, model.SelectedIndex);
        model.Quicksave();
        Assert.True(model.Select(MainMenuAction.Quit));
        Assert.Equal("", model.Notice);
        Assert.Equal(4, model.SelectedIndex);
    }

    [Fact]
    public void An_action_the_menu_does_not_list_cannot_be_selected()
    {
        var model = Title(Slot("a", 2));

        Assert.False(model.Select(MainMenuAction.Save));
        Assert.False(model.Select(MainMenuAction.Extras));
        Assert.Equal(MainMenuAction.Continue, model.Selected.Action);
    }

    [Fact]
    public void Activating_returns_the_selected_entry()
    {
        var model = Title(Slot("a", 2));
        model.Select(MainMenuAction.Load);

        Assert.Same(Entry(model, MainMenuAction.Load), model.Activate());
    }

    [Fact]
    public void A_gate_that_gives_no_reason_leaves_the_disabled_reason_empty_and_quicksave_uses_the_standard_sentence()
    {
        var store = new InMemorySaveStore();
        var model = new MainMenuModel(store, null, false, MainMenuMode.Pause, new NullReasonGate(), store);

        Assert.Equal("", Entry(model, MainMenuAction.Save).DisabledReason);
        Assert.Equal("", Entry(model, MainMenuAction.Quicksave).DisabledReason);

        var result = model.Quicksave();

        Assert.Equal(new ActionResult(false, SaveListController.CannotSaveText), result);
        Assert.Equal(SaveListController.CannotSaveText, model.Notice);
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void Quicksave_with_a_writer_but_no_save_query_is_refused_with_the_standard_sentence()
    {
        var store = new InMemorySaveStore();
        var model = new MainMenuModel(store, null, false, MainMenuMode.Pause, null, store);

        var result = model.Quicksave();

        Assert.Equal(new ActionResult(false, SaveListController.CannotSaveText), result);
        Assert.Equal(SaveListController.CannotSaveText, model.Notice);
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void A_writer_failing_without_a_reason_shows_the_generic_failure_but_returns_the_bare_result()
    {
        var model = new MainMenuModel(new InMemorySaveStore(), null, false, MainMenuMode.Pause, new SettableCanSave(), new SilentFailWriter());

        var result = model.Quicksave();

        Assert.Equal(new ActionResult(false), result);
        Assert.Equal(SaveListController.FailedText, model.Notice);
    }

    [Fact]
    public void A_writer_that_throws_with_a_blank_message_shows_the_generic_failure()
    {
        var model = new MainMenuModel(new InMemorySaveStore(), null, false, MainMenuMode.Pause, new SettableCanSave(), new BlankMessageWriter());

        var result = model.Quicksave();

        Assert.False(result.Ok);
        Assert.Equal("", result.Reason);
        Assert.Equal(SaveListController.FailedText, model.Notice);
    }

    [Fact]
    public void A_successful_quicksave_enables_load_and_makes_the_new_save_the_latest()
    {
        var store = new InMemorySaveStore();
        var model = new MainMenuModel(store, null, false, MainMenuMode.Pause, new SettableCanSave(), store);
        Assert.False(Entry(model, MainMenuAction.Load).Enabled);
        Assert.Null(model.LastSave);

        Assert.True(model.Quicksave().Ok);

        Assert.True(Entry(model, MainMenuAction.Load).Enabled);
        Assert.Equal(InMemorySaveStore.QuicksaveId, model.LastSave!.Id);
        Assert.Equal("", model.Notice);
        Assert.Equal(MainMenuAction.Save, model.Selected.Action);
    }

    [Fact]
    public void Refresh_falls_back_to_the_first_enabled_entry_when_the_selected_one_becomes_disabled()
    {
        var gate = new SettableCanSave();
        var model = Pause(gate);
        Assert.Equal(MainMenuAction.Save, model.Selected.Action);

        gate.Allowed = false;
        gate.Reason = "Not now.";
        model.Refresh();

        Assert.Equal(MainMenuAction.Settings, model.Selected.Action);
        Assert.Equal("Not now.", Entry(model, MainMenuAction.Save).DisabledReason);
    }
}

public class MainMenuSaveInfoFileTests
{
    static SaveSlotInfo Sample() => new("slot1", "Before the bridge", "Ann", 17, TimeSpan.FromSeconds(7384.5),
        "Town A", new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)), "user://saves/slot1.png", SaveKind.Quick);

    [Fact]
    public void A_sidecar_round_trips_and_the_thumbnail_is_resolved_against_the_save_directory()
    {
        var json = SaveInfoFile.Serialize(Sample());

        var parsed = SaveInfoFile.TryParse("slot1", json, "user://saves/");

        Assert.NotNull(parsed);
        Assert.Equal("Before the bridge", parsed!.Name);
        Assert.Equal("Ann", parsed.Character);
        Assert.Equal(17, parsed.Level);
        Assert.Equal(TimeSpan.FromSeconds(7384.5), parsed.Playtime);
        Assert.Equal("Town A", parsed.Location);
        Assert.Equal(Sample().Timestamp, parsed.Timestamp);
        Assert.Equal(Sample().Timestamp.Offset, parsed.Timestamp.Offset);
        Assert.Equal("user://saves/slot1.png", parsed.ThumbnailPath);
        Assert.Equal(SaveKind.Quick, parsed.Kind);
    }

    [Fact]
    public void Missing_or_wrongly_typed_fields_fall_back_to_safe_defaults()
    {
        var parsed = SaveInfoFile.TryParse("slot2", "{\"name\":5,\"level\":\"high\",\"playtimeSeconds\":-30,\"timestamp\":\"yesterday\",\"kind\":\"weird\"}", "dir");

        Assert.NotNull(parsed);
        Assert.Equal("slot2", parsed!.Name);
        Assert.Equal(0, parsed.Level);
        Assert.Equal(TimeSpan.Zero, parsed.Playtime);
        Assert.Equal(DateTimeOffset.MinValue, parsed.Timestamp);
        Assert.Equal("", parsed.ThumbnailPath);
        Assert.Equal(SaveKind.Manual, parsed.Kind);
        Assert.Equal("", parsed.Character);
    }

    [Fact]
    public void Negative_levels_and_absurd_playtimes_are_clamped()
    {
        var parsed = SaveInfoFile.TryParse("s", "{\"level\":-4,\"playtimeSeconds\":1e300}", "dir");

        Assert.Equal(0, parsed!.Level);
        Assert.Equal(TimeSpan.FromSeconds(1e9), parsed.Playtime);
    }

    [Fact]
    public void Invalid_json_non_objects_and_unsafe_ids_are_rejected()
    {
        Assert.Null(SaveInfoFile.TryParse("slot", "{ nope", "dir"));
        Assert.Null(SaveInfoFile.TryParse("slot", "[1,2]", "dir"));
        Assert.Null(SaveInfoFile.TryParse("../escape", "{}", "dir"));
        Assert.Null(SaveInfoFile.TryParse("a.b", "{}", "dir"));
        Assert.Null(SaveInfoFile.TryParse("", "{}", "dir"));
        Assert.True(SaveInfoFile.IsValidId("quick_1"));
        Assert.False(SaveInfoFile.IsValidId("a/b"));
        Assert.False(SaveInfoFile.IsValidId(".."));
        Assert.False(SaveInfoFile.IsValidId("a..b"));
        Assert.False(SaveInfoFile.IsValidId("a\\b"));
        Assert.False(SaveInfoFile.IsValidId("  "));
    }

    static string Thumb(string id, string thumbnail) =>
        SaveInfoFile.TryParse(id, "{\"thumbnail\":\"" + thumbnail.Replace("\\", "\\\\") + "\"}", "user://saves")!.ThumbnailPath;

    [Fact]
    public void A_thumbnail_is_accepted_only_as_a_png_named_after_its_own_slot_with_no_directory_part()
    {
        Assert.Equal("user://saves/s.png", Thumb("s", "s.png"));
        Assert.Equal("user://saves/s.shot.PNG", Thumb("s", "s.shot.PNG"));
        Assert.Equal("", Thumb("s", "../../secret/pic.png"));
        Assert.Equal("", Thumb("s", "sub/s.png"));
        Assert.Equal("", Thumb("s", "sub\\s.png"));
        Assert.Equal("", Thumb("A", "B.sav"));
        Assert.Equal("", Thumb("A", "B.png"));
        Assert.Equal("", Thumb("A", "A.sav"));
        Assert.Equal("", Thumb("A", "A.info.json"));
        Assert.Equal("", Thumb("s", ".."));
        Assert.Equal("", Thumb("s", "s..png"));
        Assert.Equal("", Thumb("s", ".png"));
    }

    [Fact]
    public void Serializing_drops_a_thumbnail_that_does_not_belong_to_the_slot()
    {
        var foreign = Sample() with { ThumbnailPath = "user://saves/other.png" };

        var parsed = SaveInfoFile.TryParse("slot1", SaveInfoFile.Serialize(foreign), "user://saves");

        Assert.Equal("", parsed!.ThumbnailPath);
        Assert.Equal("pic.png", SaveInfoFile.LeafName("a\\b\\pic.png"));
        Assert.Equal("s.info.json", SaveInfoFile.FileNameFor("s"));
    }
}

public class MainMenuSaveSlotListTests
{
    static SaveSlotInfo Slot(string id, string name, string character, int level, int day, SaveKind kind, string location = "Harbor") =>
        FakeSaves.NamedSlot(id, name, character, level, day, kind, location, "thumb/" + id + ".png");

    static FakeSaves Saves() => FakeSaves.Sample(withThumbs: true);

    static string[] Ids(SaveSlotListModel model) => model.Visible.Select(s => s.Id).ToArray();

    [Fact]
    public void Default_order_is_newest_first_within_manual_then_quick_then_auto_groups()
    {
        var model = new SaveSlotListModel(Saves());

        Assert.Equal(new[] { "s2", "s1", "s3", "s4", "s5" }, Ids(model));
        Assert.Equal("s2", model.Current?.Id);
    }

    [Fact]
    public void Name_sort_is_ascending_by_default_and_case_insensitive()
    {
        var model = new SaveSlotListModel(Saves());

        model.SetSort(SaveSort.Name);
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s5" }, Ids(model));
    }

    [Fact]
    public void Level_sort_is_highest_first_by_default_and_the_direction_can_be_toggled()
    {
        var model = new SaveSlotListModel(Saves());

        model.SetSort(SaveSort.Level);
        Assert.Equal(new[] { "s2", "s1", "s3", "s4", "s5" }, Ids(model));

        model.ToggleDirection();
        Assert.False(model.Descending);
        Assert.Equal(new[] { "s1", "s2", "s3", "s5", "s4" }, Ids(model));
    }

    [Fact]
    public void Equal_sort_values_fall_back_to_a_stable_id_order()
    {
        var saves = new FakeSaves();
        saves.Slots.Add(Slot("b", "Same", "Ann", 1, 1, SaveKind.Manual));
        saves.Slots.Add(Slot("a", "Same", "Ann", 1, 1, SaveKind.Manual));

        Assert.Equal(new[] { "a", "b" }, Ids(new SaveSlotListModel(saves)));
    }

    [Fact]
    public void Character_filter_narrows_the_list_and_lists_the_distinct_characters()
    {
        var model = new SaveSlotListModel(Saves());
        Assert.Equal(new[] { "Ann", "Ben" }, model.Characters.ToArray());

        model.SetCharacter("Ann");
        Assert.Equal(new[] { "s1", "s3", "s5" }, Ids(model));

        model.SetCharacter(null);
        Assert.Equal(5, model.Visible.Count);
    }

    [Fact]
    public void Search_matches_name_character_and_location()
    {
        var model = new SaveSlotListModel(Saves());

        model.SetSearch("autosave");
        Assert.Equal(new[] { "s4", "s5" }, Ids(model));
        model.SetSearch("town");
        Assert.Equal(new[] { "s3" }, Ids(model));
        model.SetSearch("ben");
        Assert.Equal(new[] { "s2", "s4" }, Ids(model));
    }

    [Fact]
    public void The_selected_save_follows_a_resort()
    {
        var model = new SaveSlotListModel(Saves());
        model.Move(CursorMove.Down);
        Assert.Equal("s1", model.Current?.Id);

        model.SetSort(SaveSort.Level);

        Assert.Equal("s1", model.Current?.Id);
    }

    [Fact]
    public void Delete_needs_a_confirmation_locks_the_cursor_and_only_removes_the_confirmed_save()
    {
        var saves = Saves();
        var model = new SaveSlotListModel(saves);
        model.Move(CursorMove.Down);

        Assert.True(model.RequestDelete());
        Assert.True(model.IsConfirmingDelete);
        Assert.Equal("s1", model.PendingDelete?.Id);
        Assert.False(model.RequestDelete());
        model.Move(CursorMove.Down);
        Assert.False(model.SelectVisible(0));
        Assert.Equal(1, model.CursorIndex);
        Assert.Equal(5, saves.Slots.Count);

        model.CancelDelete();
        Assert.False(model.IsConfirmingDelete);
        Assert.Equal(5, saves.Slots.Count);

        model.RequestDelete();
        Assert.True(model.ConfirmDelete());

        Assert.DoesNotContain(saves.Slots, s => s.Id == "s1");
        Assert.Equal(new[] { "s2", "s3", "s4", "s5" }, Ids(model));
        Assert.Equal("s3", model.Current?.Id);
        Assert.False(model.IsConfirmingDelete);
    }

    [Fact]
    public void A_refused_delete_leaves_the_list_alone_and_ends_the_confirmation()
    {
        var saves = Saves();
        saves.DeleteSucceeds = false;
        var model = new SaveSlotListModel(saves);
        model.RequestDelete();

        Assert.False(model.ConfirmDelete());

        Assert.Equal(5, model.Visible.Count);
        Assert.False(model.IsConfirmingDelete);
    }

    [Fact]
    public void Delete_is_unavailable_with_nothing_selected_and_confirm_without_request_does_nothing()
    {
        var saves = Saves();
        var model = new SaveSlotListModel(saves);
        Assert.False(model.ConfirmDelete());
        model.SetSearch("zzz");

        Assert.False(model.RequestDelete());
        Assert.Equal(5, saves.Slots.Count);
    }

    [Fact]
    public void Reload_picks_up_new_saves_and_drops_a_pending_delete_whose_save_vanished()
    {
        var saves = Saves();
        var model = new SaveSlotListModel(saves);
        model.RequestDelete();
        saves.Slots.RemoveAll(s => s.Id == "s2");
        saves.Slots.Add(Slot("s6", "Fresh", "Cy", 1, 20, SaveKind.Manual));

        model.Reload();

        Assert.False(model.IsConfirmingDelete);
        Assert.Equal("s6", model.Visible[0].Id);
        Assert.Contains("Cy", model.Characters);
    }
}

public class MainMenuSaveSlotViewTests
{
    static SaveSlotInfo Slot(string id, string name, string character, int level, int day, SaveKind kind) =>
        FakeSaves.NamedSlot(id, name, character, level, day, kind);

    static FakeSaves Saves() => FakeSaves.Sample();

    static SaveSlotListView Make(FakeSaves? saves = null, IFavouriteStore? store = null) =>
        new(new SaveSlotListModel(saves ?? Saves(), store));

    static readonly Dictionary<string, string> IdByName = new()
    {
        ["Alpha"] = "s1", ["Bravo"] = "s2", ["Quicksave"] = "s3", ["Autosave 1"] = "s4", ["Autosave 2"] = "s5", ["Solo"] = "s6",
    };

    static string[] Ids(SaveSlotListView view) =>
        Enumerable.Range(0, view.RowCount).Select(i => IdByName[view.RowText(i).Split(": ").Last()]).ToArray();

    [Fact]
    public void Rows_show_the_save_name_with_a_kind_prefix_and_the_level_as_detail()
    {
        var view = Make();

        Assert.Equal(new[] { "s2", "s1", "s3", "s4", "s5" }, Ids(view));
        Assert.Equal("Bravo", view.RowText(0));
        Assert.Equal("Lv 20", view.RowDetail(0));
        Assert.Equal("Quick: Quicksave", view.RowText(2));
        Assert.Equal("Auto: Autosave 1", view.RowText(3));
        Assert.Equal("", view.RowText(9));
        Assert.Equal("", view.RowDetail(-1));
    }

    [Fact]
    public void Tabs_are_all_then_each_character_then_favourites_and_selecting_one_filters_the_rows()
    {
        var view = Make();
        Assert.Equal(new[] { "All", "Ann", "Ben", "Favourites" }, view.Tabs.ToArray());

        view.SelectTab(1);

        Assert.Equal(1, view.TabIndex);
        Assert.Equal(new[] { "s1", "s3", "s5" }, Ids(view));
        view.SelectTab(0);
        Assert.Equal(0, view.TabIndex);
        Assert.Equal(5, view.RowCount);
    }

    [Fact]
    public void Tab_actions_wrap_around_the_ends()
    {
        var view = Make();

        view.Handle(MenuInputAction.TabPrev);
        Assert.Equal(3, view.TabIndex);
        view.Handle(MenuInputAction.TabNext);
        Assert.Equal(0, view.TabIndex);
    }

    [Fact]
    public void Sorting_by_the_current_key_flips_the_direction_and_a_new_key_uses_its_natural_one()
    {
        var view = Make();
        Assert.Equal(new[] { "Date", "Name", "Level" }, view.SortNames.ToArray());
        Assert.Equal(0, view.SortIndex);
        Assert.True(view.SortDescending);

        view.SortBy(0);
        Assert.False(view.SortDescending);
        Assert.Equal(new[] { "s1", "s2", "s3", "s5", "s4" }, Ids(view));

        view.SortBy(1);
        Assert.Equal(1, view.SortIndex);
        Assert.False(view.SortDescending);
        Assert.Equal("Alpha", view.RowText(0));

        view.SortBy(2);
        Assert.True(view.SortDescending);
        Assert.Equal("Bravo", view.RowText(0));
    }

    [Fact]
    public void The_sort_action_steps_through_the_sorts_and_wraps()
    {
        var view = Make();

        view.Handle(MenuInputAction.Sort);
        Assert.Equal(1, view.SortIndex);
        view.Handle(MenuInputAction.Sort);
        view.Handle(MenuInputAction.Sort);
        Assert.Equal(0, view.SortIndex);
    }

    [Fact]
    public void Favourites_are_stored_and_the_favourites_tab_shows_only_them()
    {
        var store = new InMemoryFavouriteStore();
        var view = Make(store: store);

        Assert.True(view.ToggleFavouriteAt(1));

        Assert.True(view.RowIsFavourite(1));
        Assert.False(view.RowIsFavourite(0));
        Assert.Contains("s1", store.Load());
        view.SelectTab(view.Tabs.Count - 1);
        Assert.Equal(new[] { "s1" }, Ids(view));
        Assert.Equal(view.Tabs.Count - 1, view.TabIndex);
    }

    [Fact]
    public void Delete_asks_first_locks_the_view_and_only_deletes_when_confirmed()
    {
        var saves = Saves();
        var view = Make(saves);
        SaveSlotInfo? asked = null;
        view.DeleteRequested += slot => asked = slot;
        view.Select(1);

        Assert.True(view.Handle(MenuInputAction.Compare));

        Assert.Equal("s1", asked?.Id);
        Assert.Empty(view.Hints);
        Assert.True(view.Handle(MenuInputAction.Down));
        Assert.False(view.Select(0));
        Assert.Equal(1, view.SelectedIndex);
        Assert.Equal(5, saves.Slots.Count);

        view.CancelDelete();
        Assert.NotEmpty(view.Hints);
        Assert.Equal(5, saves.Slots.Count);

        view.Handle(MenuInputAction.Compare);
        Assert.True(view.ConfirmDelete());
        Assert.Equal(new[] { "s2", "s3", "s4", "s5" }, Ids(view));
        Assert.DoesNotContain(saves.Slots, s => s.Id == "s1");
        Assert.Equal("s3", view.Selected?.Id);
    }

    [Fact]
    public void Deleting_the_last_save_of_a_character_returns_to_the_all_tab()
    {
        var saves = Saves();
        saves.Slots.Add(Slot("s6", "Solo", "Cy", 1, 20, SaveKind.Manual));
        var view = Make(saves);
        view.SelectTab(view.Tabs.ToList().IndexOf("Cy"));
        Assert.Equal(new[] { "s6" }, Ids(view));

        view.Handle(MenuInputAction.Compare);
        view.ConfirmDelete();

        Assert.Equal(0, view.TabIndex);
        Assert.DoesNotContain("Cy", view.Tabs);
        Assert.Equal(5, view.RowCount);
    }

    [Fact]
    public void Search_filters_rows_and_back_clears_it_before_leaving()
    {
        var view = Make();

        view.SetSearch("auto");
        Assert.Equal(2, view.RowCount);
        Assert.Contains("2 of 5 saves", view.Summary);
        Assert.True(view.Handle(MenuInputAction.Back));
        Assert.Equal("", view.SearchText);
        Assert.Equal(5, view.RowCount);
        Assert.False(view.Handle(MenuInputAction.Back));

        view.BeginSearch();
        view.SetSearch("auto");
        Assert.True(view.IsSearching);
        Assert.True(view.Handle(MenuInputAction.Back));
        Assert.False(view.IsSearching);
        Assert.Equal(5, view.RowCount);
    }

    [Fact]
    public void Accepting_raises_the_chosen_save_and_a_click_selects_before_accepting()
    {
        var view = Make();
        var chosen = new List<string>();
        view.Accepted += slot => chosen.Add(slot.Id);

        Assert.True(view.Handle(MenuInputAction.Accept));
        Assert.True(view.Activate(1));
        Assert.False(view.Activate(99));

        Assert.Equal(new[] { "s2", "s1" }, chosen.ToArray());
        Assert.Equal(1, view.SelectedIndex);
        view.SetSearch("zzz");
        Assert.False(view.Handle(MenuInputAction.Accept));
    }

    [Fact]
    public void Scrolling_follows_the_cursor_and_paging_uses_the_visible_row_count()
    {
        var view = Make();
        view.SetViewRows(2);
        view.Handle(MenuInputAction.Down);
        view.Handle(MenuInputAction.Down);
        view.Handle(MenuInputAction.Down);
        Assert.Equal(3, view.SelectedIndex);
        Assert.Equal(2, view.ScrollTop);

        view.Handle(MenuInputAction.Down);
        Assert.Equal(3, view.ScrollTop);
        view.Handle(MenuInputAction.PageUp);
        Assert.Equal(3, view.SelectedIndex);
    }

    [Fact]
    public void Hints_name_load_delete_and_sort_and_the_neighbouring_tabs()
    {
        var view = Make();

        var hints = view.Hints.ToDictionary(h => h.Action, h => h.Label);

        Assert.Equal("Load", hints[MenuInputAction.Accept]);
        Assert.Equal("Delete", hints[MenuInputAction.Compare]);
        Assert.Equal("Sort: Date descending", hints[MenuInputAction.Sort]);
        Assert.Equal("Next: Ann", hints[MenuInputAction.TabNext]);
        Assert.Equal("Previous: Favourites", hints[MenuInputAction.TabPrev]);
    }

    [Fact]
    public void Changes_are_reported_to_listeners()
    {
        var view = Make();
        var count = 0;
        view.Changed += () => count++;

        view.SelectTab(1);
        view.Handle(MenuInputAction.Down);

        Assert.Equal(2, count);
    }

    [Fact]
    public void Save_text_formats_playtime_dates_and_summaries()
    {
        Assert.Equal("3h 20m", SaveSlotText.Playtime(TimeSpan.FromMinutes(200)));
        Assert.Equal("1h 01m", SaveSlotText.Playtime(TimeSpan.FromMinutes(61)));
        Assert.Equal("45m", SaveSlotText.Playtime(TimeSpan.FromMinutes(45)));
        Assert.Equal("0m", SaveSlotText.Playtime(TimeSpan.FromMinutes(-5)));
        Assert.Equal("Unknown date", SaveSlotText.Timestamp(DateTimeOffset.MinValue));
        Assert.Equal("2026-03-04 05:06", SaveSlotText.Timestamp(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2))));
        Assert.Equal("Level 10, Harbor, 1h 40m", SaveSlotText.Summary(Slot("a", "n", "c", 10, 1, SaveKind.Manual)));
        Assert.Equal("Level 1, 10m", SaveSlotText.Summary(Slot("a", "n", "c", 1, 1, SaveKind.Manual) with { Location = "" }));
    }
}

public sealed class MainMenuConfirmationTests
{
    sealed class Saves : ISaveSource
    {
        public List<SaveSlotInfo> Slots { get; } = new();

        public IReadOnlyList<SaveSlotInfo> List() => Slots.ToList();

        public bool Delete(string id) => Slots.RemoveAll(s => s.Id == id) > 0;
    }

    static SaveSlotInfo Slot(string id, string location = "Sanctuary", string character = "Ann", TimeSpan? play = null) =>
        new(id, id, character, 7, play ?? TimeSpan.FromMinutes(95), location, new DateTimeOffset(2026, 2, 3, 0, 0, 0, TimeSpan.Zero), "");

    static MainMenuEntry Entry(MainMenuModel model, MainMenuAction action) => model.Entries.Single(e => e.Action == action);

    [Fact]
    public void With_no_saves_new_game_starts_at_once_and_only_quit_asks()
    {
        var model = new MainMenuModel(new Saves());

        Assert.False(Entry(model, MainMenuAction.NewGame).NeedsConfirmation);
        Assert.DoesNotContain(model.Entries, e => e.Action == MainMenuAction.Continue);
        Assert.True(Entry(model, MainMenuAction.Quit).NeedsConfirmation);
        Assert.NotEqual("", Entry(model, MainMenuAction.Quit).ConfirmPrompt);
    }

    [Fact]
    public void With_a_save_new_game_and_continue_ask_and_continue_names_the_newest_save()
    {
        var saves = new Saves();
        saves.Slots.Add(Slot("older"));
        var newest = Slot("newest", "Diamond City") with { Timestamp = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero) };
        saves.Slots.Add(newest);
        var model = new MainMenuModel(saves);

        var newGame = Entry(model, MainMenuAction.NewGame);
        var cont = Entry(model, MainMenuAction.Continue);

        Assert.True(newGame.NeedsConfirmation);
        Assert.NotEqual("", newGame.ConfirmPrompt);
        Assert.True(cont.NeedsConfirmation);
        Assert.Equal(MainMenuModel.ContinuePromptKey, cont.ConfirmPrompt);
        Assert.Equal("newest", model.LastSave!.Id);
        Assert.False(Entry(model, MainMenuAction.Load).NeedsConfirmation);
        Assert.False(Entry(model, MainMenuAction.Settings).NeedsConfirmation);
    }

    [Fact]
    public void Refresh_drops_the_new_game_confirmation_when_the_last_save_disappears()
    {
        var saves = new Saves();
        saves.Slots.Add(Slot("a"));
        var model = new MainMenuModel(saves);
        Assert.True(Entry(model, MainMenuAction.NewGame).NeedsConfirmation);

        saves.Slots.Clear();
        model.Refresh();

        Assert.False(Entry(model, MainMenuAction.NewGame).NeedsConfirmation);
        Assert.DoesNotContain(model.Entries, e => e.Action == MainMenuAction.Continue);
    }

    [Fact]
    public void Clip_keeps_text_within_the_limit_with_an_ellipsis_mark()
    {
        Assert.Equal(new string('a', 30), SaveSlotText.Clip(new string('a', 30), 30));
        string clipped = SaveSlotText.Clip(new string('b', 40), 30);
        Assert.Equal(new string('b', 29) + "…", clipped);
        Assert.Equal("", SaveSlotText.Clip("", 20));
    }

    [Fact]
    public void Clip_does_not_split_a_surrogate_pair()
    {
        string text = string.Concat(Enumerable.Repeat("\U0001F600", 25));
        string clipped = SaveSlotText.Clip(text, 20);

        Assert.Equal(string.Concat(Enumerable.Repeat("\U0001F600", 19)) + "…", clipped);
        Assert.False(char.IsHighSurrogate(clipped[^2]) && !char.IsLowSurrogate(clipped[^1]));
    }

    [Fact]
    public void Character_names_clip_at_20_and_locations_at_30()
    {
        var slot = Slot("a", new string('L', 40), new string('N', 25));

        Assert.Equal(new string('N', 19) + "…", SaveSlotText.CharacterName(slot));
        Assert.Equal(new string('L', 29) + "…", SaveSlotText.Location(slot));
        Assert.Contains(new string('L', 29) + "…", SaveSlotText.Summary(slot));
        Assert.DoesNotContain(new string('L', 30), SaveSlotText.Summary(slot));
    }

    [Fact]
    public void Play_time_shows_days_from_24_hours_with_hours_modulo_24()
    {
        Assert.Equal("1d 1h 01m", SaveSlotText.Playtime(TimeSpan.FromSeconds(90061)));
        Assert.Equal("1d 0h 05m", SaveSlotText.Playtime(TimeSpan.FromMinutes(1445)));
        Assert.Equal("23h 59m", SaveSlotText.Playtime(TimeSpan.FromMinutes(1439)));
        Assert.Equal("2d 3h 00m", SaveSlotText.Playtime(TimeSpan.FromHours(51)));
        Assert.Equal("0m", SaveSlotText.Playtime(TimeSpan.FromSeconds(59)));
    }

    [Fact]
    public void The_preview_clears_at_once_on_change_and_appears_after_200_ms_of_stillness()
    {
        var p = new SavePreviewDebounce();
        p.Select("a");
        Assert.Null(p.ShownId);
        Assert.False(p.Tick(0.15));
        Assert.Null(p.ShownId);
        Assert.True(p.Tick(0.06));
        Assert.Equal("a", p.ShownId);

        p.Select("b");
        Assert.Null(p.ShownId);
        p.Tick(0.15);
        p.Select("c");
        Assert.False(p.Tick(0.15));
        Assert.Null(p.ShownId);
        Assert.True(p.Tick(0.1));
        Assert.Equal("c", p.ShownId);
    }

    [Fact]
    public void Flush_shows_the_pending_preview_immediately_and_reselecting_the_shown_id_changes_nothing()
    {
        var p = new SavePreviewDebounce();
        p.Select("a");

        Assert.True(p.Flush());
        Assert.Equal("a", p.ShownId);
        Assert.False(p.Flush());

        p.Select("a");
        Assert.Equal("a", p.ShownId);

        p.Select(null);
        Assert.Null(p.ShownId);
        Assert.False(p.Tick(1));
    }

    [Fact]
    public void Clip_with_a_tiny_limit_does_not_throw()
    {
        Assert.Equal("", SaveSlotText.Clip("abcdef", 0));
        Assert.Equal("", SaveSlotText.Clip("abcdef", -1));
        Assert.Equal("…", SaveSlotText.Clip("abcdef", 1));
        Assert.Equal("a…", SaveSlotText.Clip("abcdef", 2));
        Assert.Equal("abc", SaveSlotText.Clip("abc", 3));
        Assert.Equal("ab…", SaveSlotText.Clip("abcdef", 3));
    }
}

public class MainMenuExtrasTests
{
    sealed class ThrowingWriter : ISaveWriter
    {
        public ActionResult SaveNew() => throw new InvalidOperationException("boom");

        public ActionResult Overwrite(string id) => throw new InvalidOperationException("boom");

        public ActionResult Quicksave() => throw new InvalidOperationException("boom");
    }

    static MainMenuModel Pause(InMemorySaveStore store, SettableCanSave gate, ISaveWriter? writer = null) =>
        new(store, null, false, MainMenuMode.Pause, gate, writer ?? store);

    static SaveSlotInfo Slot(string id, int day) =>
        new(id, id, "Ann", 5, TimeSpan.FromHours(1), "Somewhere", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), "");

    static MainMenuAction[] Actions(MainMenuModel model) => model.Entries.Select(e => e.Action).ToArray();

    static InMemorySaveStore Saves(params SaveSlotInfo[] slots) => new(slots);

    [Fact]
    public void The_title_menu_has_no_credits_row_unless_asked()
    {
        var model = new MainMenuModel(Saves());

        Assert.DoesNotContain(MainMenuAction.Credits, Actions(model));
        Assert.Equal(MainMenuMode.Title, model.Mode);
    }

    [Fact]
    public void The_credits_row_sits_before_quit_and_is_always_enabled()
    {
        var model = new MainMenuModel(Saves(), null, true);

        Assert.Equal(
            new[]
            {
                MainMenuAction.NewGame, MainMenuAction.Load, MainMenuAction.Settings,
                MainMenuAction.Credits, MainMenuAction.Quit,
            },
            Actions(model));
        var credits = model.Entries.Single(e => e.Action == MainMenuAction.Credits);
        Assert.Equal(MainMenuModel.CreditsKey, credits.Label);
        Assert.True(credits.Enabled);
        Assert.False(credits.NeedsConfirmation);
    }

    [Fact]
    public void The_credits_row_follows_the_extras_row()
    {
        var model = new MainMenuModel(Saves(), "Mods", true);

        Assert.Equal(MainMenuAction.Extras, model.Entries[^3].Action);
        Assert.Equal(MainMenuAction.Credits, model.Entries[^2].Action);
        Assert.Equal(MainMenuAction.Quit, model.Entries[^1].Action);
    }

    [Fact]
    public void Credits_can_be_selected_and_activated()
    {
        var model = new MainMenuModel(Saves(), null, true);

        Assert.True(model.Select(MainMenuAction.Credits));
        Assert.Equal(MainMenuAction.Credits, model.Activate()?.Action);
    }

    [Fact]
    public void The_pause_menu_lists_quicksave_save_load_settings_and_exit()
    {
        var model = new MainMenuModel(Saves(Slot("a", 2)), null, false, MainMenuMode.Pause, new SettableCanSave());

        Assert.Equal(
            new[]
            {
                MainMenuAction.Quicksave, MainMenuAction.Save, MainMenuAction.Load, MainMenuAction.Settings,
                MainMenuAction.Quit,
            },
            Actions(model));
        Assert.Equal(new[] { "$QUICKSAVE", "$SAVE", "$LOAD", "$SETTINGS", "$QUIT" }, model.Entries.Select(e => e.Label).ToArray());
        Assert.Equal(MainMenuMode.Pause, model.Mode);
    }

    [Fact]
    public void The_pause_menu_selects_save_first_when_saving_is_allowed()
    {
        var model = new MainMenuModel(Saves(Slot("a", 2)), null, false, MainMenuMode.Pause, new SettableCanSave());

        Assert.Equal(MainMenuAction.Save, model.Selected.Action);
        Assert.True(model.Entries[0].Enabled);
        Assert.True(model.Entries[1].Enabled);
        Assert.Equal(string.Empty, model.Entries[1].DisabledReason);
    }

    [Fact]
    public void When_saving_is_not_allowed_both_save_rows_say_why_and_selection_moves_on()
    {
        var canSave = new SettableCanSave { Allowed = false, Reason = "You can't save in combat." };
        var model = new MainMenuModel(Saves(Slot("a", 2)), null, false, MainMenuMode.Pause, canSave);

        Assert.False(model.Entries[0].Enabled);
        Assert.False(model.Entries[1].Enabled);
        Assert.Equal("You can't save in combat.", model.Entries[0].DisabledReason);
        Assert.Equal("You can't save in combat.", model.Entries[1].DisabledReason);
        Assert.False(model.Select(MainMenuAction.Save));
        Assert.Equal(MainMenuAction.Load, model.Selected.Action);
    }

    [Fact]
    public void Without_a_save_query_the_pause_menu_cannot_save()
    {
        var model = new MainMenuModel(Saves(), null, false, MainMenuMode.Pause);

        Assert.False(model.Entries[0].Enabled);
        Assert.False(model.Entries[1].Enabled);
        Assert.Equal(MainMenuAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void Pause_load_needs_a_save_and_exit_asks_first()
    {
        var model = new MainMenuModel(Saves(), null, false, MainMenuMode.Pause, new SettableCanSave());

        Assert.False(model.Entries[2].Enabled);
        Assert.NotEqual(string.Empty, model.Entries[2].DisabledReason);
        var exit = model.Entries[^1];
        Assert.Equal(MainMenuAction.Quit, exit.Action);
        Assert.True(exit.NeedsConfirmation);
        Assert.Equal(MainMenuModel.PauseQuitPromptKey, exit.ConfirmPrompt);
    }

    [Fact]
    public void Refresh_rechecks_whether_saving_is_allowed()
    {
        var canSave = new SettableCanSave { Allowed = false, Reason = "Not now." };
        var model = new MainMenuModel(Saves(), null, false, MainMenuMode.Pause, canSave);
        Assert.False(model.Entries[1].Enabled);

        canSave.Allowed = true;
        model.Refresh();

        Assert.True(model.Entries[0].Enabled);
        Assert.True(model.Entries[1].Enabled);
        Assert.Equal(MainMenuAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void Moving_in_the_pause_menu_skips_disabled_rows_and_wraps()
    {
        var model = new MainMenuModel(Saves(), null, false, MainMenuMode.Pause);

        model.Move(CursorMove.Down);
        Assert.Equal(MainMenuAction.Quit, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(MainMenuAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void The_title_menu_never_shows_the_pause_rows()
    {
        var model = new MainMenuModel(Saves(Slot("a", 2)), "Mods", true, MainMenuMode.Title, new SettableCanSave());

        Assert.DoesNotContain(MainMenuAction.Save, Actions(model));
        Assert.DoesNotContain(MainMenuAction.Quicksave, Actions(model));
        Assert.Equal(MainMenuAction.Continue, model.Selected.Action);
    }

    [Fact]
    public void Back_resumes_the_game_only_in_pause_mode()
    {
        Assert.True(Pause(Saves(), new SettableCanSave()).ResumesOnBack);
        Assert.False(new MainMenuModel(Saves()).ResumesOnBack);
    }

    [Fact]
    public void Quicksave_writes_through_the_writer_and_leaves_no_notice()
    {
        var store = Saves();
        var model = Pause(store, new SettableCanSave());

        var result = model.Quicksave();

        Assert.True(result.Ok);
        Assert.Equal(1, store.WriteCount);
        Assert.Equal(SaveKind.Quick, store.List().Single().Kind);
        Assert.Equal(string.Empty, model.Notice);
    }

    [Fact]
    public void Quicksave_rechecks_saving_at_activation_and_refuses_a_stale_enabled_row()
    {
        var store = Saves();
        var gate = new SettableCanSave();
        var model = Pause(store, gate);
        Assert.True(model.Entries[0].Enabled);
        gate.Allowed = false;
        gate.Reason = "You can't save in combat.";

        var result = model.Quicksave();

        Assert.False(result.Ok);
        Assert.Equal(0, store.WriteCount);
        Assert.Equal("You can't save in combat.", model.Notice);
        Assert.False(model.Entries[0].Enabled);
    }

    [Fact]
    public void A_refusal_without_a_reason_uses_the_standard_sentence()
    {
        var gate = new SettableCanSave { Allowed = false };
        var model = Pause(Saves(), gate);

        model.Quicksave();

        Assert.Equal(SaveListController.CannotSaveText, model.Notice);
    }

    [Fact]
    public void A_failed_quicksave_keeps_the_menu_open_with_the_error_and_a_retry_works()
    {
        var store = Saves();
        store.FailNext = "Disk full.";
        var model = Pause(store, new SettableCanSave());
        model.Select(MainMenuAction.Quicksave);

        Assert.False(model.Quicksave().Ok);
        Assert.Equal("Disk full.", model.Notice);
        Assert.Equal(MainMenuAction.Quicksave, model.Selected.Action);

        Assert.True(model.Quicksave().Ok);
        Assert.Equal(string.Empty, model.Notice);
    }

    [Fact]
    public void A_writer_that_throws_becomes_a_notice()
    {
        var model = Pause(Saves(), new SettableCanSave(), new ThrowingWriter());

        var result = model.Quicksave();

        Assert.False(result.Ok);
        Assert.Equal("boom", model.Notice);
    }

    [Fact]
    public void Quicksave_without_a_writer_fails_with_a_notice()
    {
        var model = new MainMenuModel(Saves(), null, false, MainMenuMode.Pause, new SettableCanSave());

        Assert.False(model.Quicksave().Ok);
        Assert.Equal(SaveListController.FailedText, model.Notice);
    }

    [Fact]
    public void Moving_the_cursor_clears_the_notice()
    {
        var gate = new SettableCanSave { Allowed = false, Reason = "Not now." };
        var model = Pause(Saves(), gate);
        model.Quicksave();
        Assert.Equal("Not now.", model.Notice);

        model.Move(CursorMove.Down);

        Assert.Equal(string.Empty, model.Notice);
    }
}

public sealed class MainMenuFaithfulTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes("$NEW\tNEW GAME\n$CREW\tCREDITS\n"));

    private static SwfSprite[] Labels(SwfBindings b) => b.Sprites.Where(s => s.Label is not null).ToArray();

    [Fact]
    public void Row_keys_resolve_through_the_translation_table_and_unknown_keys_fall_back_to_the_cleaned_key()
    {
        var rows = new[] { new MainMenuRow(MainMenuModel.NewKey, true, true), new MainMenuRow(MainMenuModel.CreditsKey, true, false), new MainMenuRow(MainMenuModel.QuitKey, true, false) };

        Assert.Equal(["NEW GAME", "CREDITS", "QUIT"], Labels(MainMenuArt.Build(rows, false, "", null, Words)).Select(s => s.Label!.Text));
        Assert.Equal(["NEW", "CREW", "QUIT"], Labels(MainMenuArt.Build(rows, false)).Select(s => s.Label!.Text));
    }

    [Fact]
    public void The_list_state_has_no_hints_so_the_real_bar_is_hidden()
    {
        var b = MainMenuArt.Build([new MainMenuRow("$NEW", true, true)], true);
        SwfHintBars.Add(b, MainMenuArt.HintBar, MainMenuArt.Hints, false);

        Assert.Empty(MainMenuArt.Hints);
        Assert.Contains(MainMenuArt.HintBar, b.Hide);
        Assert.Empty(b.HintBars);
    }

    [Fact]
    public void Pressing_an_enabled_row_plays_ok_except_quicksave_save_and_load_and_a_disabled_row_plays_cancel()
    {
        Assert.Equal(MainMenuArt.OkSound, MainMenuArt.PressSound(true, MainMenuArt.Silent(MainMenuAction.NewGame)));
        Assert.Equal(MainMenuArt.OkSound, MainMenuArt.PressSound(true, MainMenuArt.Silent(MainMenuAction.Continue)));
        Assert.Equal(MainMenuArt.OkSound, MainMenuArt.PressSound(true, MainMenuArt.Silent(MainMenuAction.Settings)));
        Assert.Equal(MainMenuArt.OkSound, MainMenuArt.PressSound(true, MainMenuArt.Silent(MainMenuAction.Credits)));
        Assert.Equal(MainMenuArt.OkSound, MainMenuArt.PressSound(true, MainMenuArt.Silent(MainMenuAction.Quit)));
        foreach (var action in new[] { MainMenuAction.Quicksave, MainMenuAction.Save, MainMenuAction.Load })
            Assert.Null(MainMenuArt.PressSound(true, MainMenuArt.Silent(action)));
        Assert.Equal(MainMenuArt.CancelSound, MainMenuArt.PressSound(false, true));
        Assert.Null(MainMenuArt.PressSound(true, MainMenuArt.Silent(PauseAction.SaveGame)));
        Assert.Null(MainMenuArt.PressSound(true, MainMenuArt.Silent(PauseAction.LoadGame)));
        Assert.Equal(MainMenuArt.OkSound, MainMenuArt.PressSound(true, MainMenuArt.Silent(PauseAction.Settings)));
    }

    [Fact]
    public void Only_a_menu_that_resumes_on_back_plays_the_cancel_sound()
    {
        Assert.Equal(MainMenuArt.CancelSound, MainMenuArt.BackSound(true));
        Assert.Null(MainMenuArt.BackSound(false));
    }

    [Fact]
    public void The_title_rows_use_the_real_keys_and_confirm_prompts()
    {
        var saves = new InMemorySaveStore([new SaveSlotInfo("a", "a", "Ann", 5, System.TimeSpan.FromHours(1), "Somewhere", new System.DateTimeOffset(2026, 1, 2, 0, 0, 0, System.TimeSpan.Zero), "")]);
        var model = new MainMenuModel(saves, null, true);

        Assert.Equal(["$CONTINUE", "$NEW", "$LOAD", "$SETTINGS", "$CREW", "$QUIT"], model.Entries.Select(e => e.Label));
        Assert.Equal("$ConfirmNew", model.Entries.Single(e => e.Action == MainMenuAction.NewGame).ConfirmPrompt);
        Assert.Equal("$ConfirmContinue", model.Entries.Single(e => e.Action == MainMenuAction.Continue).ConfirmPrompt);
        Assert.Equal("$Quit to desktop?", model.Entries.Single(e => e.Action == MainMenuAction.Quit).ConfirmPrompt);
    }

    [Fact]
    public void The_shipped_pause_rows_use_the_real_keys_have_no_resume_row_and_start_on_the_first_enabled_row()
    {
        var model = new PauseFlowModel(false, false, false) { SaveAvailable = true };
        model.Open(false);

        Assert.Equal(["$SAVE", "$LOAD", "$SETTINGS", "$QUIT"], model.Entries.Select(e => e.Label));
        Assert.Equal(PauseAction.SaveGame, model.Selected.Action);
        Assert.False(model.Entries.Single(e => e.Action == PauseAction.LoadGame).Enabled);
    }
}

public sealed class MainMenuVideoLoopTests
{
    private static BinkVideoInfo StandardInfo(uint frames = 3) => new(
        Width: 2,
        Height: 2,
        FrameCount: frames,
        CurrentFrame: 0,
        FpsNum: 30,
        FpsDen: 1,
        HasAlpha: false,
        AudioTrackCount: 1,
        ActiveAudioTrack: -1,
        AudioSampleRate: 0,
        AudioChannels: 0,
        AudioBitsPerSample: 0,
        AudioMaxPacketSize: 0);

    [Fact]
    public void NativeDecoderAvailabilityDoesNotRequireExternalBinkLibrary()
    {
        var factory = new RadicleBinkVideoDecoderFactory();

        Assert.True(factory.IsRuntimeAvailable(Path.Combine("missing", "bink2w64.dll")));
    }

    [Fact]
    public void LocatorPrefersOverrideDataRootForMainMenuLoopAndFindsRuntimeLibrary()
    {
        var mo2Video = Path.Combine("C:", "MO2", "mods", "MenuOverride", "Video", "MainMenuLoop.bk2");
        var vanillaData = Path.Combine("C:", "Games", "Fallout 4", "Data");
        var vanillaVideo = Path.Combine(vanillaData, "Video", "MainMenuLoop.bk2");
        var binkDll = Path.Combine("C:", "Games", "Fallout 4", "bink2w64.dll");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { mo2Video, vanillaVideo, binkDll };

        var found = BinkMediaLocator.LocateMainMenuLoop(
            new[] { Path.Combine("C:", "MO2", "mods", "MenuOverride"), vanillaData },
            Path.Combine("C:", "Games", "Fallout 4"),
            existing.Contains);

        Assert.Equal(mo2Video, found.VideoPath);
        Assert.Equal(binkDll, found.LibraryPath);
    }

    [Fact]
    public void LocatorFallsBackToVanillaFallout4DataRootForMainMenuLoop()
    {
        var gameRoot = Path.Combine("C:", "Games", "Fallout 4");
        var vanillaVideo = Path.Combine(gameRoot, "Data", "Video", "MainMenuLoop.bk2");
        var binkDll = Path.Combine(gameRoot, "bink2w64.dll");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { vanillaVideo, binkDll };

        var found = BinkMediaLocator.LocateMainMenuLoop(
            Array.Empty<string>(),
            gameRoot,
            existing.Contains);

        Assert.Equal(vanillaVideo, found.VideoPath);
        Assert.Equal(binkDll, found.LibraryPath);
    }

    [Fact]
    public void LocatorReturnsNullsWhenMainMenuLoopAndLibraryAreAbsent()
    {
        var found = BinkMediaLocator.LocateMainMenuLoop(
            new[] { Path.Combine("C:", "Missing", "Data") },
            Path.Combine("C:", "Missing"),
            static _ => false);

        Assert.Null(found.VideoPath);
        Assert.Null(found.LibraryPath);
    }

    [Fact]
    public void LoopingDriverOpensMutedReusesFrameBufferAndLoopsViaSeekOnEof()
    {
        var session = new FakeLoopSession(StandardInfo(frames: 2), totalFrames: 2);
        var factory = new FakeLoopFactory(available: true, () => session);
        using var driver = new LoopingBinkPlaybackDriver();

        Assert.True(driver.TryStart(factory, "Data/Video/MainMenuLoop.bk2", "bink2w64.dll"));
        Assert.True(driver.IsActive);
        Assert.Equal(LoopingBinkPlaybackDriver.MutedAudioTrackIndex, factory.LastAudioTrackIndex);

        var initialBuffer = driver.RgbaFrameBuffer;
        Assert.Equal(16, initialBuffer.Length);

        var frame1 = driver.Step(0d);
        Assert.True(frame1.FrameDecoded);
        Assert.False(frame1.Looped);
        Assert.False(frame1.Stopped);
        Assert.Equal((byte)1, driver.RgbaFrameBuffer[0]);
        Assert.Same(initialBuffer, driver.RgbaFrameBuffer);

        var between = driver.Step(0.01d);
        Assert.False(between.FrameDecoded);
        Assert.False(between.Looped);
        Assert.False(between.Stopped);

        var frame2 = driver.Step(0.03d);
        Assert.True(frame2.FrameDecoded);
        Assert.False(frame2.Looped);
        Assert.False(frame2.Stopped);
        Assert.Equal((byte)2, driver.RgbaFrameBuffer[0]);
        Assert.Same(initialBuffer, driver.RgbaFrameBuffer);

        var looped = driver.Step(0.04d);
        Assert.True(looped.FrameDecoded);
        Assert.True(looped.Looped);
        Assert.False(looped.Stopped);
        Assert.Equal(1, driver.LoopCount);
        Assert.Equal(3, driver.FramesDecoded);
        Assert.Equal(1, session.SeekCalls);
        Assert.Equal((byte)1, driver.RgbaFrameBuffer[0]);
        Assert.Same(initialBuffer, driver.RgbaFrameBuffer);
        Assert.Equal(1, factory.OpenCalls);
    }

    [Fact]
    public void LoopingDriverReopensSessionWhenSeekFailsOnEof()
    {
        var created = new List<FakeLoopSession>();
        var factory = new FakeLoopFactory(available: true, () =>
        {
            var s = new FakeLoopSession(StandardInfo(frames: 1), totalFrames: 1, throwOnSeek: true);
            created.Add(s);
            return s;
        });
        using var driver = new LoopingBinkPlaybackDriver();

        Assert.True(driver.TryStart(factory, "Data/Video/MainMenuLoop.bk2", "bink2w64.dll"));

        var first = driver.Step(0d);
        Assert.True(first.FrameDecoded);
        Assert.False(first.Looped);

        var looped = driver.Step(0.04d);
        Assert.True(looped.FrameDecoded);
        Assert.True(looped.Looped);
        Assert.False(looped.Stopped);
        Assert.Equal(1, driver.LoopCount);
        Assert.Equal(2, factory.OpenCalls);
        Assert.Equal(2, created.Count);
        Assert.True(created[0].Disposed);
        Assert.False(created[1].Disposed);
    }

    [Fact]
    public void LoopingDriverStopsCleanlyWhenReopenCannotDecodeFrame()
    {
        var openCount = 0;
        var factory = new FakeLoopFactory(available: true, () =>
        {
            openCount++;
            return new FakeLoopSession(StandardInfo(frames: 1), totalFrames: openCount == 1 ? 1 : 0, throwOnSeek: true);
        });
        using var driver = new LoopingBinkPlaybackDriver();

        Assert.True(driver.TryStart(factory, "Data/Video/MainMenuLoop.bk2", "bink2w64.dll"));
        Assert.True(driver.Step(0d).FrameDecoded);

        var failedLoop = driver.Step(0.04d);
        Assert.False(failedLoop.FrameDecoded);
        Assert.False(failedLoop.Looped);
        Assert.True(failedLoop.Stopped);
        Assert.NotNull(failedLoop.FailureReason);
        Assert.False(driver.IsActive);
        Assert.True(driver.IsStopped);
    }

    [Fact]
    public void LoopingDriverFallsBackWhenVideoMissingRuntimeUnavailableOrDecodeFails()
    {
        using var missingPathDriver = new LoopingBinkPlaybackDriver();
        Assert.False(missingPathDriver.TryStart(new FakeLoopFactory(available: true), null));
        Assert.False(missingPathDriver.IsActive);
        Assert.NotNull(missingPathDriver.StartFailure);

        using var unavailableDriver = new LoopingBinkPlaybackDriver();
        Assert.False(unavailableDriver.TryStart(new FakeLoopFactory(available: false), "Data/Video/MainMenuLoop.bk2"));
        Assert.False(unavailableDriver.IsActive);
        Assert.Equal("Bink 2 runtime not available", unavailableDriver.StartFailure);

        var zeroDimSession = new FakeLoopSession(StandardInfo() with { Width = 0 }, totalFrames: 1);
        using var zeroDimDriver = new LoopingBinkPlaybackDriver();
        Assert.False(zeroDimDriver.TryStart(new FakeLoopFactory(available: true, () => zeroDimSession), "Data/Video/MainMenuLoop.bk2"));
        Assert.True(zeroDimSession.Disposed);

        var throwingSession = new FakeLoopSession(StandardInfo(frames: 4), totalFrames: 4, throwOnDecode: true);
        using var decodeFailDriver = new LoopingBinkPlaybackDriver();
        Assert.True(decodeFailDriver.TryStart(new FakeLoopFactory(available: true, () => throwingSession), "Data/Video/MainMenuLoop.bk2"));
        var step = decodeFailDriver.Step(0d);
        Assert.True(step.Stopped);
        Assert.False(step.FrameDecoded);
        Assert.NotNull(step.FailureReason);
        Assert.True(throwingSession.Disposed);
    }

    [Fact]
    public void LoopingDriverDisposesSessionImmediatelyOnStopAndDispose()
    {
        var sessionA = new FakeLoopSession(StandardInfo(frames: 5), totalFrames: 5);
        using var driverA = new LoopingBinkPlaybackDriver();
        Assert.True(driverA.TryStart(new FakeLoopFactory(available: true, () => sessionA), "Data/Video/MainMenuLoop.bk2"));
        driverA.Stop();
        Assert.True(sessionA.Disposed);
        Assert.False(driverA.IsActive);

        var sessionB = new FakeLoopSession(StandardInfo(frames: 5), totalFrames: 5);
        var driverB = new LoopingBinkPlaybackDriver();
        Assert.True(driverB.TryStart(new FakeLoopFactory(available: true, () => sessionB), "Data/Video/MainMenuLoop.bk2"));
        driverB.Dispose();
        Assert.True(sessionB.Disposed);
        Assert.False(driverB.IsActive);
    }

    private sealed class FakeLoopFactory(bool available, Func<IBinkVideoSession>? sessionFactory = null) : IBinkVideoDecoderFactory
    {
        public int OpenCalls { get; private set; }

        public int LastAudioTrackIndex { get; private set; }

        public bool IsRuntimeAvailable(string? libraryPath = null) => available;

        public IBinkVideoSession OpenFile(string path, string? libraryPath = null, int audioTrackIndex = 0)
        {
            OpenCalls++;
            LastAudioTrackIndex = audioTrackIndex;
            return sessionFactory?.Invoke() ?? throw new InvalidOperationException("decoder open failed");
        }
    }

    private sealed class FakeLoopSession(BinkVideoInfo info, int totalFrames, bool throwOnDecode = false, bool throwOnSeek = false) : IBinkVideoSession
    {
        private int _decoded;

        public bool Disposed { get; private set; }

        public int SeekCalls { get; private set; }

        public BinkVideoInfo GetInfo() => info;

        public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten)
        {
            if (throwOnDecode)
                throw new InvalidOperationException("simulated decode failure");

            pcmBytesWritten = 0;
            if (_decoded >= totalFrames)
                return false;

            rgbaBuffer.Fill((byte)(_decoded + 1));
            _decoded++;
            return true;
        }

        public void SeekFrame(uint frameIndex)
        {
            SeekCalls++;
            if (throwOnSeek)
                throw new InvalidOperationException("simulated seek failure");
            _decoded = (int)frameIndex;
        }

        public void Dispose() => Disposed = true;
    }
}

public sealed class MainMenuLiveStageTests
{
    [Fact]
    public void The_camera_loop_ends_where_it_starts()
    {
        var start = MainMenuLiveStage.Shot(0);
        var end = MainMenuLiveStage.Shot(MainMenuLiveStage.LoopSeconds);
        var later = MainMenuLiveStage.Shot(MainMenuLiveStage.LoopSeconds * 3 + 7.5);
        var same = MainMenuLiveStage.Shot(7.5);

        Assert.True(System.Numerics.Vector3.Distance(start.Eye, end.Eye) < 0.01f);
        Assert.True(System.Numerics.Vector3.Distance(start.Target, end.Target) < 0.01f);
        Assert.True(System.Numerics.Vector3.Distance(later.Eye, same.Eye) < 0.01f);
    }

    [Fact]
    public void The_camera_moves_and_stays_inside_the_room_and_off_the_subject()
    {
        var eyes = Enumerable.Range(0, 480).Select(i => MainMenuLiveStage.Shot(i * 0.1).Eye).ToList();

        Assert.All(eyes, eye =>
        {
            var arc = new System.Numerics.Vector2(eye.X - MainMenuLiveStage.Subject.X, eye.Y - MainMenuLiveStage.Subject.Y).Length();
            Assert.InRange(arc, MainMenuLiveStage.EyeDistance - 0.01f, MainMenuLiveStage.EyeDistance + 0.01f);
            Assert.InRange(eye.Z, MainMenuLiveStage.EyeHeight - MainMenuLiveStage.EyeBob, MainMenuLiveStage.EyeHeight + MainMenuLiveStage.EyeBob);
            Assert.True(eye.X > MainMenuLiveStage.RoomMin.X && eye.X < MainMenuLiveStage.RoomMax.X);
            Assert.True(eye.Y > MainMenuLiveStage.RoomMin.Y && eye.Y < MainMenuLiveStage.RoomMax.Y);
            Assert.True(eye.Z > MainMenuLiveStage.RoomMin.Z && eye.Z < MainMenuLiveStage.RoomMax.Z);
        });
        Assert.True(eyes.Max(eye => eye.X) - eyes.Min(eye => eye.X) > 50f);
        Assert.True(eyes.Zip(eyes.Skip(1), System.Numerics.Vector3.Distance).Max() < 2f);
    }

    [Fact]
    public void The_backdrop_starts_with_video_then_falls_back_to_static_and_stops_there()
    {
        Assert.Equal(MainMenuBackdropSource.Video, MainMenuBackdropOrder.First);
        Assert.Equal(MainMenuBackdropSource.Static, MainMenuBackdropOrder.After(MainMenuBackdropSource.Live));
        Assert.Equal(MainMenuBackdropSource.Static, MainMenuBackdropOrder.After(MainMenuBackdropSource.Video));
        Assert.Equal(MainMenuBackdropSource.Static, MainMenuBackdropOrder.After(MainMenuBackdropSource.Static));
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void The_flat_art_shows_only_when_neither_the_live_scene_nor_the_video_does(bool live, bool video, bool shown)
    {
        Assert.Equal(shown, MainMenuBackdropOrder.FlatArtShown(live, video));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-12.5)]
    [InlineData(1e12)]
    public void A_bad_clock_still_gives_a_usable_shot(double seconds)
    {
        var shot = MainMenuLiveStage.Shot(seconds);

        Assert.True(float.IsFinite(shot.Eye.X) && float.IsFinite(shot.Eye.Y) && float.IsFinite(shot.Eye.Z));
        Assert.True(float.IsFinite(shot.Target.X) && float.IsFinite(shot.Target.Y) && float.IsFinite(shot.Target.Z));
        Assert.True(System.Numerics.Vector3.Distance(shot.Eye, shot.Target) > 1f);
    }

    [Fact]
    public void Only_the_room_is_required_and_every_piece_and_light_sits_inside_it()
    {
        Assert.Equal(["GarageShell"], MainMenuLiveStage.Pieces.Where(p => p.Required).Select(p => p.Name));
        Assert.Equal(MainMenuLiveStage.Pieces.Length, MainMenuLiveStage.Pieces.Select(p => p.Name).Distinct().Count());
        Assert.All(MainMenuLiveStage.Pieces, p => Assert.StartsWith("Meshes/", p.Nif));
        Assert.All(MainMenuLiveStage.Pieces.Where(p => !p.Required && p.Nif != MainMenuLiveStage.FloorTile), p =>
            Assert.Equal(p.Position, System.Numerics.Vector3.Clamp(p.Position, MainMenuLiveStage.RoomMin, MainMenuLiveStage.RoomMax)));
        Assert.All(MainMenuLiveStage.Lights, l =>
            Assert.Equal(l.Position, System.Numerics.Vector3.Clamp(l.Position, MainMenuLiveStage.RoomMin, MainMenuLiveStage.RoomMax)));
        Assert.Contains(MainMenuLiveStage.Lights, l => l.Shadow);
    }
}

public sealed class LoadingArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(
        Encoding.UTF8.GetBytes("$VDSGPrepend\tVDSG No. \n$LEVEL\tLEVEL\n"));

    [Fact]
    public void The_slide_number_is_the_translated_prepend_then_the_number_and_the_bare_number_when_the_key_is_unresolved()
    {
        Assert.Equal("VDSG No. 12", LoadingArt.NumberText(12, Words));
        Assert.Equal("12", LoadingArt.NumberText(12, SwfTranslations.Empty));
    }

    [Fact]
    public void The_level_text_is_the_translated_level_word_a_space_and_the_level()
    {
        Assert.Equal("LEVEL 25", LoadingArt.LevelText(25, Words));
        Assert.Equal("LEVEL 25", LoadingArt.Build("tip", 1, 1, level: 25, words: Words).Text[LoadingArt.LevelField]);
    }

    [Theory]
    [InlineData("tip", 1, true)]
    [InlineData("tip", 0, false)]
    [InlineData("tip", -4, false)]
    [InlineData("", 9, false)]
    public void The_level_shows_only_outside_minimal_mode_and_above_zero(string tip, int level, bool shown)
    {
        Assert.Equal(shown, LoadingArt.ShowsLevel(tip, level));
        var b = LoadingArt.Build(tip, 1, 1, level: level, words: Words);
        Assert.Equal(!shown, b.Hide.Contains(LoadingArt.LevelMeter));
        Assert.Equal(!shown, b.Hide.Contains(LoadingArt.LevelField));
        Assert.Equal(shown, b.Text.ContainsKey(LoadingArt.LevelField));
    }

    [Theory]
    [InlineData(1, 0.0, 81.35 - 29 - 44 - 6.4, 81.35 - 29 - 44 - 27 + 18)]
    [InlineData(3, 45.6, 81.35 - 45.6 - 29 - 44 - 6.4, 81.35 - 45.6 - 29 - 44 - 27 + 18)]
    public void The_meter_and_level_text_sit_above_the_slide_number_by_the_actionscript_spacers(int lines, double lift, double meterDelta, double levelDelta)
    {
        var b = LoadingArt.Build("tip", 1, lines, level: 5, words: Words);
        Assert.Equal(-lift, b.Place[LoadingArt.TipField].Ty, 6);
        Assert.Equal(52.35 - lift - 52.6, b.Place[LoadingArt.NumberField].Ty, 6);
        Assert.Equal(meterDelta, b.Place[LoadingArt.LevelMeter].Ty, 6);
        Assert.Equal(levelDelta, b.Place[LoadingArt.LevelField].Ty, 6);
        Assert.Equal(1, b.Place[LoadingArt.LevelMeter].Scale);
        Assert.Equal(0, b.Place[LoadingArt.LevelMeter].Tx);
    }

    [Theory]
    [InlineData(0.4, 0.4)]
    [InlineData(2.0, 1.0)]
    [InlineData(-1.0, 0.0)]
    [InlineData(double.NaN, 0.0)]
    public void The_meter_fill_is_the_level_progress_clamped_to_the_meter(double progress, double expected)
    {
        var b = LoadingArt.Build("tip", 1, 1, level: 2, progress: progress, words: Words);
        Assert.Equal(expected, b.FillX[LoadingArt.LevelMeter + "/Fill_mc"], 6);
    }

    [Fact]
    public void The_black_rect_shows_only_in_minimal_mode_and_the_real_tip_and_number_fields_carry_the_text()
    {
        var minimal = LoadingArt.Build("", 0, 1, level: 9, words: Words);
        Assert.DoesNotContain(LoadingArt.Black, minimal.Hide);
        Assert.Empty(minimal.FillX);
        Assert.Empty(minimal.Place);

        var loading = LoadingArt.Build("tip", 1, 1, words: Words);
        Assert.Contains(LoadingArt.Black, loading.Hide);
        Assert.DoesNotContain(LoadingArt.TipField, loading.Hide);
        Assert.DoesNotContain(LoadingArt.NumberField, loading.Hide);
        Assert.Equal("tip", loading.Text[LoadingArt.TipField]);
    }

    [Fact]
    public void The_tip_advances_at_twenty_seconds_and_not_at_nineteen()
    {
        var model = new LoadingModel(tipSeconds: LoadingArt.RefreshSeconds);
        model.Begin("x", ["a", "b"]);
        model.Tick(19);
        Assert.Equal("a", model.Tip);
        model.Tick(1);
        Assert.Equal("b", model.Tip);
    }
}

public sealed class NewGameIntroFlowTests
{
    private static readonly NewGameStartTarget SanctuaryTarget = new(
        "res://scenes/sanctuary_prewar.tscn",
        "SanctuaryHillsWorld",
        "01ED86:Fallout4.esm",
        new NewGameSpawn(1f, 2f, 3f, 0f));

    [Theory]
    [InlineData("Intro.bk2", "Video/Intro.bk2")]
    [InlineData("Video\\Intro.bk2", "Video/Intro.bk2")]
    [InlineData("../Intro.bk2", null)]
    [InlineData("C:\\Intro.bk2", null)]
    public void ScriptVideoPathIsRootedUnderVideo(string input, string? expected)
    {
        Assert.Equal(expected, BinkMediaLocator.ScriptVideoRelativePath(input));
    }

    [Fact]
    public void SkipInputHonorsInterruptibleFlag()
    {
        var session = new FakeBinkSession(StandardInfo(), totalFrames: 3);
        using var driver = new IntroPlaybackDriver();
        Assert.True(driver.TryStart(new FakeBinkFactory(true, session), "intro"));
        Assert.False(driver.HandleSkipInput(IntroSkipInput.Escape, false));
        Assert.True(driver.IsActive);
        Assert.True(driver.HandleSkipInput(IntroSkipInput.Escape, true));
        Assert.True(driver.IsFinished);
        Assert.True(driver.WasSkipped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IntroFailureLaunchesOnceEvenWhenCompletionWasSynchronous(bool completeFirst)
    {
        var launches = 0;
        var controller = new NewGameRuntimeController(
            () => new BinkMediaPaths("intro", "runtime"), new FakeBinkFactory(available: true),
            new FixedTargetResolver(SanctuaryTarget), () => { }, () => { },
            _ => { launches++; return true; },
            (_, completed) => { if (completeFirst) completed(); throw new InvalidOperationException("playback failed"); });

        if (completeFirst) Assert.Throws<InvalidOperationException>(() => controller.BeginNewGame());
        else Assert.True(controller.BeginNewGame());
        Assert.Equal(1, launches);
        Assert.Equal(NewGamePhase.LaunchingWorld, controller.Phase);
    }

    private static BinkVideoInfo StandardInfo(uint frames = 3) => new(
        Width: 2,
        Height: 2,
        FrameCount: frames,
        CurrentFrame: 0,
        FpsNum: 30,
        FpsDen: 1,
        HasAlpha: false,
        AudioTrackCount: 1,
        ActiveAudioTrack: 0,
        AudioSampleRate: 48000,
        AudioChannels: 2,
        AudioBitsPerSample: 16,
        AudioMaxPacketSize: 16);

    [Fact]
    public void LocatorPrefersOverrideDataRootAndFindsRuntimeLibraryInGameRoot()
    {
        var mo2Video = Path.Combine("C:", "MO2", "mods", "IntroOverride", "Video", "Intro.bk2");
        var vanillaData = Path.Combine("C:", "Games", "Fallout 4", "Data");
        var vanillaVideo = Path.Combine(vanillaData, "Video", "Intro.bk2");
        var binkDll = Path.Combine("C:", "Games", "Fallout 4", "bink2w64.dll");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { mo2Video, vanillaVideo, binkDll };

        var found = BinkMediaLocator.LocateIntro(
            new[] { Path.Combine("C:", "MO2", "mods", "IntroOverride"), vanillaData },
            Path.Combine("C:", "Games", "Fallout 4"),
            existing.Contains);

        Assert.Equal(mo2Video, found.VideoPath);
        Assert.Equal(binkDll, found.LibraryPath);
    }

    [Fact]
    public void LocatorReturnsNullsWhenMediaAndLibraryAreAbsent()
    {
        var found = BinkMediaLocator.LocateIntro(
            new[] { Path.Combine("C:", "Missing", "Data") },
            Path.Combine("C:", "Missing"),
            static _ => false);

        Assert.Null(found.VideoPath);
        Assert.Null(found.LibraryPath);
    }

    [Fact]
    public void PlaybackDriverDecodesFramesUntilEofAndDisposesSession()
    {
        var session = new FakeBinkSession(StandardInfo(frames: 2), totalFrames: 2, pcmBytesPerFrame: 8);
        var factory = new FakeBinkFactory(available: true, session: session);
        using var driver = new IntroPlaybackDriver();

        Assert.True(driver.TryStart(factory, "Data/Video/Intro.bk2", "bink2w64.dll"));
        Assert.True(driver.IsActive);

        var first = driver.Step(0d);
        Assert.True(first.FrameDecoded);
        Assert.False(first.Finished);
        Assert.Equal(8, first.PcmBytesWritten);
        Assert.Equal(1, driver.FramesDecoded);

        var between = driver.Step(0.01d);
        Assert.False(between.FrameDecoded);
        Assert.False(between.Finished);

        var second = driver.Step(0.03d);
        Assert.True(second.FrameDecoded);
        Assert.False(second.Finished);
        Assert.Equal(2, driver.FramesDecoded);

        var eof = driver.Step(0.04d);
        Assert.False(eof.FrameDecoded);
        Assert.True(eof.Finished);
        Assert.True(driver.IsFinished);
        Assert.False(driver.WasSkipped);
        Assert.True(session.Disposed);
    }

    [Theory]
    [InlineData(IntroSkipInput.Escape)]
    [InlineData(IntroSkipInput.Space)]
    [InlineData(IntroSkipInput.Enter)]
    [InlineData(IntroSkipInput.KeypadEnter)]
    [InlineData(IntroSkipInput.GamepadA)]
    [InlineData(IntroSkipInput.GamepadB)]
    [InlineData(IntroSkipInput.GamepadStart)]
    public void PlaybackDriverSkipsOnEverySupportedSkipInput(IntroSkipInput input)
    {
        var session = new FakeBinkSession(StandardInfo(frames: 10), totalFrames: 10);
        var factory = new FakeBinkFactory(available: true, session: session);
        using var driver = new IntroPlaybackDriver();

        Assert.True(driver.TryStart(factory, "Data/Video/Intro.bk2", "bink2w64.dll"));
        Assert.False(driver.HandleSkipInput(IntroSkipInput.None));
        Assert.True(driver.IsActive);

        Assert.True(driver.HandleSkipInput(input));
        Assert.True(driver.IsFinished);
        Assert.True(driver.WasSkipped);
        Assert.True(session.Disposed);
    }

    [Fact]
    public void PlaybackDriverFallsBackGracefullyWhenRuntimeUnavailableOrDecoderThrows()
    {
        using var unavailableDriver = new IntroPlaybackDriver();
        Assert.False(unavailableDriver.TryStart(new FakeBinkFactory(available: false), "Data/Video/Intro.bk2"));
        Assert.True(unavailableDriver.IsFinished);

        var throwingSession = new FakeBinkSession(StandardInfo(frames: 5), totalFrames: 5, throwOnDecode: true);
        var factory = new FakeBinkFactory(available: true, session: throwingSession);
        using var driver = new IntroPlaybackDriver();
        Assert.True(driver.TryStart(factory, "Data/Video/Intro.bk2"));

        var step = driver.Step(0.05d);
        Assert.True(step.Finished);
        Assert.False(step.FrameDecoded);
        Assert.NotNull(step.FailureReason);
        Assert.True(throwingSession.Disposed);
    }

    [Fact]
    public void NewGamePlaysIntroThenLaunchesResolvedTargetAndResetsOnEntry()
    {
        var events = new List<string>();
        Action? finishIntro = null;
        NewGameStartTarget? launched = null;
        var factory = new FakeBinkFactory(available: true, session: new FakeBinkSession(StandardInfo(), 2));

        var controller = new NewGameRuntimeController(
            () => new BinkMediaPaths("Data/Video/Intro.bk2", "bink2w64.dll"),
            factory,
            new FixedTargetResolver(SanctuaryTarget),
            () => events.Add("retire"),
            () => events.Add("reset"),
            target =>
            {
                events.Add("launch:" + target.WorldspaceName);
                launched = target;
                return true;
            },
            (req, onFinished) =>
            {
                events.Add("intro:" + req.VideoPath);
                finishIntro = onFinished;
            });

        Assert.True(controller.BeginNewGame());
        Assert.Equal(NewGamePhase.PlayingIntro, controller.Phase);
        Assert.True(controller.IntroPlayed);
        Assert.False(controller.IntroSkipped);
        Assert.False(controller.BeginNewGame());
        Assert.NotNull(finishIntro);

        finishIntro!();
        Assert.Equal(NewGamePhase.LaunchingWorld, controller.Phase);
        Assert.Equal(SanctuaryTarget, launched);

        controller.NotifyWorldEntered();
        Assert.Equal(NewGamePhase.Completed, controller.Phase);
        Assert.Equal(new[] { "retire", "intro:Data/Video/Intro.bk2", "launch:SanctuaryHillsWorld", "reset" }, events);
    }

    [Fact]
    public void SkippingIntroLaunchesTargetExactlyOnce()
    {
        int launches = 0;
        Action? finishIntro = null;
        var factory = new FakeBinkFactory(available: true, session: new FakeBinkSession(StandardInfo(), 10));

        var controller = new NewGameRuntimeController(
            () => new BinkMediaPaths("Data/Video/Intro.bk2", "bink2w64.dll"),
            factory,
            new FixedTargetResolver(SanctuaryTarget),
            static () => { },
            static () => { },
            _ =>
            {
                launches++;
                return true;
            },
            (_, onFinished) => finishIntro = onFinished);

        Assert.True(controller.BeginNewGame());
        controller.SkipIntro();
        controller.SkipIntro();
        finishIntro?.Invoke();

        Assert.True(controller.IntroSkipped);
        Assert.Equal(1, launches);
        Assert.Equal(NewGamePhase.LaunchingWorld, controller.Phase);
    }

    [Fact]
    public void MissingIntroOrUnavailableRuntimeFallsBackDirectlyToResolvedTarget()
    {
        int introCalls = 0;
        NewGameStartTarget? launched = null;

        var missingVideoController = new NewGameRuntimeController(
            () => new BinkMediaPaths(null, null),
            new FakeBinkFactory(available: true, session: new FakeBinkSession(StandardInfo(), 1)),
            new FixedTargetResolver(SanctuaryTarget),
            static () => { },
            static () => { },
            target =>
            {
                launched = target;
                return true;
            },
            (_, _) => introCalls++);

        Assert.True(missingVideoController.BeginNewGame());
        Assert.Equal(0, introCalls);
        Assert.False(missingVideoController.IntroPlayed);
        Assert.Equal(NewGamePhase.LaunchingWorld, missingVideoController.Phase);
        Assert.Equal(SanctuaryTarget, launched);

        launched = null;
        var unavailableRuntimeController = new NewGameRuntimeController(
            () => new BinkMediaPaths("Data/Video/Intro.bk2", null),
            new FakeBinkFactory(available: false),
            new FixedTargetResolver(SanctuaryTarget),
            static () => { },
            static () => { },
            target =>
            {
                launched = target;
                return true;
            },
            (_, _) => introCalls++);

        Assert.True(unavailableRuntimeController.BeginNewGame());
        Assert.Equal(0, introCalls);
        Assert.Equal(NewGamePhase.LaunchingWorld, unavailableRuntimeController.Phase);
        Assert.Equal(SanctuaryTarget, launched);
    }

    [Fact]
    public void FailedLaunchAllowsCleanRetry()
    {
        bool shouldSucceed = false;
        var controller = new NewGameRuntimeController(
            () => new BinkMediaPaths(null, null),
            new FakeBinkFactory(available: false),
            new FixedTargetResolver(SanctuaryTarget),
            static () => { },
            static () => { },
            _ => shouldSucceed);

        Assert.False(controller.BeginNewGame());
        Assert.Equal(NewGamePhase.Failed, controller.Phase);

        shouldSucceed = true;
        Assert.True(controller.BeginNewGame());
        Assert.Equal(NewGamePhase.LaunchingWorld, controller.Phase);
    }

    [Fact]
    public void SynchronousIntroFailurePropagatesLaunchFailure()
    {
        var factory = new FakeBinkFactory(available: true, session: new FakeBinkSession(StandardInfo(), 1));
        var controller = new NewGameRuntimeController(
            () => new BinkMediaPaths("Data/Video/Intro.bk2", "bink2w64.dll"),
            factory,
            new FixedTargetResolver(SanctuaryTarget),
            static () => { },
            static () => { },
            static _ => false,
            (_, onFinished) => onFinished());

        Assert.False(controller.BeginNewGame());
        Assert.Equal(NewGamePhase.Failed, controller.Phase);
    }

    [Fact]
    public void RadicleDecoderFactoryMapsEveryInfoField()
    {
        var mapped = RadicleBinkVideoDecoderFactory.ToVideoInfo(new Bink2DecoderInfo(
            Width: 1,
            Height: 2,
            FrameCount: 3,
            CurrentFrame: 4,
            FpsNum: 5,
            FpsDen: 6,
            HasAlpha: true,
            AudioTrackCount: 7,
            ActiveAudioTrack: 8,
            AudioSampleRate: 9,
            AudioChannels: 10,
            AudioBitsPerSample: 11,
            AudioMaxPacketSize: 12));

        Assert.Equal(new BinkVideoInfo(1, 2, 3, 4, 5, 6, true, 7, 8, 9, 10, 11, 12), mapped);
    }

    [Fact]
    public void RadicleDecoderFactoryDoesNotRequireExternalRuntimeAndReportsMissingVideo()
    {
        var missingRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var missingLibrary = Path.Combine(missingRoot, BinkMediaLocator.RuntimeLibraryName);
        var factory = new RadicleBinkVideoDecoderFactory();
        using var driver = new IntroPlaybackDriver();

        Assert.True(factory.IsRuntimeAvailable(missingLibrary));
        Assert.False(driver.TryStart(factory, Path.Combine(missingRoot, "Intro.bk2"), missingLibrary));
        Assert.True(driver.IsFinished);
        Assert.NotNull(driver.StartFailure);
        Assert.Throws<RadicleException>(() => factory.OpenFile(Path.Combine(missingRoot, "Intro.bk2"), missingLibrary));
    }

    [Fact]
    public void NativeFactoryDecodesFileAndMemoryWithoutBinkRuntime()
    {
        var bytes = Convert.FromBase64String(
            "S0IyZwQBAAACAAAAZAAAAAIAAAAgAAAAgAAAAB4AAAABAAAAAAAAAAEAAAAAgAAAgLsAcAAAAABFAAAAqAAAAAwBAABQAAAAAB4AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA8OHDhw8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHz48OEDAAAAwAAADAAAAFNTAABTUwAAUAAAAAAeAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPDhw4cPAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB8+PDhAwAAAMAAAAwAAAAAAAAAAAAAAA==");
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.bk2");
        File.WriteAllBytes(path, bytes);
        try
        {
            var factory = new RadicleBinkVideoDecoderFactory();
            using var file = factory.OpenFile(path, "missing-bink-runtime.dll", 0);
            using var memory = factory.OpenMemory(bytes, 0);
            var info = file.GetInfo();
            Assert.Equal(32u, info.Width);
            Assert.Equal(128u, info.Height);
            Assert.Equal(48000u, info.AudioSampleRate);
            Assert.Equal((ushort)2, info.AudioChannels);
            Assert.Equal((ushort)16, info.AudioBitsPerSample);
            var pcmBuffer = new byte[info.AudioMaxPacketSize];
            var fileFrame = new byte[info.RgbaFrameByteCount];
            var memoryFrame = new byte[info.RgbaFrameByteCount];
            Assert.True(file.DecodeNextFrame(fileFrame, pcmBuffer, out var pcm));
            Assert.True(pcm > 0);
            Assert.Equal(0, pcm % 4);
            Assert.True(memory.DecodeNextFrame(memoryFrame, Span<byte>.Empty, out _));
            Assert.Equal(fileFrame, memoryFrame);
            Assert.Equal(255, fileFrame[3]);
            Assert.True(file.DecodeNextFrame(fileFrame, Span<byte>.Empty, out _));
            Assert.False(file.DecodeNextFrame(fileFrame, Span<byte>.Empty, out _));
            file.SeekFrame(0);
            Assert.True(file.DecodeNextFrame(fileFrame, Span<byte>.Empty, out _));
            Assert.Equal(memoryFrame, fileFrame);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PlaybackDriverRecordsWhyTheDecoderCouldNotStart()
    {
        using var driver = new IntroPlaybackDriver();

        Assert.False(driver.TryStart(new FakeBinkFactory(available: true), "Data/Video/Intro.bk2"));
        Assert.True(driver.IsFinished);
        Assert.Equal("decoder open failed", driver.StartFailure);

        using var probeDriver = new IntroPlaybackDriver();
        var failingProbe = new FakeBinkFactory(available: true, probeFailure: "radicle probe failed");
        Assert.False(probeDriver.TryStart(failingProbe, "Data/Video/Intro.bk2"));
        Assert.Equal("radicle probe failed", probeDriver.StartFailure);
    }

    [Theory]
    [InlineData(0u, null)]
    [InlineData(2u, "decoder info failed")]
    public void PlaybackDriverDisposesASessionItCannotStart(uint width, string? expectedFailure)
    {
        var session = new FakeBinkSession(StandardInfo() with { Width = width }, totalFrames: 1, infoFailure: expectedFailure);
        using var driver = new IntroPlaybackDriver();

        Assert.False(driver.TryStart(new FakeBinkFactory(available: true, session), "Data/Video/Intro.bk2"));
        Assert.True(session.Disposed);
        Assert.Equal(expectedFailure, driver.StartFailure);
    }

    [Theory]
    [InlineData(null, "Bink 2 runtime not available")]
    [InlineData("radicle probe failed", "radicle probe failed")]
    public void ControllerReportsWhyTheIntroDecoderIsUnavailable(string? probeFailure, string expected)
    {
        var reasons = new List<string>();
        var controller = new NewGameRuntimeController(
            () => new BinkMediaPaths("Data/Video/Intro.bk2", null),
            new FakeBinkFactory(available: false, probeFailure: probeFailure),
            new FixedTargetResolver(SanctuaryTarget),
            static () => { },
            static () => { },
            static _ => true,
            static (_, _) => { },
            reasons.Add);

        Assert.True(controller.BeginNewGame());
        Assert.False(controller.IntroPlayed);
        Assert.Equal(new[] { expected }, reasons);
    }

    [Theory]
    [InlineData(null, "Video/Intro.bk2 was not found")]
    [InlineData("data roots unreadable", "could not locate Video/Intro.bk2: data roots unreadable")]
    public void ControllerWarnsOnceWhenTheIntroVideoCannotBeLocated(string? locatorFailure, string expected)
    {
        var reasons = new List<string>();
        var controller = new NewGameRuntimeController(
            () => locatorFailure is null ? new BinkMediaPaths(null, null) : throw new InvalidOperationException(locatorFailure),
            new FakeBinkFactory(available: false),
            new FixedTargetResolver(SanctuaryTarget),
            static () => { },
            static () => { },
            static _ => true,
            static (_, _) => { },
            reasons.Add);

        Assert.True(controller.BeginNewGame());
        Assert.False(controller.IntroPlayed);
        Assert.Equal(NewGamePhase.LaunchingWorld, controller.Phase);
        Assert.Equal(new[] { expected }, reasons);
    }

    [Fact]
    public void NewGameSpawnTakesPositionThenHeading()
    {
        var spawn = new NewGameSpawn(1f, 2f, 3f, 4f);
        Assert.Equal((1f, 2f, 3f, 4f), (spawn.X, spawn.Y, spawn.Z, spawn.Heading));
    }

    private sealed class FixedTargetResolver(NewGameStartTarget target) : INewGameTargetResolver
    {
        public NewGameStartTarget Resolve() => target;
    }

    private sealed class FakeBinkFactory(bool available, IBinkVideoSession? session = null, string? probeFailure = null) : IBinkVideoDecoderFactory
    {
        public bool IsRuntimeAvailable(string? libraryPath = null) =>
            probeFailure is null ? available : throw new InvalidOperationException(probeFailure);

        public IBinkVideoSession OpenFile(string path, string? libraryPath = null, int audioTrackIndex = 0) =>
            session ?? throw new InvalidOperationException("decoder open failed");
    }

    private sealed class FakeBinkSession(BinkVideoInfo info, int totalFrames, int pcmBytesPerFrame = 0, bool throwOnDecode = false, string? infoFailure = null) : IBinkVideoSession
    {
        private int _decoded;

        public bool Disposed { get; private set; }

        public BinkVideoInfo GetInfo() => infoFailure is null ? info : throw new InvalidOperationException(infoFailure);

        public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten)
        {
            if (throwOnDecode)
                throw new InvalidOperationException("simulated decode failure");

            if (_decoded >= totalFrames)
            {
                pcmBytesWritten = 0;
                return false;
            }

            rgbaBuffer.Fill((byte)(_decoded + 1));
            pcmBytesWritten = Math.Min(pcmBytesPerFrame, pcmBuffer.Length);
            if (pcmBytesWritten > 0)
                pcmBuffer[..pcmBytesWritten].Fill(0x2A);
            _decoded++;
            return true;
        }

        public void SeekFrame(uint frameIndex) => _decoded = (int)frameIndex;

        public void Dispose() => Disposed = true;
    }
}

public class FirstPlayableRouteTests
{
    [Fact]
    public void TitleDestinationRemainsLeasedUntilAdopted()
    {
        var lease = new OpenCommonwealth.Services.Ui.MainMenuFlow.PendingSceneLease();
        lease.HandToEngine(7);
        Assert.True(lease.ChangeInFlight);
        Assert.Equal(OpenCommonwealth.Services.Ui.MainMenuFlow.PendingSceneVerdict.None, lease.ReleaseOnExit(true, false));
        Assert.Equal(7UL, lease.PendingId);
        lease.Adopted();
        Assert.False(lease.ChangeInFlight);
        Assert.False(lease.IsArmed);
    }

    [Fact]
    public void TheNewGameDestinationIsAdoptedBeforeTheResetRuns()
    {
        var lease = new OpenCommonwealth.Services.Ui.MainMenuFlow.PendingSceneLease();
        lease.HandToEngine(11);
        var resetSawAdoptedLease = false;
        lease.AdoptThen(() => resetSawAdoptedLease = !lease.IsArmed && !lease.ChangeInFlight);
        Assert.True(resetSawAdoptedLease);
        Assert.False(lease.IsArmed);
        Assert.False(lease.ChangeInFlight);
    }
}

public class PauseFlowModelTests
{
    static PauseFlowModel Opened(bool hasSaves)
    {
        var model = new PauseFlowModel(includeGallery: true);
        Assert.True(model.Open(hasSaves));
        return model;
    }

    static PauseFlowModel At(bool hasSaves, PauseAction action)
    {
        var model = Opened(hasSaves);
        Assert.True(model.Select(action));
        return model;
    }

    [Fact]
    public void Starts_closed()
    {
        var model = new PauseFlowModel();

        Assert.Equal(PauseFlowState.Closed, model.State);
        Assert.False(model.IsOpen);
        Assert.False(model.QuitRequested);
    }

    [Fact]
    public void Entries_are_load_settings_character_appearance_gallery_quit_in_that_order()
    {
        var model = Opened(true);

        Assert.Equal(
            new[]
            {
                PauseAction.LoadGame, PauseAction.Settings, PauseAction.Character, PauseAction.Appearance,
                PauseAction.Gallery, PauseAction.Quit,
            },
            model.Entries.Select(e => e.Action).ToArray());
        Assert.Equal(
            new[] { "$LOAD", "$SETTINGS", "Character", "Appearance", "UI Gallery", "$QUIT" },
            model.Entries.Select(e => e.Label).ToArray());
    }

    [Fact]
    public void The_gallery_entry_is_left_out_unless_the_model_is_asked_to_include_it()
    {
        var model = new PauseFlowModel();
        Assert.True(model.Open(true));

        Assert.DoesNotContain(model.Entries, e => e.Action == PauseAction.Gallery);
        Assert.False(model.Select(PauseAction.Gallery));
        Assert.Equal(PauseAction.Quit, model.Entries[^1].Action);
    }

    [Fact]
    public void Load_game_is_disabled_with_a_reason_when_there_are_no_saves()
    {
        var model = Opened(false);
        var load = model.Entries.Single(e => e.Action == PauseAction.LoadGame);

        Assert.False(load.Enabled);
        Assert.Equal(PauseFlowModel.NoSaves, load.DisabledReason);
        Assert.All(model.Entries.Where(e => e.Action != PauseAction.LoadGame), e => Assert.True(e.Enabled));
    }

    [Fact]
    public void Existing_slots_cannot_enable_load_without_a_host_reader()
    {
        var model = new PauseFlowModel { LoadAvailable = false };
        Assert.True(model.Open(true));
        Assert.False(model.Select(PauseAction.LoadGame));
        Assert.Equal("Loading unavailable here", model.Entries.Single(e => e.Action == PauseAction.LoadGame).DisabledReason);
        model.Refresh(true);
        Assert.False(model.Select(PauseAction.LoadGame));
    }

    [Fact]
    public void Load_game_is_enabled_when_a_save_exists()
    {
        var load = Opened(true).Entries.Single(e => e.Action == PauseAction.LoadGame);

        Assert.True(load.Enabled);
        Assert.Equal("", load.DisabledReason);
    }

    [Fact]
    public void Open_enters_pause_with_the_first_row_selected_and_refuses_a_second_open()
    {
        var model = Opened(true);

        Assert.Equal(PauseFlowState.Pause, model.State);
        Assert.True(model.IsOpen);
        Assert.Equal(PauseAction.LoadGame, model.Selected.Action);
        Assert.False(model.Open(true));
    }

    [Fact]
    public void Moving_skips_the_disabled_entry_and_wraps()
    {
        var model = Opened(false);

        Assert.Equal(PauseAction.Settings, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(PauseAction.Character, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(PauseAction.Appearance, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(PauseAction.Gallery, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(PauseAction.Quit, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(PauseAction.Settings, model.Selected.Action);
        model.Move(CursorMove.Up);
        Assert.Equal(PauseAction.Quit, model.Selected.Action);
    }

    [Fact]
    public void Home_and_end_jump_to_the_first_and_last_enabled_entry()
    {
        var model = Opened(true);

        model.Move(CursorMove.End);
        Assert.Equal(PauseAction.Quit, model.Selected.Action);
        model.Move(CursorMove.Home);
        Assert.Equal(PauseAction.LoadGame, model.Selected.Action);
    }

    [Fact]
    public void Select_refuses_a_disabled_entry_and_keeps_the_cursor()
    {
        var model = Opened(false);

        Assert.False(model.Select(PauseAction.LoadGame));
        Assert.Equal(PauseAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void There_is_no_resume_row_and_back_closes_the_flow()
    {
        var model = Opened(true);

        Assert.DoesNotContain(model.Entries, e => e.Label.Contains("Resume"));
        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Closed, model.State);
    }

    [Fact]
    public void Activating_settings_load_gallery_and_quit_move_to_their_states()
    {
        var settings = At(true, PauseAction.Settings);
        var load = At(true, PauseAction.LoadGame);
        var gallery = At(true, PauseAction.Gallery);
        var quit = At(true, PauseAction.Quit);

        Assert.Equal(PauseAction.Settings, settings.Activate()?.Action);
        Assert.Equal(PauseAction.LoadGame, load.Activate()?.Action);
        Assert.Equal(PauseAction.Gallery, gallery.Activate()?.Action);
        Assert.Equal(PauseAction.Quit, quit.Activate()?.Action);
        Assert.Equal(PauseFlowState.Settings, settings.State);
        Assert.Equal(PauseFlowState.Load, load.State);
        Assert.Equal(PauseFlowState.Gallery, gallery.State);
        Assert.Equal(PauseFlowState.ConfirmQuit, quit.State);
    }

    [Fact]
    public void Activating_does_nothing_when_closed_or_already_in_a_sub_state()
    {
        var closed = new PauseFlowModel();
        var nested = At(true, PauseAction.Settings);
        nested.Activate();

        Assert.Null(closed.Activate());
        Assert.Null(nested.Activate());
        Assert.Equal(PauseFlowState.Settings, nested.State);
    }

    [Fact]
    public void Back_steps_out_one_level_at_a_time()
    {
        foreach (var action in new[] { PauseAction.Settings, PauseAction.LoadGame, PauseAction.Gallery, PauseAction.Quit })
        {
            var model = At(true, action);
            model.Activate();

            Assert.True(model.Back());
            Assert.Equal(PauseFlowState.Pause, model.State);
            Assert.True(model.Back());
            Assert.Equal(PauseFlowState.Closed, model.State);
            Assert.False(model.Back());
        }
    }

    [Fact]
    public void Confirming_quit_requests_it_and_closes()
    {
        var model = At(true, PauseAction.Quit);
        model.Activate();

        Assert.True(model.ConfirmQuit(true));
        Assert.True(model.QuitRequested);
        Assert.Equal(PauseFlowState.Closed, model.State);
    }

    [Fact]
    public void Declining_quit_returns_to_the_pause_menu_without_a_request()
    {
        var model = At(true, PauseAction.Quit);
        model.Activate();

        Assert.True(model.ConfirmQuit(false));
        Assert.False(model.QuitRequested);
        Assert.Equal(PauseFlowState.Pause, model.State);
    }

    [Fact]
    public void Quit_confirmation_is_refused_outside_the_confirm_state()
    {
        var model = Opened(true);

        Assert.False(model.ConfirmQuit(true));
        Assert.False(model.QuitRequested);
        Assert.Equal(PauseFlowState.Pause, model.State);
    }

    [Fact]
    public void Choosing_a_save_closes_the_flow_only_from_the_load_state()
    {
        var model = At(true, PauseAction.LoadGame);

        Assert.False(model.LoadChosen());
        model.Activate();
        Assert.True(model.LoadChosen());
        Assert.Equal(PauseFlowState.Closed, model.State);
    }

    [Fact]
    public void Close_forces_the_flow_shut_from_any_state()
    {
        var model = At(true, PauseAction.Settings);
        model.Activate();

        Assert.True(model.Close());
        Assert.Equal(PauseFlowState.Closed, model.State);
        Assert.False(model.Close());
    }

    [Fact]
    public void Reopening_clears_an_earlier_quit_request()
    {
        var model = At(true, PauseAction.Quit);
        model.Activate();
        model.ConfirmQuit(true);

        Assert.True(model.Open(true));
        Assert.False(model.QuitRequested);
    }

    [Fact]
    public void Refresh_keeps_the_selection_while_it_stays_enabled()
    {
        var model = At(true, PauseAction.Settings);

        model.Refresh(false);

        Assert.Equal(PauseAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void Refresh_moves_the_cursor_to_the_first_enabled_entry_when_the_selected_entry_becomes_disabled()
    {
        var model = At(true, PauseAction.LoadGame);

        model.Refresh(false);

        Assert.Equal(PauseAction.Settings, model.Selected.Action);
        Assert.False(model.Entries.Single(e => e.Action == PauseAction.LoadGame).Enabled);
    }

    [Fact]
    public void Modal_session_enters_once_and_exits_once()
    {
        var session = new ModalSession();

        Assert.Equal(ModalChange.None, session.Update(false, true));
        Assert.Equal(ModalChange.Entered, session.Update(true, true));
        Assert.True(session.Active);
        Assert.Equal(ModalChange.None, session.Update(true, false));
        Assert.Equal(ModalChange.ExitedRestoreCapture, session.Update(false, false));
        Assert.False(session.Active);
        Assert.Equal(ModalChange.None, session.Update(false, false));
    }

    [Fact]
    public void Modal_session_restores_capture_only_if_the_mouse_was_captured_on_entry()
    {
        var session = new ModalSession();

        session.Update(true, false);

        Assert.Equal(ModalChange.Exited, session.Update(false, false));
    }

    [Fact]
    public void Modal_session_forgets_the_previous_capture_between_sessions()
    {
        var session = new ModalSession();
        session.Update(true, true);
        session.Update(false, false);

        session.Update(true, false);

        Assert.Equal(ModalChange.Exited, session.Update(false, true));
    }
}

public class PauseFlowCharacterGateTests
{
    static PauseFlowModel Opened(bool includeCharacter, bool hasSaves = true)
    {
        var model = new PauseFlowModel(includeGallery: true, includeServices: true, includeCharacter: includeCharacter);
        Assert.True(model.Open(hasSaves));
        return model;
    }

    [Fact]
    public void Without_character_the_entries_are_only_the_real_ones()
    {
        var model = Opened(false);

        Assert.Equal(
            new[] { PauseAction.LoadGame, PauseAction.Settings, PauseAction.Services, PauseAction.Gallery, PauseAction.Quit },
            model.Entries.Select(e => e.Action));
    }

    [Fact]
    public void Without_character_the_character_entries_cannot_be_selected()
    {
        var model = Opened(false);

        Assert.False(model.Select(PauseAction.Character));
        Assert.False(model.Select(PauseAction.Appearance));
        Assert.Equal(PauseAction.LoadGame, model.Selected.Action);
    }

    [Fact]
    public void Without_character_selection_survives_refresh()
    {
        var model = Opened(false, hasSaves: false);
        Assert.True(model.Select(PauseAction.Settings));

        model.Refresh(true);

        Assert.Equal(PauseAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void Character_entries_default_to_present_and_sit_after_settings()
    {
        var model = new PauseFlowModel();

        Assert.Equal(
            new[] { PauseAction.LoadGame, PauseAction.Settings, PauseAction.Character, PauseAction.Appearance, PauseAction.Quit },
            model.Entries.Select(e => e.Action));
    }
}

public class PauseFlowCharacterTests
{
    static PauseFlowModel At(PauseAction action)
    {
        var model = new PauseFlowModel();
        Assert.True(model.Open(false));
        Assert.True(model.Select(action));
        return model;
    }

    [Theory]
    [InlineData(PauseAction.Character, PauseFlowState.Character)]
    [InlineData(PauseAction.Appearance, PauseFlowState.Appearance)]
    public void Activating_a_character_entry_moves_to_its_state_and_returns_the_entry(PauseAction action, PauseFlowState state)
    {
        var model = At(action);

        Assert.Equal(action, model.Activate()?.Action);
        Assert.Equal(state, model.State);
    }

    [Theory]
    [InlineData(PauseAction.Character)]
    [InlineData(PauseAction.Appearance)]
    public void Back_from_a_character_state_returns_to_the_pause_menu_then_closes(PauseAction action)
    {
        var model = At(action);
        model.Activate();

        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Pause, model.State);
        Assert.Equal(action, model.Selected.Action);
        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Closed, model.State);
    }

    [Theory]
    [InlineData(PauseAction.Character)]
    [InlineData(PauseAction.Appearance)]
    public void Character_entries_stay_enabled_without_saves(PauseAction action)
    {
        var model = At(action);

        Assert.True(model.Selected.Enabled);
        Assert.Equal("", model.Selected.DisabledReason);
    }

    [Fact]
    public void Character_entries_do_not_open_a_second_flow_while_one_is_active()
    {
        var model = At(PauseAction.Character);
        model.Activate();

        Assert.Null(model.Activate());
        Assert.False(model.Open(false));
        Assert.Equal(PauseFlowState.Character, model.State);
    }
}

public class PauseFlowSaveTests
{
    [Fact]
    public void No_save_entry_until_a_writer_is_connected()
    {
        var model = new PauseFlowModel();
        model.Open(true);
        Assert.DoesNotContain(model.Entries, e => e.Action == PauseAction.SaveGame);
    }

    [Fact]
    public void Save_entry_sits_first_and_opens_the_save_state()
    {
        var model = new PauseFlowModel { SaveAvailable = true };
        model.Open(false);
        Assert.Equal(PauseAction.SaveGame, model.Entries[0].Action);
        Assert.Equal(PauseAction.SaveGame, model.Selected.Action);
        Assert.True(model.Select(PauseAction.SaveGame));
        Assert.Equal(PauseAction.SaveGame, model.Activate()!.Action);
        Assert.Equal(PauseFlowState.Save, model.State);
        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Pause, model.State);
    }

    [Fact]
    public void Refresh_keeps_the_selected_save_entry()
    {
        var model = new PauseFlowModel { SaveAvailable = true };
        model.Open(false);
        model.Select(PauseAction.SaveGame);
        model.Refresh(true);
        Assert.Equal(PauseAction.SaveGame, model.Selected.Action);
    }

    [Fact]
    public void Accepting_new_save_reaches_the_connected_writer()
    {
        var written = new List<string>();
        Func<string, bool>? write = id => { written.Add(id); return true; };
        var ctrl = SaveListController.Named(new InMemorySaveStore(), () => write);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "save_1" }, written);
        Assert.True(ctrl.IsFinished);
    }

    [Fact]
    public void A_writer_reset_while_the_list_is_open_blocks_the_save_without_throwing()
    {
        var written = new List<string>();
        Func<string, bool>? write = id => { written.Add(id); return true; };
        var ctrl = SaveListController.Named(new InMemorySaveStore(), () => write);
        write = null;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Empty(written);
        Assert.False(ctrl.IsFinished);
        Assert.Contains(ctrl.DetailLines, l => l.Text == SaveWriterGate.UnavailableText);
    }
}

public class PauseFlowServicesTests
{
    [Fact]
    public void The_services_entry_is_absent_unless_asked_for()
    {
        var model = new PauseFlowModel(includeGallery: true);
        model.Open(true);

        Assert.DoesNotContain(model.Entries, e => e.Action == PauseAction.Services);
        Assert.False(model.Select(PauseAction.Services));
    }

    [Fact]
    public void The_services_entry_sits_before_gallery_and_quit()
    {
        var model = new PauseFlowModel(includeGallery: true, includeServices: true);
        model.Open(true);

        var actions = model.Entries.Select(e => e.Action).ToArray();

        Assert.Equal(new[]
        {
            PauseAction.LoadGame, PauseAction.Settings, PauseAction.Character,
            PauseAction.Appearance, PauseAction.Services, PauseAction.Gallery, PauseAction.Quit,
        }, actions);
        Assert.Equal("Mods and Setup", model.Entries.Single(e => e.Action == PauseAction.Services).Label);
        Assert.True(model.Entries.Single(e => e.Action == PauseAction.Services).Enabled);
    }

    [Fact]
    public void It_is_enabled_even_with_no_saved_games()
    {
        var model = new PauseFlowModel(includeServices: true);
        model.Open(false);

        Assert.True(model.Select(PauseAction.Services));
    }

    [Fact]
    public void Activating_it_enters_the_services_state_and_back_returns_to_the_pause_menu()
    {
        var model = new PauseFlowModel(includeServices: true);
        model.Open(true);
        model.Select(PauseAction.Services);

        var entry = model.Activate();

        Assert.Equal(PauseAction.Services, entry?.Action);
        Assert.Equal(PauseFlowState.Services, model.State);

        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Pause, model.State);
        Assert.Equal(PauseAction.Services, model.Selected.Action);
    }

    [Fact]
    public void The_hub_lists_the_four_services_and_flags_unfinished_setup()
    {
        var pending = ServiceCatalog.Entries(setupNeeded: true);
        var finished = ServiceCatalog.Entries(setupNeeded: false);

        Assert.Equal(
            new[] { ServiceKind.ModManager, ServiceKind.ContentLibrary, ServiceKind.Profiles, ServiceKind.Setup },
            pending.Select(e => e.Kind).ToArray());
        Assert.Contains("Not finished yet", pending[3].Description);
        Assert.DoesNotContain("Not finished yet", finished[3].Description);
    }

    [Fact]
    public void The_sample_backends_start_with_setup_unfinished_and_a_default_profile()
    {
        var backends = InMemoryServiceBackends.Create();

        Assert.False(backends.Setup.IsComplete);
        Assert.Equal("default", backends.Profiles.ActiveId);
        Assert.Equal(
            new[] { "Base.esm", "Addon.esm", "Weapons.esp", "Armor.esp", "Small.esl", "Gone.esp" },
            backends.Mods.Load().Select(m => m.FileName).ToArray());
        Assert.Equal(
            new[] { ("Base.esm", true), ("Addon.esm", true), ("Weapons.esp", true), ("Armor.esp", false) },
            backends.Content.Load().Select(c => (c.FileName, c.Enabled)).ToArray());
    }

    [Fact]
    public void The_hub_rebuilds_its_entries_when_setup_completes()
    {
        var needed = true;
        var hub = new ServiceHubModel(() => needed);
        Assert.Contains("Not finished yet", hub.Entries[3].Description);

        needed = false;
        hub.Refresh();

        Assert.DoesNotContain("Not finished yet", hub.Entries[3].Description);
        Assert.Equal(4, hub.Entries.Count);
    }

    [Fact]
    public void The_hub_keeps_its_selection_across_a_refresh()
    {
        var hub = new ServiceHubModel(() => false);
        hub.View.Select(3);

        hub.Refresh();

        Assert.Equal(ServiceKind.Setup, hub.Selected?.Kind);
    }

    [Fact]
    public void The_hub_has_no_search_hint_and_accept_requests_the_selected_service()
    {
        var hub = new ServiceHubModel(() => false);
        var opened = new List<ServiceKind>();
        hub.OpenRequested += opened.Add;
        hub.View.Select(2);

        Assert.DoesNotContain(hub.View.Hints, h => h.Action == MenuInputAction.Search);
        Assert.True(hub.View.Handle(MenuInputAction.Accept));

        Assert.Equal(new[] { ServiceKind.Profiles }, opened.ToArray());
        Assert.StartsWith("Profiles", hub.DetailText);
    }

    [Fact]
    public void Left_and_right_scroll_the_detail_pane_and_nothing_else_does()
    {
        var actions = Enum.GetValues<MenuInputAction>();

        Assert.Equal(-ServiceDetailScroll.Step, ServiceDetailScroll.Delta(MenuInputAction.Left));
        Assert.Equal(ServiceDetailScroll.Step, ServiceDetailScroll.Delta(MenuInputAction.Right));
        Assert.Equal(2, actions.Count(a => ServiceDetailScroll.Delta(a) != 0));
        Assert.Equal(2, ServiceDetailScroll.Hints.Count);
    }
}

public class ProfilePickerGap9Tests
{
    static (ProfilePickerModel Model, InMemoryProfileStore Store) WithWork(bool inGame = false)
    {
        var store = new InMemoryProfileStore();
        var model = new ProfilePickerModel(store, inGame);
        Assert.True(model.Create("Work"));
        return (model, store);
    }

    static string[] Names(ProfilePickerModel model) => model.View.Inner.Rows.Select(p => p.Name).ToArray();

    static string Detail(ProfilePickerModel model) => model.DetailText.Replace("\r\n", "\n");

    [Fact]
    public void Toggling_to_the_deleted_list_swaps_the_rows_clears_the_status_and_toggles_back()
    {
        var (model, store) = WithWork();
        Assert.True(model.RequestDelete());
        Assert.True(model.ConfirmPending());
        Assert.Equal("Moved \"Work\" to Deleted.", model.Status);

        model.ToggleDeleted();

        Assert.True(model.ShowingDeleted);
        Assert.Equal("", model.Status);
        Assert.Equal(new[] { "Work" }, Names(model));
        Assert.Equal("Work (deleted)", model.View.RowText(0));
        Assert.Equal("1 deleted profile(s)", model.Summary);
        Assert.Equal("Work\nState: deleted (can be restored)", Detail(model));

        model.ToggleDeleted();

        Assert.False(model.ShowingDeleted);
        Assert.Equal(new[] { "Default" }, Names(model));
        Assert.Equal("1 profile(s), active: Default", model.Summary);
        Assert.Equal("default", store.ActiveId);
    }

    [Fact]
    public void Toggling_to_an_empty_deleted_list_shows_the_empty_text()
    {
        var model = new ProfilePickerModel(new InMemoryProfileStore());

        model.ToggleDeleted();

        Assert.Empty(Names(model));
        Assert.Null(model.Selected);
        Assert.Equal("0 deleted profile(s)", model.Summary);
        Assert.Equal("No deleted profiles.", Detail(model));
    }

    [Fact]
    public void Toggling_is_ignored_while_a_confirmation_is_pending()
    {
        var (model, _) = WithWork();
        Assert.True(model.RequestDelete());
        var status = model.Status;

        model.ToggleDeleted();

        Assert.False(model.ShowingDeleted);
        Assert.Equal(ProfilePending.Delete, model.Pending);
        Assert.Equal(status, model.Status);
        Assert.Equal(new[] { "Default", "Work" }, Names(model));
    }

    [Fact]
    public void Requesting_a_delete_records_the_selected_profile_as_pending_and_cancelling_clears_it()
    {
        var (model, _) = WithWork();
        Assert.Null(model.PendingProfile);
        Assert.Equal(ProfilePending.None, model.Pending);

        Assert.True(model.RequestDelete());

        Assert.Equal(ProfilePending.Delete, model.Pending);
        Assert.Equal(new ProfileInfo("p1", "Work"), model.PendingProfile);
        Assert.Equal(
            "Delete \"Work\"? It moves to Deleted and can be restored. Press Accept to confirm or Back to cancel.",
            model.Status);

        model.CancelPending();

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Null(model.PendingProfile);
        Assert.Equal("Cancelled.", model.Status);
    }

    [Fact]
    public void Confirming_a_delete_moves_the_pending_profile_even_when_the_selection_has_moved()
    {
        var (model, store) = WithWork();
        Assert.True(model.RequestDelete());
        Assert.True(model.View.Inner.Select(0));
        Assert.Equal("Default", model.Selected?.Name);

        Assert.True(model.ConfirmPending());

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Null(model.PendingProfile);
        Assert.Equal(new[] { "Default" }, Names(model));
        Assert.Equal(new[] { "Work" }, store.Deleted().Select(p => p.Name).ToArray());
        Assert.Equal("Moved \"Work\" to Deleted.", model.Status);
    }

    [Fact]
    public void Confirming_a_delete_that_the_store_rejects_reports_the_failure_and_clears_the_pending_state()
    {
        var (model, store) = WithWork();
        Assert.True(model.RequestDelete());
        store.FailWrites = true;

        Assert.False(model.ConfirmPending());

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Null(model.PendingProfile);
        Assert.Equal("Delete failed: The profile data could not be written.", model.Status);
        Assert.Equal(new[] { "Default", "Work" }, Names(model));
        Assert.Empty(store.Deleted());
    }

    [Fact]
    public void Confirming_an_in_game_switch_activates_the_pending_profile_and_announces_it()
    {
        var (model, store) = WithWork(inGame: true);
        var chosen = new List<ProfileInfo>();
        model.ProfileChosen += chosen.Add;
        Assert.True(model.Choose());
        Assert.Equal(ProfilePending.Switch, model.Pending);
        Assert.Equal(new ProfileInfo("p1", "Work"), model.PendingProfile);
        Assert.Equal("default", store.ActiveId);
        Assert.Empty(chosen);

        Assert.True(model.ConfirmPending());

        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Null(model.PendingProfile);
        Assert.Equal("p1", store.ActiveId);
        Assert.Equal(new[] { "p1" }, store.ChosenIds.ToArray());
        Assert.Equal(new[] { new ProfileInfo("p1", "Work") }, chosen.ToArray());
        Assert.Equal("Switched to \"Work\".", model.Status);
    }

    [Fact]
    public void Confirming_a_switch_the_store_refuses_reports_the_failure_and_keeps_the_active_profile()
    {
        var (model, store) = WithWork(inGame: true);
        var chosen = new List<ProfileInfo>();
        model.ProfileChosen += chosen.Add;
        Assert.True(model.Choose());
        store.FailWrites = true;

        Assert.False(model.ConfirmPending());

        Assert.Equal("default", store.ActiveId);
        Assert.Empty(chosen);
        Assert.Equal("Could not switch profile: The profile data could not be written.", model.Status);
        Assert.Equal(ProfilePending.None, model.Pending);
    }

    [Fact]
    public void Confirming_with_nothing_pending_does_nothing()
    {
        var (model, store) = WithWork();
        var status = model.Status;

        Assert.False(model.ConfirmPending());

        Assert.Equal(status, model.Status);
        Assert.Equal(ProfilePending.None, model.Pending);
        Assert.Null(model.PendingProfile);
        Assert.Equal(new[] { "Default", "Work" }, Names(model));
        Assert.Empty(store.Deleted());
        Assert.Empty(store.ChosenIds);
    }
}
}

namespace OpenCw.Ui.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using OpenCommonwealth.Tests;
using Xunit;

public sealed class InterfaceArchiveFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> Reason = new(() => Probe(false));
    private static readonly Lazy<string?> ContainerReason = new(() => Probe(true));

    public InterfaceArchiveFactAttribute(bool container = false) => Skip = container ? ContainerReason.Value : Reason.Value;

    private static string? Probe(bool container)
    {
        try
        {
            if (Fo4Data.Folder is not { } data)
                return $"needs {Fo4Data.Variable} set to the Fallout 4 Data folder";
            using var assets = Fo4Data.Assets();
            foreach (var movie in container ? new[] { ContainerArt.Movie } : new[] { MainMenuArt.Movie, LoadingArt.Movie, FadeArt.Movie, SwfFontOutlines.FontMovies[0] })
                if (assets?.Read(movie) is null) return $"{movie} not found in {data}";
            return null;
        }
        catch (Exception e)
        {
            return $"could not read the Fallout 4 archives: {e.GetType().Name}";
        }
    }
}

public sealed class MainMenuArtTests
{
    private static List<MainMenuRow> Rows(int selected, params (string Label, bool Enabled)[] rows) =>
        rows.Select((r, i) => new MainMenuRow(r.Label, r.Enabled, i == selected)).ToList();

    private static SwfSprite[] Under(SwfBindings b) => b.Sprites.Where(s => s.Parent == MainMenuArt.List).ToArray();

    [Fact]
    public void Rows_sit_on_the_vanilla_pitch_and_labels_are_upper_case()
    {
        var b = MainMenuArt.Build(Rows(0, ("New Game", true), ("Quit", true)), false);
        var labels = Under(b).Where(s => s.Label is not null).ToArray();

        Assert.Equal(["NEW GAME", "QUIT"], labels.Select(s => s.Label!.Text));
        Assert.Equal(0, labels[0].Y);
        Assert.Equal(29.2, labels[1].Y, 6);
        Assert.Equal(new[] { 12.0, 2.6, 121.0 }, new[] { labels[0].Label!.X, labels[0].Label!.Y, labels[0].Label!.Width });
        Assert.Equal(19, labels[0].Label!.FontSize);
        Assert.True(labels[0].Label!.Shrink);
        Assert.Equal(SwfAlign.Left, labels[0].Label!.Align);
    }

    [Fact]
    public void The_selected_row_is_a_solid_white_bar_emitted_before_its_black_label()
    {
        var b = MainMenuArt.Build(Rows(1, ("A", true), ("B", true)), false);
        var sprites = Under(b);

        var barIndex = Array.FindIndex(sprites, s => s.Bar is not null);
        var labelIndex = Array.FindIndex(sprites, s => s.Label?.Text == "B");
        Assert.True(barIndex >= 0 && barIndex < labelIndex);
        Assert.Equal(0, sprites[barIndex].Bar!.Track);
        Assert.Equal(1, sprites[barIndex].Alpha);
        Assert.Equal(29.2, sprites[barIndex].Y, 6);
        Assert.Equal((134.12, 28.0), (sprites[barIndex].Bar!.Width, sprites[barIndex].Bar!.Height));
        Assert.Equal(MainMenuArt.Selected, sprites[labelIndex].Label!.Rgb);
        Assert.Equal(MainMenuArt.Enabled, sprites.First(s => s.Label?.Text == "A").Label!.Rgb);
        Assert.Single(sprites, s => s.Bar is not null);
    }

    [Fact]
    public void Disabled_rows_use_the_vanilla_greys_and_a_faint_bar_when_selected()
    {
        var rest = MainMenuArt.Build(Rows(0, ("A", true), ("B", false)), false);
        Assert.Equal(4473924u, Under(rest).Single(s => s.Label?.Text == "B").Label!.Rgb);

        var selected = MainMenuArt.Build(Rows(1, ("A", true), ("B", false)), false);
        var bar = Under(selected).Single(s => s.Bar is not null);
        Assert.Equal(0.35, bar.Alpha);
        Assert.Equal(2236962u, Under(selected).Single(s => s.Label?.Text == "B").Label!.Rgb);
    }

    [Fact]
    public void Only_the_title_menu_shows_the_logo_and_every_other_panel_is_hidden()
    {
        var title = MainMenuArt.Build(Rows(0, ("A", true)), false);
        var pause = MainMenuArt.Build(Rows(0, ("A", true)), true);

        Assert.Contains(MainMenuArt.Root + MainMenuArt.Logo, title.Show);
        Assert.DoesNotContain(MainMenuArt.Root + MainMenuArt.Logo, title.Hide);
        Assert.Contains(MainMenuArt.Root + MainMenuArt.Logo, pause.Hide);
        foreach (var panel in MainMenuArt.Panels)
            Assert.Contains(MainMenuArt.Root + panel, title.Hide);
        Assert.DoesNotContain(MainMenuArt.Root + "MainPanel_mc", title.Hide);
    }

    [Fact]
    public void More_than_nine_rows_scroll_with_the_selection_and_row_rects_follow_the_window()
    {
        var rows = Enumerable.Range(0, 12).Select(i => new MainMenuRow("Row" + i, true, i == 11)).ToList();
        var scroll = new SwfScroll();
        var b = MainMenuArt.Build(rows, true, "", scroll);

        var labels = Under(b).Where(s => s.Label is not null).Select(s => s.Label!.Text).ToArray();
        Assert.Equal(9, labels.Length);
        Assert.Equal("ROW3", labels[0]);
        Assert.Equal("ROW11", labels[^1]);
        Assert.Equal(3, MainMenuArt.Window(scroll, rows).First);
        Assert.Equal((303.0, 302.0 + 29.2, 134.12, 28.0), MainMenuArt.RowRect(1));
    }

    [Fact]
    public void A_notice_is_a_wrapped_label_under_the_list_and_part_of_the_signature()
    {
        var rows = Rows(0, ("A", true));
        var quiet = MainMenuArt.Build(rows, false);
        var noisy = MainMenuArt.Build(rows, false, "Quicksave failed");

        Assert.Contains(Under(noisy), s => s.Label is { Wrap: true, Text: "Quicksave failed" });
        Assert.NotEqual(quiet.Signature(), noisy.Signature());
    }

    [Fact]
    public void Sprite_text_colour_alignment_and_bar_track_change_the_signature()
    {
        SwfBindings One(SwfSpriteText t, SwfSpriteBar? bar = null)
        {
            var b = new SwfBindings();
            b.Sprites.Add(new SwfSprite("", "p", 0, 0, 1, t, bar));
            return b;
        }
        var baseline = One(new SwfSpriteText("x", 0, 0, 10, 10, 10, false)).Signature();

        Assert.NotEqual(baseline, One(new SwfSpriteText("x", 0, 0, 10, 10, 10, false, 0)).Signature());
        Assert.NotEqual(baseline, One(new SwfSpriteText("x", 0, 0, 10, 10, 10, false, Align: 0)).Signature());
        Assert.NotEqual(baseline, One(new SwfSpriteText("x", 0, 0, 10, 10, 10, false, Shrink: true)).Signature());
        Assert.NotEqual(baseline, One(new SwfSpriteText("x", 0, 0, 10, 10, 10, false, Wrap: true)).Signature());
        Assert.NotEqual(One(new SwfSpriteText("x", 0, 0, 10, 10, 10, false), new SwfSpriteBar(0, 0, 5, 5, 1)).Signature(),
            One(new SwfSpriteText("x", 0, 0, 10, 10, 10, false), new SwfSpriteBar(0, 0, 5, 5, 1, 0)).Signature());
    }

    [Fact]
    public void Loading_text_grows_upward_one_line_height_per_extra_line_and_the_border_follows()
    {
        Assert.Equal(81.35, LoadingArt.TextTop(1), 6);
        Assert.Equal(81.35 - 22.8 * 2, LoadingArt.TextTop(3), 6);
        Assert.Equal(81.35, LoadingArt.TextTop(0), 6);

        var b = LoadingArt.Build("tip", 7, 3, words: SwfTranslations.Parse(System.Text.Encoding.UTF8.GetBytes("$VDSGPrepend" + (char)9 + "VDSG No. ")));
        Assert.Equal("tip", b.Text[LoadingArt.TipField]);
        Assert.Equal(22.8, b.LinePitch[LoadingArt.TipField], 6);
        Assert.Equal("VDSG No. 7", b.Text[LoadingArt.NumberField]);
        Assert.Equal(LoadingArt.TextTop(3) - 81.35, b.Place[LoadingArt.TipField].Ty, 6);
        Assert.Equal(LoadingArt.TextTop(3) - 29 - 52.6, b.Place[LoadingArt.NumberField].Ty, 6);
        Assert.DoesNotContain(LoadingArt.TipField, b.Hide);
        Assert.DoesNotContain(LoadingArt.NumberField, b.Hide);
        Assert.DoesNotContain(b.Sprites, s => s.Label is not null);
        Assert.Equal(4, b.Sprites.Count(s => s.Bar is { Track: 0 }));
        var (x, y, w, h) = LoadingArt.Border(3);
        Assert.Equal(13 - 8, x);
        Assert.Equal(LoadingArt.TextTop(3) - 3, y, 6);
        Assert.Equal(504.95 + 13, w, 6);
        Assert.Equal(2 + 3 * 22.8 + 13, h, 6);
    }

    [Fact]
    public void The_loading_slide_number_is_the_tip_index_plus_one_and_zero_without_tips()
    {
        var model = new OpenCommonwealth.Services.Ui.Hud.LoadingModel();
        model.Begin("x", ["a", "b", "c"], 1);
        Assert.Equal(2, model.TipNumber);
        model.Begin("x");
        Assert.Equal(0, model.TipNumber);
    }

    [Fact]
    public void Loading_without_a_tip_is_minimal_mode_and_the_xp_meter_is_never_fed()
    {
        var minimal = LoadingArt.Build("", 0, 1);
        Assert.Empty(minimal.Sprites);
        foreach (var path in LoadingArt.Hidden)
            Assert.Contains(path, minimal.Hide);
        Assert.Contains(LoadingArt.Left + "/LevelMeter_mc", LoadingArt.Build("tip", 1, 1).Hide);
        Assert.DoesNotContain(LoadingArt.Black, minimal.Hide);
    }

    [Fact]
    public void Fade_shows_the_spinner_with_the_fade_alpha_only_while_black_and_never_the_rect()
    {
        var clear = FadeArt.Build(0.5, false);
        Assert.Contains(FadeArt.Spinner, clear.Hide);
        Assert.Contains(FadeArt.Rect, clear.Hide);

        var black = FadeArt.Build(1, true);
        Assert.DoesNotContain(FadeArt.Spinner, black.Hide);
        Assert.Equal(1, black.Alpha[FadeArt.Spinner]);
        Assert.Contains(FadeArt.Rect, black.Hide);
        Assert.Contains(FadeArt.Spinner, FadeArt.Build(0, true).Hide);
    }

    private static SwfStage Movie(string entry)
    {
        var bytes = Fo4Data.Read(entry);
        Assert.NotNull(bytes);
        return SwfStage.Read(bytes);
    }

    private static void Collect(SwfNode node, HashSet<string> into)
    {
        into.Add(node.Path);
        foreach (var child in node.Children)
            Collect(child, into);
    }

    [InterfaceArchiveFact]
    public void Every_top_level_clip_of_the_real_main_menu_is_hidden_or_shown_and_every_bound_path_exists()
    {
        var stage = Movie(MainMenuArt.Movie);
        using (stage)
        {
            var paths = new HashSet<string>();
            Collect(stage.Root, paths);
            var top = stage.Root.Children.Single(c => c.Name == "Menu_mc").Children.Select(c => c.Name).ToArray();
            var accounted = MainMenuArt.Panels.Concat(MainMenuArt.Shown).ToHashSet();
            Assert.Empty(top.Where(n => !accounted.Contains(n)));
            var b = MainMenuArt.Build(Rows(0, ("A", true)), false);
            foreach (var path in b.Hide.Concat(b.Show).Append(MainMenuArt.List))
                Assert.Contains(path, paths);
        }
    }

    [InterfaceArchiveFact]
    public void The_real_loading_and_fade_movies_have_every_bound_path_and_no_unaccounted_top_level_clip()
    {
        var loading = Movie(LoadingArt.Movie);
        using (loading)
        {
            var paths = new HashSet<string>();
            Collect(loading.Root, paths);
            var b = LoadingArt.Build("tip", 1, 1);
            foreach (var path in b.Hide.Append(LoadingArt.Left).Append(LoadingArt.Black))
                Assert.Contains(path, paths);
            var menu = loading.Root.Children.Single(c => c.Name == "FilterHolder_mc").Children.Single(c => c.Name == "Menu_mc");
            Assert.Equal(["BlackRect_mc", "LeftText_mc", "VaultTecLogo_mc"], menu.Children.Select(c => c.Name).OrderBy(n => n));
        }
        var fade = Movie(FadeArt.Movie);
        using (fade)
        {
            var paths = new HashSet<string>();
            Collect(fade.Root, paths);
            Assert.Contains(FadeArt.Rect, paths);
            Assert.Contains(FadeArt.Spinner, paths);
            Assert.Equal(["FadeRect_mc", "SpinnerIcon_mc"], fade.Root.Children.Single(c => c.Name == "Menu_mc").Children.Select(c => c.Name).OrderBy(n => n));
        }
    }

    private static IEnumerable<SwfNode> Flatten(SwfNode? node) =>
        node is null ? [] : new[] { node }.Concat(node.Children.SelectMany(Flatten));

    [InterfaceArchiveFact]
    public void The_real_spinner_clips_resolve_every_frame_template_and_the_morphs_change_ratio()
    {
        foreach (var (entry, clip, templates) in new[] { (LoadingArt.Movie, LoadingArt.Spinner, LoadingArt.Templates()), (FadeArt.Movie, FadeArt.SpinnerClip, FadeArt.Templates()) })
        {
            using var stage = Movie(entry);
            var paths = new HashSet<string>();
            Collect(stage.Root, paths);
            Assert.Contains(clip, paths);
            var ratios = new HashSet<ushort>();
            foreach (var template in templates)
            {
                var root = stage.ReadTemplate(template);
                Assert.NotNull(root);
                foreach (var node in Flatten(root).Where(n => n.Ratio is not null))
                    ratios.Add(node.Ratio!.Value);
            }
            Assert.True(ratios.Count > 1);

            var morph = templates.Select(stage.ReadTemplate).SelectMany(Flatten).First(n => n.Ratio is > 0);
            var middle = stage.ShapeSvg(morph.CharacterId, morph.Ratio);
            Assert.StartsWith("<svg", middle);
            Assert.NotEqual(middle, stage.ShapeSvg(morph.CharacterId, 0));
            Assert.NotEqual(middle, stage.ShapeSvg(morph.CharacterId, 65535));
            Assert.Same(stage.ShapeSvg(morph.CharacterId, 0), stage.ShapeSvg(morph.CharacterId));
            Assert.False(stage.MorphExportFailed);
        }
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using Xunit;


internal sealed class FakeSaves : ISaveSource
{
    public List<SaveSlotInfo> Slots { get; } = new();

    public bool DeleteSucceeds { get; set; } = true;

    public IReadOnlyList<SaveSlotInfo> List() => Slots.ToList();

    public bool Delete(string id) => DeleteSucceeds && Slots.RemoveAll(s => s.Id == id) > 0;

    public static SaveSlotInfo NamedSlot(string id, string name, string character, int level, int day, SaveKind kind,
                                         string location = "Harbor", string thumb = "") =>
        new(id, name, character, level, TimeSpan.FromMinutes(level * 10), location,
            new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), thumb, kind);

    public static FakeSaves Sample(bool withThumbs = false)
    {
        var saves = new FakeSaves();
        string Thumb(string id) => withThumbs ? "thumb/" + id + ".png" : "";
        saves.Slots.Add(NamedSlot("s1", "Alpha", "Ann", 10, 3, SaveKind.Manual, thumb: Thumb("s1")));
        saves.Slots.Add(NamedSlot("s2", "Bravo", "Ben", 20, 5, SaveKind.Manual, thumb: Thumb("s2")));
        saves.Slots.Add(NamedSlot("s3", "Quicksave", "Ann", 12, 6, SaveKind.Quick, withThumbs ? "Town A" : "Harbor", Thumb("s3")));
        saves.Slots.Add(NamedSlot("s4", "Autosave 1", "Ben", 15, 7, SaveKind.Auto, thumb: Thumb("s4")));
        saves.Slots.Add(NamedSlot("s5", "Autosave 2", "Ann", 5, 4, SaveKind.Auto, thumb: Thumb("s5")));
        return saves;
    }
}

public class MainMenuModelTests
{
    static SaveSlotInfo Slot(string id, int day, SaveKind kind = SaveKind.Manual) =>
        new(id, id, "Ann", 5, TimeSpan.FromHours(1), "Somewhere", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), "", kind);

    static MainMenuAction[] Actions(MainMenuModel model) => model.Entries.Select(e => e.Action).ToArray();

    [Fact]
    public void Without_saves_continue_is_absent_and_load_is_disabled_with_a_reason_and_new_game_is_selected()
    {
        var model = new MainMenuModel(new FakeSaves());

        Assert.Equal(
            new[] { MainMenuAction.NewGame, MainMenuAction.Load, MainMenuAction.Settings, MainMenuAction.Quit },
            Actions(model));
        Assert.False(model.Entries[1].Enabled);
        Assert.NotEqual("", model.Entries[1].DisabledReason);
        Assert.Null(model.LastSave);
        Assert.Equal(MainMenuAction.NewGame, model.Selected.Action);
    }

    [Fact]
    public void With_saves_continue_targets_the_newest_save_of_any_kind_and_is_the_default_selection()
    {
        var saves = new FakeSaves();
        saves.Slots.Add(Slot("old", 3));
        saves.Slots.Add(Slot("auto", 9, SaveKind.Auto));
        saves.Slots.Add(Slot("mid", 5));

        var model = new MainMenuModel(saves);

        Assert.Equal("auto", model.LastSave?.Id);
        Assert.True(model.Entries.All(e => e.Enabled));
        Assert.Equal(MainMenuAction.Continue, model.Selected.Action);
    }

    [Fact]
    public void The_extras_entry_exists_only_when_a_label_is_given_and_sits_before_quit()
    {
        Assert.DoesNotContain(MainMenuAction.Extras, Actions(new MainMenuModel(new FakeSaves())));

        var model = new MainMenuModel(new FakeSaves(), "Mods");

        var extras = model.Entries.Single(e => e.Action == MainMenuAction.Extras);
        Assert.Equal("Mods", extras.Label);
        Assert.Equal(MainMenuAction.Quit, model.Entries[^1].Action);
        Assert.Equal(MainMenuAction.Settings, model.Entries[^3].Action);
    }

    [Fact]
    public void Moving_skips_disabled_entries_and_wraps()
    {
        var model = new MainMenuModel(new FakeSaves());

        model.Move(CursorMove.Down);
        Assert.Equal(MainMenuAction.Settings, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(MainMenuAction.Quit, model.Selected.Action);
        model.Move(CursorMove.Down);
        Assert.Equal(MainMenuAction.NewGame, model.Selected.Action);
        model.Move(CursorMove.Up);
        Assert.Equal(MainMenuAction.Quit, model.Selected.Action);
        model.Move(CursorMove.Home);
        Assert.Equal(MainMenuAction.NewGame, model.Selected.Action);
        model.Move(CursorMove.End);
        Assert.Equal(MainMenuAction.Quit, model.Selected.Action);
    }

    [Fact]
    public void Disabled_entries_cannot_be_selected_and_quit_asks_for_confirmation()
    {
        var model = new MainMenuModel(new FakeSaves());

        Assert.False(model.Select(MainMenuAction.Continue));
        Assert.Equal(MainMenuAction.NewGame, model.Selected.Action);
        Assert.True(model.Select(MainMenuAction.Quit));
        Assert.Equal(MainMenuAction.Quit, model.Activate()?.Action);
        Assert.True(model.Selected.NeedsConfirmation);
        Assert.False(model.Entries.Where(e => e.Action != MainMenuAction.Quit).Any(e => e.NeedsConfirmation));
    }

    [Fact]
    public void Refresh_enables_entries_when_saves_appear_and_keeps_the_current_selection()
    {
        var saves = new FakeSaves();
        var model = new MainMenuModel(saves);
        model.Select(MainMenuAction.Settings);
        saves.Slots.Add(Slot("a", 2));

        model.Refresh();

        Assert.Equal(MainMenuAction.Continue, model.Entries[0].Action);
        Assert.True(model.Entries[2].Enabled);
        Assert.Equal("a", model.LastSave?.Id);
        Assert.Equal(MainMenuAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void Refresh_moves_the_selection_off_continue_when_the_last_save_disappears()
    {
        var saves = new FakeSaves();
        saves.Slots.Add(Slot("a", 2));
        var model = new MainMenuModel(saves);
        Assert.Equal(MainMenuAction.Continue, model.Selected.Action);
        saves.Slots.Clear();

        model.Refresh();

        Assert.Equal(MainMenuAction.NewGame, model.Selected.Action);
        Assert.DoesNotContain(MainMenuAction.Continue, Actions(model));
        Assert.Null(model.LastSave);
    }
}




}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;


public sealed class MainMenuPresentationTests
{
    [Theory]
    [InlineData(1920f, 1080f, 1024f, 576f)]
    [InlineData(2560f, 1080f, 1024f, 576f)]
    [InlineData(1280f, 960f, 1024f, 576f)]
    [InlineData(800f, 1200f, 1024f, 576f)]
    public void Cover_rect_always_fills_viewport_even_at_extreme_parallax_offsets(
        float vw, float vh, float tw, float th)
    {
        foreach (var ox in new[] { -2f, -1f, 0f, 1f, 2f })
        {
            foreach (var oy in new[] { -2f, -1f, 0f, 1f, 2f })
            {
                var r = MainMenuBackdropMath.ComputeCoverRect(vw, vh, tw, th, 1.065f, ox, oy, 1.006f);
                Assert.True(r.X <= 0.01f, $"Left edge exposed: X={r.X}");
                Assert.True(r.Y <= 0.01f, $"Top edge exposed: Y={r.Y}");
                Assert.True(r.X + r.Width >= vw - 0.01f, $"Right edge exposed: Right={r.X + r.Width} < {vw}");
                Assert.True(r.Y + r.Height >= vh - 0.01f, $"Bottom edge exposed: Bottom={r.Y + r.Height} < {vh}");
                var expectedAspect = tw / th;
                var actualAspect = r.Width / r.Height;
                Assert.InRange(MathF.Abs(actualAspect - expectedAspect), 0f, 0.001f);
            }
        }
    }

    [Fact]
    public void Cover_rect_handles_invalid_inputs_without_nan()
    {
        var zero = MainMenuBackdropMath.ComputeCoverRect(0f, 1080f, 1024f, 576f);
        Assert.Equal(new BackdropRect(0f, 0f, 0f, 0f), zero);

        var nanOffset = MainMenuBackdropMath.ComputeCoverRect(1280f, 720f, 1024f, 576f, float.NaN, float.NaN, float.PositiveInfinity, float.NaN);
        Assert.True(float.IsFinite(nanOffset.X) && float.IsFinite(nanOffset.Y));
        Assert.True(nanOffset.Width >= 1280f && nanOffset.Height >= 720f);
    }

    [Fact]
    public void Pointer_normalization_clamps_to_unit_square()
    {
        Assert.Equal((0f, 0f), MainMenuBackdropMath.NormalizePointer(640f, 360f, 1280f, 720f));
        Assert.Equal((-1f, -1f), MainMenuBackdropMath.NormalizePointer(-50f, -10f, 1280f, 720f));
        Assert.Equal((1f, 1f), MainMenuBackdropMath.NormalizePointer(2000f, 1000f, 1280f, 720f));
        Assert.Equal((0f, 0f), MainMenuBackdropMath.NormalizePointer(100f, 100f, 0f, 720f));
    }

    [Fact]
    public void Staggered_entrance_progress_monotonically_eases_from_zero_to_one()
    {
        Assert.Equal(0f, MainMenuMotion.StaggeredProgress(0.05f, 0.1f, 0.3f));
        var mid = MainMenuMotion.StaggeredProgress(0.25f, 0.1f, 0.3f);
        Assert.InRange(mid, 0.5f, 0.95f);
        Assert.Equal(1f, MainMenuMotion.StaggeredProgress(0.5f, 0.1f, 0.3f));
    }

    [Fact]
    public void Approach_moves_smoothly_toward_target_and_handles_non_finite_values()
    {
        var next = MainMenuMotion.Approach(0f, 100f, 10f, 0.05f);
        Assert.InRange(next, 20f, 60f);
        Assert.Equal(50f, MainMenuMotion.Approach(float.NaN, 50f, 10f, 0.05f));
        Assert.Equal(12f, MainMenuMotion.Approach(12f, 50f, 10f, 0f));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Service;
using Xunit;




public class PauseFlowModelCursorTests
{
    static PauseFlowModel Opened(bool hasSaves, bool gallery = false, bool services = false)
    {
        var model = new PauseFlowModel(gallery, services);
        Assert.True(model.Open(hasSaves));
        return model;
    }

    [Fact]
    public void Page_keys_jump_to_the_first_and_last_enabled_entry_like_home_and_end()
    {
        var model = Opened(false);
        model.Select(PauseAction.Character);

        model.Move(CursorMove.PageDown);
        Assert.Equal(PauseAction.Quit, model.Selected.Action);
        Assert.Equal(4, model.SelectedIndex);

        model.Move(CursorMove.PageUp);
        Assert.Equal(PauseAction.Settings, model.Selected.Action);
        Assert.Equal(1, model.SelectedIndex);
    }

    [Fact]
    public void Up_from_the_first_enabled_entry_wraps_to_the_last_skipping_the_disabled_one_and_otherwise_steps_up()
    {
        var model = Opened(false);

        model.Move(CursorMove.Up);
        Assert.Equal(PauseAction.Quit, model.Selected.Action);

        model.Select(PauseAction.Appearance);
        model.Move(CursorMove.Up);
        Assert.Equal(PauseAction.Character, model.Selected.Action);
    }

    [Fact]
    public void Moving_with_saves_visits_every_entry_once_in_order_and_wraps_to_the_start()
    {
        var model = Opened(true, gallery: true, services: true);
        var visited = new List<PauseAction> { model.Selected.Action };

        for (var i = 0; i < model.Entries.Count; i++)
        {
            model.Move(CursorMove.Down);
            visited.Add(model.Selected.Action);
        }

        Assert.Equal(
            new[]
            {
                PauseAction.LoadGame, PauseAction.Settings, PauseAction.Character, PauseAction.Appearance,
                PauseAction.Services, PauseAction.Gallery, PauseAction.Quit, PauseAction.LoadGame,
            },
            visited.ToArray());
    }

    [Fact]
    public void Next_category_leaves_the_cursor_alone()
    {
        var model = Opened(true);
        model.Select(PauseAction.Appearance);

        model.Move(CursorMove.NextCategory);

        Assert.Equal(PauseAction.Appearance, model.Selected.Action);
        Assert.Equal(3, model.SelectedIndex);
    }

    [Fact]
    public void Reopening_starts_on_the_first_row_again_and_re_reads_whether_saves_exist()
    {
        var model = Opened(false);
        model.Select(PauseAction.Quit);
        Assert.False(model.Entries.Single(e => e.Action == PauseAction.LoadGame).Enabled);
        Assert.True(model.Close());

        Assert.True(model.Open(true));

        Assert.Equal(0, model.SelectedIndex);
        Assert.Equal(PauseAction.LoadGame, model.Selected.Action);
        Assert.True(model.Entries.Single(e => e.Action == PauseAction.LoadGame).Enabled);
    }

    [Fact]
    public void Refresh_keeps_the_cursor_on_quit_when_load_game_becomes_enabled()
    {
        var model = Opened(false, gallery: true);
        model.Select(PauseAction.Quit);
        Assert.Equal(5, model.SelectedIndex);

        model.Refresh(true);

        Assert.Equal(PauseAction.Quit, model.Selected.Action);
        Assert.Equal(5, model.SelectedIndex);
        Assert.True(model.Entries[0].Enabled);
    }

    [Fact]
    public void Selecting_an_entry_that_is_absent_changes_nothing()
    {
        var model = Opened(true);
        model.Select(PauseAction.Settings);

        Assert.False(model.Select(PauseAction.Gallery));
        Assert.False(model.Select(PauseAction.Services));
        Assert.Equal(PauseAction.Settings, model.Selected.Action);
    }

    [Fact]
    public void Backing_out_of_a_sub_state_keeps_the_cursor_on_the_entry_that_opened_it()
    {
        var model = Opened(true);
        model.Select(PauseAction.Character);
        model.Activate();
        model.Back();

        Assert.Equal(PauseFlowState.Pause, model.State);
        Assert.Equal(PauseAction.Character, model.Selected.Action);
        Assert.True(model.Back());
        Assert.Equal(5, model.Entries.Count);
    }
}


}
