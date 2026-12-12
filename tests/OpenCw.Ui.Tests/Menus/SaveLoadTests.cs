using System.Text;
using System.Text.Json;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class SaveListControllerTests
{
    static readonly DateTimeOffset Now = new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);

    sealed class ThrowingWriter : ISaveWriter
    {
        public ActionResult SaveNew() => throw new InvalidOperationException("boom");

        public ActionResult Overwrite(string id) => throw new InvalidOperationException("boom");

        public ActionResult Quicksave() => throw new InvalidOperationException("boom");
    }

    sealed class StubbornSaves : ISaveSource
    {
        private readonly ISaveSource _inner;

        public StubbornSaves(ISaveSource inner)
        {
            _inner = inner;
        }

        public IReadOnlyList<SaveSlotInfo> List() => _inner.List();

        public bool Delete(string id) => false;
    }

    static SaveSlotInfo Slot(string id, string name, int day, SaveKind kind = SaveKind.Manual) =>
        new(id, name, "Ann", 5, TimeSpan.FromHours(1), "Somewhere", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), "", kind);

    static (SaveListController Ctrl, InMemorySaveStore Store, SettableCanSave Gate) Make()
    {
        var store = new InMemorySaveStore(new[] { Slot("a", "Alpha", 3), Slot("b", "Beta", 5) }, () => Now);
        var gate = new SettableCanSave();
        return (new SaveListController(store, store, gate), store, gate);
    }

    static string[] Rows(SaveListController ctrl) => WorkshopTestHelpers.RowTexts(ctrl.List);

    [Fact]
    public void The_new_save_row_comes_first_and_is_selected_with_saves_newest_first()
    {
        var (ctrl, _, _) = Make();

        Assert.Equal(new[] { "[NEW SAVE]", "Beta", "Alpha" }, Rows(ctrl));
        Assert.Equal(SaveListController.NewSaveKey, ctrl.Rows.Selected!.Key);
        Assert.Equal("2 saved games", ctrl.Header);
        Assert.Equal("Save game", ctrl.Title);
    }

    [Fact]
    public void One_saved_game_is_singular()
    {
        var store = new InMemorySaveStore(new[] { Slot("a", "Alpha", 3) }, () => Now);
        var ctrl = new SaveListController(store, store, new SettableCanSave());

        Assert.Equal("1 saved game", ctrl.Header);
    }

    [Fact]
    public void An_empty_store_still_offers_the_new_save_row()
    {
        var store = new InMemorySaveStore();
        var ctrl = new SaveListController(store, store, new SettableCanSave());

        Assert.Equal(new[] { "[NEW SAVE]" }, Rows(ctrl));
        Assert.Equal("0 saved games", ctrl.Header);
    }

    [Fact]
    public void Quick_and_auto_saves_keep_their_prefixes()
    {
        var store = new InMemorySaveStore(new[] { Slot("q", "Q", 4, SaveKind.Quick), Slot("u", "U", 3, SaveKind.Auto) }, () => Now);
        var ctrl = new SaveListController(store, store, new SettableCanSave());

        Assert.Equal(new[] { "[NEW SAVE]", "Quick: Q", "Auto: U" }, Rows(ctrl));
    }

    [Fact]
    public void The_delete_hint_is_offered_for_a_save_but_not_for_the_new_save_row()
    {
        var (ctrl, _, _) = Make();

        Assert.DoesNotContain(ctrl.Hints, hint => hint.Action == MenuInputAction.Compare);
        Assert.Equal("Save", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Accept).Label);

        ctrl.Handle(MenuInputAction.Down);

        Assert.Equal("Delete", ctrl.Hints.Single(hint => hint.Action == MenuInputAction.Compare).Label);
    }

    [Fact]
    public void Accepting_the_new_save_row_writes_a_new_save_and_finishes()
    {
        var (ctrl, store, _) = Make();
        var sounds = new List<string>();
        var results = new List<bool>();
        ctrl.SoundRequested += sounds.Add;
        ctrl.Finished += results.Add;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(1, store.WriteCount);
        Assert.Contains(store.List(), slot => slot.Id == "save_1");
        Assert.Equal(SaveListController.SavedText, ctrl.Message);
        Assert.Contains("menu.confirm", sounds);
        Assert.Equal(new[] { true }, results);
        Assert.True(ctrl.IsConfirmed);
    }

    [Fact]
    public void Accepting_a_save_asks_before_overwriting_and_a_second_accept_writes()
    {
        var (ctrl, store, _) = Make();
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.True(ctrl.IsConfirming);
        Assert.Equal("Overwrite \"Beta\"?", ctrl.DetailLines.Single().Text);
        Assert.Equal(0, store.WriteCount);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(1, store.WriteCount);
        Assert.Equal(Now, store.List().Single(slot => slot.Id == "b").Timestamp);
        Assert.True(ctrl.IsFinished);
        Assert.True(ctrl.IsConfirmed);
    }

    [Fact]
    public void Back_cancels_the_overwrite_question_without_writing()
    {
        var (ctrl, store, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);

        ctrl.Handle(MenuInputAction.Back);

        Assert.False(ctrl.IsConfirming);
        Assert.False(ctrl.IsFinished);
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void Back_with_nothing_pending_closes_the_list()
    {
        var (ctrl, _, _) = Make();

        ctrl.Handle(MenuInputAction.Back);

        Assert.True(ctrl.IsFinished);
        Assert.False(ctrl.IsConfirmed);
    }

    [Fact]
    public void Delete_asks_first_then_removes_the_save_and_keeps_the_cursor_in_range()
    {
        var (ctrl, store, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Compare);

        Assert.True(ctrl.IsConfirming);
        Assert.Equal("Delete \"Alpha\"?", ctrl.DetailLines.Single().Text);
        Assert.Equal(2, store.List().Count);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(new[] { "[NEW SAVE]", "Beta" }, Rows(ctrl));
        Assert.Equal("b", ctrl.Rows.Selected!.Key);
        Assert.Equal(SaveListController.DeletedText, ctrl.Message);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Delete_is_not_available_on_the_new_save_row()
    {
        var (ctrl, store, _) = Make();

        ctrl.Handle(MenuInputAction.Compare);

        Assert.False(ctrl.IsConfirming);
        Assert.Equal(2, store.List().Count);
    }

    [Fact]
    public void A_delete_the_source_refuses_says_so_and_keeps_the_row()
    {
        var store = new InMemorySaveStore(new[] { Slot("a", "Alpha", 3) }, () => Now);
        var ctrl = new SaveListController(new StubbornSaves(store), store, new SettableCanSave());
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Compare);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(SaveListController.DeleteFailedText, ctrl.Message);
        Assert.Equal(new[] { "[NEW SAVE]", "Alpha" }, Rows(ctrl));
    }

    [Fact]
    public void When_saving_is_not_allowed_nothing_is_written_and_the_reason_is_shown()
    {
        var (ctrl, store, gate) = Make();
        gate.Allowed = false;
        gate.Reason = "You can't save in combat.";

        Assert.Contains(ctrl.DetailLines, line => line.Text == "You can't save in combat." && line.Tone == LineTone.Bad);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("You can't save in combat.", ctrl.Message);
        Assert.Equal(0, store.WriteCount);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Without_a_save_query_saving_is_refused_quietly()
    {
        var store = new InMemorySaveStore();
        var ctrl = new SaveListController(store, store, null);
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(0, store.WriteCount);
        Assert.Equal(string.Empty, ctrl.Message);
        Assert.Equal(new[] { "menu.blocked" }, sounds);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Saving_becoming_disallowed_after_the_overwrite_question_blocks_the_write()
    {
        var (ctrl, store, gate) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);
        gate.Allowed = false;
        gate.Reason = "Not now.";

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("Not now.", ctrl.Message);
        Assert.Equal(0, store.WriteCount);
        Assert.False(ctrl.IsFinished);
        Assert.False(ctrl.IsConfirming);
    }

    [Fact]
    public void A_failed_write_shows_the_reason_and_stays_open_so_a_retry_works()
    {
        var (ctrl, store, _) = Make();
        store.FailNext = "Disk full.";

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("Disk full.", ctrl.Message);
        Assert.False(ctrl.IsFinished);
        Assert.Equal(0, store.WriteCount);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.True(ctrl.IsFinished);
        Assert.Equal(1, store.WriteCount);
    }

    [Fact]
    public void A_writer_that_throws_becomes_a_failure_with_its_message()
    {
        var store = new InMemorySaveStore();
        var ctrl = new SaveListController(store, new ThrowingWriter(), new SettableCanSave());

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("boom", ctrl.Message);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void Nothing_is_handled_once_the_list_has_finished()
    {
        var (ctrl, _, _) = Make();
        ctrl.Handle(MenuInputAction.Accept);

        Assert.False(ctrl.Handle(MenuInputAction.Down));
    }
}

public class SaveListControllerDetailTests
{
    static readonly DateTimeOffset Now = new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);

    sealed class SilentFailWriter : ISaveWriter
    {
        public ActionResult SaveNew() => new(false);

        public ActionResult Overwrite(string id) => new(false);

        public ActionResult Quicksave() => new(false);
    }

    sealed class ReentrantWriter : ISaveWriter
    {
        public SaveListController? Controller { get; set; }

        public int Calls { get; private set; }

        public bool? InnerHandled { get; private set; }

        public ActionResult SaveNew()
        {
            Calls++;
            InnerHandled = Controller!.Handle(MenuInputAction.Accept);
            return new ActionResult(true);
        }

        public ActionResult Overwrite(string id) => new(true);

        public ActionResult Quicksave() => new(true);
    }

    static SaveSlotInfo Slot(string id, string name, int day) =>
        new(id, name, "Ann", 5, TimeSpan.FromHours(1), "Somewhere", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), "");

    static (SaveListController Ctrl, InMemorySaveStore Store, SettableCanSave Gate) Make()
    {
        var store = new InMemorySaveStore(new[] { Slot("a", "Alpha", 3), Slot("b", "Beta", 5) }, () => Now);
        var gate = new SettableCanSave();
        return (new SaveListController(store, store, gate), store, gate);
    }

    static List<string> Sounds(SaveListController ctrl)
    {
        var sounds = new List<string>();
        ctrl.SoundRequested += sounds.Add;
        return sounds;
    }

    [Fact]
    public void Rows_are_records_of_key_text_and_slot_with_the_new_save_row_first_and_ties_broken_by_ordinal_id()
    {
        var store = new InMemorySaveStore(new[] { Slot("a", "a", 3), Slot("B", "B", 3), Slot("c", "c", 4) }, () => Now);
        var ctrl = new SaveListController(store, store, new SettableCanSave());

        Assert.Equal(new SaveRow(SaveListController.NewSaveKey, "[NEW SAVE]", null), ctrl.Rows.Rows[0]);
        Assert.Equal(new[] { "c", "B", "a" }, ctrl.Rows.Rows.Skip(1).Select(r => r.Key).ToArray());
        Assert.Equal(new SaveRow("c", "c", Slot("c", "c", 4)), ctrl.Rows.Rows[1]);
    }

    [Fact]
    public void The_header_counts_saves_without_the_new_save_row_and_singularise_one()
    {
        var (ctrl, _, _) = Make();
        Assert.Equal("2 saved games", ctrl.Header);

        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Compare);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("1 saved game", ctrl.Header);
    }

    [Fact]
    public void A_saved_row_details_the_character_the_summary_and_the_date()
    {
        var (ctrl, _, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Down);

        Assert.Equal(
            new[]
            {
                new MenuTextLine("Ann", LineTone.Heading),
                new MenuTextLine("Level 5, Somewhere, 1h 00m", LineTone.Normal),
                new MenuTextLine("2026-01-03 00:00", LineTone.Muted),
            },
            ctrl.DetailLines.ToArray());
    }

    [Fact]
    public void The_new_save_row_explains_itself_and_adds_the_reason_only_when_saving_is_blocked_with_one()
    {
        var (ctrl, _, gate) = Make();
        Assert.Equal(new[] { new MenuTextLine("Writes a new save.", LineTone.Muted) }, ctrl.DetailLines.ToArray());

        gate.Allowed = false;
        gate.Reason = "Not now.";
        Assert.Equal(
            new[] { new MenuTextLine("Writes a new save.", LineTone.Muted), new MenuTextLine("Not now.", LineTone.Bad) },
            ctrl.DetailLines.ToArray());

        gate.Reason = "";
        Assert.Equal(new[] { new MenuTextLine("Writes a new save.", LineTone.Muted) }, ctrl.DetailLines.ToArray());
    }

    [Fact]
    public void Hints_offer_save_delete_and_back_on_a_save_and_confirm_and_cancel_while_asking()
    {
        var (ctrl, _, _) = Make();
        Assert.Equal(
            new[] { new MenuHint(MenuInputAction.Accept, "Save"), new MenuHint(MenuInputAction.Back, "Back") },
            ctrl.Hints.ToArray());

        ctrl.Handle(MenuInputAction.Down);
        Assert.Equal(
            new[]
            {
                new MenuHint(MenuInputAction.Accept, "Save"), new MenuHint(MenuInputAction.Compare, "Delete"),
                new MenuHint(MenuInputAction.Back, "Back"),
            },
            ctrl.Hints.ToArray());

        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(
            new[] { new MenuHint(MenuInputAction.Accept, "Confirm"), new MenuHint(MenuInputAction.Back, "Cancel") },
            ctrl.Hints.ToArray());
    }

    [Fact]
    public void While_a_question_is_open_every_other_action_is_swallowed_and_the_question_stays()
    {
        var (ctrl, store, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);

        Assert.True(ctrl.Handle(MenuInputAction.Down));
        Assert.True(ctrl.Handle(MenuInputAction.Compare));
        Assert.True(ctrl.Handle(MenuInputAction.TabNext));

        Assert.Equal(1, ctrl.Rows.SelectedIndex);
        Assert.True(ctrl.IsConfirming);
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void Asking_cancelling_blocking_and_deleting_each_request_their_own_sound()
    {
        var (ctrl, _, _) = Make();
        var sounds = Sounds(ctrl);

        ctrl.Handle(MenuInputAction.Compare);
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);
        ctrl.Handle(MenuInputAction.Back);
        ctrl.Handle(MenuInputAction.Compare);
        ctrl.Handle(MenuInputAction.Back);

        Assert.Equal(new[] { "menu.blocked", "menu.forward", "menu.back", "menu.forward", "menu.back" }, sounds);
    }

    [Fact]
    public void A_writer_failure_without_a_reason_says_the_generic_failure_and_stays_open()
    {
        var store = new InMemorySaveStore();
        var ctrl = new SaveListController(store, new SilentFailWriter(), new SettableCanSave());
        var sounds = Sounds(ctrl);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(SaveListController.FailedText, ctrl.Message);
        Assert.Equal(new[] { "menu.blocked" }, sounds);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void A_blocked_save_with_no_reason_stays_silent_apart_from_the_blocked_sound()
    {
        var (ctrl, store, gate) = Make();
        gate.Allowed = false;
        var sounds = Sounds(ctrl);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("", ctrl.Message);
        Assert.Equal(new[] { "menu.blocked" }, sounds);
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void An_overwrite_whose_save_vanished_reports_the_stores_reason_and_stays_open()
    {
        var (ctrl, store, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Accept);
        store.Delete("b");
        var sounds = Sounds(ctrl);

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal("That save is gone.", ctrl.Message);
        Assert.Equal(new[] { "menu.blocked" }, sounds);
        Assert.False(ctrl.IsConfirming);
        Assert.False(ctrl.IsFinished);
    }

    [Fact]
    public void A_writer_that_calls_back_into_the_controller_during_a_write_is_ignored_and_writes_once()
    {
        var store = new InMemorySaveStore();
        var writer = new ReentrantWriter();
        var ctrl = new SaveListController(store, writer, new SettableCanSave());
        writer.Controller = ctrl;

        ctrl.Handle(MenuInputAction.Accept);

        Assert.Equal(1, writer.Calls);
        Assert.True(writer.InnerHandled);
        Assert.True(ctrl.IsFinished);
        Assert.True(ctrl.IsConfirmed);
    }

    [Fact]
    public void A_status_message_lasts_three_seconds_and_other_actions_are_passed_to_the_row_list()
    {
        var (ctrl, _, _) = Make();
        ctrl.Handle(MenuInputAction.Down);
        ctrl.Handle(MenuInputAction.Compare);
        ctrl.Handle(MenuInputAction.Accept);
        Assert.Equal(SaveListController.DeletedText, ctrl.Message);

        ctrl.Tick(1.5);
        Assert.Equal(SaveListController.DeletedText, ctrl.Message);
        ctrl.Tick(1.5);
        Assert.Equal("", ctrl.Message);

        Assert.True(ctrl.Handle(MenuInputAction.Up));
        Assert.Equal(0, ctrl.Rows.SelectedIndex);
        Assert.False(ctrl.Handle(MenuInputAction.TabNext));
        Assert.False(ctrl.Handle(MenuInputAction.Sort));
    }
}

public class SaveInfoFileEdgeTests
{
    [Fact]
    public void Host_scene_round_trips_and_defaults_for_older_sidecars()
    {
        var info = Sample() with { HostScene = "PrewarSanctuary", Location = "Interior" };
        Assert.Equal("PrewarSanctuary", Parse(SaveInfoFile.Serialize(info)).HostScene);
        Assert.Equal("", Parse("{}").HostScene);
    }

    static SaveSlotInfo Sample(string thumbnail = "user://saves/slot1.png") => new("slot1", "Before the bridge", "Ann", 17,
        TimeSpan.FromSeconds(7384.5), "Town A", new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)), thumbnail, SaveKind.Quick);

    static SaveSlotInfo Parse(string json, string id = "s", string directory = "dir") => SaveInfoFile.TryParse(id, json, directory)!;

    [Fact]
    public void A_serialized_sidecar_has_exactly_the_documented_fields_in_order()
    {
        using var doc = JsonDocument.Parse(SaveInfoFile.Serialize(Sample()));
        var root = doc.RootElement;

        Assert.Equal(
            new[] { "version", "name", "character", "level", "playtimeSeconds", "location", "hostScene", "timestamp", "thumbnail", "kind" },
            root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("Before the bridge", root.GetProperty("name").GetString());
        Assert.Equal("Ann", root.GetProperty("character").GetString());
        Assert.Equal(17, root.GetProperty("level").GetInt32());
        Assert.Equal(7384.5, root.GetProperty("playtimeSeconds").GetDouble());
        Assert.Equal("Town A", root.GetProperty("location").GetString());
        Assert.Equal("2026-03-04T05:06:07.0000000+02:00", root.GetProperty("timestamp").GetString());
        Assert.Equal("slot1.png", root.GetProperty("thumbnail").GetString());
        Assert.Equal("quick", root.GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData("C:\\saves\\slot1.png", "slot1.png")]
    [InlineData("user://saves/slot1.png", "slot1.png")]
    [InlineData("slot1.png", "slot1.png")]
    [InlineData("", "")]
    [InlineData("user://saves/other.png", "")]
    [InlineData("user://saves/", "")]
    public void Serializing_stores_only_the_leaf_of_a_thumbnail_that_belongs_to_the_slot(string path, string expected)
    {
        using var doc = JsonDocument.Parse(SaveInfoFile.Serialize(Sample(path)));

        Assert.Equal(expected, doc.RootElement.GetProperty("thumbnail").GetString());
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(".", "")]
    [InlineData("..", "")]
    [InlineData("...", "")]
    [InlineData("dir/", "")]
    [InlineData("dir\\", "")]
    [InlineData("a/..", "")]
    [InlineData("x.png", "x.png")]
    [InlineData("a/b\\c/x.png", "x.png")]
    [InlineData("dir/.hidden", ".hidden")]
    public void The_leaf_name_is_what_follows_the_last_separator_unless_it_is_only_dots(string path, string expected)
    {
        Assert.Equal(expected, SaveInfoFile.LeafName(path));
    }

    [Theory]
    [InlineData("slot", "slot.png", true)]
    [InlineData("slot", "slot.PNG", true)]
    [InlineData("slot", "slot.png.png", true)]
    [InlineData("slot", "slot.a.png", true)]
    [InlineData("slot", "slot1.png", false)]
    [InlineData("slot", "SLOT.png", false)]
    [InlineData("slot", "slot.pn", false)]
    [InlineData("slot", "slot.", false)]
    [InlineData("slot", "slot.a/b.png", false)]
    [InlineData("slot", "slot.a\\b.png", false)]
    [InlineData("slot", "slot.a:b.png", false)]
    [InlineData("slot", "slot..png", false)]
    [InlineData("slot", "slot.a..b.png", false)]
    [InlineData("slot", "", false)]
    public void A_thumbnail_name_must_start_with_the_slot_id_and_a_dot_end_in_png_and_stay_inside_the_directory(
        string id, string name, bool expected)
    {
        Assert.Equal(expected, SaveInfoFile.IsOwnThumbnail(id, name));
    }

    [Theory]
    [InlineData("quick_1", true)]
    [InlineData("-", true)]
    [InlineData("é_1", true)]
    [InlineData("a:b", false)]
    [InlineData("a.b", false)]
    [InlineData("\t", false)]
    [InlineData("", false)]
    public void Slot_ids_may_not_contain_separators_dots_or_colons_or_be_blank(string id, bool expected)
    {
        Assert.Equal(expected, SaveInfoFile.IsValidId(id));
    }

    [Fact]
    public void An_empty_object_parses_to_the_defaults_with_the_id_as_the_name()
    {
        var parsed = Parse("{}", "slot9");

        Assert.Equal(new SaveSlotInfo("slot9", "slot9", "", 0, TimeSpan.Zero, "", DateTimeOffset.MinValue, "", SaveKind.Manual), parsed);
    }

    [Theory]
    [InlineData("{\"level\":3.7}", 0)]
    [InlineData("{\"level\":3000000000}", 0)]
    [InlineData("{\"level\":\"7\"}", 0)]
    [InlineData("{\"level\":null}", 0)]
    [InlineData("{\"level\":0}", 0)]
    [InlineData("{\"level\":42}", 42)]
    [InlineData("{\"level\":2147483647}", int.MaxValue)]
    public void The_level_must_be_a_whole_number_that_fits_an_int(string json, int expected)
    {
        Assert.Equal(expected, Parse(json).Level);
    }

    [Theory]
    [InlineData("{\"playtimeSeconds\":59.5}", 59.5)]
    [InlineData("{\"playtimeSeconds\":0}", 0.0)]
    [InlineData("{\"playtimeSeconds\":-0.5}", 0.0)]
    [InlineData("{\"playtimeSeconds\":1000000000}", 1e9)]
    [InlineData("{\"playtimeSeconds\":2000000000}", 1e9)]
    [InlineData("{\"playtimeSeconds\":\"12\"}", 0.0)]
    [InlineData("{\"playtimeSeconds\":true}", 0.0)]
    public void Playtime_seconds_are_clamped_to_zero_through_a_billion_and_must_be_a_number(string json, double expected)
    {
        Assert.Equal(TimeSpan.FromSeconds(expected), Parse(json).Playtime);
    }

    [Theory]
    [InlineData("quick", SaveKind.Quick)]
    [InlineData("QUICK", SaveKind.Quick)]
    [InlineData("Auto", SaveKind.Auto)]
    [InlineData("manual", SaveKind.Manual)]
    [InlineData("7", SaveKind.Manual)]
    [InlineData("-1", SaveKind.Manual)]
    [InlineData("", SaveKind.Manual)]
    [InlineData("autosave", SaveKind.Manual)]
    public void The_kind_is_matched_ignoring_case_and_anything_undefined_is_manual(string kind, SaveKind expected)
    {
        Assert.Equal(expected, Parse("{\"kind\":\"" + kind + "\"}").Kind);
        Assert.Equal(SaveKind.Manual, Parse("{\"kind\":2}").Kind);
    }

    [Fact]
    public void A_timestamp_keeps_its_offset_and_a_date_without_one_parses_to_that_day_and_junk_is_unknown()
    {
        var withOffset = Parse("{\"timestamp\":\"2026-03-04T05:06:07+02:00\"}");
        Assert.Equal(new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)), withOffset.Timestamp);
        Assert.Equal(TimeSpan.FromHours(2), withOffset.Timestamp.Offset);

        var dateOnly = Parse("{\"timestamp\":\"2026-03-04\"}").Timestamp;
        Assert.Equal((2026, 3, 4), (dateOnly.Year, dateOnly.Month, dateOnly.Day));

        Assert.Equal(DateTimeOffset.MinValue, Parse("{\"timestamp\":\"not a date\"}").Timestamp);
        Assert.Equal(DateTimeOffset.MinValue, Parse("{\"timestamp\":20260304}").Timestamp);
        Assert.Equal(DateTimeOffset.MinValue, Parse("{\"timestamp\":null}").Timestamp);
    }

    [Theory]
    [InlineData("dir", "dir/s.png")]
    [InlineData("dir/", "dir/s.png")]
    [InlineData("dir\\", "dir/s.png")]
    [InlineData("a/b///", "a/b/s.png")]
    [InlineData("user://saves/", "user://saves/s.png")]
    public void The_thumbnail_is_joined_to_the_directory_with_one_forward_slash(string directory, string expected)
    {
        Assert.Equal(expected, Parse("{\"thumbnail\":\"s.png\"}", "s", directory).ThumbnailPath);
    }

    [Fact]
    public void A_non_string_thumbnail_or_text_field_falls_back_to_its_default()
    {
        var parsed = Parse("{\"thumbnail\":5,\"character\":false,\"location\":[1],\"name\":null}", "slot2");

        Assert.Equal("", parsed.ThumbnailPath);
        Assert.Equal("", parsed.Character);
        Assert.Equal("", parsed.Location);
        Assert.Equal("slot2", parsed.Name);
    }

    [Fact]
    public void Unknown_properties_are_ignored_and_literals_empty_text_and_very_deep_json_are_rejected()
    {
        Assert.Equal("Keep", Parse("{\"extra\":{\"a\":[1,2,3]},\"name\":\"Keep\"}").Name);
        Assert.Null(SaveInfoFile.TryParse("s", "null", "dir"));
        Assert.Null(SaveInfoFile.TryParse("s", "5", "dir"));
        Assert.Null(SaveInfoFile.TryParse("s", "\"text\"", "dir"));
        Assert.Null(SaveInfoFile.TryParse("s", "", "dir"));
        Assert.Null(SaveInfoFile.TryParse("s", "{\"name\":\"x\",}", "dir"));
        Assert.Null(SaveInfoFile.TryParse("s", string.Concat(Enumerable.Repeat("{\"a\":", 100)) + "1" + new string('}', 100), "dir"));
    }
}

public sealed class GameSaveRefusalTests
{
    [Fact]
    public void SanctuarySaveRefusesByNotCallingTheHostSaveWhenPlacementIsNotReady()
    {
        var slots = new List<string>();

        Assert.False(SaveGate.SanctuarySave(false, slot => { slots.Add(slot); return true; }, "quicksave"));
        Assert.Empty(slots);
    }

    [Fact]
    public void SanctuarySaveHandsTheSlotToTheHostSaveWhenPlacementIsReady()
    {
        var slots = new List<string>();

        Assert.True(SaveGate.SanctuarySave(true, slot => { slots.Add(slot); return true; }, "quicksave"));
        Assert.Equal(new[] { "quicksave" }, slots);
    }

    [Fact]
    public void SanctuaryLoadRefusesByNotCallingTheHostLoadWhenPlacementIsNotReady()
    {
        var slots = new List<string>();

        Assert.False(SaveGate.SanctuaryLoad(false, slot => { slots.Add(slot); return true; }, "quicksave"));
        Assert.Empty(slots);
    }

    [Fact]
    public void SanctuaryLoadReportsTheHostRefusalItGot() =>
        Assert.False(SaveGate.SanctuaryLoad(true, _ => false, "quicksave"));

    [Fact]
    public void StrictSanctuaryRefusalMatchesTheBannerPathTheHostUses()
    {
        const string message = "1 of 3 compiled scenes were built against another plugin set";
        Assert.StartsWith("STALE WORLD, NOT STARTED:", SaveGate.StrictStaleWorldRefusal(true, staleWorldVerdict: true, message));
        Assert.Null(SaveGate.StrictStaleWorldRefusal(false, staleWorldVerdict: true, message));
    }

    [Fact]
    public void StrictWorldIsRequestedByTheProjectSettingOrTheCommandLineFlag()
    {
        Assert.True(SanctuaryRouteGuards.StrictWorldRequested(settingEnabled: true, []));
        Assert.True(SanctuaryRouteGuards.StrictWorldRequested(settingEnabled: false, [SanctuaryRouteGuards.StrictWorldFlag]));
        Assert.True(SanctuaryRouteGuards.StrictWorldRequested(settingEnabled: false, ["--other", SanctuaryRouteGuards.StrictWorldFlag]));
        Assert.False(SanctuaryRouteGuards.StrictWorldRequested(settingEnabled: false, ["--other"]));
    }

    [Fact]
    public void TheStrictWorldFlagIsTheOneTheBannerAndTheSettingNameChecksUse()
    {
        Assert.Equal("--strict-world", SanctuaryRouteGuards.StrictWorldFlag);
        Assert.Equal("play/refuse_stale_world", SanctuaryRouteGuards.StrictWorldSetting);
    }
}

public class InteractionSaveRoundTripTests
{
    const string Stim = "000B01:Fallout4.esm";
    const string Leather = "000C01:Fallout4.esm";
    const string Gun = "000F01:Fallout4.esm";
    const string Ammo = "000F02:Fallout4.esm";
    const string Core = "000F03:Fallout4.esm";
    const string Chest = "000A01:Fallout4.esm";
    const string Door = "000A02:Fallout4.esm";
    const string Pickup = "000A03:Fallout4.esm";
    const string Frame = "000A04:Fallout4.esm";

    static readonly WeaponInfo Pistol = new(9, Ammo, 6, 20, 0, 3000, 1, 0, 0.5, 2, 0);

    static (ContainerLedger Ledger, PlayerItems Items) Reload(ContainerLedger ledger, PlayerItems items)
    {
        var sections = ContainerStateSave.Sections(ledger, items);
        var loadedLedger = new ContainerLedger();
        var loadedItems = new PlayerItems();
        ContainerStateSave.Apply(sections, loadedLedger, loadedItems);
        return (loadedLedger, loadedItems);
    }

    static PowerArmorSession Armor(PlayerItems store) => new(t => t.BaseKey == "frame", k => k == Core, store,
        new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 0.01), Capacity: 100, DamageRate: 100));

    [Fact]
    public void LootedContainerAndUnlockSurviveAndKeepTheirOrder()
    {
        var ledger = new ContainerLedger();
        ledger.Freeze(Chest, [new InventoryStack(Leather, 3), new InventoryStack(Stim, 1)]);
        ledger.MarkUnlocked(Chest);
        var items = new PlayerItems();
        items.Add(Ammo, 12);

        var (loaded, loadedItems) = Reload(ledger, items);

        Assert.Equal([(Leather, 3), (Stim, 1)], loaded.Find(Chest)!.Stacks.Select(s => (s.Id, s.Count)));
        Assert.True(loaded.IsUnlocked(Chest));
        Assert.Equal(12, loadedItems.CountOf(Ammo));
    }

    [Fact]
    public void OpenDoorsAndTakenWorldItemsSurvive()
    {
        var ledger = new ContainerLedger();
        var items = new PlayerItems();
        var store = items;
        var pickup = new ItemPickup(store, _ => true, _ => { }, ledger);
        var target = new ActivationTarget(Pickup, Leather, "MiscItem", new HashSet<string>(), 4);
        pickup.ActivateTarget(target);
        ledger.SetOpened(Door, true);

        var (loaded, loadedItems) = Reload(ledger, items);

        Assert.True(loaded.IsTaken(Pickup));
        Assert.True(loaded.IsOpened(Door));
        Assert.Equal(4, loadedItems.CountOf(Leather));
    }

    [Fact]
    public void AReferenceAScriptPutInAContainerIsStillThereAfterReload()
    {
        var ledger = new ContainerLedger();
        ledger.HeldReferences[Pickup] = (Chest, Leather, 2);

        var (loaded, _) = Reload(ledger, new PlayerItems());

        Assert.Equal((Chest, Leather, 2), loaded.HeldReferences[Pickup.ToLowerInvariant()]);
        var (empty, _) = Reload(new ContainerLedger(), new PlayerItems());
        Assert.Empty(empty.HeldReferences);
    }

    [Fact]
    public void AReferenceTakenOutByHandIsNotRevivedByALaterItemOfTheSameKind()
    {
        var ledger = new ContainerLedger();
        var chest = ledger.Freeze(Chest, new[] { new InventoryStack(Leather, 1) });
        ledger.HeldReferences[Pickup] = (Chest, Leather, 1);

        Assert.True(chest.Transform(Leather, ItemState.Plain, ItemState.Plain.WithRank(1)));
        Assert.Single(ledger.HeldReferences);

        Assert.True(chest.Remove(Leather, 1));
        chest.Add(Leather, 1);
        Assert.Empty(ledger.HeldReferences);
    }

    [Fact]
    public void OpenContainerAndClosedDoorSurviveSaveAndReload()
    {
        var ledger = new ContainerLedger();
        ledger.SetOpened(Door, true);
        ledger.SetOpened(Chest, true);
        ledger.SetOpened(Door, false);

        var (loaded, _) = Reload(ledger, new PlayerItems());

        Assert.True(loaded.IsOpened(Chest.ToLowerInvariant()));
        Assert.False(loaded.IsOpened(Door));
        loaded.SetOpened(Chest, false);
        var (closed, _) = Reload(loaded, new PlayerItems());
        Assert.False(closed.IsOpened(Chest));
    }

    [Fact]
    public void ClosingADoorRemovesItFromTheSave()
    {
        var ledger = new ContainerLedger();
        ledger.SetOpened(Door, true);
        ledger.SetOpened(Door, false);
        Assert.Empty(ContainerStateSave.Sections(ledger, new PlayerItems()));
    }

    [Fact]
    public void ADoorThatStartsOpenStaysClosedAfterReloadOnceClosed()
    {
        var ledger = new ContainerLedger { OpenByDefault = key => key == Door };
        Assert.True(ledger.IsOpened(Door));
        Assert.False(ledger.IsOpened(Chest));
        Assert.Empty(ContainerStateSave.Sections(ledger, new PlayerItems()));

        ledger.SetOpened(Door, false);
        Assert.False(ledger.IsOpened(Door));
        var sections = ContainerStateSave.Sections(ledger, new PlayerItems());
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(sections, loaded, new PlayerItems());
        loaded.OpenByDefault = ledger.OpenByDefault;
        Assert.False(loaded.IsOpened(Door));

        loaded.SetOpened(Door, true);
        Assert.True(loaded.IsOpened(Door));
        Assert.Empty(loaded.Closed);
        loaded.SetOpened(Door, false);
        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), loaded, new PlayerItems());
        Assert.True(loaded.IsOpened(Door));
    }

    private sealed class LockedDoorReader : global::OpenCommonwealth.Services.Navigation.IRadicleDoorVerdictReader
    {
        public global::OpenCommonwealth.DoorVerdict Read(string doorFormKey, string? npcKey) => global::OpenCommonwealth.DoorVerdict.Blocked;
    }

    [Fact]
    public void AnOpenDoorIsPassableEvenWhenItsLockWouldBlockIt()
    {
        var ledger = new ContainerLedger { OpenByDefault = key => key == Door };
        var verdicts = new global::OpenCommonwealth.Services.Navigation.RadicleDoorVerdicts(new LockedDoorReader(), ledger);

        Assert.Equal(global::OpenCommonwealth.DoorVerdict.Passable, verdicts.DoorVerdictFor(Door, null));
        ledger.SetOpened(Door, false);
        Assert.Equal(global::OpenCommonwealth.DoorVerdict.Blocked, verdicts.DoorVerdictFor(Door, null));
    }

    [Fact]
    public void ACraftedItemIsInThePlayerStockAfterReload()
    {
        var reader = new FakeRecordReader();
        reader.Add(Stim, "ALCH", name: "Stimpak");
        reader.Add(Leather, "MISC", name: "Leather");
        reader.Add("000D01:Fallout4.esm", "KYWD", "WorkshopRecipeFilterChemsHealing");
        reader.AddRecipe("000E01:Fallout4.esm", Stim, "000A01:Fallout4.esm", ["000D01:Fallout4.esm"], (Leather, 2));
        var items = new PlayerItems();
        items.Add(Leather, 5);
        var bench = new RecordBenchRecipes(reader, items, ["000A01:Fallout4.esm"], "Chem Station");
        Assert.True(bench.Craft("bench", "", "000E01:Fallout4.esm").Ok);

        var (_, loadedItems) = Reload(new ContainerLedger(), items);

        Assert.Equal(1, loadedItems.CountOf(Stim));
        Assert.Equal(3, loadedItems.CountOf(Leather));
    }

    [Fact]
    public void EquippedWeaponKeepsClipAndDrawnStateAndReserve()
    {
        var items = new PlayerItems();
        items.Add(Ammo, 20);
        items.Add(Gun, 1);
        var weapons = new WeaponController(items);
        weapons.Equip(Gun, Pistol, clip: 4);
        weapons.Draw();
        var ledger = new ContainerLedger { Weapon = weapons.Capture() };

        var (loaded, loadedItems) = Reload(ledger, items);
        var restored = new WeaponController(loadedItems);
        restored.Restore(loaded.Weapon, key => key == Gun ? Pistol : null);

        Assert.Equal(Gun, restored.WeaponKey);
        Assert.Equal(4, restored.Clip);
        Assert.True(restored.IsDrawn);
        Assert.Equal(20, restored.Reserve);
    }

    [Fact]
    public void AModdedWeaponKeepsItsInstanceState()
    {
        var state = new ItemState(["000AAA:Fallout4.esm"], 0.5, 2);
        var weapons = new WeaponController(new PlayerItems());
        weapons.Equip(Gun, Pistol, 3, state);
        var (loaded, _) = Reload(new ContainerLedger { Weapon = weapons.Capture() }, new PlayerItems());
        Assert.Equal(state, loaded.Weapon!.Item);
    }

    [Fact]
    public void ASheathedWeaponStaysSheathed()
    {
        var weapons = new WeaponController(new PlayerItems());
        weapons.Equip(Gun, Pistol, clip: 6);
        var (loaded, _) = Reload(new ContainerLedger { Weapon = weapons.Capture() }, new PlayerItems());
        var held = new PlayerItems();
        held.Add(Gun, 1);
        var restored = new WeaponController(held);
        restored.Restore(loaded.Weapon, _ => Pistol);
        Assert.Equal(WeaponState.Sheathed, restored.State);
    }

    [Fact]
    public void AWeaponWhoseRecordIsGoneRestoresAsNothingEquipped()
    {
        var restored = new WeaponController(new PlayerItems());
        restored.Equip("old", Pistol);
        restored.Restore(new WeaponSave(Gun, 3, true, ItemState.Plain), _ => null);
        Assert.Null(restored.WeaponKey);
        Assert.Equal(WeaponState.None, restored.State);
    }

    [Fact]
    public void PowerArmorOccupancyAndInstalledCoreSurvive()
    {
        var items = new PlayerItems();
        var store = items;
        items.Add(Core, 1);
        var session = Armor(store);
        var target = new ActivationTarget(Frame, "frame", "Furniture", new HashSet<string> { "furniture" });
        session.ActivateTarget(target);
        var frame = session.Occupied!;
        Assert.Equal(Core, frame.CoreKey);
        frame.CoreCharge = 0.75;
        var ledger = new ContainerLedger { PowerArmor = session.Capture() };

        var (loaded, loadedItems) = Reload(ledger, items);
        var restored = Armor(loadedItems);
        var entered = 0;
        restored.Entered += _ => entered++;
        restored.Restore(loaded.PowerArmor);

        Assert.True(restored.InArmor);
        Assert.Equal(1, entered);
        Assert.Equal(Frame, restored.Occupied!.RefKey);
        Assert.Equal(Core, restored.Occupied.CoreKey);
        Assert.Equal(0.75, restored.Occupied.CoreCharge);
        Assert.Equal(0, loadedItems.CountOf(Core));
    }

    [Fact]
    public void AnExitedFrameKeepsItsCoreWithoutOccupancy()
    {
        var store = new PlayerItems();
        store.Add(Core, 1);
        var session = Armor(store);
        session.ActivateTarget(new ActivationTarget(Frame, "frame", "Furniture", new HashSet<string>()));
        session.Occupied!.CoreCharge = 0.5;
        session.Exit();

        var (loaded, _) = Reload(new ContainerLedger { PowerArmor = session.Capture() }, new PlayerItems());
        var restored = Armor(new PlayerItems());
        restored.Restore(loaded.PowerArmor);

        Assert.False(restored.InArmor);
        Assert.Equal(Core, restored.Frame(Frame).CoreKey);
        Assert.Equal(0.5, restored.Frame(Frame).CoreCharge);
    }

    [Fact]
    public void LoadingASaveWithoutArmorExitsTheArmorTheSessionIsIn()
    {
        var session = Armor(new PlayerItems());
        session.ActivateTarget(new ActivationTarget(Frame, "frame", "Furniture", new HashSet<string>()));
        var exited = 0;
        session.Exited += _ => exited++;
        session.Restore(null);
        Assert.False(session.InArmor);
        Assert.Equal(1, exited);
    }

    [Fact]
    public void ASaveFromBeforeTheseKeysStillLoads()
    {
        var json = "{\"version\":1,\"player\":[{\"id\":\"" + Stim + "\",\"count\":2}],\"containers\":[]}";
        var ledger = new ContainerLedger();
        ledger.SetOpened(Door, true);
        var items = new PlayerItems();
        ContainerStateSave.Apply(new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(json) }, ledger, items);
        Assert.Equal(2, items.CountOf(Stim));
        Assert.False(ledger.IsOpened(Door));
        Assert.Null(ledger.Weapon);
        Assert.Null(ledger.PowerArmor);
    }

    [Theory]
    [InlineData("\"weapon\":{\"key\":\"w\",\"clip\":-1}")]
    [InlineData("\"weapon\":{\"clip\":1}")]
    [InlineData("\"opened\":[\"\"]")]
    [InlineData("\"taken\":{}")]
    [InlineData("\"powerArmor\":{\"occupied\":\"x\",\"frames\":[]}")]
    [InlineData("\"powerArmor\":{\"frames\":[{\"ref\":\"f\",\"charge\":\"high\"}]}")]
    [InlineData("\"worn\":{}")]
    [InlineData("\"worn\":[{\"id\":\"x\",\"count\":1}]")]
    [InlineData("\"worn\":[{\"id\":\"x\",\"count\":1,\"mask\":-1}]")]
    [InlineData("\"worn\":[{\"id\":\"x\",\"count\":1,\"mask\":\"a\"}]")]
    public void AMalformedInteractionRowLeavesTheLiveStateUntouched(string extra)
    {
        var json = "{\"version\":1,\"player\":[],\"containers\":[]," + extra + "}";
        var ledger = new ContainerLedger();
        ledger.SetOpened(Door, true);
        var items = new PlayerItems();
        items.Add(Stim, 1);
        Assert.Throws<FormatException>(() =>
            ContainerStateSave.Apply(new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(json) }, ledger, items));
        Assert.True(ledger.IsOpened(Door));
        Assert.Equal(1, items.CountOf(Stim));
    }

    [Theory]
    [InlineData("[0.5,1,1,1]")]
    [InlineData("[0.5,1,1,1,1,1,1]")]
    [InlineData("[]")]
    [InlineData("[0.5,\"x\",1,1,1,1]")]
    [InlineData("[0.5,null,1,1,1,1]")]
    [InlineData("[0.5,{},1,1,1,1]")]
    [InlineData("\"all\"")]
    public void AWrongLengthOrMalformedPartsArrayLoadsTheFrameWithFullPieces(string parts)
    {
        var json = "{\"version\":1,\"player\":[],\"containers\":[],\"powerArmor\":{\"occupied\":\"f\",\"frames\":[{\"ref\":\"f\",\"core\":\"" + Core + "\",\"charge\":0.4,\"parts\":" + parts + "}]}}";
        var ledger = new ContainerLedger();
        ContainerStateSave.Apply(new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(json) }, ledger, new PlayerItems());
        var restored = Armor(new PlayerItems());
        restored.Restore(ledger.PowerArmor);
        Assert.Equal("f", restored.Occupied!.RefKey);
        Assert.Equal(0.4, restored.Occupied.CoreCharge);
        Assert.Equal(6, restored.Occupied.Parts.Count);
        Assert.All(restored.Occupied.Parts, p => Assert.Equal(1, p.Condition));
    }

    [Fact]
    public void AWellFormedPartsArrayRestoresItsConditionsAndClampsOutOfRangeValues()
    {
        var json = "{\"version\":1,\"player\":[],\"containers\":[],\"powerArmor\":{\"frames\":[{\"ref\":\"f\",\"charge\":1,\"parts\":[0.5,-1,7,0,1,-5]}]}}";
        var ledger = new ContainerLedger();
        ContainerStateSave.Apply(new Dictionary<string, byte[]> { [ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(json) }, ledger, new PlayerItems());
        var restored = Armor(new PlayerItems());
        restored.Restore(ledger.PowerArmor);
        var frame = restored.Frame("f");
        Assert.Equal(0.5, frame.ConditionOf((PowerArmorPartId)0));
        Assert.Null(frame.ConditionOf((PowerArmorPartId)1));
        Assert.Equal(1, frame.ConditionOf((PowerArmorPartId)2));
        Assert.Equal(0, frame.ConditionOf((PowerArmorPartId)3));
        Assert.Null(frame.ConditionOf((PowerArmorPartId)5));
    }

    [Fact]
    public void PickedUpArmorStaysWornWithItsStateAndSlotsAfterASaveAndLoad()
    {
        var state = new ItemState(["000AAA:Fallout4.esm"], 0.5, 1);
        var items = new PlayerItems();
        var pickup = new ItemPickup(items, _ => true, _ => { });
        pickup.ActivateTarget(new ActivationTarget("000A05:Fallout4.esm", Leather, "Armor", new HashSet<string>(), 1));
        items.Transform(Leather, ItemState.Plain, state);
        var equipment = new PlayerEquipment();
        equipment.Wear(Leather, state, 0b101);

        var (loaded, loadedItems) = Reload(new ContainerLedger { Armor = equipment.Armor.ToArray() }, items);
        var restored = new PlayerEquipment();
        restored.Restore(loaded.Armor, loadedItems);

        Assert.Equal([new EquippedArmor(Leather, state, 0b101)], restored.Armor);
        Assert.True(restored.IsEquipped(Leather, state));
        Assert.Equal(1, loadedItems.CountOf(Leather, state));
    }

    [Fact]
    public void ArmorChangedFiresOncePerRealChangeAndNotForANoOp()
    {
        var held = new PlayerItems();
        held.Add(Leather, 1);
        held.Add(Stim, 1);
        var equipment = new PlayerEquipment();
        var fired = 0;
        equipment.ArmorChanged += () => fired++;

        equipment.Wear(Leather, ItemState.Plain, 0b011);
        Assert.Equal(1, fired);
        equipment.Wear(Leather, ItemState.Plain, 0b011);
        Assert.Equal(1, fired);
        equipment.Wear(Stim, ItemState.Plain, 0b010);
        Assert.Equal(2, fired);
        Assert.False(equipment.Remove(Leather));
        Assert.Equal(2, fired);
        equipment.SetWeapon("000D01:Fallout4.esm", ItemState.Plain);
        equipment.ClearWeapon();
        equipment.Reconcile(held);
        Assert.Equal(2, fired);
        Assert.True(equipment.Remove(Stim));
        Assert.Equal(3, fired);
        equipment.Clear();
        Assert.Equal(3, fired);
    }

    [Fact]
    public void ArmorChangedFiresOnceForARestoreThatChangesWhatIsWornAndNotForOneThatDoesNot()
    {
        var held = new PlayerItems();
        held.Add(Leather, 1);
        held.Add(Stim, 1);
        var equipment = new PlayerEquipment();
        var fired = 0;
        equipment.ArmorChanged += () => fired++;
        EquippedArmor[] worn = [new EquippedArmor(Leather, ItemState.Plain, 1), new EquippedArmor(Stim, ItemState.Plain, 2)];

        equipment.Restore(worn, held);
        Assert.Equal(1, fired);
        equipment.Restore(worn, held);
        Assert.Equal(1, fired);
        equipment.Restore([], held);
        Assert.Equal(2, fired);
        equipment.Restore([], held);
        Assert.Equal(2, fired);

        equipment.Restore(worn, held);
        held.Remove(Stim, 1);
        equipment.Reconcile(held);
        Assert.Equal(4, fired);
        equipment.Clear();
        Assert.Equal(5, fired);
    }

    [Fact]
    public void RestoringWornArmorDropsPiecesThePlayerNoLongerHolds()
    {
        var held = new PlayerItems();
        held.Add(Leather, 1);
        var restored = new PlayerEquipment();
        restored.Restore([new EquippedArmor(Leather, ItemState.Plain, 1), new EquippedArmor(Stim, ItemState.Plain, 2)], held);
        Assert.Equal([new EquippedArmor(Leather, ItemState.Plain, 1)], restored.Armor);
    }

    [Fact]
    public void LoadingASaveWithoutWornArmorUndressesThePlayer()
    {
        var held = new PlayerItems();
        held.Add(Leather, 1);
        var equipment = new PlayerEquipment();
        equipment.Wear(Leather, ItemState.Plain, 1);
        var ledger = new ContainerLedger { Armor = equipment.Armor.ToArray() };
        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), ledger, new PlayerItems());
        held.Add(Leather, 1);
        equipment.Restore(ledger.Armor, held);
        Assert.Empty(ledger.Armor);
        Assert.Empty(equipment.Armor);
    }

    [Fact]
    public void WornArmorAloneKeepsTheLedgerNonEmptyAndOverlappingSlotsDisplace()
    {
        var ledger = new ContainerLedger { Armor = [new EquippedArmor(Leather, ItemState.Plain, 1)] };
        Assert.False(ledger.IsEmpty);
        Assert.NotEmpty(ContainerStateSave.Sections(ledger, new PlayerItems()));
        var held = new PlayerItems();
        held.Add(Leather, 1);
        held.Add(Stim, 1);
        var equipment = new PlayerEquipment();
        equipment.Restore([new EquippedArmor(Leather, ItemState.Plain, 0b011), new EquippedArmor(Stim, ItemState.Plain, 0b010)], held);
        Assert.Equal([new EquippedArmor(Stim, ItemState.Plain, 0b010)], equipment.Armor);
    }

    [Fact]
    public void LoadingASaveWithNoSectionClearsEverything()
    {
        var ledger = new ContainerLedger { Weapon = new WeaponSave(Gun, 1, false, ItemState.Plain) };
        ledger.SetOpened(Door, true);
        ledger.MarkTaken(Pickup);
        var items = new PlayerItems();
        items.Add(Stim, 1);
        ContainerStateSave.Apply(new Dictionary<string, byte[]>(), ledger, items);
        Assert.True(ledger.IsEmpty);
        Assert.Empty(items.Stacks);
    }
}

public sealed class SaveLoadArtTests
{
    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes(
        "$CONFIRM\tConfirm\n$DELETE\tDelete\n$CANCEL\tCancel\n$[NEW SAVE]\tNew save\n"));

    private static readonly SwfTranslations Flags = SwfTranslations.Parse(Encoding.UTF8.GetBytes(
        "$SAVE CORRUPT\tSave corrupt\n$SAVE OBSOLETE\tSave obsolete\n$SELECT\tSelect\n$BACK\tBack\n$SELECT CHARACTER\tSelect character\n$CONFIRM\tConfirm\n$DELETE\tDelete\n$CANCEL\tCancel\n"));

    private static SaveSlotInfo Slot(string id, string location = "Sanctuary Hills", string character = "Nate", double minutes = 185) =>
        new(id, "name " + id, character, 10, TimeSpan.FromMinutes(minutes), location, DateTimeOffset.UnixEpoch, "");

    private static SaveLoadFrame Frame(IReadOnlyList<SaveSlotInfo?> entries, int selected, int first = 0, bool controller = false, SaveSlotInfo? detail = null) =>
        new(entries, selected, first, controller, detail);

    private static IEnumerable<SwfSpriteText> Labels(SwfBindings b) => b.Sprites.Where(s => s.Label is not null).Select(s => s.Label!);

    [Theory]
    [InlineData(30, 30)]
    [InlineData(31, 30)]
    [InlineData(80, 30)]
    public void A_location_longer_than_thirty_characters_keeps_twenty_seven_and_an_ellipsis(int length, int shown)
    {
        var text = SaveLoadArt.Truncate(new string('a', length), SaveLoadArt.MaxLocation);

        Assert.Equal(shown, text.Length);
        Assert.Equal(length > 30, text.EndsWith("..."));
    }

    [Fact]
    public void A_player_name_longer_than_twenty_characters_keeps_seventeen_and_an_ellipsis()
    {
        Assert.Equal(new string('n', 17) + "...", SaveLoadArt.Truncate(new string('n', 21), SaveLoadArt.MaxPlayer));
        Assert.Equal(new string('n', 20), SaveLoadArt.Truncate(new string('n', 20), SaveLoadArt.MaxPlayer));
    }

    [Theory]
    [InlineData(185, "3h 5m")]
    [InlineData(59, "0h 59m")]
    [InlineData(1440 + 125, "1d 2h 5m")]
    [InlineData(25 * 1440, "25d 0h 0m")]
    public void Play_time_omits_the_day_part_only_when_it_is_zero(int minutes, string expected) =>
        Assert.Equal(expected, SaveLoadArt.PlayTime(TimeSpan.FromMinutes(minutes)));

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_zero_play_time_draws_no_time_text(int seconds) =>
        Assert.Equal("", SaveLoadArt.PlayTime(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void A_row_without_play_time_has_no_time_label_and_a_full_width_location()
    {
        var b = SaveLoadArt.Build(Frame(new SaveSlotInfo?[] { Slot("a", "Home", minutes: 0) }, 0), Words).Bindings;

        var label = Assert.Single(Labels(b));
        Assert.Equal(SaveLoadArt.LocationWidth + SaveLoadArt.TimeWidth, label.Width);
        Assert.Equal("", SaveLoadArt.Build(Frame(new SaveSlotInfo?[] { Slot("a", minutes: 0) }, 0, detail: Slot("a", minutes: 0)), Words).Bindings.Text[SaveLoadArt.TimeField]);
    }

    [Fact]
    public void A_known_play_time_under_a_minute_still_draws_zero_hours() =>
        Assert.Equal("0h 0m", SaveLoadArt.PlayTime(TimeSpan.FromSeconds(30)));

    [Fact]
    public void A_save_without_a_location_draws_an_empty_row_and_a_new_save_row_uses_its_key()
    {
        var slot = Slot("a", location: "") with { Kind = SaveKind.Quick };

        Assert.Equal("", SaveLoadArt.RowText(slot, Words));
        Assert.Equal("New save", SaveLoadArt.RowText(null, Words));
        Assert.Equal("[NEW SAVE]", SaveLoadArt.RowText(null, SwfTranslations.Empty));
    }

    [Fact]
    public void Three_rows_are_drawn_with_the_selected_one_on_a_white_bar_in_black_text()
    {
        var entries = new SaveSlotInfo?[] { Slot("a", "One"), Slot("b", "Two"), Slot("c", "Three"), Slot("d", "Four") };

        var (b, first) = SaveLoadArt.Build(Frame(entries, 1), Words);

        Assert.Equal(0, first);
        var bar = Assert.Single(b.Sprites, s => s.Bar is not null);
        Assert.Equal(SaveLoadArt.Rows, bar.Parent);
        Assert.Equal(SaveLoadArt.RowTop + SaveLoadArt.RowPitch, bar.Y, 6);
        Assert.Equal(SaveLoadArt.RowWidth, bar.Bar!.Width);
        Assert.Equal(new[] { "One", "Two", "Three" }, Labels(b).Where(l => l.Align == SwfAlign.Left).Select(l => l.Text));
        Assert.Equal(new[] { SaveLoadArt.Rest, SaveLoadArt.Selected, SaveLoadArt.Rest }, Labels(b).Where(l => l.Align == SwfAlign.Left).Select(l => l.Rgb));
        Assert.Equal(new[] { SaveLoadArt.Rest, SaveLoadArt.Selected, SaveLoadArt.Rest }, Labels(b).Where(l => l.Align == SwfAlign.Right).Select(l => l.Rgb));
    }

    [Fact]
    public void Selecting_past_the_third_row_scrolls_the_window()
    {
        var entries = Enumerable.Range(0, 6).Select(i => (SaveSlotInfo?)Slot("s" + i, "L" + i)).ToArray();

        var (b, first) = SaveLoadArt.Build(Frame(entries, 4), Words);

        Assert.Equal(2, first);
        Assert.Equal(new[] { "L2", "L3", "L4" }, Labels(b).Where(l => l.Align == SwfAlign.Left).Select(l => l.Text));
        Assert.Equal(SaveLoadArt.RowTop + 2 * SaveLoadArt.RowPitch, Assert.Single(b.Sprites, s => s.Bar is not null).Y, 6);
        Assert.Equal(1, SaveLoadArt.Build(Frame(entries, 2, 1), Words).First);
    }

    [Fact]
    public void The_new_save_row_has_no_play_time_so_its_text_takes_the_whole_row()
    {
        var entries = new SaveSlotInfo?[] { null, Slot("a") };

        var (b, _) = SaveLoadArt.Build(Frame(entries, 0), Words);

        var names = Labels(b).Where(l => l.Align == SwfAlign.Left).ToList();
        Assert.Equal(SaveLoadArt.LocationWidth + SaveLoadArt.TimeWidth, names[0].Width);
        Assert.Equal(SaveLoadArt.LocationWidth, names[1].Width);
        Assert.Single(Labels(b), l => l.Align == SwfAlign.Right && l.Text == "3h 5m");
    }

    [Fact]
    public void The_detail_fields_stay_blank_until_a_slot_is_shown_then_carry_the_truncated_texts()
    {
        var entries = new SaveSlotInfo?[] { Slot("a", new string('L', 40), new string('C', 25)) };

        var blank = SaveLoadArt.Build(Frame(entries, 0), Words).Bindings;
        var shown = SaveLoadArt.Build(Frame(entries, 0, detail: entries[0]), Words).Bindings;

        Assert.All(new[] { SaveLoadArt.PlayerField, SaveLoadArt.LocationField, SaveLoadArt.TimeField }, path => Assert.Equal("", blank.Text[path]));
        Assert.Equal(new string('C', 17) + "...", shown.Text[SaveLoadArt.PlayerField]);
        Assert.Equal(new string('L', 27) + "...", shown.Text[SaveLoadArt.LocationField]);
        Assert.Equal("3h 5m", shown.Text[SaveLoadArt.TimeField]);
    }

    [Fact]
    public void Only_the_save_load_panel_its_backdrop_and_the_hint_bar_are_shown_over_the_shared_movie()
    {
        var b = SaveLoadArt.Build(Frame(new SaveSlotInfo?[] { Slot("a") }, 0), Words).Bindings;

        foreach (var panel in MainMenuArt.Panels.Where(p => p is not ("SaveLoadHolder_mc" or "BackgroundAndBrackets_mc" or "ButtonHintBar_mc")))
            Assert.Contains(MainMenuArt.Root + panel, b.Hide);
        Assert.Contains(MainMenuArt.Panel, b.Hide);
        Assert.Contains(MainMenuArt.Root + MainMenuArt.Logo, b.Hide);
        Assert.Contains(SaveLoadArt.Backdrop + "/DLCPanelBrackets_mc", b.Hide);
        Assert.Contains(SaveLoadArt.Panel + "/LevelText_tf", b.Hide);
        Assert.Contains(SaveLoadArt.Panel + "/ModsLoaded_tf", b.Hide);
        foreach (var path in new[] { SaveLoadArt.Holder, SaveLoadArt.Panel, SaveLoadArt.Rows, SaveLoadArt.Backdrop, SaveLoadArt.Background, SaveLoadArt.Brackets, SaveLoadArt.HintBar })
        {
            Assert.Contains(path, b.Show);
            Assert.DoesNotContain(path, b.Hide);
        }
    }

    [Fact]
    public void The_keyboard_bar_offers_confirm_delete_and_cancel_in_that_order()
    {
        var hints = SaveLoadArt.Hints(Words, false);

        Assert.Equal(new[] { "Enter:Confirm", "X:Delete", "Esc:Cancel" }, hints.Select(h => h.Key + ":" + h.Text));
        Assert.All(hints, h => Assert.Equal(SwfHintBars.NoGlyph, h.Glyph));
    }

    [Fact]
    public void The_controller_bar_drops_confirm_and_uses_the_pad_glyphs()
    {
        var hints = SaveLoadArt.Hints(Words, true);

        Assert.Equal(new[] { "Delete", "Cancel" }, hints.Select(h => h.Text));
        Assert.Equal(new[] { SwfHintBars.PadGlyph(MenuPadButton.X), SwfHintBars.PadGlyph(MenuPadButton.B) }, hints.Select(h => h.Glyph));
    }

    [Theory]
    [InlineData(1920d, 1080d)]
    [InlineData(1000d, 1000d)]
    [InlineData(2000d, 500d)]
    public void The_screenshot_is_as_wide_as_the_sizer_and_centred_vertically_on_it(double width, double height)
    {
        var (x, y, w, h) = SaveLoadArt.ScreenshotRect(width, height);

        Assert.Equal(0d, x);
        Assert.Equal(SaveLoadArt.SizerWidth, w, 6);
        Assert.Equal(SaveLoadArt.SizerWidth * height / width, h, 6);
        Assert.Equal(SaveLoadArt.SizerHeight / 2, y + h / 2, 6);
    }

    [Theory]
    [InlineData(10d, 4d, -1)]
    [InlineData(10d, 5d, 0)]
    [InlineData(10d, 30.9d, 0)]
    [InlineData(10d, 31.5d, -1)]
    [InlineData(10d, 33d, 1)]
    [InlineData(10d, 5 + 2 * 27.7 + 1d, 2)]
    [InlineData(10d, 5 + 3 * 27.7 + 1d, -1)]
    [InlineData(-1d, 10d, -1)]
    [InlineData(330d, 10d, -1)]
    public void A_point_in_the_list_clip_maps_to_a_visible_row_or_none(double x, double y, int expected) =>
        Assert.Equal(expected, SaveLoadArt.RowAt(x, y));

    [Fact]
    public void The_load_view_lists_the_visible_slots_for_the_art()
    {
        var store = new InMemorySaveStore(new[] { Slot("a"), Slot("b") with { Timestamp = DateTimeOffset.UnixEpoch.AddDays(1) } }, () => DateTimeOffset.UnixEpoch);

        var view = new SaveSlotListView(new SaveSlotListModel(store));

        Assert.Equal(new[] { "b", "a" }, view.Slots.Select(s => s.Id));
    }

    [Fact]
    public void The_save_controller_says_which_confirmation_it_is_waiting_on()
    {
        var store = new InMemorySaveStore(new[] { Slot("a") }, () => DateTimeOffset.UnixEpoch);
        var ctrl = new SaveListController(store, store, new SettableCanSave());
        ctrl.Handle(MenuInputAction.Down);

        ctrl.Handle(MenuInputAction.Accept);
        var overwriting = (ctrl.IsConfirming, ctrl.IsConfirmingDelete);
        ctrl.Handle(MenuInputAction.Back);
        ctrl.Handle(MenuInputAction.Compare);
        var deleting = (ctrl.IsConfirming, ctrl.IsConfirmingDelete);

        Assert.Equal((true, false), overwriting);
        Assert.Equal((true, true), deleting);
    }

    [Theory]
    [InlineData(SaveHealth.Corrupt, "Save corrupt", "", "")]
    [InlineData(SaveHealth.Obsolete, "Save obsolete", "", "")]
    [InlineData(SaveHealth.Ok, "Nate", "Sanctuary Hills", "3h 5m")]
    public void A_corrupt_or_obsolete_save_shows_its_flag_in_place_of_the_character_and_drops_the_other_facts(SaveHealth health, string player, string location, string time)
    {
        var slot = Slot("a");

        var b = SaveLoadArt.Build(Frame(new SaveSlotInfo?[] { slot }, 0, detail: slot) with { Health = health }, Flags).Bindings;

        Assert.Equal(player, b.Text[SaveLoadArt.PlayerField]);
        Assert.Equal(location, b.Text[SaveLoadArt.LocationField]);
        Assert.Equal(time, b.Text[SaveLoadArt.TimeField]);
    }

    [Fact]
    public void The_named_characters_list_each_name_once_sorted_and_skips_saves_without_one()
    {
        var store = new InMemorySaveStore(new[] { Slot("a", character: "nate"), Slot("b", character: "Ann"), Slot("c", character: "nate"), Slot("d", character: "") }, () => DateTimeOffset.UnixEpoch);

        Assert.Equal(new[] { "Ann", "nate" }, new SaveSlotListModel(store).NamedCharacters);
    }

    [Fact]
    public void Picking_a_character_filters_by_its_position_so_a_name_like_a_tab_label_still_works()
    {
        var store = new InMemorySaveStore(new[] { Slot("a", character: "All"), Slot("b", character: "Ann"), Slot("c", character: "") }, () => DateTimeOffset.UnixEpoch);
        var view = new SaveSlotListView(new SaveSlotListModel(store));

        view.SelectCharacter(0);

        Assert.Equal("All", view.CurrentCharacter);
        Assert.Equal(new[] { "a" }, view.Slots.Select(slot => slot.Id));
        Assert.Equal(2, view.TabIndex);
        view.SelectCharacter(5);
        Assert.Equal("All", view.CurrentCharacter);
    }

    [Fact]
    public void Character_select_draws_the_names_as_rows_without_play_time_and_blanks_the_detail()
    {
        var slot = Slot("a");
        var frame = Frame(new SaveSlotInfo?[] { slot }, 1) with { Characters = new[] { "Ann", "Nate" } };

        var (b, _) = SaveLoadArt.Build(frame, Flags);

        Assert.Equal(new[] { "Ann", "Nate" }, Labels(b).Where(l => l.Align == SwfAlign.Left).Select(l => l.Text));
        Assert.DoesNotContain(Labels(b), l => l.Align == SwfAlign.Right);
        Assert.Equal(SaveLoadArt.RowTop + SaveLoadArt.RowPitch, Assert.Single(b.Sprites, s => s.Bar is not null).Y, 6);
        Assert.All(new[] { SaveLoadArt.PlayerField, SaveLoadArt.LocationField, SaveLoadArt.TimeField }, path => Assert.Equal("", b.Text[path]));
    }

    [Fact]
    public void The_bar_offers_select_character_on_t_only_when_there_is_one_to_pick_and_select_and_back_while_picking()
    {
        Assert.Equal(new[] { "Enter:Confirm", "X:Delete", "T:Select character", "Esc:Cancel" }, SaveLoadArt.Hints(Flags, false, canPick: true).Select(h => h.Key + ":" + h.Text));
        Assert.Equal(new[] { "Enter:Confirm", "X:Delete", "Esc:Cancel" }, SaveLoadArt.Hints(Flags, false).Select(h => h.Key + ":" + h.Text));
        Assert.Equal(new[] { "Enter:Select", "Esc:Back" }, SaveLoadArt.Hints(Flags, false, canPick: true, picking: true).Select(h => h.Key + ":" + h.Text));
        Assert.Contains(SaveLoadArt.Hints(Flags, true, canPick: true), h => h.Glyph == SwfHintBars.PadGlyph(MenuPadButton.Y));
    }

    [Fact]
    public void The_header_probe_tells_obsolete_from_corrupt_without_reading_the_whole_save()
    {
        var good = GeSaveContainer.Write(new Dictionary<string, byte[]>());
        var newer = (byte[])good.Clone();
        newer[4] = (byte)(GeSaveContainer.CurrentVersion + 1);
        var older = (byte[])good.Clone();
        older[4] = 0;
        var foreign = (byte[])good.Clone();
        foreign[0] = (byte)'X';

        Assert.Equal(40, good.Length);
        Assert.Equal(GeSaveStatus.Ok, GeSaveContainer.ProbeHeader(good.AsSpan(0, 8), 40));
        Assert.Equal(GeSaveStatus.Corrupt, GeSaveContainer.ProbeHeader(good.AsSpan(0, 8), 39));
        Assert.Equal(GeSaveStatus.Ok, GeSaveContainer.ProbeHeader(good.AsSpan(0, 8), GeSaveContainer.MaxFileBytes));
        Assert.Equal(GeSaveStatus.Corrupt, GeSaveContainer.ProbeHeader(good.AsSpan(0, 8), GeSaveContainer.MaxFileBytes + 1L));
        Assert.Equal(GeSaveStatus.UnsupportedVersion, GeSaveContainer.ProbeHeader(newer.AsSpan(0, 8), 40));
        Assert.Equal(GeSaveStatus.Corrupt, GeSaveContainer.ProbeHeader(older.AsSpan(0, 8), 40));
        Assert.Equal(GeSaveStatus.Corrupt, GeSaveContainer.ProbeHeader(foreign.AsSpan(0, 8), 40));
        Assert.Equal(GeSaveStatus.Corrupt, GeSaveContainer.ProbeHeader(good.AsSpan(0, 4), 40));
    }
}

public class SaveSlotTextTests
{
    static SaveSlotInfo Slot(string name = "n", string character = "c", int level = 1, TimeSpan? playtime = null,
                             string location = "", SaveKind kind = SaveKind.Manual) =>
        new("id", name, character, level, playtime ?? TimeSpan.Zero, location, DateTimeOffset.MinValue, "", kind);

    [Theory]
    [InlineData(0, "0m")]
    [InlineData(59.999, "0m")]
    [InlineData(60, "1m")]
    [InlineData(300, "5m")]
    [InlineData(3599, "59m")]
    [InlineData(3600, "1h 00m")]
    [InlineData(3660, "1h 01m")]
    [InlineData(86399, "23h 59m")]
    [InlineData(86400, "1d 0h 00m")]
    [InlineData(90000, "1d 1h 00m")]
    [InlineData(907800, "10d 12h 10m")]
    public void Playtime_floors_to_whole_minutes_and_pads_minutes_only_after_hours(double seconds, string expected)
    {
        Assert.Equal(expected, SaveSlotText.Playtime(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Playtime_never_goes_negative()
    {
        Assert.Equal("0m", SaveSlotText.Playtime(TimeSpan.FromSeconds(-30)));
        Assert.Equal("0m", SaveSlotText.Playtime(TimeSpan.MinValue));
    }

    [Fact]
    public void A_timestamp_is_shown_in_its_own_offset_with_zero_padded_fields()
    {
        Assert.Equal("2026-01-02 03:04", SaveSlotText.Timestamp(new DateTimeOffset(2026, 1, 2, 3, 4, 59, TimeSpan.Zero)));
        Assert.Equal("2026-12-31 23:59", SaveSlotText.Timestamp(new DateTimeOffset(2026, 12, 31, 23, 59, 0, TimeSpan.FromHours(5))));
        Assert.Equal("Unknown date", SaveSlotText.Timestamp(DateTimeOffset.MinValue));
    }

    [Theory]
    [InlineData("abcd", 4, "abcd")]
    [InlineData("abcde", 4, "abc…")]
    [InlineData("abc", 2, "a…")]
    [InlineData("ab", 2, "ab")]
    [InlineData("", 5, "")]
    public void Clip_keeps_text_that_fits_and_ends_longer_text_with_an_ellipsis_inside_the_limit(string text, int max, string expected)
    {
        Assert.Equal(expected, SaveSlotText.Clip(text, max));
    }

    [Fact]
    public void Location_clips_at_thirty_and_character_names_at_twenty_characters()
    {
        Assert.Equal(new string('L', 30), SaveSlotText.Location(Slot(location: new string('L', 30))));
        Assert.Equal(new string('L', 29) + "…", SaveSlotText.Location(Slot(location: new string('L', 31))));
        Assert.Equal(new string('N', 20), SaveSlotText.CharacterName(Slot(character: new string('N', 20))));
        Assert.Equal(new string('N', 19) + "…", SaveSlotText.CharacterName(Slot(character: new string('N', 21))));
        Assert.Equal("", SaveSlotText.CharacterName(Slot(character: "")));
    }

    [Fact]
    public void The_summary_lists_level_then_the_location_when_there_is_one_then_playtime()
    {
        Assert.Equal("Level 0, 0m", SaveSlotText.Summary(Slot(level: 0)));
        Assert.Equal("Level 3, Town, 1d 2h 03m", SaveSlotText.Summary(Slot(level: 3, playtime: TimeSpan.FromMinutes(1563), location: "Town")));
        Assert.Equal("Level 1234567, 5m", SaveSlotText.Summary(Slot(level: 1234567, playtime: TimeSpan.FromMinutes(5))));
    }

    [Theory]
    [InlineData(SaveKind.Manual, "Bridge")]
    [InlineData(SaveKind.Quick, "Quick: Bridge")]
    [InlineData(SaveKind.Auto, "Auto: Bridge")]
    [InlineData((SaveKind)9, "Bridge")]
    public void The_row_text_prefixes_quick_and_auto_saves_only(SaveKind kind, string expected)
    {
        Assert.Equal(expected, SaveSlotText.RowText(Slot(name: "Bridge", kind: kind)));
    }

    [Fact]
    public void The_row_detail_is_the_level_without_grouping_separators()
    {
        Assert.Equal("Lv 0", SaveSlotText.RowDetail(Slot(level: 0)));
        Assert.Equal("Lv 12", SaveSlotText.RowDetail(Slot(level: 12)));
        Assert.Equal("Lv 1234567", SaveSlotText.RowDetail(Slot(level: 1234567)));
    }
}

[Collection("TitleLoadHandoff")]
public class TitleLoadHandoffTests
{
    public TitleLoadHandoffTests() => TitleLoadHandoff.Clear();

    [Fact]
    public void Invalid_slots_are_not_armed()
    {
        Assert.False(TitleLoadHandoff.TryArm("../escape"));
        Assert.False(TitleLoadHandoff.IsArmed);
    }

    [Fact]
    public void A_valid_arm_is_consumed_once_with_directory()
    {
        string? loadedSlot = null;
        string? loadedDirectory = null;

        Assert.True(TitleLoadHandoff.TryArm("quicksave", "user://alt"));
        var result = TitleLoadHandoff.TryConsume((slot, directory) =>
        {
            loadedSlot = slot;
            loadedDirectory = directory;
            return true;
        });

        Assert.Equal("quicksave", loadedSlot);
        Assert.Equal("user://alt", loadedDirectory);
        Assert.True(result.HadPending);
        Assert.True(result.Applied);
        Assert.Equal("quicksave", result.Slot);
        Assert.Equal("user://alt", result.Directory);
        Assert.False(TitleLoadHandoff.IsArmed);
    }

    [Fact]
    public void A_failed_load_still_clears_the_pending_slot()
    {
        Assert.True(TitleLoadHandoff.TryArm("save_1"));
        var result = TitleLoadHandoff.TryConsume((_, _) => false);
        Assert.True(result.HadPending);
        Assert.False(result.Applied);
        Assert.False(TitleLoadHandoff.IsArmed);
    }

    [Fact]
    public void Abandon_if_armed_clears_without_consuming()
    {
        Assert.True(TitleLoadHandoff.TryArm("save_2"));
        TitleLoadHandoff.AbandonIfArmed();
        Assert.False(TitleLoadHandoff.IsArmed);
        var idle = TitleLoadHandoff.TryConsume((_, _) => true);
        Assert.False(idle.HadPending);
    }

    [Fact]
    public void Consumption_without_an_armed_slot_is_idle()
    {
        var result = TitleLoadHandoff.TryConsume((_, _) => throw new InvalidOperationException("should not run"));
        Assert.False(result.HadPending);
        Assert.False(result.Applied);
    }
}

[Collection("TitleLoadHandoff")]
public class TitleScreenRouteTests
{
    public TitleScreenRouteTests() => TitleLoadHandoff.Clear();

    [Fact]
    public void Nothing_armed_polls_idle_and_never_loads()
    {
        var calls = 0;
        Assert.Equal(TitleLoadPoll.Idle, TitleLoadHandoff.Poll(TitleLoadReadiness.Ready, (_, _) => { calls++; return true; }, out var slot));
        Assert.Null(slot);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void A_cold_start_load_waits_while_papyrus_loads_then_applies_once_ready()
    {
        var calls = 0;
        Assert.True(TitleLoadHandoff.TryArm("save_1"));
        for (var i = 0; i < 3; i++)
            Assert.Equal(TitleLoadPoll.Waiting, TitleLoadHandoff.Poll(TitleLoadReadiness.Loading, (_, _) => { calls++; return true; }, out _));
        Assert.True(TitleLoadHandoff.IsArmed);
        Assert.Equal(0, calls);
        Assert.Equal(TitleLoadPoll.Applied, TitleLoadHandoff.Poll(TitleLoadReadiness.Ready, (_, _) => { calls++; return true; }, out var slot));
        Assert.Equal("save_1", slot);
        Assert.Equal(1, calls);
        Assert.False(TitleLoadHandoff.IsArmed);
    }

    [Fact]
    public void A_papyrus_load_failure_fails_the_title_load_without_loading()
    {
        var calls = 0;
        Assert.True(TitleLoadHandoff.TryArm("save_2"));
        Assert.Equal(TitleLoadPoll.Failed, TitleLoadHandoff.Poll(TitleLoadReadiness.Failed, (_, _) => { calls++; return true; }, out var slot));
        Assert.Equal("save_2", slot);
        Assert.Equal(0, calls);
        Assert.False(TitleLoadHandoff.IsArmed);
    }

    [Fact]
    public void A_rejected_save_reports_failed_with_its_slot_and_is_not_retried()
    {
        Assert.True(TitleLoadHandoff.TryArm("save_3"));
        Assert.Equal(TitleLoadPoll.Failed, TitleLoadHandoff.Poll(TitleLoadReadiness.Ready, (_, _) => false, out var slot));
        Assert.Equal("save_3", slot);
        Assert.Equal(TitleLoadPoll.Idle, TitleLoadHandoff.Poll(TitleLoadReadiness.Ready, (_, _) => true, out _));
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;


public class DroppedItemSaveTests
{
    private const string Cell = "Cell:0001";
    private const string Rifle = "Rifle:Fallout4.esm";
    private static readonly ItemState Modded = new(["mod_a", "mod_b"], 0.5, 2);

    private static DroppedRef Place(DroppedItemStates store, ItemState state, string cell = Cell, int count = 1, double x = 1.5)
    {
        var drop = new DroppedRef(store.Remember(state), cell, Rifle, "Weapon", count, state, x, 2.25, -3, 0.75);
        store.Place(drop);
        return drop;
    }

    private static IReadOnlyDictionary<string, byte[]> Section(string json) =>
        new Dictionary<string, byte[]> { [DroppedItemStates.SectionName] = Encoding.UTF8.GetBytes(json) };

    [Fact]
    public void ARoundTripKeepsPoseCountCellAndInstanceState()
    {
        var store = new DroppedItemStates();
        var plain = Place(store, ItemState.Plain, count: 3);
        var modded = Place(store, Modded);

        var loaded = new DroppedItemStates();
        loaded.Apply(store.Sections());

        Assert.Equal(2, loaded.Placed.Count);
        Assert.Contains(plain, loaded.Placed);
        var back = Assert.Single(loaded.Placed, drop => drop.Token == modded.Token);
        Assert.Equal(Modded, back.State);
        Assert.Equal((Cell, Rifle, "Weapon", 1, 1.5, 2.25, -3.0, 0.75), (back.Cell, back.Id, back.BaseType, back.Count, back.X, back.Y, back.Z, back.Yaw));
    }

    [Fact]
    public void ALoadedModdedDropReturnsItsStateOnPickupAndLeavesTheRegistry()
    {
        var store = new DroppedItemStates();
        var modded = Place(store, Modded);
        var loaded = new DroppedItemStates();
        loaded.Apply(store.Sections());

        Assert.Equal(Modded, loaded.Take(modded.Token));

        Assert.True(loaded.IsEmpty);
        Assert.Empty(loaded.Sections());
    }

    [Fact]
    public void PickingUpAPlainDropRemovesItFromTheSavedSection()
    {
        var store = new DroppedItemStates();
        var plain = Place(store, ItemState.Plain);

        Assert.Null(store.Take(plain.Token));

        Assert.True(store.IsEmpty);
        Assert.Empty(store.Sections());
    }

    [Fact]
    public void AnEmptyRegistryWritesNoSectionAndASaveWithoutOneClearsTheRegistry()
    {
        var store = new DroppedItemStates();
        Assert.Empty(store.Sections());
        Place(store, ItemState.Plain);

        store.Apply(new Dictionary<string, byte[]>());

        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void TokensMintedAfterALoadNeverReuseASavedToken()
    {
        var store = new DroppedItemStates();
        Place(store, ItemState.Plain);
        var second = Place(store, ItemState.Plain);
        var loaded = new DroppedItemStates();
        loaded.Apply(store.Sections());

        var fresh = loaded.Remember(ItemState.Plain);

        Assert.NotEqual(second.Token, fresh);
        Assert.DoesNotContain(loaded.Placed, drop => drop.Token == fresh);
        Assert.True(string.CompareOrdinal(fresh, second.Token) > 0);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("[{\"token\":\"Built:000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Dropped:ZZ\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Dropped:00000001\",\"cell\":\"\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":0,\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":\"a\",\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":0,\"y\":0,\"z\":0}]")]
    [InlineData("[{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"condition\":2,\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":1e39,\"y\":0,\"z\":0,\"yaw\":0}]")]
    [InlineData("[{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"mods\":[\"a\",\"A\"],\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}]")]
    public void AMalformedSectionRefusesTheWholeSectionAndLeavesTheRegistryAlone(string json)
    {
        var store = new DroppedItemStates();
        var kept = Place(store, Modded);

        Assert.Throws<FormatException>(() => store.Apply(Section(json)));

        Assert.Equal(kept, Assert.Single(store.Placed));
        Assert.Equal(Modded, store.Take(kept.Token));
    }

    [Fact]
    public void ADuplicateTokenRefusesTheSectionEvenWhenEveryRowIsOtherwiseValid()
    {
        const string row = "{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":0,\"y\":0,\"z\":0,\"yaw\":0}";

        Assert.Throws<FormatException>(() => new DroppedItemStates().Apply(Section("[" + row + "," + row + "]")));
    }

    [Fact]
    public void ARowWithoutStateFieldsLoadsAsAPlainItem()
    {
        var store = new DroppedItemStates();

        store.Apply(Section("[{\"token\":\"Dropped:0000000A\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":2,\"x\":1,\"y\":2,\"z\":3,\"yaw\":4}]"));

        var drop = Assert.Single(store.Placed);
        Assert.True(drop.State.IsPlain);
        Assert.Equal(2, drop.Count);
        Assert.Equal("Dropped:0000000B", store.Remember(ItemState.Plain));
    }

    [Fact]
    public void APoseAtTheFloatLimitLoads()
    {
        var store = new DroppedItemStates();

        store.Apply(Section("[{\"token\":\"Dropped:00000001\",\"cell\":\"c\",\"id\":\"i\",\"type\":\"t\",\"count\":1,\"x\":3.4028234663852886e38,\"y\":0,\"z\":0,\"yaw\":0}]"));

        Assert.Equal((double)float.MaxValue, Assert.Single(store.Placed).X);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e39)]
    public void PlaceRefusesAPoseThatIsNotAFiniteFloat(double x)
    {
        var store = new DroppedItemStates();
        var drop = new DroppedRef("Dropped:00000001", Cell, Rifle, "Weapon", 1, ItemState.Plain, x, 0, 0, 0);

        Assert.Throws<ArgumentException>(() => store.Place(drop));

        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void ReconcileSpawnsSavedDropsOfTheCellMissingFromTheSceneAndFreesLiveOnesTheRegistryLost()
    {
        var store = new DroppedItemStates();
        var here = Place(store, ItemState.Plain);
        var alive = Place(store, ItemState.Plain);
        Place(store, ItemState.Plain, cell: "Cell:0002");

        var plan = store.Reconcile(Cell.ToLowerInvariant(), new[] { alive.Token, "Dropped:0000FFFF" });

        Assert.Equal(new[] { "Dropped:0000FFFF" }, plan.Free);
        Assert.Equal(new[] { here }, plan.Spawn);
    }

    [Fact]
    public void ReconcileWithNothingLiveRespawnsEveryDropOfTheCell()
    {
        var store = new DroppedItemStates();
        var one = Place(store, ItemState.Plain);
        var two = Place(store, Modded);

        var plan = store.Reconcile(Cell, Array.Empty<string>());

        Assert.Empty(plan.Free);
        Assert.Equal(new HashSet<DroppedRef> { one, two }, new HashSet<DroppedRef>(plan.Spawn));
    }

    [Fact]
    public void ClearEmptiesTheRegistryAndItsSectionButNeverReissuesATokenAndDropsTheKeptState()
    {
        var store = new DroppedItemStates();
        var first = Place(store, Modded);

        store.Clear();
        var second = Place(store, Modded);

        Assert.NotEqual(first.Token, second.Token);
        store.Clear();
        Assert.True(store.IsEmpty);
        Assert.Empty(store.Sections());
        Assert.Null(store.Take(first.Token));
        Assert.Null(store.Take(second.Token));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;


public class NamedSaveWriterTests
{
    static NamedSaveWriter Make(InMemorySaveStore saves, List<string> written, bool ok = true) =>
        new(saves, id => { written.Add(id); return ok; });

    [Fact]
    public void New_saves_take_the_first_free_number()
    {
        var saves = new InMemorySaveStore();
        saves.SaveNew();
        var written = new List<string>();

        Assert.True(Make(saves, written).SaveNew().Ok);

        Assert.Equal(new[] { "save_2" }, written);
    }

    [Fact]
    public void Quicksave_uses_the_quicksave_slot()
    {
        var written = new List<string>();
        Assert.True(Make(new InMemorySaveStore(), written).Quicksave().Ok);
        Assert.Equal(new[] { "quicksave" }, written);
    }

    [Fact]
    public void Overwrite_of_a_missing_slot_fails_without_writing()
    {
        var written = new List<string>();
        var result = Make(new InMemorySaveStore(), written).Overwrite("save_9");
        Assert.False(result.Ok);
        Assert.Equal(NamedSaveWriter.GoneText, result.Reason);
        Assert.Empty(written);
    }

    [Fact]
    public void Overwrite_of_an_existing_slot_writes_it()
    {
        var saves = new InMemorySaveStore();
        saves.SaveNew();
        var written = new List<string>();
        Assert.True(Make(saves, written).Overwrite("save_1").Ok);
        Assert.Equal(new[] { "save_1" }, written);
    }

    [Fact]
    public void A_failed_write_reports_the_standard_failure_text()
    {
        var result = Make(new InMemorySaveStore(), new List<string>(), ok: false).SaveNew();
        Assert.Equal(new OpenCommonwealth.Services.Ui.Menus.ActionResult(false, SaveListController.FailedText), result);
    }

    [Fact]
    public void An_io_error_is_reported_not_thrown()
    {
        var writer = new NamedSaveWriter(new InMemorySaveStore(), _ => throw new System.IO.IOException("disk"));
        Assert.False(writer.Quicksave().Ok);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services;
using Xunit;


public sealed class SaveGateTests
{
    [Fact]
    public void SaveIsAllowedWhenEveryConditionIsClear() =>
        Assert.Null(SaveGate.SaveRefusal(null, false));

    [Fact]
    public void SaveRefusesAFailedPapyrusBeforeALoadingOne() =>
        Assert.Equal("papyrus failed: boom", SaveGate.SaveRefusal("boom", true));

    [Fact]
    public void SaveRefusesWhilePapyrusLoads() =>
        Assert.Equal("papyrus not ready", SaveGate.SaveRefusal(null, true));

    [Fact]
    public void LoadIsAllowedWhenPapyrusIsReady() =>
        Assert.Null(SaveGate.LoadRefusal(null, false));

    [Fact]
    public void LoadRefusesAFailedPapyrusBeforeALoadingOne() =>
        Assert.Equal("papyrus failed: boom", SaveGate.LoadRefusal("boom", true));

    [Fact]
    public void LoadRefusesWhilePapyrusLoads() =>
        Assert.Equal("papyrus is still loading", SaveGate.LoadRefusal(null, true));

    [Fact]
    public void ASaveWithoutASessionCarriesOnlyTheSlotThatHadASession() =>
        Assert.True(SaveGate.CarriesSlotQuests(false, "quicksave", "quicksave"));

    [Fact]
    public void ASaveAfterNewGameOrAtStartDoesNotCarry() =>
        Assert.False(SaveGate.CarriesSlotQuests(false, null, "quicksave"));

    [Fact]
    public void ACarrySlotDoesNotApplyToAnotherSlot() =>
        Assert.False(SaveGate.CarriesSlotQuests(false, "quicksave", "slot2"));

    [Fact]
    public void ALiveSessionNeverCarries() =>
        Assert.False(SaveGate.CarriesSlotQuests(true, "quicksave", "quicksave"));

    [Fact]
    public void ANoSessionSaveToAnotherSlotIsRefusedWhenQuestsBelongElsewhere() =>
        Assert.Equal(
            "quest progress belongs to slot quicksave and no Papyrus session is running",
            SaveGate.OtherSlotQuestSaveRefusal("quicksave", "slot2"));

    [Fact]
    public void ANoSessionSaveToTheCarrySlotIsNotARefusal() =>
        Assert.Null(SaveGate.OtherSlotQuestSaveRefusal("quicksave", "quicksave"));
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;


public class SavePreviewDebounceTests
{
    [Fact]
    public void A_fresh_debounce_shows_nothing_and_has_nothing_pending()
    {
        var p = new SavePreviewDebounce();

        Assert.Equal(0.2, SavePreviewDebounce.DelaySeconds);
        Assert.Null(p.ShownId);
        Assert.False(p.Tick(5.0));
        Assert.False(p.Flush());
    }

    [Fact]
    public void The_preview_appears_exactly_at_the_delay_and_not_a_moment_before()
    {
        var early = new SavePreviewDebounce();
        early.Select("a");
        Assert.False(early.Tick(0.19999));
        Assert.Null(early.ShownId);

        var exact = new SavePreviewDebounce();
        exact.Select("a");
        Assert.False(exact.Tick(0.1));
        Assert.True(exact.Tick(0.1));
        Assert.Equal("a", exact.ShownId);

        var single = new SavePreviewDebounce();
        single.Select("a");
        Assert.True(single.Tick(5.0));
    }

    [Fact]
    public void Ticks_with_a_bad_delta_neither_show_the_preview_nor_count_towards_the_delay()
    {
        var p = new SavePreviewDebounce();
        p.Select("a");

        Assert.False(p.Tick(double.NaN));
        Assert.False(p.Tick(double.PositiveInfinity));
        Assert.False(p.Tick(double.NegativeInfinity));
        Assert.False(p.Tick(-1.0));
        Assert.False(p.Tick(0.0));
        Assert.Null(p.ShownId);

        Assert.False(p.Tick(0.1));
        Assert.True(p.Tick(0.1));
        Assert.Equal("a", p.ShownId);
    }

    [Fact]
    public void Selecting_another_id_or_the_same_pending_id_again_restarts_the_wait()
    {
        var other = new SavePreviewDebounce();
        other.Select("a");
        other.Tick(0.1);
        other.Select("b");
        Assert.False(other.Tick(0.1));
        Assert.True(other.Tick(0.1));
        Assert.Equal("b", other.ShownId);

        var same = new SavePreviewDebounce();
        same.Select("a");
        same.Tick(0.1);
        same.Select("a");
        Assert.False(same.Tick(0.1));
        Assert.True(same.Tick(0.1));
        Assert.Equal("a", same.ShownId);
    }

    [Fact]
    public void Selecting_nothing_while_a_preview_is_pending_drops_it()
    {
        var p = new SavePreviewDebounce();
        p.Select("a");

        p.Select(null);

        Assert.Null(p.ShownId);
        Assert.False(p.Tick(5.0));
        Assert.False(p.Flush());
    }

    [Fact]
    public void Moving_away_from_the_shown_preview_and_back_hides_it_until_the_delay_passes_again()
    {
        var p = new SavePreviewDebounce();
        p.Select("a");
        p.Flush();
        Assert.Equal("a", p.ShownId);

        p.Select("b");
        Assert.Null(p.ShownId);
        p.Select("a");

        Assert.Null(p.ShownId);
        Assert.True(p.Tick(0.2));
        Assert.Equal("a", p.ShownId);
    }

    [Fact]
    public void Once_shown_further_ticks_do_nothing_and_the_next_selection_waits_a_fresh_delay()
    {
        var p = new SavePreviewDebounce();
        p.Select("a");
        Assert.True(p.Tick(0.2));

        Assert.False(p.Tick(10.0));
        Assert.Equal("a", p.ShownId);

        p.Select("b");
        Assert.False(p.Tick(0.1));
        Assert.True(p.Tick(0.1));
        Assert.Equal("b", p.ShownId);
    }

    [Fact]
    public void Flush_shows_the_pending_id_without_waiting_and_a_later_tick_does_not_repeat_it()
    {
        var p = new SavePreviewDebounce();
        p.Select("a");

        Assert.True(p.Flush());
        Assert.Equal("a", p.ShownId);
        Assert.False(p.Tick(1.0));
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;


public sealed class TitleLoadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "title-load-" + Guid.NewGuid().ToString("N"));

    public TitleLoadTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static SaveSlotInfo Slot(string id, int day, SaveKind kind = SaveKind.Manual) =>
        new(id, id, "Nora", 3, TimeSpan.FromMinutes(20), "Sanctuary", new DateTimeOffset(2026, 11, day, 9, 0, 0, TimeSpan.Zero), "", kind);

    [Fact]
    public void NoSavesListsNothing()
    {
        Assert.Empty(TitleLoad.Newest(new InMemorySaveStore()));
    }

    [Fact]
    public void SavesListNewestFirst()
    {
        var store = new InMemorySaveStore(new[] { Slot("old", 1), Slot("autosave", 9, SaveKind.Auto), Slot("mid", 5) });

        Assert.Equal(new[] { "autosave", "mid", "old" }, TitleLoad.Newest(store).Select(slot => slot.Id));
    }

    [Fact]
    public void APendingLoadIsTakenOnce()
    {
        var load = new TitleLoad();
        load.Request("quicksave");

        Assert.Equal("quicksave", load.Pending);
        Assert.Equal("quicksave", load.Take());
        Assert.Null(load.Pending);
        Assert.Null(load.Take());
    }

    [Fact]
    public void ReturningToTheTitleDropsAStaleRequestSoANewGameDoesNotLoadIt()
    {
        var load = new TitleLoad();
        load.Request("autosave");

        Assert.Null(load.Arrive());
        Assert.Null(load.Pending);
    }

    [Fact]
    public void ARefusedLoadClearsThePendingSlotAndLeavesOneNoticeForTheTitle()
    {
        var load = new TitleLoad();
        load.Request("slot1");
        load.Refuse("slot1", "the save was refused");

        Assert.Null(load.Pending);
        Assert.Equal("Could not load slot1: the save was refused.", load.Arrive());
        Assert.Null(load.Arrive());
    }

    [Fact]
    public void ANewRequestClearsAnOldNotice()
    {
        var load = new TitleLoad();
        load.Refuse("slot1", "damaged");
        load.Request("slot2");

        Assert.Null(load.Arrive());
    }

    [Theory]
    [InlineData(false, 0.0, ScriptWait.Ready)]
    [InlineData(false, 500.0, ScriptWait.Ready)]
    [InlineData(true, 0.0, ScriptWait.Waiting)]
    [InlineData(true, 119.9, ScriptWait.Waiting)]
    [InlineData(true, 120.0, ScriptWait.TimedOut)]
    [InlineData(true, 300.0, ScriptWait.TimedOut)]
    public void ATitleLoadWaitsForScriptsUntilTheGiveUpDeadline(bool loading, double waited, ScriptWait expected) =>
        Assert.Equal(expected, TitleLoad.WaitForScripts(loading, waited, 120.0));

    public static IEnumerable<object?[]> BadFiles() => new[]
    {
        new object?[] { null, GeSaveStatus.Missing },
        new object?[] { Array.Empty<byte>(), GeSaveStatus.Corrupt },
        new object?[] { new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40 }, GeSaveStatus.Corrupt },
    };

    [Theory]
    [MemberData(nameof(BadFiles))]
    public void AMissingEmptyOrDamagedFileIsRefusedWithAReadableReason(byte[]? bytes, GeSaveStatus expected)
    {
        var path = Path.Combine(_dir, "slot1" + GeSaveContainer.Extension);
        if (bytes is not null) File.WriteAllBytes(path, bytes);

        var read = GeSaveContainer.ReadFile(path);

        Assert.Equal(expected, read.Status);
        Assert.NotEmpty(read.Message);
        Assert.StartsWith("Could not load slot1: ", TitleLoad.Refusal("slot1", read.Message));
    }

    [Fact]
    public void AGoodFilePassesTheTitleCheck()
    {
        var path = Path.Combine(_dir, "good" + GeSaveContainer.Extension);
        Assert.Null(GeSaveContainer.WriteFile(path, NpcActorSave.Pack(Array.Empty<NpcActorState>(), NpcActorSave.Codec)));

        var read = GeSaveContainer.ReadFile(path);
        Assert.Equal(GeSaveStatus.Ok, read.Status);
        var load = NpcActorSave.DecodeNpcActors(read, NpcActorSave.Codec);
        Assert.Equal(GeSaveStatus.Ok, load.Status);
        Assert.Empty(load.Message);
    }

    [Fact]
    public void ADamagedActorSectionIsRefusedWithAReadableReason()
    {
        var path = Path.Combine(_dir, "bad-actors" + GeSaveContainer.Extension);
        var bytes = GeSaveContainer.Write(new Dictionary<string, byte[]>
        {
            [NpcActorSave.Codec.SaveSectionName] = Encoding.UTF8.GetBytes("{ not json"),
        });
        Assert.Null(GeSaveContainer.WriteFile(path, bytes));

        var read = GeSaveContainer.ReadFile(path);
        Assert.Equal(GeSaveStatus.Ok, read.Status);
        var load = NpcActorSave.DecodeNpcActors(read, NpcActorSave.Codec);
        Assert.Equal(GeSaveStatus.Corrupt, load.Status);
        Assert.NotEmpty(load.Message);
        Assert.StartsWith("Could not load bad-actors: ", TitleLoad.Refusal("bad-actors", load.Message));
    }
}

public class SavePlayClockTests
{
    [Fact]
    public void Unknown_playtime_preserves_the_same_slot_without_stamping_unrelated_slots()
    {
        var clock = new SavePlayClock(1000);
        Assert.False(clock.Restore("user://saves/", "slotA", null, 2000));
        Assert.False(clock.IsKnown);

        Assert.Equal(TimeSpan.FromMinutes(12), clock.ResolveForWrite("user://saves", "slotA", 9000, () => TimeSpan.FromMinutes(12)));
        Assert.Equal(TimeSpan.Zero, clock.ResolveForWrite("user://saves", "slotB", 9000, () => TimeSpan.FromMinutes(45)));
    }

    [Fact]
    public void Restoring_positive_playtime_and_resetting_clear_unknown_slot_tracking()
    {
        var clock = new SavePlayClock(1000);
        Assert.False(clock.Restore("user://saves", "slotA", TimeSpan.Zero, 1500));

        Assert.True(clock.Restore("user://saves", "slotC", TimeSpan.FromSeconds(30), 2000));
        Assert.True(clock.IsKnown);
        Assert.Equal(TimeSpan.FromSeconds(35), clock.ResolveForWrite("user://saves", "slotA", 7000, () => TimeSpan.FromMinutes(99)));

        clock.Reset(10000);
        Assert.True(clock.IsKnown);
        Assert.Equal(TimeSpan.FromSeconds(2), clock.ResolveForWrite("user://saves", "slotB", 12000, () => TimeSpan.FromMinutes(5)));
    }
}
}
