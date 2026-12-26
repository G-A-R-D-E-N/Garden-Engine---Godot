using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using Radicle.Interop;
using Xunit;
using AliasKind = Radicle.Interop.Native.QuestAliasKind;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using FillType = Radicle.Interop.Native.QuestFillType;
using FormKey = Radicle.Interop.FormKey;
using ItemType = Radicle.Interop.Native.TerminalItemType;
using NameKind = Radicle.Interop.Native.NameKind;
using ParamKind = Radicle.Interop.Native.ConditionParamKind;
using QuestAliasResolver = OpenCommonwealth.Services.Ui.TextTags.QuestAliasResolver;
using QuestState = OpenCommonwealth.Services.Papyrus.Quest.QuestState;
using RadicleCtdaAdapter = OpenCommonwealth.Services.Papyrus.RadicleCtdaAdapter;
using Record = Radicle.Interop.Record;

namespace OpenCw.Ui.Tests
{

public class DialogsConfirmTests
{
    [Fact]
    public void Holding_to_the_end_completes_exactly_once()
    {
        var model = new HoldToConfirmModel(1.0);
        model.Press();

        Assert.False(model.Tick(0.5));
        Assert.Equal(0.5, model.Progress);
        Assert.Equal(HoldState.Holding, model.State);

        Assert.True(model.Tick(0.6));
        Assert.True(model.IsCompleted);
        Assert.Equal(1.0, model.Progress);

        Assert.False(model.Tick(1.0));
        Assert.False(model.Press());
    }

    [Fact]
    public void Releasing_early_resets_progress_and_the_next_hold_starts_from_zero()
    {
        var model = new HoldToConfirmModel(1.0);
        model.Press();
        model.Tick(0.9);

        model.Release();

        Assert.Equal(HoldState.Idle, model.State);
        Assert.Equal(0.0, model.Progress);

        model.Press();
        Assert.False(model.Tick(0.9));
        Assert.Equal(0.9, model.Progress, 6);
    }

    [Fact]
    public void Release_after_completion_does_not_undo_it()
    {
        var model = new HoldToConfirmModel(0.5);
        model.Press();
        model.Tick(1.0);

        model.Release();

        Assert.True(model.IsCompleted);
    }

    [Fact]
    public void Key_repeat_presses_while_holding_do_not_restart_the_timer()
    {
        var model = new HoldToConfirmModel(1.0);
        model.Press();
        model.Tick(0.6);

        model.Press();

        Assert.Equal(0.6, model.Progress, 6);
        Assert.True(model.Tick(0.5));
    }

    [Fact]
    public void Time_does_not_advance_unless_a_hold_is_in_progress_and_bad_deltas_are_ignored()
    {
        var model = new HoldToConfirmModel(1.0);

        Assert.False(model.Tick(5.0));
        Assert.Equal(HoldState.Idle, model.State);

        model.Press();
        Assert.False(model.Tick(double.NaN));
        Assert.False(model.Tick(-1.0));
        Assert.False(model.Tick(double.PositiveInfinity));
        Assert.Equal(0.0, model.Progress);
    }

    [Fact]
    public void One_oversized_tick_completes_once_with_progress_clamped_to_one()
    {
        var model = new HoldToConfirmModel(1.0);
        model.Press();

        Assert.True(model.Tick(60.0));
        Assert.False(model.Tick(60.0));
        Assert.Equal(1.0, model.Progress);
    }

    [Fact]
    public void Double_press_mode_arms_on_the_first_press_and_completes_on_the_second()
    {
        var model = new HoldToConfirmModel(1.0, HoldMode.DoublePress, 1.5);

        Assert.False(model.Press());
        Assert.Equal(HoldState.Armed, model.State);
        Assert.Equal(0.5, model.Progress);

        model.Release();
        Assert.Equal(HoldState.Armed, model.State);

        Assert.True(model.Press());
        Assert.True(model.IsCompleted);
        Assert.False(model.Press());
    }

    [Fact]
    public void Double_press_arming_expires_after_the_window_and_needs_two_fresh_presses()
    {
        var model = new HoldToConfirmModel(1.0, HoldMode.DoublePress, 1.5);
        model.Press();

        Assert.False(model.Tick(1.0));
        Assert.False(model.Tick(0.6));
        Assert.Equal(HoldState.Idle, model.State);

        Assert.False(model.Press());
        Assert.Equal(HoldState.Armed, model.State);
    }

    [Fact]
    public void A_second_press_inside_the_window_completes_even_after_time_has_passed()
    {
        var model = new HoldToConfirmModel(1.0, HoldMode.DoublePress, 1.5);
        model.Press();
        model.Tick(1.4);

        Assert.True(model.Press());
    }

    [Fact]
    public void Switching_mode_resets_an_unfinished_attempt_but_not_a_completed_one()
    {
        var model = new HoldToConfirmModel(1.0);
        model.Press();
        model.Tick(0.5);

        model.SetMode(HoldMode.DoublePress);
        Assert.Equal(HoldState.Idle, model.State);
        Assert.Equal(HoldMode.DoublePress, model.Mode);

        model.Press();
        model.Press();
        model.SetMode(HoldMode.Hold);

        Assert.True(model.IsCompleted);
        Assert.Equal(HoldMode.DoublePress, model.Mode);
    }

    [Fact]
    public void Reset_returns_an_unfinished_attempt_to_idle()
    {
        var model = new HoldToConfirmModel(1.0, HoldMode.DoublePress);
        model.Press();

        model.Reset();

        Assert.Equal(HoldState.Idle, model.State);
        Assert.Equal(0.0, model.Progress);
    }

    [Fact]
    public void Invalid_durations_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HoldToConfirmModel(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HoldToConfirmModel(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HoldToConfirmModel(1.0, HoldMode.Hold, -1));
    }

    [Fact]
    public void Typed_confirmation_needs_the_exact_phrase_when_case_matters()
    {
        var model = new TypedConfirmModel("delete world");

        model.Prompt.Insert("Delete World");
        Assert.False(model.Matches);
        Assert.False(model.CanConfirm);
        Assert.False(model.Confirm());
        Assert.Equal(DialogOutcome.Pending, model.Outcome);

        model.Prompt.SelectAll();
        model.Prompt.Insert("delete world");
        Assert.True(model.Matches);
        Assert.True(model.Confirm());
        Assert.Equal(DialogOutcome.Confirmed, model.Outcome);
    }

    [Fact]
    public void Typed_confirmation_ignores_case_when_asked_to()
    {
        var model = new TypedConfirmModel("Delete World", CaseRule.Insensitive);

        model.Prompt.Insert("DELETE world");

        Assert.True(model.Confirm());
    }

    [Fact]
    public void Typed_confirmation_ignores_surrounding_and_repeated_spaces()
    {
        var model = new TypedConfirmModel("delete world");

        model.Prompt.Insert("  delete    world ");

        Assert.True(model.Matches);
    }

    [Fact]
    public void Typed_confirmation_treats_composed_and_decomposed_accents_as_equal()
    {
        var model = new TypedConfirmModel("café");

        model.Prompt.Insert("café");

        Assert.True(model.Confirm());
    }

    [Fact]
    public void Typed_confirmation_with_a_partial_phrase_reports_what_to_type()
    {
        var model = new TypedConfirmModel("erase");

        Assert.False(model.CanConfirm);
        Assert.Equal("Type \"erase\" to continue.", model.Prompt.Validity.Message);

        model.Prompt.Insert("eras");
        Assert.Equal("Type \"erase\" to continue.", model.Prompt.Validity.Message);

        model.Prompt.Insert("e");
        Assert.True(model.Prompt.Validity.IsValid);
    }

    [Fact]
    public void Typed_confirmation_cannot_be_confirmed_after_cancel()
    {
        var model = new TypedConfirmModel("erase");
        model.Prompt.Insert("erase");

        model.Cancel();

        Assert.Equal(DialogOutcome.Cancelled, model.Outcome);
        Assert.False(model.Confirm());
    }

    [Fact]
    public void Typed_confirmation_limits_input_to_a_little_more_than_the_phrase()
    {
        var model = new TypedConfirmModel("ab");

        model.Prompt.Insert(new string('x', 100));

        Assert.Equal(model.Phrase.Length + 16, model.Prompt.Value.Length);
        Assert.False(model.Matches);
    }

    [Fact]
    public void Typed_confirmation_rejects_a_blank_phrase()
    {
        Assert.Throws<ArgumentException>(() => new TypedConfirmModel("   "));
    }
}

public class DialogsTextPromptTests
{
    const string Smile = "\U0001F600";

    static TextPromptModel Make(string? initial = null, int max = 64, Func<Rune, bool>? allowed = null,
        TrimMode trim = TrimMode.Ends, bool allowEmpty = false, Func<string, string?>? validator = null) =>
        new(initial, new TextPromptOptions
        {
            MaxLength = max,
            AllowedChar = allowed,
            Trim = trim,
            AllowEmpty = allowEmpty,
            Validator = validator,
        });

    [Fact]
    public void Insert_truncates_at_the_maximum_length_and_reports_how_many_units_went_in()
    {
        var model = Make(max: 5);

        Assert.Equal(5, model.Insert("abcdefgh"));
        Assert.Equal("abcde", model.Value);
        Assert.Equal(0, model.Insert("z"));
        Assert.Equal("abcde", model.Value);
    }

    [Fact]
    public void The_maximum_length_never_splits_a_surrogate_pair()
    {
        var model = Make(max: 3);

        Assert.Equal(2, model.Insert(Smile + Smile));
        Assert.Equal(Smile, model.Value);
    }

    [Fact]
    public void Disallowed_characters_are_dropped_and_control_characters_never_get_in()
    {
        var model = Make(allowed: r => Rune.IsDigit(r));

        model.Insert("a1b2\n3");

        Assert.Equal("123", model.Value);
    }

    [Fact]
    public void Typing_only_disallowed_text_over_a_selection_leaves_the_selection_alone()
    {
        var model = Make("hello", allowed: r => Rune.IsLetter(r));
        model.SelectAll();

        Assert.Equal(0, model.Insert("9"));

        Assert.Equal("hello", model.Value);
        Assert.Equal("hello", model.SelectedText);
    }

    [Fact]
    public void Insert_replaces_the_selection_and_leaves_the_caret_after_the_new_text()
    {
        var model = Make("hello");
        model.SelectAll();

        model.Insert("yo");

        Assert.Equal("yo", model.Value);
        Assert.Equal(2, model.Caret);
        Assert.False(model.HasSelection);
    }

    [Fact]
    public void Insert_at_the_caret_in_the_middle_keeps_both_sides()
    {
        var model = Make("ac");
        model.SetCaret(1);

        model.Insert("b");

        Assert.Equal("abc", model.Value);
        Assert.Equal(2, model.Caret);
    }

    [Fact]
    public void The_maximum_length_counts_the_text_that_a_selection_will_free()
    {
        var model = Make("abcde", max: 5);
        model.SetCaret(1);
        model.SetCaret(3, extend: true);

        Assert.Equal(2, model.Insert("XYZ"));

        Assert.Equal("aXYde", model.Value);
    }

    [Fact]
    public void Paste_turns_line_breaks_and_tabs_into_a_single_space()
    {
        var model = Make();

        model.Paste("a\r\nb\t\tc");

        Assert.Equal("a b c", model.Value);
    }

    [Fact]
    public void Backspace_and_delete_remove_a_whole_surrogate_pair()
    {
        var model = Make("a" + Smile + "b");

        Assert.True(model.Backspace());
        Assert.Equal("a" + Smile, model.Value);
        Assert.True(model.Backspace());
        Assert.Equal("a", model.Value);

        model.MoveToStart();
        model.Insert(Smile);
        model.MoveToStart();
        Assert.True(model.Delete());
        Assert.Equal("a", model.Value);
    }

    [Fact]
    public void Backspace_at_the_start_and_delete_at_the_end_do_nothing()
    {
        var model = Make("ab");
        model.MoveToStart();
        Assert.False(model.Backspace());
        model.MoveToEnd();
        Assert.False(model.Delete());
        Assert.Equal("ab", model.Value);
    }

    [Fact]
    public void Backspace_with_a_selection_removes_only_the_selection()
    {
        var model = Make("abcd");
        model.SetCaret(1);
        model.SetCaret(3, extend: true);

        Assert.True(model.Backspace());

        Assert.Equal("ad", model.Value);
        Assert.Equal(1, model.Caret);
    }

    [Fact]
    public void Word_delete_removes_back_to_the_start_of_the_previous_word()
    {
        var model = Make("one two three");

        model.Backspace(byWord: true);
        Assert.Equal("one two ", model.Value);
        model.Backspace(byWord: true);
        Assert.Equal("one ", model.Value);

        model.MoveToStart();
        model.Delete(byWord: true);
        Assert.Equal(" ", model.Value);
    }

    [Fact]
    public void Extending_the_caret_builds_a_selection_and_a_plain_move_collapses_it_to_an_edge()
    {
        var model = Make("abc");
        model.MoveToStart();
        model.MoveCaret(1, extend: true);
        model.MoveCaret(1, extend: true);
        Assert.Equal("ab", model.SelectedText);

        model.MoveCaret(1);
        Assert.False(model.HasSelection);
        Assert.Equal(2, model.Caret);

        model.SelectAll();
        model.MoveCaret(-1);
        Assert.False(model.HasSelection);
        Assert.Equal(0, model.Caret);
    }

    [Fact]
    public void Setting_the_caret_inside_a_surrogate_pair_snaps_to_before_the_pair()
    {
        var model = Make("a" + Smile + "b");

        model.SetCaret(2);

        Assert.Equal(1, model.Caret);
    }

    [Fact]
    public void Select_all_initially_lets_the_first_keystroke_replace_the_starting_text()
    {
        var model = new TextPromptModel("Old", new TextPromptOptions { SelectAllInitially = true });

        model.Insert("New");

        Assert.Equal("New", model.Value);
    }

    [Fact]
    public void Result_applies_the_trim_rule_without_changing_the_edited_value()
    {
        Assert.Equal("a  b", Make("  a  b  ", trim: TrimMode.Ends).Result);
        Assert.Equal("a b", Make("  a  b  ", trim: TrimMode.Collapse).Result);
        Assert.Equal("  a  b  ", Make("  a  b  ", trim: TrimMode.None).Result);
        Assert.Equal("  a  b  ", Make("  a  b  ").Value);
    }

    [Fact]
    public void Empty_and_whitespace_only_input_is_invalid_unless_empty_is_allowed()
    {
        var model = Make("   ");

        Assert.False(model.Validity.IsValid);
        Assert.Equal("Enter a value.", model.Validity.Message);
        Assert.False(model.CanConfirm);
        Assert.Null(model.Confirm());

        Assert.True(Make("", allowEmpty: true).Validity.IsValid);
        Assert.Equal("", Make("", allowEmpty: true).Confirm());
    }

    [Fact]
    public void The_injected_validator_sees_the_trimmed_value_and_blocks_confirm_with_its_message()
    {
        string? seen = null;
        var model = Make("  bad  ", validator: s =>
        {
            seen = s;
            return s == "bad" ? "That name is taken." : null;
        });

        Assert.Equal("That name is taken.", model.Validity.Message);
        Assert.Equal("bad", seen);
        Assert.Null(model.Confirm());
        Assert.Equal(DialogOutcome.Pending, model.Outcome);

        model.SelectAll();
        model.Insert("good");

        Assert.True(model.Validity.IsValid);
        Assert.Equal("good", model.Confirm());
        Assert.Equal(DialogOutcome.Confirmed, model.Outcome);
    }

    [Fact]
    public void Confirm_returns_the_trimmed_result_and_freezes_the_model()
    {
        var model = Make("  Alex ");

        Assert.Equal("Alex", model.Confirm());

        Assert.Equal(0, model.Insert("x"));
        Assert.False(model.Backspace());
        Assert.Null(model.Confirm());
        Assert.Equal("  Alex ", model.Value);
    }

    [Fact]
    public void Cancel_restores_the_original_text_and_resolves_as_cancelled()
    {
        var model = Make("Bob");
        model.SelectAll();
        model.Insert("Alice");
        Assert.Equal("Alice", model.Value);

        Assert.Equal("Bob", model.Cancel());

        Assert.Equal("Bob", model.Value);
        Assert.Equal(3, model.Caret);
        Assert.Equal(DialogOutcome.Cancelled, model.Outcome);
        Assert.Equal(0, model.Insert("z"));
        Assert.Null(model.Confirm());
    }

    [Fact]
    public void Composition_is_shown_in_the_display_text_but_not_in_the_value()
    {
        var model = Make("Bob");

        model.SetComposition("ka");

        Assert.Equal("Bob", model.Value);
        Assert.Equal("Bobka", model.DisplayText);
        Assert.True(model.IsComposing);
    }

    [Fact]
    public void Composition_over_a_selection_replaces_the_selection_in_the_display()
    {
        var model = Make("Bob");
        model.SelectAll();

        model.SetComposition("X");

        Assert.Equal("X", model.DisplayText);
        Assert.Equal("Bob", model.Value);
    }

    [Fact]
    public void Confirm_and_editing_are_refused_while_composing_and_commit_inserts_the_text()
    {
        var model = Make("Bob");
        model.SetComposition("ka");

        Assert.False(model.CanConfirm);
        Assert.Null(model.Confirm());
        Assert.False(model.Backspace());

        Assert.Equal(2, model.CommitComposition());

        Assert.Equal("Bobka", model.Value);
        Assert.Equal("", model.Composition);
        Assert.True(model.CanConfirm);
    }

    [Fact]
    public void Cancelling_a_composition_discards_it_and_cancel_clears_a_pending_one()
    {
        var model = Make("Bob");
        model.SetComposition("ka");
        model.CancelComposition();
        Assert.False(model.IsComposing);
        Assert.Equal("Bob", model.DisplayText);

        model.SetComposition("ka");
        model.Cancel();
        Assert.False(model.IsComposing);
    }

    [Fact]
    public void Committed_ime_text_is_filtered_like_any_other_input()
    {
        var model = Make(allowed: r => r.Value < 128);

        model.SetComposition("aか");
        model.CommitComposition();

        Assert.Equal("a", model.Value);
    }

    [Fact]
    public void Replace_all_filters_editor_text_and_snaps_the_caret()
    {
        var model = Make(max: 4, allowed: r => r.Value != 'x');

        string result = model.ReplaceAll("axb" + Smile + "cd", 99);

        Assert.Equal("ab" + Smile, result);
        Assert.Equal("ab" + Smile, model.Value);
        Assert.Equal(4, model.Caret);

        model.ReplaceAll("a" + Smile + "b", 2);
        Assert.Equal(1, model.Caret);
    }

    [Fact]
    public void Rune_and_utf16_index_helpers_agree_around_astral_characters()
    {
        string text = "a" + Smile + "b";

        Assert.Equal(3, TextPromptModel.RuneIndexToUtf16(text, 2));
        Assert.Equal(2, TextPromptModel.Utf16ToRuneIndex(text, 3));
        Assert.Equal(4, TextPromptModel.RuneIndexToUtf16(text, 99));
        Assert.Equal(3, TextPromptModel.Utf16ToRuneIndex(text, 99));
    }

    [Fact]
    public void A_zero_maximum_length_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => new TextPromptModel("a", new TextPromptOptions { MaxLength = 0 }));
    }

    [Fact]
    public void Every_edit_caret_move_composition_and_outcome_raises_changed_and_a_no_op_does_not()
    {
        var prompt = new TextPromptModel("abc");
        var changes = 0;
        prompt.Changed += () => changes++;

        prompt.Insert("d");
        prompt.Backspace();
        prompt.MoveCaret(-1);
        prompt.SelectAll();
        prompt.SetComposition("x");
        prompt.CancelComposition();
        Assert.Equal(6, changes);

        prompt.Insert("");
        prompt.CancelComposition();
        Assert.Equal(6, changes);

        prompt.Cancel();
        Assert.Equal(7, changes);
    }
}

public class DialogsWaitTests
{
    static GameClock At(int day, int hour, int minute = 0) => new(day, hour * 60 + minute);

    [Fact]
    public void Result_time_rolls_over_to_the_next_day_and_counts_days_ahead()
    {
        var model = new WaitDurationModel(At(3, 23));
        model.SetHours(2);

        Assert.Equal(At(4, 1), model.ResultTime);
        Assert.Equal(1, model.DaysAhead);
    }

    [Fact]
    public void Waiting_a_full_day_lands_on_the_same_clock_time_one_day_later()
    {
        var model = new WaitDurationModel(At(0, 0, 30));
        model.SetToMaximum();

        Assert.Equal(24, model.Hours);
        Assert.Equal(At(1, 0, 30), model.ResultTime);
        Assert.Equal(1, model.DaysAhead);
    }

    [Fact]
    public void Waiting_within_the_same_day_does_not_advance_the_day()
    {
        var model = new WaitDurationModel(At(2, 8));
        model.SetHours(5);

        Assert.Equal(0, model.DaysAhead);
        Assert.Equal(At(2, 13), model.ResultTime);
    }

    [Fact]
    public void Hours_clamp_to_the_range_and_snap_to_the_step_grid()
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait,
            new WaitOptions { MinHours = 2, MaxHours = 24, Step = 5, DefaultHours = 2 });

        Assert.Equal(22, model.MaxHours);

        model.SetHours(24);
        Assert.Equal(22, model.Hours);

        model.SetHours(9);
        Assert.Equal(7, model.Hours);

        model.SetHours(10);
        Assert.Equal(12, model.Hours);

        model.SetHours(-50);
        Assert.Equal(2, model.Hours);
    }

    [Fact]
    public void Adjust_moves_by_whole_steps_and_reports_whether_anything_changed()
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait,
            new WaitOptions { MinHours = 2, MaxHours = 24, Step = 5, DefaultHours = 2 });

        Assert.False(model.Adjust(-1));
        Assert.Equal(2, model.Hours);

        Assert.True(model.Adjust(1));
        Assert.Equal(7, model.Hours);

        Assert.True(model.Adjust(100));
        Assert.Equal(22, model.Hours);
        Assert.False(model.Adjust(1));
    }

    [Fact]
    public void Default_hours_start_inside_the_range()
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { DefaultHours = 99 });

        Assert.Equal(24, model.Hours);
    }

    [Fact]
    public void Preview_names_the_time_of_day_of_the_result()
    {
        var model = new WaitDurationModel(At(0, 4));
        model.SetHours(5);
        Assert.Equal("Morning", model.ResultTimeOfDay);

        model.SetHours(18);
        Assert.Equal("Night", model.ResultTimeOfDay);

        model.SetHours(1);
        Assert.Equal("Dawn", model.ResultTimeOfDay);
    }

    [Fact]
    public void Until_presets_round_up_to_whole_hours_and_pass_the_target()
    {
        var model = new WaitDurationModel(At(0, 22));
        int morning = model.Presets.ToList().FindIndex(p => p.Label == "Until morning");

        Assert.Equal(8, model.ResolvePreset(morning));
        Assert.True(model.ApplyPreset(morning));
        Assert.Equal(At(1, 6), model.ResultTime);

        model.UpdateNow(At(0, 5, 30));
        Assert.Equal(1, model.ResolvePreset(morning));
    }

    [Fact]
    public void An_until_preset_for_the_current_hour_means_the_next_day_and_is_clamped_to_the_maximum()
    {
        var model = new WaitDurationModel(At(0, 6), WaitMode.Wait, new WaitOptions { MaxHours = 12 });
        int morning = model.Presets.ToList().FindIndex(p => p.Label == "Until morning");

        Assert.Equal(12, model.ResolvePreset(morning));
    }

    [Fact]
    public void Fixed_presets_apply_their_hours_and_bad_indexes_are_rejected()
    {
        var model = new WaitDurationModel(At(0, 0));
        int six = model.Presets.ToList().FindIndex(p => p.Label == "6 hours");

        Assert.True(model.ApplyPreset(six));
        Assert.Equal(6, model.Hours);
        Assert.False(model.ApplyPreset(-1));
        Assert.False(model.ApplyPreset(model.Presets.Count));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.ResolvePreset(model.Presets.Count));
    }

    [Fact]
    public void Sleep_is_refused_while_a_blocking_state_is_active_but_waiting_is_not()
    {
        var options = new WaitOptions
        {
            Blocks = new[] { new ModeBlock(WaitMode.Sleep, "combat", "You cannot sleep during combat.") },
        };
        var model = new WaitDurationModel(At(0, 12), WaitMode.Sleep, options);
        model.SetActiveStates(new[] { "combat" });

        Assert.Equal("You cannot sleep during combat.", model.BlockMessage);
        Assert.False(model.CanConfirm);
        Assert.Null(model.Confirm());
        Assert.Equal(DialogOutcome.Pending, model.Outcome);

        model.SetMode(WaitMode.Wait);
        Assert.Null(model.BlockMessage);
        Assert.Equal("You cannot sleep during combat.", model.BlockMessageFor(WaitMode.Sleep));
        Assert.True(model.CanConfirm);
    }

    [Fact]
    public void Clearing_the_blocking_state_unblocks_sleep()
    {
        var options = new WaitOptions
        {
            Blocks = new[] { new ModeBlock(WaitMode.Sleep, "combat", "No sleep in combat.") },
        };
        var model = new WaitDurationModel(At(0, 12), WaitMode.Sleep, options);
        model.SetActiveStates(new[] { "combat" });
        Assert.False(model.CanConfirm);

        model.SetActiveStates(Array.Empty<string>());

        Assert.True(model.CanConfirm);
        Assert.Equal(new WaitRequest(WaitMode.Sleep, 1), model.Confirm());
    }

    [Fact]
    public void Confirm_returns_the_mode_and_hours_once_and_freezes_the_model()
    {
        var model = new WaitDurationModel(At(0, 12), WaitMode.Sleep);
        model.SetHours(8);

        Assert.Equal(new WaitRequest(WaitMode.Sleep, 8), model.Confirm());
        Assert.Equal(DialogOutcome.Confirmed, model.Outcome);

        Assert.False(model.SetHours(3));
        Assert.Equal(8, model.Hours);
        Assert.Null(model.Confirm());
    }

    [Fact]
    public void Cancel_resolves_the_dialog_and_prevents_a_later_confirm()
    {
        var model = new WaitDurationModel(At(0, 12));

        model.Cancel();

        Assert.Equal(DialogOutcome.Cancelled, model.Outcome);
        Assert.Null(model.Confirm());
        Assert.False(model.CanConfirm);
    }

    [Fact]
    public void Bad_options_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { MinHours = 5, MaxHours = 4 }));
        Assert.Throws<ArgumentException>(() =>
            new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { Step = 0 }));
        Assert.Throws<ArgumentException>(() =>
            new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { MinHours = 0 }));
    }

    [Fact]
    public void Clock_adds_minutes_across_midnight_and_rejects_invalid_values()
    {
        Assert.Equal(At(1, 0), At(0, 23, 59).AddMinutes(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameClock(0, 1440));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameClock(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => At(0, 0).AddHours(-1));
    }

    [Fact]
    public void Custom_time_bands_are_validated_and_looked_up_by_start_hour()
    {
        var bands = new TimeBands(new[] { new TimeBand("Dark", 0), new TimeBand("Light", 7) });

        Assert.Equal("Dark", bands.NameAt(At(0, 6, 59)));
        Assert.Equal("Light", bands.NameAt(At(0, 7)));
        Assert.Throws<ArgumentException>(() => new TimeBands(new[] { new TimeBand("Late", 3) }));
        Assert.Throws<ArgumentException>(() =>
            new TimeBands(new[] { new TimeBand("A", 0), new TimeBand("B", 5), new TimeBand("C", 5) }));
    }
}

public sealed class DialogueSessionEdgeTests
{
    static DialogueChoice[] Four() => new[]
    {
        new DialogueChoice("Zero"), new DialogueChoice("One"), new DialogueChoice("Two"), new DialogueChoice("Three"),
    };

    static DialogueNode Node(string line = "", IReadOnlyList<DialogueChoice>? choices = null) =>
        new("n1", "Speaker", line, choices ?? Four());

    static DialogueSession Waiting(List<string>? cues = null)
    {
        var session = new DialogueSession(Node());
        if (cues is not null) session.CueRequested += cues.Add;
        session.Choose(0);
        session.Tick(DialogueSession.OthersFadeOutSeconds);
        Assert.Equal(DialogueState.Waiting, session.State);
        return session;
    }

    static string?[] Texts(DialogueSession session) => Enumerable.Range(0, DialogueSession.SlotCount).Select(i => session.Slot(i).Choice?.Text).ToArray();

    [Fact]
    public void A_second_choice_asking_for_a_taken_slot_goes_to_its_own_position_or_the_first_free_one()
    {
        var session = new DialogueSession(Node(choices: new[]
        {
            new DialogueChoice("A", Slot: 2), new DialogueChoice("B", Slot: 2), new DialogueChoice("C"),
        }));

        Assert.Equal(new string?[] { "C", "B", "A", null }, Texts(session));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(-1)]
    public void An_out_of_range_requested_slot_is_ignored_and_the_choice_keeps_its_position(int requested)
    {
        var session = new DialogueSession(Node(choices: new[] { new DialogueChoice("A", Slot: requested) }));

        Assert.Equal(new string?[] { "A", null, null, null }, Texts(session));
    }

    [Fact]
    public void A_missing_choice_is_skipped_and_the_next_one_takes_the_first_position()
    {
        var session = new DialogueSession(Node(choices: new[] { null!, new DialogueChoice("B") }));

        Assert.Equal(new string?[] { "B", null, null, null }, Texts(session));
    }

    [Fact]
    public void A_node_with_no_choice_list_finishes_straight_away()
    {
        var session = new DialogueSession(new DialogueNode("n", "S", "", null!));

        Assert.Equal(DialogueState.Closing, session.State);
    }

    [Fact]
    public void Slot_indexes_outside_zero_to_three_are_rejected()
    {
        var session = new DialogueSession(Node());

        Assert.Throws<ArgumentOutOfRangeException>(() => session.Slot(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Slot(DialogueSession.SlotCount));
    }

    [Fact]
    public void The_echo_is_empty_until_a_choice_is_made_then_the_chosen_text()
    {
        var session = new DialogueSession(Node());
        Assert.Equal(string.Empty, session.EchoText);

        session.Choose(1);

        Assert.Equal("One", session.EchoText);
    }

    [Fact]
    public void Choosing_while_waiting_for_the_game_is_refused_without_a_cue()
    {
        var cues = new List<string>();
        var session = Waiting(cues);

        Assert.False(session.Choose(1));

        Assert.Equal(new[] { DialogueSession.AcceptCue }, cues);
        Assert.Equal(DialogueState.Waiting, session.State);
    }

    [Fact]
    public void A_challenge_result_can_only_be_played_while_waiting_and_advance_needs_a_node()
    {
        var session = new DialogueSession(Node("Hello"));
        Assert.False(session.PlayChallengeResult(true));
        Assert.Equal(DialogueState.Speaking, session.State);

        var waiting = Waiting();
        Assert.Throws<ArgumentNullException>(() => waiting.Advance(null!));
    }

    [Fact]
    public void The_panel_fades_over_the_close_time_and_is_gone_once_ended()
    {
        var session = new DialogueSession(Node());
        Assert.Equal(1.0, session.PanelAlpha);

        session.Finish();
        Assert.Equal(1.0, session.PanelAlpha);
        session.Tick(0.1);
        Assert.Equal(0.5, session.PanelAlpha);
        session.Tick(0.1);

        Assert.Equal(DialogueState.Ended, session.State);
        Assert.Equal(0.0, session.PanelAlpha);
        Assert.False(session.Finish());
    }

    [Fact]
    public void The_challenge_banner_ramps_up_holds_and_ramps_down()
    {
        var session = Waiting();
        Assert.Equal(0.0, session.BannerAlpha);
        session.PlayChallengeResult(true);
        Assert.Equal(0.0, session.BannerAlpha);

        session.Tick(0.075);
        Assert.Equal(0.5, session.BannerAlpha, 6);
        session.Tick(0.425);
        Assert.Equal(1.0, session.BannerAlpha, 6);
        session.Tick(0.425);
        Assert.Equal(0.5, session.BannerAlpha, 6);
    }

    [Theory]
    [InlineData(25, 0, 1500)]
    [InlineData(26, 0, 1560)]
    [InlineData(2, 100, 100)]
    [InlineData(2, -5, 1500)]
    [InlineData(0, 500, 0)]
    public void The_speaking_time_is_the_given_duration_or_sixty_ms_a_character_with_a_floor(int length, int durationMs, int expected)
    {
        var node = new DialogueNode("n", "S", new string('a', length), Four(), durationMs);

        Assert.Equal(expected, node.SpeakingMs);
    }

    [Fact]
    public void The_waiting_notice_is_only_for_the_waiting_state()
    {
        var session = new DialogueSession(Node());

        session.Tick(DialogueSession.WaitingNoticeSeconds);

        Assert.False(session.ShowWaitingNotice);
    }

    [Fact]
    public void A_silent_first_node_reports_that_its_finish_was_already_announced()
    {
        var silent = new DialogueSession(Node());
        var speaking = new DialogueSession(Node("Hello"));

        Assert.True(silent.InitialNodeFinished);
        Assert.False(speaking.InitialNodeFinished);
    }
}

public sealed class DialogueArtTests
{
    private static DialogueSession Choosing(params DialogueChoice[] choices) =>
        new(new DialogueNode("n", "Speaker", "", choices, 0, false, false));

    private static DialogueChoice[] Four() =>
    [
        new("Zero"), new("One", "[Tag]"), new("Two"), new("Three"),
    ];

    private static DialogueSession Waiting()
    {
        var s = Choosing(Four());
        Assert.True(s.Choose(0));
        for (var i = 0; i < 20; i++)
            s.Tick(0.1);
        return s;
    }

    [Fact]
    public void A_successful_challenge_shows_the_banner_clip_with_the_success_frame_at_the_banner_alpha()
    {
        var s = Waiting();
        Assert.True(s.PlayChallengeResult(true));
        s.Tick(0.05);
        Assert.InRange(s.BannerAlpha, 0.01, 0.99);

        var b = DialogueArt.Build(s, false);

        Assert.Contains(DialogueArt.Challenge, b.Show);
        Assert.DoesNotContain(DialogueArt.Challenge, b.Hide);
        var sprite = Assert.Single(b.Sprites);
        Assert.Equal((DialogueArt.Success, DialogueArt.Challenge, s.BannerAlpha), (sprite.Template, sprite.Parent, sprite.Alpha));
        Assert.Equal(
            [
                new SwfTemplate(DialogueArt.Success, DialogueArt.SuccessSymbol, null, DialogueArt.SuccessFrame),
                new SwfTemplate(DialogueArt.Failure, DialogueArt.FailureSymbol, null, DialogueArt.FailureFrame),
            ],
            DialogueArt.Templates());
    }

    [Fact]
    public void Without_the_banner_template_a_successful_challenge_draws_no_sprite_and_keeps_the_clip_hidden()
    {
        var s = Waiting();
        Assert.True(s.PlayChallengeResult(true));
        s.Tick(0.05);

        var b = DialogueArt.Build(s, false, false);

        Assert.Contains(DialogueArt.Challenge, b.Hide);
        Assert.DoesNotContain(DialogueArt.Challenge, b.Show);
        Assert.Empty(b.Sprites);
    }

    [Fact]
    public void A_dollar_key_choice_is_resolved_through_the_translations_and_other_text_is_left_alone()
    {
        var words = SwfTranslations.Parse(System.Text.Encoding.UTF8.GetBytes("$TESTKEY\tsome word\n"));
        var s = Choosing(new DialogueChoice("$TESTKEY"), new DialogueChoice("a prompt"), new DialogueChoice("$MISSING_KEY"));
        for (var i = 0; i < 20; i++)
            s.Tick(0.1);

        var b = DialogueArt.Build(s, false, true, words);
        var plain = DialogueArt.Build(s, false);

        Assert.Equal("SOME WORD", b.Text[DialogueArt.ButtonPath(0) + "/textField_tf"]);
        Assert.Equal("A PROMPT", b.Text[DialogueArt.ButtonPath(1) + "/textField_tf"]);
        Assert.Equal("MISSING KEY", b.Text[DialogueArt.ButtonPath(2) + "/textField_tf"]);
        Assert.Equal("TESTKEY", plain.Text[DialogueArt.ButtonPath(0) + "/textField_tf"]);
    }

    [Fact]
    public void A_failed_challenge_shows_the_failure_banner_and_other_states_keep_the_clip_hidden()
    {
        var failed = Waiting();
        Assert.True(failed.PlayChallengeResult(false));
        failed.Tick(0.05);
        var failedArt = DialogueArt.Build(failed, false);
        Assert.Contains(DialogueArt.Challenge, failedArt.Show);
        Assert.Equal(DialogueArt.Failure, Assert.Single(failedArt.Sprites).Template);
        foreach (var s in new[] { Waiting(), Choosing(Four()) })
        {
            var b = DialogueArt.Build(s, false);
            Assert.Contains(DialogueArt.Challenge, b.Hide);
            Assert.Empty(b.Sprites);
        }
    }

    [Fact]
    public void The_subtitle_widget_shows_the_speaker_and_line_and_hides_the_rest_of_the_hud()
    {
        var shown = DialogueArt.Subtitles(true, "Piper", "Hello there");

        Assert.Equal(
            [DialogueArt.Subtitle, DialogueArt.Subtitle + "/SpeakerName_tf", DialogueArt.Subtitle + "/SubtitleText_tf"],
            shown.Show);
        Assert.Equal("Piper", shown.Text[DialogueArt.Subtitle + "/SpeakerName_tf"]);
        Assert.Equal("Hello there", shown.Text[DialogueArt.Subtitle + "/SubtitleText_tf"]);
        Assert.Contains("SafeRect_mc", shown.Hide);
        Assert.Contains("BottomCenterGroup_mc/CompassWidget_mc", shown.Hide);
        Assert.DoesNotContain(DialogueArt.Subtitle, shown.Hide);

        var hidden = DialogueArt.Subtitles(false, "Piper", "Hello there");
        Assert.Contains(DialogueArt.Subtitle, hidden.Hide);
        Assert.Empty(hidden.Show);
        Assert.Empty(hidden.Text);
    }

    [Fact]
    public void A_spoken_line_binds_the_node_speaker_and_line_and_is_not_an_echo()
    {
        var speaking = new DialogueSession(new DialogueNode("n", "Piper", "Hello there", Four(), 1000, false, false));

        var b = DialogueArt.Subtitles(speaking);

        Assert.False(DialogueArt.Echoing(speaking));
        Assert.Equal("Piper", b.Text[DialogueArt.Subtitle + "/SpeakerName_tf"]);
        Assert.Equal("Hello there", b.Text[DialogueArt.Subtitle + "/SubtitleText_tf"]);
    }

    [Fact]
    public void The_echo_of_the_chosen_line_carries_an_empty_speaker_instead_of_a_made_up_name()
    {
        var resolving = Choosing(Four());
        Assert.True(resolving.Choose(1));

        foreach (var s in new[] { resolving, Waiting() })
        {
            var b = DialogueArt.Subtitles(s);
            Assert.True(DialogueArt.Echoing(s));
            Assert.Equal(s.EchoText, b.Text[DialogueArt.Subtitle + "/SubtitleText_tf"]);
            Assert.Equal("", b.Text[DialogueArt.Subtitle + "/SpeakerName_tf"]);
            Assert.Contains(DialogueArt.Subtitle, b.Show);
        }
    }

    [Fact]
    public void Choosing_has_no_echo_and_hides_the_subtitle_widget_when_there_is_no_line()
    {
        var choosing = Choosing(Four());

        var b = DialogueArt.Subtitles(choosing);

        Assert.False(DialogueArt.Echoing(choosing));
        Assert.Contains(DialogueArt.Subtitle, b.Hide);
        Assert.Empty(b.Text);
    }

    [Fact]
    public void Four_choices_bind_the_slot_clips_in_vanilla_order_with_upper_case_text()
    {
        var b = DialogueArt.Build(Choosing(Four()), false);

        Assert.Equal(
            [
                (DialogueArt.ButtonPath(0), "ZERO", false, 'V', "Down"),
                (DialogueArt.ButtonPath(1), "[TAG] ONE", false, 'U', "Right"),
                (DialogueArt.ButtonPath(2), "TWO", true, 'T', "Left"),
                (DialogueArt.ButtonPath(3), "THREE", true, 'W', "Up"),
            ],
            b.Hints.Select(h => (h.Path, h.Text, h.RightJustified, h.Glyph, h.Fallback)).ToArray());
        Assert.Equal("Menu_mc/FadeHolder_mc/Positive/Holder/Button_mc/textField_tf", DialogueArt.ButtonPath(0) + "/textField_tf");
        Assert.Equal("Menu_mc/FadeHolder_mc/Question/Holder/Button_mc/textField_tf", DialogueArt.ButtonPath(3) + "/textField_tf");
        Assert.Contains(DialogueArt.Root + "SpeechChallengeAnim_mc", b.Hide);
        for (var i = 0; i < 4; i++)
        {
            Assert.Contains(DialogueArt.ButtonPath(i) + "/SecondaryIconHolderInstance", b.Hide);
            Assert.Contains(DialogueArt.IconTextPath(i), b.Hide);
            Assert.DoesNotContain(DialogueArt.SlotPath(i), b.Hide);
        }
    }

    [Fact]
    public void A_controller_gets_the_pad_glyphs_and_words()
    {
        var b = DialogueArt.Build(Choosing(Four()), true);

        Assert.Equal(['A', 'B', 'C', 'D'], b.Hints.Select(h => h.Glyph).ToArray());
        Assert.Equal(["A", "B", "X", "Y"], b.Hints.Select(h => h.Fallback).ToArray());
    }

    [Fact]
    public void A_reply_shows_its_whole_line_only_when_asked()
    {
        var choice = new DialogueChoice("Sure", FullText: DialogueChoice.FullLine(new[] { "Sure thing.", " ", null, "Lead on." }));
        Assert.Equal("Sure", choice.Label(false));
        Assert.Equal("Sure thing. Lead on.", choice.Label(true));
        Assert.Equal("Sure", new DialogueChoice("Sure").Label(true));
    }

    [Fact]
    public void The_wheel_is_hidden_when_the_replies_are_listed_instead()
    {
        var b = DialogueArt.Build(Choosing(new DialogueChoice("A")), false, wheel: false);
        Assert.Empty(b.Hints);
        Assert.Contains(DialogueArt.SlotPath(0), b.Hide);
    }

    [Fact]
    public void Missing_slots_and_the_speaking_state_hide_their_clips_and_bind_no_hint()
    {
        var two = DialogueArt.Build(Choosing(new DialogueChoice("A"), new DialogueChoice("B")), false);
        Assert.Equal(2, two.Hints.Count);
        Assert.Contains(DialogueArt.SlotPath(2), two.Hide);
        Assert.Contains(DialogueArt.SlotPath(3), two.Hide);

        var speaking = new DialogueSession(new DialogueNode("n", "Speaker", "Hello", Four(), 1000, false, false));
        var b = DialogueArt.Build(speaking, false);
        Assert.Empty(b.Hints);
        Assert.Empty(b.Text);
        for (var i = 0; i < 4; i++)
            Assert.Contains(DialogueArt.SlotPath(i), b.Hide);
    }

    [Fact]
    public void A_disabled_choice_is_dimmed_and_the_focused_one_is_flagged()
    {
        var choices = Four();
        choices[1] = choices[1] with { Enabled = false };
        var session = Choosing(choices);
        for (var t = 0; t < 100; t++)
            session.Tick(0.05);
        session.FocusSlot(2);
        var b = DialogueArt.Build(session, false);

        Assert.Equal(session.Slot(1).Alpha, b.Alpha[DialogueArt.SlotPath(1)]);
        Assert.True(b.Alpha[DialogueArt.SlotPath(1)] < 1);
        Assert.Equal(1, b.Alpha[DialogueArt.SlotPath(0)]);
        Assert.Equal([false, false, true, false], b.Hints.Select(h => h.Focused).ToArray());
    }

    [Fact]
    public void The_signature_changes_with_the_hint_text_the_focus_and_the_pad()
    {
        var plain = DialogueArt.Build(Choosing(Four()), false).Signature();
        var session = Choosing(Four());
        session.FocusSlot(1);

        Assert.NotEqual(plain, DialogueArt.Build(session, false).Signature());
        Assert.NotEqual(plain, DialogueArt.Build(Choosing(Four()), true).Signature());
        Assert.Equal(plain, DialogueArt.Build(Choosing(Four()), false).Signature());
    }
}

public sealed class SpeechCheckD76Tests
{
    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static DialogueSession Choosing(params DialogueChoice[] choices) =>
        new(new DialogueNode("n", "Speaker", "", choices, 0, false, false));

    [Theory]
    [InlineData(0, SpeechBand.None, DialogueChallenge.None, 0xFFFFFF)]
    [InlineData(1, SpeechBand.Yellow, DialogueChallenge.Easy, 0xFFFF00)]
    [InlineData(2, SpeechBand.Orange, DialogueChallenge.Medium, 0xFF8000)]
    [InlineData(3, SpeechBand.Red, DialogueChallenge.Hard, 0xFF0000)]
    [InlineData(4, SpeechBand.Purple, DialogueChallenge.VeryHard, 0xFF00FF)]
    [InlineData(5, SpeechBand.Yellow, DialogueChallenge.Easy, 0xFFFF00)]
    [InlineData(6, SpeechBand.Orange, DialogueChallenge.Medium, 0xFF8000)]
    [InlineData(7, SpeechBand.Red, DialogueChallenge.Hard, 0xFF0000)]
    [InlineData(9, SpeechBand.None, DialogueChallenge.None, 0xFFFFFF)]
    public void Incc_difficulty_maps_to_band_challenge_and_rgb(int difficulty, SpeechBand band, DialogueChallenge challenge, uint rgb)
    {
        Assert.Equal(band, SpeechBands.Of(difficulty));
        Assert.Equal(challenge, SpeechBands.ChallengeOf(difficulty));
        Assert.Equal(rgb, SpeechBands.Rgb(band));
        Assert.Equal(band, new DialogueChoice("x", Challenge: challenge).Band);
    }

    [Fact]
    public void Wheel_hints_carry_the_band_rgb_for_speech_choices()
    {
        var session = Choosing(
            new DialogueChoice("Easy line", Challenge: DialogueChallenge.Easy),
            new DialogueChoice("Hard line", Challenge: DialogueChallenge.Hard),
            new DialogueChoice("Plain line"));
        for (var i = 0; i < 20; i++)
            session.Tick(0.1);
        var b = DialogueArt.Build(session, false);
        Assert.Equal([0xFFFF00u, 0xFF0000u, 0xFFFFFFu], b.Hints.Select(h => h.Rgb).ToArray());
    }

    [Fact]
    public void Gmst_curve_drives_charisma_pass_fail_at_the_roll_boundary()
    {
        var settings = new Dictionary<string, double?>
        {
            ["fAVDCharismaBaseEasy"] = 20,
            ["fAVDCharismaMultEasy"] = 4,
            ["fAVDCharismaBaseMedium"] = 0,
            ["fAVDCharismaMultMedium"] = 3,
            ["fAVDCharismaBaseHard"] = -20,
            ["fAVDCharismaMultHard"] = 2,
            ["fAVDCharismaMin"] = 5,
            ["fAVDCharismaMax"] = 95,
        };
        var odds = SpeechOdds.Read(name => settings.GetValueOrDefault(name));
        Assert.NotNull(odds);
        Assert.Equal((24.0, 12.0, 5.0), (odds!.Chance(1, 1), odds.Chance(2, 4), odds.Chance(3, 1)));
        Assert.Equal(95.0, odds.Chance(1, 30));
        var challenges = new SpeechChallenges();
        Assert.True(challenges.Choose(Key(1).ToString(), [Key(1).ToString()], 1, 0, () => odds.Chance(1, 1), () => 23));
        Assert.False(challenges.Choose(Key(2).ToString(), [Key(2).ToString()], 1, 0, () => odds.Chance(1, 1), () => 24));
        Assert.Null(challenges.Choose(Key(3).ToString(), [Key(3).ToString()], 0, 0, () => odds.Chance(0, 1), () => 0));
    }

    [Fact]
    public void Walking_away_closes_with_left_outcome_and_marks_the_session()
    {
        var session = Choosing(new DialogueChoice("Stay"), new DialogueChoice("Go"));
        var outcomes = new List<DialogueOutcome>();
        session.Ended += outcomes.Add;
        Assert.True(session.WalkAway());
        Assert.True(session.WalkedAway);
        Assert.Equal(DialogueState.Closing, session.State);
        Assert.False(session.Choose(0));
        session.Tick(DialogueSession.CloseFadeSeconds);
        Assert.Equal([DialogueOutcome.Left], outcomes);
        Assert.Equal(DialogueState.Ended, session.State);
        Assert.False(session.WalkAway());
    }

    [Fact]
    public void Walking_away_while_speaking_also_exits_the_dialogue()
    {
        var session = new DialogueSession(new DialogueNode("n", "S", "Hello there.", [new DialogueChoice("Ok")], 1000, false, false));
        Assert.Equal(DialogueState.Speaking, session.State);
        Assert.True(session.WalkAway());
        Assert.Equal(DialogueState.Closing, session.State);
    }

    [Fact]
    public void Stepping_beyond_the_distance_on_tick_walks_away_but_death_still_aborts()
    {
        bool beyond = false, alive = true;
        var walked = new DialogueSession(new DialogueNode("n", "S", "", [new DialogueChoice("Ok")], 0, false, false), stillValid: () => alive, walkedBeyond: () => beyond);
        var walkedOutcomes = new List<DialogueOutcome>();
        walked.Ended += walkedOutcomes.Add;
        beyond = true;
        walked.Tick(0.01);
        Assert.True(walked.WalkedAway);
        Assert.Equal(DialogueState.Closing, walked.State);
        walked.Tick(DialogueSession.CloseFadeSeconds);
        Assert.Equal([DialogueOutcome.Left], walkedOutcomes);

        var dead = new DialogueSession(new DialogueNode("n", "S", "", [new DialogueChoice("Ok")], 0, false, false), stillValid: () => alive, walkedBeyond: () => beyond);
        var deadOutcomes = new List<DialogueOutcome>();
        dead.Ended += deadOutcomes.Add;
        beyond = false;
        alive = false;
        dead.Tick(0.01);
        Assert.False(dead.WalkedAway);
        Assert.Equal([DialogueOutcome.Aborted], deadOutcomes);
    }

    [Fact]
    public void Finish_cannot_truncate_a_challenge_banner()
    {
        var session = new DialogueSession(new DialogueNode("n", "S", "", [new DialogueChoice("Ok")], 0, false, false));
        Assert.True(session.Choose(0));
        for (int i = 0; i < 20 && session.State != DialogueState.Waiting; i++)
            session.Tick(0.1);
        Assert.Equal(DialogueState.Waiting, session.State);
        Assert.True(session.PlayChallengeResult(false));
        Assert.False(session.Finish());
        Assert.Equal(DialogueState.ChallengeResult, session.State);
        var done = 0;
        session.ChallengeResultDone += () => done++;
        for (int i = 0; i < 20 && done == 0; i++)
            session.Tick(0.1);
        Assert.Equal(1, done);
        Assert.True(session.Finish());
    }

    sealed class Records : IDialogueRecords
    {
        public int Difficulty { get; init; }

        public bool? Result { get; init; }

        public string SpeakerName(FormKey npc) => "S";

        public FormKey? VoiceType(FormKey npc) => null;

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc) => [];

        public bool Eligible(FormKey npc, DialogueInfoData info) => true;

        public bool? ChooseLine(DialogueTopicData topic, DialogueInfoData info) => Result;

        public int ChallengeDifficulty(DialogueInfoData info) => Difficulty;
    }

    static DialogueInfoData Info(uint id, string text, string prompt) =>
        new(Key(id), new DialogueInfo(null, null, null, null, null, null, null, null, null, new DialogueText(NameKind.Absent, null, 0),
            [new DialogueResponse(null, Key(0x900), 1, 0, 0, 0, 0, new DialogueText(NameKind.Inline, text, 0), null, null)], []), [text], prompt, [], PlayerSpoken: true);

    [Fact]
    public void Hub_choice_carries_the_incc_band_and_the_roll_reaches_the_conversation()
    {
        var line = Info(20, "Answer.", "Ask hard");
        var records = new Records { Difficulty = 3, Result = false };
        var topics = new[]
        {
            new DialogueTopicData(Key(2), "Ask", 0, "CUST", 1, [line]),
        };
        var conversation = new DialogueConversation(Key(0x19FD9), new RecordsWithTopics(topics, records));
        var choice = conversation.First.Choices.Single(c => c.Text == "Ask hard");
        Assert.Equal(DialogueChallenge.Hard, choice.Challenge);
        Assert.Equal(SpeechBand.Red, choice.Band);
        var reply = conversation.Next(conversation.First.Id, choice.Slot!.Value);
        Assert.Equal("Answer.", reply!.Line);
        Assert.False(conversation.ConsumeChallenge());
        Assert.Null(conversation.ConsumeChallenge());
    }

    sealed class RecordsWithTopics(IReadOnlyList<DialogueTopicData> topics, Records inner) : IDialogueRecords
    {
        public string SpeakerName(FormKey npc) => inner.SpeakerName(npc);

        public FormKey? VoiceType(FormKey npc) => inner.VoiceType(npc);

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc) => topics;

        public bool Eligible(FormKey npc, DialogueInfoData info) => true;

        public bool? ChooseLine(DialogueTopicData topic, DialogueInfoData info) => inner.ChooseLine(topic, info);

        public int ChallengeDifficulty(DialogueInfoData info) => inner.ChallengeDifficulty(info);
    }
}

public sealed class DialogueConditionValuesWiringTests
{
    sealed class OneLock(string door) : IRefLocks
    {
        public bool? Locked(string refKey) => refKey == door ? true : null;
        public int? Level(string refKey) => refKey == door ? 50 : null;
    }

    [Fact]
    public void Lock_rows_are_answered_for_an_alias_or_a_reference_and_never_for_the_speakers()
    {
        FormKey door = Key(0xABC);
        InfoCondition Lock(ConditionRunOn runOn) => Cond(LockConditions.Locked, runOn, SourceA) with
        {
            Row = new RadicleCondition(0, 1065353216, LockConditions.Locked, 0, 0, 0, 0, 0, 11, null, null),
            Reference = door,
        };
        var source = Source() with { Alias = slot => slot == 11 ? Npc() with { Ref = door } : null };

        var values = Run((record, rows, live) => rows.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(),
            [Lock(ConditionRunOn.QuestAlias), Lock(ConditionRunOn.Reference), Lock(ConditionRunOn.Target), Lock(ConditionRunOn.Subject)],
            source, store: new LiveStateStore { Locks = new OneLock(door.ToString()) });

        Assert.Equal((true, 1.0), (values[0].Known, values[0].Value));
        Assert.Equal((true, 1.0), (values[1].Known, values[1].Value));
        Assert.False(values[2].Known);
        Assert.False(values[3].Known);
    }

    [Fact]
    public void Target_rows_ask_about_the_reference_the_line_was_given_and_not_about_the_player()
    {
        FormKey door = Key(0xABC), cell = Key(0x55);
        InfoCondition[] rows =
        [
            Cond(LockConditions.Locked, ConditionRunOn.Target, SourceA),
            Cond(ConditionFunctions.HasPerk, ConditionRunOn.Target, SourceA, Key(0x52401)),
        ];
        var source = Source() with
        {
            Target = new ActorFacts(null, null, null, null, null, null, Cell: cell, Ref: door),
            PlayerHasPerk = _ => true,
        };
        bool? seen = null;

        var values = Run((record, asked, live) =>
        {
            seen = live.InCell(On(ConditionRunOn.Target), cell);
            return asked.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList();
        }, rows, source, store: new LiveStateStore { Locks = new OneLock(door.ToString()) });

        Assert.True(seen);
        Assert.Equal((true, 1.0), (values[0].Known, values[0].Value));
        Assert.False(values[1].Known);
    }

    sealed class KeyedLock(string door, FormKey? key) : OpenCommonwealth.Services.Ui.Lockpick.ILockFacts
    {
        public Radicle.Interop.Native.LockKind Lock(string refKey) => Radicle.Interop.Native.LockKind.None;
        public bool HasKey(string refKey) => false;
        public bool TryKey(string refKey, out FormKey? found)
        {
            found = refKey == door ? key : null;
            return refKey == door;
        }
    }

    static LiveStateStore Keyed(string door, FormKey? key) => new()
    {
        Locks = new OpenCommonwealth.Services.Ui.Lockpick.LedgerRefLocks(() => new KeyedLock(door, key), new OpenCommonwealth.Services.Ui.Trade.ContainerLedger()),
    };

    [Theory]
    [InlineData("speaker", true, 1, 1.0)]
    [InlineData("speaker", true, 0, 0.0)]
    [InlineData("player line", true, 1, 1.0)]
    [InlineData("player line", true, 0, 0.0)]
    [InlineData("player speaks", true, 1, 1.0)]
    [InlineData("player speaks", true, 0, 0.0)]
    [InlineData("speaker", false, 1, 0.0)]
    [InlineData("speaker", true, null, null)]
    public void HasKey_with_no_parameter_asks_whether_the_subject_holds_the_key_to_the_target(string who, bool lockNamesAKey, int? carried, double? expected)
    {
        FormKey door = Key(0xABC), key = Key(0xDEF);
        Func<FormKey, int?>? items = carried is { } count ? item => item == key ? count : 0 : null;
        var source = Source() with
        {
            Npc = Npc() with { Items = who == "speaker" ? items : null },
            NpcRef = who == "player speaks" ? Player : null,
            PlayerRef = Player,
            Player = () => Pc() with { Items = who == "speaker" ? null : items },
            Target = new ActorFacts(null, null, null, null, null, null, Ref: door),
        };

        var values = DialogueConditionValues.ValuesFrom((record, asked, live) => asked.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(),
            Keyed(door.ToString(), lockNamesAKey ? key : null),
            [Cond(ConditionFunctions.HasKey, ConditionRunOn.Subject, SourceA)], who == "player line", source);

        Assert.Equal(expected is not null, values[0].Known);
        if (expected is { } value) Assert.Equal(value, values[0].Value);
    }

    [Fact]
    public void HasKey_stays_unknown_without_a_target_or_a_readable_lock_or_when_the_row_names_something()
    {
        FormKey door = Key(0xABC);
        var plain = Cond(ConditionFunctions.HasKey, ConditionRunOn.Subject, SourceA);
        var aimed = Source() with { Target = new ActorFacts(null, null, null, null, null, null, Ref: door) };
        ConditionInput Answer(InfoCondition row, DialogueSource source, string lockedRef) =>
            Run((record, asked, live) => asked.Select(r => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(),
                [row], source, store: Keyed(lockedRef, null))[0];

        Assert.True(Answer(plain, aimed, door.ToString()).Known);
        Assert.False(Answer(plain, Source(), door.ToString()).Known);
        Assert.False(Answer(plain, aimed, "another").Known);
        Assert.False(Answer(plain with { Row = plain.Row!.Value with { Param1 = 0xABC } }, aimed, door.ToString()).Known);
        Assert.False(Answer(plain with { Row = plain.Row!.Value with { Param2 = 1 } }, aimed, door.ToString()).Known);
        Assert.False(Answer(plain with { Rule = new ConditionRule(0x02, 1065353216, ConditionFunctions.HasKey, 0, 0) }, aimed, door.ToString()).Known);
        Assert.False(Answer(Cond(ConditionFunctions.HasKey, ConditionRunOn.Target, SourceA), aimed, door.ToString()).Known);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_target_that_is_the_player_or_the_speaker_reads_as_that_actor(bool isPlayer)
    {
        FormKey speaker = Key(0x1A4D7), home = Key(0x55);
        var source = Source() with
        {
            Npc = isPlayer ? Npc() : Npc() with { Cell = home },
            NpcRef = speaker,
            PlayerRef = Player,
            Player = () => isPlayer ? Pc() with { Cell = home } : Pc(),
            Target = new ActorFacts(null, null, null, null, null, null, Ref: isPlayer ? Player : speaker),
            PlayerHasPerk = _ => true,
        };
        bool? seen = null;

        var values = Run((record, asked, live) =>
        {
            seen = live.InCell(On(ConditionRunOn.Target), home);
            return asked.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList();
        }, [Cond(ConditionFunctions.HasPerk, ConditionRunOn.Target, SourceA, Key(0x52401))], source);

        Assert.True(seen);
        Assert.Equal(isPlayer, values[0].Known);
    }

    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static readonly FormKey Preston = Key(0x19FD9);
    static readonly FormKey Player = Key(0x7);
    static readonly Record SourceA = new(new IntPtr(1), null!);
    static readonly Record SourceB = new(new IntPtr(2), null!);

    delegate IReadOnlyList<ConditionInput> Reader(Record record, IReadOnlyList<RadicleCondition> rows, IConditionLiveState state);

    static ConditionInput Known(double value) => new(true, value, false, 0, 0, 0);

    static RadicleCondition Row(ushort function, string? variable = null) => new(0, 1065353216, function, 0, 0, 0, 0, 0, 0, null, variable);

    static InfoCondition Cond(ushort function, ConditionRunOn runOn, Record? source, FormKey? param = null, int rawParam1 = 0, string? variable = null) =>
        new(new ConditionRule(0, 1065353216, function, (uint)runOn, 0), param, null, 0, false, null, rawParam1, source, source is null ? null : Row(function, variable));

    static LiveSubject On(ConditionRunOn runOn) => new((uint)runOn, null, 0, 0);

    static ActorFacts Npc() => new(Preston, null, new Dictionary<FormKey, int>(), null, null, false);

    static ActorFacts Pc(double? level = null) => new(Player, null, new Dictionary<FormKey, int>(), null, level, false);

    static DialogueSource Source(Func<FormKey, double?>? global = null, Func<FormKey, double?>? actorValue = null, Func<ActorFacts>? player = null) =>
        new(Npc(), 12, player ?? (() => Pc()), null, global ?? (_ => null), actorValue);

    static IReadOnlyList<ConditionInput> Run(Reader read, IReadOnlyList<InfoCondition> conditions, DialogueSource? source = null,
        Action<Record, RadicleException>? fault = null, LiveStateStore? store = null, Func<FormKey, FormKey, bool?>? cellIsIn = null) =>
        DialogueConditionValues.ValuesFrom((r, rows, state) => read(r, rows, state), store ?? new LiveStateStore(), conditions, false, source ?? Source(), fault, cellIsIn);

    [Fact]
    public void Teammate_rows_ask_about_the_speaker_reference_not_its_base()
    {
        var reference = Key(0x123);
        var store = new LiveStateStore { IsTeammate = key => key == TeammateConditions.KeyOf(reference), TeammateCount = () => 2 };

        var values = Run((_, rows, _) => rows.Select(_ => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(),
            [Cond(Radicle.Interop.ConditionFunctions.Id("GetPlayerTeammate")!.Value, ConditionRunOn.Subject, SourceA),
             Cond(Radicle.Interop.ConditionFunctions.Id("GetPlayerTeammateCount")!.Value, ConditionRunOn.Subject, SourceA)],
            Source() with { NpcRef = reference }, store: store);

        Assert.Equal(1, values[0].Value);
        Assert.Equal(2, values[1].Value);
    }

    [Fact]
    public void Rows_are_read_once_per_source_record_in_list_order_and_a_row_without_a_source_stays_unknown()
    {
        var calls = new List<(Record Record, int Rows)>();
        var conditions = new[]
        {
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceA),
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceB),
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceA),
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, null),
        };

        var values = Run((record, rows, state) =>
        {
            calls.Add((record, rows.Count));
            return rows.Select((row, i) => Known((record == SourceA ? 100 : 200) + i)).ToList();
        }, conditions);

        Assert.Equal(new[] { (SourceA, 2), (SourceB, 1) }, calls);
        Assert.Equal(100, values[0].Value);
        Assert.Equal(200, values[1].Value);
        Assert.Equal(101, values[2].Value);
        Assert.False(values[3].Known);
    }

    [Fact]
    public void The_player_subject_globals_and_actor_values_are_read_once_before_the_environment_is_called()
    {
        var glob = Key(0x40);
        var actorValue = Key(0x50);
        int playerCalls = 0, globalCalls = 0, valueCalls = 0;
        var seen = new List<(double?, double?, double?)>();
        var conditions = new[]
        {
            Cond(ConditionFunctions.GetGlobalValue, ConditionRunOn.Subject, SourceA, glob),
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Target, SourceA),
            Cond(ConditionFunctions.GetValue, ConditionRunOn.Subject, SourceA, actorValue),
        };

        Run((record, rows, state) =>
        {
            Assert.Equal((1, 1, 1), (playerCalls, globalCalls, valueCalls));
            seen.Add((state.GlobalValue(glob), state.Level(On(ConditionRunOn.Target)), state.ActorValue(On(ConditionRunOn.Subject), actorValue)));
            seen.Add((state.GlobalValue(glob), state.Level(On(ConditionRunOn.Target)), state.ActorValue(On(ConditionRunOn.Subject), actorValue)));
            return rows.Select(row => Known(0)).ToList();
        }, conditions,
            Source(global: _ => { globalCalls++; return 2.5; }, actorValue: _ => { valueCalls++; return 9; }, player: () => { playerCalls++; return Pc(level: 3); }));

        Assert.Equal(new (double?, double?, double?)[] { (2.5, 3, 9), (2.5, 3, 9) }, seen);
        Assert.Equal((1, 1, 1), (playerCalls, globalCalls, valueCalls));
    }

    sealed class ScriptVariables(Func<FormKey, string, double?> read) : IQuestState
    {
        public QuestState StateOf(FormKey quest) => QuestState.Running;
        public int StageOf(FormKey quest) => 0;
        public bool StageDone(FormKey quest, int stage) => false;
        public double? Variable(FormKey quest, string name) => read(quest, name);
    }

    [Theory]
    [InlineData(1.0, ConditionRunOn.Subject, true)]
    [InlineData(2.0, ConditionRunOn.Subject, false)]
    [InlineData(1.0, ConditionRunOn.Reference, true)]
    public void A_vm_quest_variable_row_radicle_cannot_read_is_answered_from_the_script_variable(double live, ConditionRunOn runOn, bool holds)
    {
        var quest = Key(0x1E7F4);
        var asked = new List<(FormKey, string)>();
        var store = new LiveStateStore { Quests = new ScriptVariables((form, name) => { asked.Add((form, name)); return live; }) };
        var condition = Cond(ConditionFunctions.GetVMQuestVariable, runOn, SourceA, quest, variable: "::Intro_var");

        var values = Run((record, rows, state) => rows.Select(row => RadicleCtdaAdapter.Unknown).ToList(), [condition], store: store);

        Assert.Equal(new[] { (quest, "::Intro_var") }, asked);
        Assert.True(values[0].Known);
        Assert.Equal(live, values[0].Value);
        Assert.Equal(holds, RadicleCtdaAdapter.Evaluate([condition.Rule], values.ToArray()).Verdict == RuleVerdict.True);
    }

    [Fact]
    public void A_vm_quest_variable_row_with_no_live_script_stays_unknown_and_one_radicle_already_read_is_kept()
    {
        var quest = Key(0x1E7F4);
        var unread = Cond(ConditionFunctions.GetVMQuestVariable, ConditionRunOn.Subject, SourceA, quest, variable: "Intro");
        var read = Cond(ConditionFunctions.GetVMQuestVariable, ConditionRunOn.Subject, SourceB, quest, variable: "Intro");
        var asked = 0;
        var store = new LiveStateStore { Quests = new ScriptVariables((form, name) => { asked++; return 7; }) };
        IReadOnlyList<ConditionInput> Read(Record record, IReadOnlyList<RadicleCondition> rows, IConditionLiveState state) =>
            rows.Select(row => record == SourceB ? Known(4) : RadicleCtdaAdapter.Unknown).ToList();

        var unbound = Run(Read, [unread, read]);
        Assert.False(unbound[0].Known);
        Assert.Equal(4, unbound[1].Value);

        var bound = Run(Read, [unread, read], store: store);
        Assert.Equal(new double[] { 7, 4 }, bound.Select(v => v.Value));
        Assert.Equal(1, asked);
    }

    [Fact]
    public void A_background_conversation_build_reads_its_pinned_copy_and_never_the_live_scripts()
    {
        var askedLive = 0;
        var store = new LiveStateStore { Quests = new ScriptVariables((form, name) => { askedLive++; return 7; }) };
        var condition = Cond(ConditionFunctions.GetVMQuestVariable, ConditionRunOn.Subject, SourceA, Key(0x1E7F4), variable: "Intro");

        using (DialogueBuildScope.Pin(new ScriptVariables((form, name) => 3), null))
        {
            var values = Run((record, rows, state) => rows.Select(row => RadicleCtdaAdapter.Unknown).ToList(), [condition], store: store);
            Assert.Equal(3, values[0].Value);
        }

        Assert.Equal(0, askedLive);
    }

    [Fact]
    public void The_current_location_row_is_answered_from_the_cell_of_the_row_subject()
    {
        FormKey npcCell = Key(0x3000), playerCell = Key(0x3001), place = Key(0x500);
        var asked = new List<(FormKey, FormKey)>();
        var conditions = new[]
        {
            Cond(ConditionFunctions.GetInCurrentLocation, ConditionRunOn.Subject, SourceA, place),
            Cond(ConditionFunctions.GetInCurrentLocation, ConditionRunOn.Target, SourceA, place),
            Cond(ConditionFunctions.GetInCurrentLocation, ConditionRunOn.Subject, null, place),
            Cond(ConditionFunctions.GetInCurrentLocation, ConditionRunOn.QuestAlias, SourceA, place),
        };
        Reader unanswered = (record, rows, state) => rows.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList();
        var source = new DialogueSource(Npc() with { Cell = npcCell }, 12, () => Pc() with { Cell = playerCell }, null, _ => null);

        var values = Run(unanswered, conditions, source, cellIsIn: (cell, location) => { asked.Add((cell, location)); return cell == npcCell; });

        Assert.Equal(new[] { (npcCell, place), (playerCell, place) }, asked);
        Assert.Equal((true, 1.0), (values[0].Known, values[0].Value));
        Assert.Equal((true, 0.0), (values[1].Known, values[1].Value));
        Assert.False(values[2].Known);
        Assert.False(values[3].Known);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void The_combat_state_row_is_answered_from_the_speaker_and_never_from_the_player(int state)
    {
        var conditions = new[]
        {
            Cond(ConditionFunctions.GetCombatState, ConditionRunOn.Subject, SourceA),
            Cond(ConditionFunctions.GetCombatState, ConditionRunOn.Target, SourceA),
        };
        var source = new DialogueSource(Npc() with { CombatState = state }, 12, () => Pc(), null, _ => null);

        var values = Run((record, rows, live) => rows.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(), conditions, source);

        Assert.Equal((true, (double)state), (values[0].Known, values[0].Value));
        Assert.False(values[1].Known);
    }

    [Fact]
    public void The_current_location_row_stays_unknown_when_the_subject_cell_is_not_known()
    {
        var asked = 0;

        var values = Run((record, rows, state) => rows.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(),
            [Cond(ConditionFunctions.GetInCurrentLocation, ConditionRunOn.Subject, SourceA, Key(0x500))],
            cellIsIn: (_, _) => { asked++; return true; });

        Assert.Equal(0, asked);
        Assert.False(values[0].Known);
    }

    [Fact]
    public void The_player_is_not_read_when_no_row_needs_the_player_facts()
    {
        var playerCalls = 0;

        Run((record, rows, state) => rows.Select(row => Known(1)).ToList(), [Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceA)],
            Source(player: () => { playerCalls++; return Pc(); }));

        Assert.Equal(0, playerCalls);
    }

    [Fact]
    public void A_fact_on_an_undecidable_run_on_is_reset_to_unknown_and_a_live_function_keeps_the_value_radicle_read()
    {
        var conditions = new[]
        {
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.QuestAlias, SourceA),
            Cond(ConditionFunctions.GetIsSex, ConditionRunOn.Subject, SourceA, rawParam1: 1),
            Cond(ConditionFunctions.GetIsSex, ConditionRunOn.QuestAlias, SourceA, rawParam1: 1),
        };

        var values = Run((record, rows, state) => rows.Select(row => Known(5)).ToList(), conditions);

        Assert.False(values[0].Known);
        Assert.True(values[1].Known);
        Assert.Equal(5.0, values[1].Value);
        Assert.False(values[2].Known);
    }

    [Fact]
    public void The_live_facts_radicle_asks_are_put_in_the_store_before_the_call()
    {
        var npcRef = Key(0x2000);
        var quest = Key(0x400);
        var asked = new List<(int? Sex, int? Items, bool? Alias, int? PlayerSex, int? PlayerItems)>();
        var aliases = new RecordingAliases();
        var store = new LiveStateStore { Aliases = aliases };
        var conditions = new[]
        {
            Cond(ConditionFunctions.GetIsSex, ConditionRunOn.Subject, SourceA, rawParam1: 1),
            Cond(ConditionFunctions.GetItemCount, ConditionRunOn.Target, SourceA, Key(0xF)),
            Cond(ConditionFunctions.GetIsAliasRef, ConditionRunOn.Subject, SourceA, rawParam1: 2),
            Cond(ConditionFunctions.GetIsSex, ConditionRunOn.Target, SourceA, rawParam1: 0),
        };
        var source = new DialogueSource(Npc(), 12, () => Pc() with { Items = item => item == Key(0xF) ? 4 : 0 }, Key(0x14), _ => null,
            NpcSex: () => 1, NpcRef: npcRef, Quest: quest, PlayerSex: () => 0);

        Run((record, rows, state) =>
        {
            asked.Add((state.SexOf(On(ConditionRunOn.Subject)), state.ItemCount(On(ConditionRunOn.Subject), Key(0xF)),
                state.IsAliasRef(On(ConditionRunOn.Subject), null, 2), state.SexOf(On(ConditionRunOn.Target)), state.ItemCount(On(ConditionRunOn.Target), Key(0xF))));
            return rows.Select(row => Known(1)).ToList();
        }, conditions, source, store: store);

        Assert.Equal(((int?)1, (int?)null, (bool?)true, (int?)0, (int?)4), Assert.Single(asked));
        Assert.Equal((quest, 2, npcRef, (FormKey?)Preston), aliases.Asked);
    }

    [Fact]
    public void A_perk_row_on_the_player_is_answered_from_the_perks_the_player_holds()
    {
        var held = Key(0x1000);
        var conditions = new[]
        {
            Cond(ConditionFunctions.HasPerk, ConditionRunOn.Target, SourceA, held),
            Cond(ConditionFunctions.HasPerk, ConditionRunOn.Target, SourceA, Key(0x1001)),
            Cond(ConditionFunctions.HasPerk, ConditionRunOn.Subject, SourceA, held),
        };
        var source = new DialogueSource(Npc(), 12, () => Pc(), null, _ => null, PlayerHasPerk: perk => perk == held);

        var values = Run((record, rows, state) => rows.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(), conditions, source);

        Assert.Equal((true, 1.0), (values[0].Known, values[0].Value));
        Assert.Equal((true, 0.0), (values[1].Known, values[1].Value));
        Assert.False(values[2].Known);
    }

    [Fact]
    public void A_speech_challenge_row_is_answered_from_the_roll_for_the_line_the_player_picked()
    {
        var challenges = new SpeechChallenges();
        var odds = new SpeechOdds(new SpeechCurve(-35, 15), new SpeechCurve(-50, 15), new SpeechCurve(-65, 15), 5, 100);
        var conditions = new[] { Cond(ConditionFunctions.GetSpeechChallengeSuccessLevel, ConditionRunOn.Subject, SourceA, Key(0x1000)) };
        string[] topic = ["a", "b"];
        bool? Pick(string line, int difficulty, int roll, double hours = 0) =>
            challenges.Choose(line, topic, difficulty, hours, () => odds.Chance(1, 5), () => roll);
        (bool, double) Answer()
        {
            var source = new DialogueSource(Npc(), 12, () => Pc(), null, _ => null, SpeechSuccessLevel: challenges.SuccessLevel);
            var values = Run((record, rows, state) => rows.Select(row => new ConditionInput(false, 0, false, 0, 0, 0)).ToList(), conditions, source);
            return (values[0].Known, values[0].Value);
        }

        Assert.Equal((40.0, 5.0, 100.0, 95.0), (odds.Chance(1, 5), odds.Chance(3, 1), odds.Chance(4, 1), new SpeechOdds(new SpeechCurve(0, 0), new SpeechCurve(0, 0), new SpeechCurve(0, 0), 5, 95).Chance(4, 1)));
        var incomplete = new Dictionary<string, double?> { ["fAVDCharismaBaseEasy"] = 20 };
        Assert.Null(SpeechOdds.Read(name => incomplete.GetValueOrDefault(name)));
        Assert.Equal((true, 0.0), Answer());
        Assert.True(Pick("a", 1, 39));
        Assert.Equal((true, 1.0), Answer());
        Assert.True(Pick("a", 1, 99));
        Assert.False(Pick("b", 1, 40));
        Assert.Equal((true, 0.0), Answer());

        Assert.True(Pick("a", 1, 99));
        Assert.Null(Pick("plain", 0, 0));
        Assert.Equal((true, 0.0), Answer());

        topic = ["again"];
        Assert.False(Pick("again", 5, 99, 10));
        Assert.False(Pick("again", 5, 0, 33));
        Assert.True(Pick("again", 5, 0, 34));

        var loaded = new SpeechChallenges();
        loaded.Apply(challenges.Sections());
        Assert.Equal(1, loaded.SuccessLevel);
        Assert.False(loaded.Choose("b", ["b"], 1, 0, () => 100, () => 0));
        Assert.Throws<FormatException>(() => loaded.Apply(new Dictionary<string, byte[]> { [SpeechChallenges.SectionName] = "{}"u8.ToArray() }));
    }

    [Fact]
    public void The_npc_sex_is_read_only_for_a_sex_row_on_the_npc()
    {
        var sexReads = 0;
        var source = new DialogueSource(Npc(), 12, () => Pc(), null, _ => null, NpcSex: () => { sexReads++; return 1; });

        Run((record, rows, state) => rows.Select(row => Known(1)).ToList(), [Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceA)], source);
        Run((record, rows, state) => rows.Select(row => Known(1)).ToList(), [Cond(ConditionFunctions.GetIsSex, ConditionRunOn.Target, SourceA, rawParam1: 1)], source);
        Assert.Equal(0, sexReads);

        Run((record, rows, state) => rows.Select(row => Known(1)).ToList(), [Cond(ConditionFunctions.GetIsSex, ConditionRunOn.Subject, SourceA, rawParam1: 1)], source);
        Assert.Equal(1, sexReads);
    }

    [Fact]
    public void The_alias_source_is_primed_before_the_call_and_only_for_an_alias_row()
    {
        var aliases = new RecordingAliases();
        var store = new LiveStateStore { Aliases = aliases };
        var primedAtCall = new List<int>();

        Run((record, rows, state) => { primedAtCall.Add(aliases.Primed); return rows.Select(row => Known(1)).ToList(); },
            [Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceA)], store: store);
        Run((record, rows, state) => { primedAtCall.Add(aliases.Primed); return rows.Select(row => Known(1)).ToList(); },
            [Cond(ConditionFunctions.GetIsAliasRef, ConditionRunOn.Subject, SourceA, rawParam1: 2)], store: store);

        Assert.Equal(new[] { 0, 1 }, primedAtCall.ToArray());
    }

    [Fact]
    public void A_sex_read_that_fails_leaves_the_sex_unknown_and_does_not_escape()
    {
        var source = new DialogueSource(Npc(), 12, () => Pc(), null, _ => null, NpcSex: () => throw new RadicleException(default, "sex"), PlayerSex: () => throw new RadicleException(default, "sex"));
        int? seen = 5;

        Run((record, rows, state) => { seen = state.SexOf(On(ConditionRunOn.Subject)); return rows.Select(row => Known(1)).ToList(); },
            [Cond(ConditionFunctions.GetIsSex, ConditionRunOn.Subject, SourceA, rawParam1: 1), Cond(ConditionFunctions.GetIsSex, ConditionRunOn.Target, SourceA, rawParam1: 1)], source);

        Assert.Null(seen);
    }

    [Fact]
    public void Same_sex_as_pc_primes_both_npc_and_player_sex_before_calling_radicle()
    {
        int npcSexReads = 0, playerSexReads = 0, playerReads = 0;
        bool? seen = null;
        var source = new DialogueSource(Npc(), 12, () => { playerReads++; return Pc(); }, null, _ => null,
            NpcSex: () => { npcSexReads++; return 1; },
            PlayerSex: () => { playerSexReads++; return 0; });

        Run((record, rows, state) =>
        {
            seen = state.SameSexAsPc(On(ConditionRunOn.Subject));
            return rows.Select(row => Known(1)).ToList();
        }, [Cond(ConditionFunctions.SameSexAsPC, ConditionRunOn.Subject, SourceA)], source);

        Assert.Equal((1, 1, 1), (npcSexReads, playerSexReads, playerReads));
        Assert.False(seen);
    }

    [Fact]
    public void A_row_run_on_a_quest_alias_reads_the_actor_the_alias_holds_and_stays_unknown_when_it_holds_none()
    {
        var condition = Cond(ConditionFunctions.GetIsSex, ConditionRunOn.QuestAlias, SourceA, rawParam1: 1);
        int? seen = null;
        Reader read = (record, rows, state) => { seen = state.SexOf(On(ConditionRunOn.QuestAlias)); return rows.Select(row => Known(1)).ToList(); };

        var other = Run(read, [condition], Source() with { Alias = id => id == 0 ? Npc() with { Ref = Key(0x2001), Sex = 1 } : null });
        Assert.Equal((true, (int?)1), (other[0].Known, seen));

        var player = Run(read, [condition], Source() with { PlayerRef = Key(0x14), PlayerSex = () => 0, Alias = _ => Npc() with { Ref = Key(0x14), Sex = 1 } });
        Assert.Equal((true, (int?)0), (player[0].Known, seen));

        var speaker = Run(read, [condition], Source() with { NpcRef = Key(0x2000), NpcSex = () => 0, Alias = _ => Npc() with { Ref = Key(0x2000), Sex = 1 } });
        Assert.Equal((true, (int?)0), (speaker[0].Known, seen));

        var empty = Run(read, [condition], Source() with { Alias = _ => null });
        Assert.Equal((false, (int?)null), (empty[0].Known, seen));
    }

    sealed class RecordingAliases : IAliasState
    {
        public int Primed;

        public void Prime() => Primed++;

        public (FormKey Quest, int Alias, FormKey Reference, FormKey? Base)? Asked;

        public bool? IsAliasRef(FormKey quest, int alias, FormKey reference, FormKey? baseForm)
        {
            Asked = (quest, alias, reference, baseForm);
            return true;
        }
    }

    [Fact]
    public void A_failing_source_record_leaves_only_its_rows_unknown_and_is_reported_once()
    {
        var faults = new List<(Record, string)>();
        var conditions = new[]
        {
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceA),
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceB),
            Cond(ConditionFunctions.GetLevel, ConditionRunOn.Subject, SourceA),
        };

        var values = Run((record, rows, state) => record == SourceA
            ? throw new RadicleException(default, "bad record")
            : rows.Select(row => Known(4)).ToList(), conditions, fault: (record, error) => faults.Add((record, error.Message)));

        Assert.False(values[0].Known);
        Assert.True(values[1].Known);
        Assert.False(values[2].Known);
        Assert.Equal(new[] { (SourceA, "bad record") }, faults);
    }
}

public sealed class DialogueConversationEdgeTests
{
    static readonly FormKey Npc = new("Fallout4.esm", 0x19FD9);
    static readonly FormKey NpcVoice = new("Fallout4.esm", 0x1234);

    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static DialogueInfoData Info(uint id, string?[] texts, string? prompt = null, FormKey? previous = null)
    {
        var responses = texts.Select((text, i) => new DialogueResponse(null, Key(0x900 + (uint)i), (byte)(i + 1), 0, 0, 0, 0,
            new DialogueText(NameKind.Inline, text, 0), null, null)).ToList();
        var info = new DialogueInfo(null, null, null, null, previous, null, null, null, null,
            new DialogueText(NameKind.Absent, null, 0), responses, []);
        return new DialogueInfoData(Key(id), info, texts, prompt, []);
    }

    static DialogueTopicData Topic(uint id, string? name, byte category, string subtype, float priority, params DialogueInfoData[] infos) =>
        new(Key(id), name, category, subtype, priority, infos);

    static DialogueTopicData Player(uint id, string name, float priority, string line = "Line.") =>
        Topic(id, name, DialogueConversation.PlayerCategory, "CUST", priority, Info(id * 0x10, [line]));

    sealed class Fake(params DialogueTopicData[] topics) : IDialogueRecords
    {
        public HashSet<FormKey> Rejected { get; } = new();

        public List<FormKey> Asked { get; } = new();

        public List<(FormKey Npc, FormKey? Reference)> TopicLookups { get; } = new();

        public PackageTopic? Named { get; private set; }

        public FormKey? Voice { get; set; } = NpcVoice;

        public string SpeakerName(FormKey npc) => "Preston";

        public FormKey? VoiceType(FormKey npc) => Voice;

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc)
        {
            TopicLookups.Add((npc, null));
            return topics;
        }

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference)
        {
            TopicLookups.Add((npc, reference));
            return topics;
        }

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference, PackageTopic? named)
        {
            Named = named;
            return Topics(npc, reference);
        }

        public bool Eligible(FormKey npc, DialogueInfoData info)
        {
            Asked.Add(info.Key);
            return !Rejected.Contains(info.Key);
        }
    }

    static string Texts(IEnumerable<DialogueChoice> choices) => string.Join("|", choices.Select(c => c.Text));

    [Theory]
    [InlineData(null, "Hi there.")]
    [InlineData("GREE", "Halt.")]
    [InlineData("HELO", "Over here.")]
    public void A_forced_greet_opens_on_the_npc_line_of_its_topic_and_not_the_player_greeting(string? subtype, string opening)
    {
        var records = new Fake(
            Topic(1, "PlayerHello", DialogueConversation.PlayerCategory, "GREE", 0, Info(10, ["Hi there."]) with { PlayerSpoken = true }),
            Topic(2, "Greet", DialogueConversation.MiscCategory, "GREE", 0, Info(20, ["Halt."])),
            Topic(3, "Hello", DialogueConversation.MiscCategory, "HELO", 0, Info(30, ["Over here."])));
        var forced = subtype is null ? null : new PackageTopic(1, 0, null, subtype);

        Assert.Equal(opening, new DialogueConversation(Npc, records, new() { Forced = forced }).First.Line);
    }

    [Fact]
    public void A_forced_greet_skips_a_player_line_that_comes_first_in_its_topic()
    {
        var records = new Fake(Topic(2, "Greet", DialogueConversation.MiscCategory, "GREE", 0, Info(10, ["Hi there."]) with { PlayerSpoken = true }, Info(20, ["Halt."])));

        Assert.Equal("Halt.", new DialogueConversation(Npc, records, new() { Forced = new PackageTopic(1, 0, null, "GREE") }).First.Line);
    }

    [Fact]
    public void A_forced_greet_with_one_line_and_no_player_choices_keeps_the_dialogue_wheel()
    {
        var records = new Fake(Topic(2, "Greet", DialogueConversation.MiscCategory, "GREE", 5, Info(20, ["Halt."])));

        Assert.True(new DialogueConversation(Npc, records).IsBarkOnly);
        Assert.False(new DialogueConversation(Npc, records, new() { Forced = new PackageTopic(1, 0, null, "GREE") }).IsBarkOnly);
    }

    [Fact]
    public void A_forced_greet_whose_topic_is_missing_is_unavailable_instead_of_falling_back_to_another_greeting()
    {
        var records = new Fake(Topic(3, "Hello", DialogueConversation.MiscCategory, "HELO", 0, Info(30, ["Over here."])));

        var conversation = new DialogueConversation(Npc, records, new() { Forced = new PackageTopic(1, 0, null, "GREE") });

        Assert.True(conversation.ForcedUnavailable);
        Assert.Equal("", conversation.First.Line);
    }

    [Fact]
    public void A_forced_greet_with_a_specific_topic_opens_on_that_topic()
    {
        var records = new Fake(
            Topic(2, "Greet", DialogueConversation.MiscCategory, "GREE", 5, Info(20, ["Halt."])),
            Topic(4, "Scripted", DialogueConversation.MiscCategory, "CUST", 0, Info(40, ["We need to talk."])));

        var first = new DialogueConversation(Npc, records, new() { Forced = new PackageTopic(0, 4, Key(4), null) }).First;

        Assert.Equal("We need to talk.", first.Line);
    }

    [Fact]
    public void A_forced_greet_names_its_topic_to_the_records()
    {
        var records = new Fake(Topic(2, "Greet", DialogueConversation.MiscCategory, "GREE", 0, Info(20, ["Halt."])));
        var forced = new PackageTopic(1, 0, null, "GREE");

        _ = new DialogueConversation(Npc, records, new() { Forced = forced });

        Assert.Same(forced, records.Named);
    }

    [Fact]
    public void Responses_with_blank_text_are_skipped_but_keep_their_response_index_and_number()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Topic(1, "Hello", 7, "GREE", 0, Info(10, ["One", "", "Three"]))));

        var one = conversation.First;
        var three = conversation.Next(one.Id, 0)!;

        Assert.Equal("One", one.Line);
        Assert.Equal(1, one.Voice!.ResponseNumber);
        Assert.Equal("Three", three.Line);
        Assert.Equal(3, three.Voice!.ResponseNumber);
        Assert.Empty(one.Choices);
        Assert.True(one.AutoAdvance);
    }

    [Fact]
    public void Texts_and_responses_of_different_lengths_use_the_shorter_and_whitespace_is_not_spoken()
    {
        var shortTexts = Info(10, ["a", "b"]) with { Texts = new string?[] { "a" } };
        var longTexts = Info(20, ["c", "d"]) with { Texts = new string?[] { "c", "d", "e" } };
        var blankOnly = Info(30, ["x", "y"]) with { Texts = new string?[] { "  ", null } };

        var a = new DialogueConversation(Npc, new Fake(Topic(1, "G", 7, "GREE", 0, shortTexts))).First;
        var c = new DialogueConversation(Npc, new Fake(Topic(1, "G", 7, "GREE", 0, longTexts)));
        var x = new DialogueConversation(Npc, new Fake(Topic(1, "G", 7, "GREE", 0, blankOnly))).First;

        Assert.Equal(("a", ""), (a.Line, Texts(a.Choices)));
        var d = c.Next(c.First.Id, 0)!;
        Assert.Equal(("d", ""), (d.Line, Texts(d.Choices)));
        Assert.Equal(("", ""), (x.Line, Texts(x.Choices)));
    }

    [Fact]
    public void Four_player_topics_show_the_three_highest_priority_in_the_topic_slots_and_nothing_is_added_in_slot_one()
    {
        var first = new DialogueConversation(Npc, new Fake(Player(1, "A", 4), Player(2, "B", 3), Player(3, "C", 2), Player(4, "D", 1))).First;

        Assert.Equal("A|B|C", Texts(first.Choices));
        Assert.Equal(new int?[] { 0, 2, 3 }, first.Choices.Select(c => c.Slot).ToArray());
        Assert.DoesNotContain(first.Choices, c => c.Kind == DialogueChoiceKind.Exit);
        Assert.All(first.Choices, c => Assert.False(c.Used));
    }

    [Fact]
    public void Barter_is_offered_only_when_enabled_and_is_the_last_choice_labelled_by_the_game_translation_key()
    {
        var records = new Fake(Player(1, "A", 2), Player(2, "B", 1));

        var without = new DialogueConversation(Npc, records, new() { OffersTrade = false }).First;
        var absent = new DialogueConversation(Npc, records).First;
        var with = new DialogueConversation(Npc, records, new() { OffersTrade = true }).First;

        Assert.Equal("A|B", Texts(without.Choices));
        Assert.Equal("A|B", Texts(absent.Choices));
        Assert.Equal($"A|B|{DialogueConversation.BarterKey}", Texts(with.Choices));
        Assert.StartsWith("$", with.Choices[2].Text);
        Assert.Equal(DialogueChoiceKind.Trade, with.Choices[^1].Kind);
    }

    [Fact]
    public void Barter_takes_the_last_topic_slot_so_every_slot_is_unique()
    {
        var first = new DialogueConversation(Npc, new Fake(Player(1, "A", 4), Player(2, "B", 3), Player(3, "C", 2), Player(4, "D", 1)), new() { OffersTrade = true }).First;

        Assert.Equal($"A|B|{DialogueConversation.BarterKey}", Texts(first.Choices));
        Assert.Equal(new int?[] { 0, 2, DialogueConversation.TradeSlot }, first.Choices.Select(c => c.Slot).ToArray());
        Assert.Equal(first.Choices.Count, first.Choices.Select(c => c.Slot).Distinct().Count());
        Assert.True(first.Choices.Count <= DialogueNode.MaxChoices);
    }

    [Fact]
    public void Barter_stays_in_the_hub_after_a_topic_is_spoken_and_picking_its_slot_speaks_nothing()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Player(1, "A", 2), Player(2, "B", 1)), new() { OffersTrade = true });

        var after = conversation.Next(conversation.First.Id, 0)!;

        Assert.Equal($"B|A|{DialogueConversation.BarterKey}", Texts(after.Choices));
        Assert.Null(conversation.Next(after.Id, DialogueConversation.TradeSlot));
    }

    [Fact]
    public void Selecting_barter_closes_the_dialogue_with_the_trade_outcome()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Player(1, "A", 1)), new() { OffersTrade = true });
        var session = new DialogueSession(conversation.First);
        DialogueOutcome? outcome = null;
        session.Ended += o => outcome = o;
        for (int i = 0; i < 200 && session.State != DialogueState.Choosing; i++) session.Tick(0.1);

        Assert.True(session.Choose(DialogueConversation.TradeSlot));
        for (int i = 0; i < 50 && outcome is null; i++) session.Tick(0.1);

        Assert.Equal(DialogueOutcome.Trade, outcome);
    }

    [Fact]
    public void Give_orders_is_offered_only_when_enabled_and_takes_the_last_topic_slot()
    {
        var records = new Fake(Player(1, "A", 4), Player(2, "B", 3), Player(3, "C", 2), Player(4, "D", 1));

        var without = new DialogueConversation(Npc, records, new() { OffersTrade = false, OffersCommand = false }).First;
        var with = new DialogueConversation(Npc, records, new() { OffersCommand = true }).First;

        Assert.Equal("A|B|C", Texts(without.Choices));
        Assert.Equal($"A|B|{DialogueConversation.CommandKey}", Texts(with.Choices));
        Assert.StartsWith("$", with.Choices[2].Text);
        Assert.Equal(new int?[] { 0, 2, 3 }, with.Choices.Select(c => c.Slot).ToArray());
        Assert.Equal(DialogueChoiceKind.Command, with.Choices[2].Kind);
    }

    [Fact]
    public void Give_orders_and_barter_together_leave_one_topic_and_keep_every_slot_unique()
    {
        var first = new DialogueConversation(Npc, new Fake(Player(1, "A", 4), Player(2, "B", 3), Player(3, "C", 2)), new() { OffersTrade = true, OffersCommand = true }).First;

        Assert.Equal($"A|{DialogueConversation.CommandKey}|{DialogueConversation.BarterKey}", Texts(first.Choices));
        Assert.Equal(new int?[] { 0, 2, DialogueConversation.TradeSlot }, first.Choices.Select(c => c.Slot).ToArray());
        Assert.Equal(first.Choices.Count, first.Choices.Select(c => c.Slot).Distinct().Count());
    }

    [Fact]
    public void Selecting_give_orders_closes_the_dialogue_with_the_command_outcome()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Player(1, "A", 1)), new() { OffersCommand = true });
        var session = new DialogueSession(conversation.First);
        DialogueOutcome? outcome = null;
        session.Ended += o => outcome = o;
        for (int i = 0; i < 200 && session.State != DialogueState.Choosing; i++) session.Tick(0.1);

        Assert.True(session.Choose(3));
        for (int i = 0; i < 50 && outcome is null; i++) session.Tick(0.1);

        Assert.Equal(DialogueOutcome.Command, outcome);
    }

    [Fact]
    public void Equal_priority_topics_keep_the_order_they_were_listed_in()
    {
        var first = new DialogueConversation(Npc, new Fake(Player(1, "First", 2), Player(2, "Second", 2), Player(3, "Third", 2))).First;

        Assert.Equal("First|Second|Third", Texts(first.Choices));
    }

    [Fact]
    public void A_used_topic_moves_behind_the_unused_ones_and_stays_marked_used()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Player(1, "A", 3), Player(2, "B", 2), Player(3, "C", 1)));
        var hub = conversation.First;

        var after = conversation.Next(hub.Id, 2)!;

        Assert.Equal("A|C|B", Texts(after.Choices));
        Assert.Equal(new[] { false, false, true }, after.Choices.Select(c => c.Used).ToArray());
        Assert.Equal(new int?[] { 0, 2, 3 }, after.Choices.Select(c => c.Slot).ToArray());
    }

    [Fact]
    public void Picking_a_used_topic_again_speaks_it_again_and_it_stays_last_among_three()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Player(1, "A", 3, "Line A."), Player(2, "B", 2), Player(3, "C", 1)));
        var afterA = conversation.Next(conversation.First.Id, 0)!;

        var again = conversation.Next(afterA.Id, 3)!;

        Assert.Equal("Line A.", again.Line);
        Assert.Equal("B|C|A", Texts(again.Choices));
        Assert.True(again.Choices.Single(c => c.Text == "A").Used);
    }

    [Fact]
    public void With_four_topics_a_used_one_is_pushed_out_of_the_three_slots()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Player(1, "A", 4), Player(2, "B", 3), Player(3, "C", 2), Player(4, "D", 1)));

        var after = conversation.Next(conversation.First.Id, 0)!;

        Assert.Equal("B|C|D", Texts(after.Choices));
        Assert.All(after.Choices, c => Assert.False(c.Used));
    }

    [Fact]
    public void A_topic_with_no_prompt_and_a_blank_or_missing_name_is_hidden()
    {
        var noName = Topic(1, null, 0, "CUST", 5, Info(10, ["Line."]));
        var blankName = Topic(2, "  ", 0, "CUST", 4, Info(20, ["Line."]));
        var prompted = Topic(3, null, 0, "CUST", 3, Info(30, ["Line."], prompt: "Ask me"));

        var first = new DialogueConversation(Npc, new Fake(noName, blankName, prompted)).First;

        Assert.Equal("Ask me", Texts(first.Choices));
        Assert.Equal(0, first.Choices[0].Slot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_prompt_falls_back_to_the_topic_name(string prompt)
    {
        var topic = Topic(1, "Name", 0, "CUST", 1, Info(10, ["Line."], prompt: prompt));

        var first = new DialogueConversation(Npc, new Fake(topic)).First;

        Assert.Equal("Name", Texts(first.Choices));
    }

    [Fact]
    public void The_prompt_of_the_first_spoken_info_replaces_the_topic_name()
    {
        var topic = Topic(1, "Name", 0, "CUST", 1, Info(10, [""], prompt: "Hidden prompt"), Info(11, ["Spoken."], prompt: "Shown prompt"));

        var first = new DialogueConversation(Npc, new Fake(topic)).First;

        Assert.Equal("Shown prompt", Texts(first.Choices));
    }

    [Fact]
    public void A_silent_hub_is_called_hub_and_response_nodes_are_named_by_info_id_with_a_shared_counter()
    {
        var silent = new DialogueConversation(Npc, new Fake(Player(1, "Ask", 1))).First;
        Assert.Equal("hub.0", silent.Id);

        var records = new Fake(
            Topic(1, "G", 7, "GREE", 0, Info(0x10, ["A", "B"])),
            Topic(2, "Ask", 0, "CUST", 1, Info(0x2B, ["C"])));
        var conversation = new DialogueConversation(Npc, records);
        var a = conversation.First;
        var b = conversation.Next(a.Id, 0)!;
        var c = conversation.Next(b.Id, 0)!;

        Assert.Equal(new[] { "00000010.0", "00000010.1", "0000002B.2" }, new[] { a.Id, b.Id, c.Id });
    }

    [Fact]
    public void A_spoken_node_can_exit_and_forces_the_line_while_the_silent_hub_can_exit_without_forcing()
    {
        var spoken = new DialogueConversation(Npc, new Fake(Topic(1, "G", 7, "GREE", 0, Info(10, ["Hi."])))).First;
        var silent = new DialogueConversation(Npc, new Fake(Player(1, "Ask", 1))).First;

        Assert.Equal((true, true, 0), (spoken.CanExit, spoken.ForceLine, spoken.LineDurationMs));
        Assert.Equal((true, false, 0), (silent.CanExit, silent.ForceLine, silent.LineDurationMs));
        Assert.Null(silent.Voice);
    }

    [Fact]
    public void A_greeting_falls_to_a_lower_priority_topic_when_the_higher_one_has_nothing_eligible()
    {
        var records = new Fake(
            Topic(1, "High", 7, "GREE", 5, Info(10, ["High line."])),
            Topic(2, "Low", 7, "GREE", 1, Info(20, ["Low line."])));
        records.Rejected.Add(Key(10));

        Assert.Equal("Low line.", new DialogueConversation(Npc, records).First.Line);
    }

    [Fact]
    public void A_greeting_with_nothing_spoken_or_eligible_falls_back_to_hello_then_to_a_silent_hub()
    {
        var blankGreeting = Topic(1, "G", 7, "GREE", 5, Info(10, [""]));
        var hello = Topic(2, "H", 7, "HELO", 0, Info(20, ["Hello line."]));
        var records = new Fake(blankGreeting, hello);

        var withHello = new DialogueConversation(Npc, records).First;
        records.Rejected.Add(Key(20));
        var silent = new DialogueConversation(Npc, records).First;

        Assert.Equal("Hello line.", withHello.Line);
        Assert.Equal(("", ""), (silent.Line, Texts(silent.Choices)));
    }

    [Fact]
    public void A_greeting_is_always_preferred_over_hello_even_with_a_lower_priority()
    {
        var first = new DialogueConversation(Npc, new Fake(
            Topic(1, "H", 7, "HELO", 9, Info(10, ["Hello line."])),
            Topic(2, "G", 7, "GREE", 0, Info(20, ["Greeting line."])))).First;

        Assert.Equal("Greeting line.", first.Line);
    }

    [Fact]
    public void A_greeting_subtype_outside_the_misc_category_is_an_ordinary_topic()
    {
        var first = new DialogueConversation(Npc, new Fake(Topic(1, "Looks like a greeting", 0, "GREE", 0, Info(10, ["Hi."])))).First;

        Assert.Equal("", first.Line);
        Assert.Equal("Looks like a greeting", Texts(first.Choices));
    }

    [Fact]
    public void Topics_in_other_categories_never_reach_the_hub()
    {
        var first = new DialogueConversation(Npc, new Fake(
            Topic(1, "Combat", 3, "CUST", 9, Info(10, ["Line."])),
            Topic(2, "Misc", DialogueConversation.MiscCategory, "CUST", 9, Info(20, ["Line."])))).First;

        Assert.Empty(first.Choices);
    }

    [Fact]
    public void The_first_info_in_chain_order_is_the_one_that_is_spoken_and_unspoken_ones_are_not_asked_about()
    {
        var records = new Fake(Topic(1, "T", 0, "CUST", 1,
            Info(22, [""]), Info(20, ["Second."], previous: Key(21)), Info(21, ["First."])));
        var conversation = new DialogueConversation(Npc, records);

        var spoken = conversation.Next(conversation.First.Id, 0)!;

        Assert.Equal("First.", spoken.Line);
        Assert.Equal(Key(21), spoken.Voice!.Info);
        Assert.Equal([Key(21)], records.Asked.Distinct());
    }

    [Fact]
    public void A_missing_npc_voice_type_leaves_the_voice_ref_without_one()
    {
        var records = new Fake(Topic(1, "G", 7, "GREE", 0, Info(10, ["Hi."]))) { Voice = null };

        Assert.Null(new DialogueConversation(Npc, records).First.Voice!.VoiceType);
    }

    [Fact]
    public void A_hub_slot_with_no_topic_behind_it_has_no_next_node()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Player(1, "A", 2), Player(2, "B", 1)));

        Assert.Null(conversation.Next(conversation.First.Id, 3));
        Assert.Null(conversation.Next(conversation.First.Id, -1));
        Assert.Equal("Line.", conversation.Next(conversation.First.Id, 2)!.Line);
    }

    [Fact]
    public void The_node_between_responses_has_no_choices_and_advances_by_itself_and_only_the_last_one_has_the_hub()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Topic(1, "G", 7, "GREE", 0, Info(10, ["a", "b", "c"])), Player(2, "Ask", 1)));
        var a = conversation.First;
        var b = conversation.Next(a.Id, 0)!;
        var c = conversation.Next(b.Id, 0)!;

        Assert.Empty(a.Choices);
        Assert.Empty(b.Choices);
        Assert.All(new[] { a, b, c }, node => Assert.True(node.AutoAdvance));
        Assert.Equal("Ask", Texts(c.Choices));
    }

    [Fact]
    public void In_chain_order_a_previous_info_outside_the_topic_is_ignored_and_a_late_listed_parent_comes_first()
    {
        var outside = Info(1, ["a"], previous: Key(99));
        var plain = Info(2, ["b"]);
        var child = Info(3, ["c"], previous: Key(4));
        var parent = Info(4, ["d"]);

        Assert.Equal([Key(1), Key(2)], DialogueConversation.InChainOrder([outside, plain]).Select(i => i.Key));
        Assert.Equal([Key(2), Key(4), Key(3)], DialogueConversation.InChainOrder([child, plain, parent]).Select(i => i.Key));
        Assert.Empty(DialogueConversation.InChainOrder([]));
    }

    [Fact]
    public void An_info_that_is_its_own_previous_is_still_placed_once()
    {
        var self = Info(5, ["x"], previous: Key(5));

        Assert.Equal([Key(5)], DialogueConversation.InChainOrder([self]).Select(i => i.Key));
    }

    [Fact]
    public void A_missing_records_source_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new DialogueConversation(Npc, null!));
    }

    [Fact]
    public void Conversation_forwards_reference_to_topics_once_on_open_and_refreshes_after_speaking()
    {
        var npcRef = Key(0x5555);
        var records = new Fake(Topic(2, "Settlements", 0, "CUST", 1, Info(20, ["Sanctuary."])));
        var conversation = new DialogueConversation(Npc, records, new() { Reference = npcRef });
        Assert.Single(records.TopicLookups);
        Assert.Equal((Npc, (FormKey?)npcRef), records.TopicLookups[0]);

        var slot = conversation.First.Choices.First(c => c.Text == "Settlements").Slot!.Value;
        _ = conversation.Next(conversation.First.Id, slot)!;

        Assert.Equal(2, records.TopicLookups.Count);
        Assert.Equal((Npc, (FormKey?)npcRef), records.TopicLookups[1]);
    }
}

public sealed class DialogueResultTests
{
    static readonly FormKey Npc = new("Fallout4.esm", 0x19FD9);
    static readonly FormKey Quest = new("Fallout4.esm", 0x400);
    static readonly FormKey Scene = new("Fallout4.esm", 0x500);

    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static DialogueInfoData Info(uint id, string text, string? prompt = null, bool player = false, InfoResult? result = null, FormKey? startScene = null, ushort? flags = null)
    {
        var responses = new List<DialogueResponse> { new(null, Key(0x900), 1, 0, 0, 0, 0, new DialogueText(NameKind.Inline, text, 0), null, null) };
        var info = new DialogueInfo(flags, null, null, null, null, null, null, null, startScene, new DialogueText(NameKind.Absent, null, 0), responses, []);
        return new DialogueInfoData(Key(id), info, [text], prompt, [], Quest, player, result);
    }

    static DialogueTopicData Topic(uint id, string? name, byte category, params DialogueInfoData[] infos) => new(Key(id), name, category, "", 0, infos);

    sealed class Recorder : IDialogueEffects
    {
        public List<string> Ran { get; } = new();

        public IReadOnlyList<EffectOutcome> RunEffects(DialogueInfoData info, bool end)
        {
            Ran.Add($"{info.Key.LocalId:X}:{(end ? "end" : "begin")}");
            return [new EffectOutcome(end ? "end" : "begin", EffectStatus.Applied, "recorded")];
        }
    }

    sealed class Throwing(bool end = true, bool begin = true) : IDialogueEffects
    {
        public bool Attempted { get; private set; }

        public IReadOnlyList<EffectOutcome> RunEffects(DialogueInfoData info, bool isEnd)
        {
            Attempted |= isEnd;
            return (isEnd ? end : begin) ? throw new InvalidOperationException("effect broke") : [];
        }
    }

    sealed class ThrowingStarter : ISceneStarter
    {
        public EffectOutcome Start(FormKey scene) => throw new InvalidOperationException("scene broke");
    }

    sealed class Starter : ISceneStarter
    {
        public List<FormKey> Started { get; } = new();

        public EffectOutcome Start(FormKey scene)
        {
            Started.Add(scene);
            return new EffectOutcome("scene-start", EffectStatus.Applied, "started");
        }
    }

    sealed class QuietWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "absent");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
    }

    static SceneDef QueuedScene(string key) => new(key, "000400:Fallout4.esm", [], [], null, null);

    [Fact]
    public void ADialogueResultThatStartsASceneQueuesItOnTheSceneRuntime()
    {
        var runtime = new SceneRuntime(key => key == "000500:Fallout4.esm" ? QueuedScene(key) : null, new QuietWorld());
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hi.", startScene: Scene)) with { Subtype = "GREE" }], new SceneData(Scene, []));
        var conversation = new DialogueConversation(Npc, records, new() { Scenes = new SceneRuntimeStarter(runtime) });

        conversation.NodeStarted(conversation.First.Id);

        Assert.True(runtime.IsPlaying("000500:Fallout4.esm"));
        Assert.Contains(conversation.EffectLog, e => e.Outcome is { Effect: "scene-start", Status: EffectStatus.Applied });
    }

    [Fact]
    public void ASceneTheRuntimeDoesNotKnowIsARefusedEffectNotAStartedScene()
    {
        var runtime = new SceneRuntime(_ => null, new QuietWorld());

        var outcome = new SceneRuntimeStarter(runtime).Start(Scene);

        Assert.Equal(EffectStatus.Refused, outcome.Status);
        Assert.False(runtime.IsPlaying("000500:Fallout4.esm"));
        Assert.Contains("000500:Fallout4.esm", outcome.Detail);
    }

    sealed class Fake(IReadOnlyList<DialogueTopicData> topics, SceneData? scene = null) : IDialogueRecords
    {
        public bool LastPhaseOpen { get; set; } = true;

        public Func<DialogueInfoData, bool>? Gate { get; set; }

        public string SpeakerName(FormKey npc) => "MacCready";

        public FormKey? VoiceType(FormKey npc) => null;

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc) => topics;

        public bool Eligible(FormKey npc, DialogueInfoData info) => Gate?.Invoke(info) ?? true;

        public SceneData? SceneOf(FormKey key) => key == Scene ? scene : null;

        public bool PhaseOpen(FormKey npc, FormKey? reference, SceneData data, ScenePhaseData phase) => phase.Name != "Last" || LastPhaseOpen;

        public List<FormKey> Chosen { get; } = new();

        public bool? ChooseLine(DialogueTopicData topic, DialogueInfoData info)
        {
            Chosen.Add(info.Key);
            return null;
        }
    }

    static (Fake Records, Recorder Effects, Starter Starter, DialogueConversation Conversation) Meet(bool lastOpen = true, ISceneStarter? host = null, ushort? beginReplyFlags = null, ushort? beginPlayerFlags = null, bool hub = false)
    {
        var yes = Topic(10, null, 2, Info(11, "You've got a deal.", "Yes", true));
        var no = Topic(12, null, 2, Info(13, "No way.", "No", true));
        var yesReply = Topic(14, null, 2, Info(15, "Lead on.", result: new InfoResult(null, 30, false)));
        var noReply = Topic(16, null, 2, Info(17, "Sticks and stones.", result: new InfoResult(null, 20, false)));
        var begin = Topic(18, null, 2, Info(19, "Opening line.", "Interested", true, startScene: beginPlayerFlags is null ? null : Scene, flags: beginPlayerFlags));
        var beginReply = Topic(20, null, 2, Info(21, "Joking?", result: new InfoResult(null, null, false), flags: beginReplyFlags));
        var phases = new List<ScenePhaseData>
        {
            new("Begin", [], [new SceneOption(SceneBranch.Positive, begin, beginReply)], null),
            new("Last", [], [new SceneOption(SceneBranch.Positive, yes, yesReply), new SceneOption(SceneBranch.Negative, no, noReply)], null),
        };
        var greeting = Info(1, "Hey, you.", result: new InfoResult(null, null, false, "Begin"), startScene: Scene);
        var topics = new List<DialogueTopicData> { Topic(2, "Hello", 7, greeting) with { Subtype = "GREE" } };
        if (hub)
            topics.Add(Topic(3, "Ask", 0, Info(4, "Answer.", "Ask")));
        var records = new Fake(topics, new SceneData(Scene, phases)) { LastPhaseOpen = lastOpen };
        var effects = new Recorder();
        var starter = new Starter();
        return (records, effects, starter, new DialogueConversation(Npc, records, new() { Effects = effects, Scenes = host ?? starter }));
    }

    static DialogueNode Pick(DialogueConversation conversation, DialogueNode node, string text) =>
        conversation.Next(node.Id, node.Choices.Single(c => c.Text == text).Slot!.Value)!;

    static DialogueNode ToFirstChoice(DialogueConversation conversation, DialogueNode node)
    {
        while (node.AutoAdvance && (node.ChoicesAfterFinish?.Invoke() ?? node.Choices).Count == 0 && conversation.Next(node.Id, 0) is { } more)
            node = more;
        return node;
    }

    static DialogueNode ToFinalChoice(DialogueConversation conversation)
    {
        var menu = ToFirstChoice(conversation, conversation.First);
        return ToFirstChoice(conversation, Pick(conversation, menu, "Interested"));
    }

    static DialogueTopicData Greeting(uint id, byte category, params DialogueInfoData[] infos) => new(Key(id), null, category, "GREE", 0, infos);

    static Fake PlayerAndNpcGreetings() => new([
        Greeting(1, DialogueConversation.MiscCategory, Info(2, "Npc hello.")),
        Greeting(3, DialogueConversation.PlayerCategory, Info(4, "Player hello.", player: true, result: new InfoResult(63, null, false)))]);

    [Fact]
    public void APlayerGreetingSpeaksFirstInThePlayersVoiceThenTheNpcGreetsAfterItsBeginEffects()
    {
        var effects = new Recorder();
        var records = PlayerAndNpcGreetings();
        records.Gate = info => info.Key != Key(2) || effects.Ran.Contains("4:begin");
        var conversation = new DialogueConversation(Npc, records, new() { Effects = effects });
        var first = conversation.First;
        Assert.Equal(("Player hello.", DialogueConversation.PlayerSpeakerName), (first.Line, first.SpeakerName));
        Assert.True(first.Voice!.PlayerLine);
        Assert.Null(first.Voice.VoiceType);
        Assert.Empty(first.Choices);
        Assert.False(conversation.IsBarkOnly);
        conversation.NodeStarted(first.Id);
        Assert.Equal(["4:begin"], effects.Ran);
        var reply = conversation.Next(first.Id, 0)!;
        Assert.Equal(("Npc hello.", "MacCready"), (reply.Line, reply.SpeakerName));
        Assert.False(reply.Voice!.PlayerLine);
    }

    [Fact]
    public void ALineThePlayerPicksInASceneOrTheTopicListIsReported()
    {
        var (records, _, _, conversation) = Meet();
        Pick(conversation, ToFirstChoice(conversation, conversation.First), "Interested");
        Assert.Equal([Key(19)], records.Chosen);

        var hub = new Fake([Topic(3, "Ask", 0, Info(4, "Answer.", "Ask"))]);
        var asking = new DialogueConversation(Npc, hub);
        Pick(asking, ToFirstChoice(asking, asking.First), "Ask");
        Assert.Equal([Key(4)], hub.Chosen);
    }

    [Fact]
    public void APlayerGreetingWithNoNpcGreetingGoesStraightToTheTopics()
    {
        var records = new Fake([Greeting(3, DialogueConversation.PlayerCategory, Info(4, "Player hello.", player: true))]);
        var conversation = new DialogueConversation(Npc, records);
        var next = conversation.Next(conversation.First.Id, 0)!;
        Assert.Equal("", next.Line);
        Assert.True(next.AutoAdvance);
    }

    [Fact]
    public void APackageBarkSkipsThePlayerGreetingAndKeepsTheNpcLine()
    {
        var conversation = new DialogueConversation(Npc, PlayerAndNpcGreetings(), new() { BarkOnly = true });
        Assert.Equal(("Npc hello.", "MacCready"), (conversation.First.Line, conversation.First.SpeakerName));
        Assert.True(conversation.IsBarkOnly);
    }

    [Fact]
    public void TheGreetingStartsItsSceneExactlyOnce()
    {
        var (_, _, starter, conversation) = Meet();
        Assert.Empty(starter.Started);
        conversation.NodeStarted(conversation.First.Id);
        Assert.Equal([Scene], starter.Started);
        conversation.NodeStarted(conversation.First.Id);
        _ = ToFirstChoice(conversation, conversation.First);
        Assert.Single(starter.Started);
    }

    [Fact]
    public void AfterTheGreetingThePlayerGetsTheScenePhaseMenu()
    {
        var (_, _, _, conversation) = Meet();
        var menu = ToFirstChoice(conversation, conversation.First);
        Assert.Equal(["Interested"], menu.Choices.Select(c => c.Text));
    }

    [Fact]
    public void AcceptingRunsTheOnEndStageOfTheReplyExactlyOnce()
    {
        var (_, effects, _, conversation) = Meet();
        var final = ToFinalChoice(conversation);
        Assert.Equal(["Yes", "No"], final.Choices.Select(c => c.Text));
        var said = Pick(conversation, final, "Yes");
        Assert.Equal("You've got a deal.", said.Line);
        var npcReply = conversation.Next(said.Id, 0)!;
        Assert.Equal("Lead on.", npcReply.Line);
        Assert.DoesNotContain("F:end", effects.Ran);
        conversation.NodeFinished(npcReply.Id);
        Assert.Equal(1, effects.Ran.Count(r => r == "F:end"));
        conversation.NodeFinished(npcReply.Id);
        conversation.Next(npcReply.Id, 0);
        Assert.Equal(1, effects.Ran.Count(r => r == "F:end"));
        Assert.DoesNotContain("11:end", effects.Ran);
    }

    [Fact]
    public void DecliningRunsTheDeclineStageAndNotTheAcceptStage()
    {
        var (_, effects, _, conversation) = Meet();
        var npcReply = conversation.Next(Pick(conversation, ToFinalChoice(conversation), "No").Id, 0)!;
        conversation.Next(npcReply.Id, 0);
        Assert.Contains("11:end", effects.Ran);
        Assert.DoesNotContain("F:end", effects.Ran);
    }

    static DialogueSession Drive(DialogueConversation conversation, DialogueNode first)
    {
        var session = new DialogueSession(first);
        session.NodeStarted += node => conversation.NodeStarted(node.Id);
        session.NodeFinished += node => conversation.NodeFinished(node.Id);
        conversation.NodeStarted(first.Id);
        return session;
    }

    static void Tick(DialogueSession session, double seconds)
    {
        for (double t = 0; t < seconds; t += 0.01)
            session.Tick(0.01);
    }

    static DialogueNode ReplyAfterYes(DialogueConversation conversation) =>
        conversation.Next(Pick(conversation, ToFinalChoice(conversation), "Yes").Id, 0)!;

    [Fact]
    public void ACancelledReplyThatNeverFinishedRunsNoEndResult()
    {
        var (_, effects, _, conversation) = Meet();
        var reply = ReplyAfterYes(conversation);
        Assert.Equal("Lead on.", reply.Line);
        var session = Drive(conversation, reply);
        Assert.Equal(DialogueState.Speaking, session.State);
        Tick(session, 0.5);
        session.Abort();
        Tick(session, 3);
        Assert.DoesNotContain("F:end", effects.Ran);
    }

    [Fact]
    public void AReplyThatFinishesRunsItsEndResultOnceThroughTheSessionEvent()
    {
        var (_, effects, _, conversation) = Meet();
        var reply = ReplyAfterYes(conversation);
        var session = Drive(conversation, reply);
        Tick(session, 0.5);
        Assert.DoesNotContain("F:end", effects.Ran);
        Tick(session, 2);
        Assert.Equal(DialogueState.Waiting, session.State);
        Assert.Equal(1, effects.Ran.Count(r => r == "F:end"));
        Tick(session, 1);
        Assert.Equal(1, effects.Ran.Count(r => r == "F:end"));
    }

    [Fact]
    public void APhaseWithFalseStartConditionsIsSkipped()
    {
        var (_, _, _, conversation) = Meet(lastOpen: false, hub: true);
        var final = ToFinalChoice(conversation);
        Assert.DoesNotContain(final.Choices, c => c.Text is "Yes" or "No");
        Assert.Contains(final.ChoicesAfterFinish!(), c => c.Text == "Ask");
    }

    [Fact]
    public void WithoutASceneStarterTheSceneIsReportedNotStarted()
    {
        var (records, _, _, _) = Meet();
        var conversation = new DialogueConversation(Npc, records);
        Assert.Empty(conversation.EffectLog);
        conversation.NodeStarted(conversation.First.Id);
        Assert.Contains(conversation.EffectLog, e => e.Outcome is { Effect: "scene-start", Status: EffectStatus.Refused });
    }

    [Fact]
    public void AnInfoWithOnlyAFragmentRunsItsBeginAndEndEffectsEachExactlyOnce()
    {
        var vmad = new InfoResult(null, null, true, null, new OpenCommonwealth.Services.Papyrus.Vmad.InfoVmadParse("F_Info", [], [new OpenCommonwealth.Services.Papyrus.Vmad.InfoFragmentRow(true, "F_Info", "Fragment_End")], null));
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hey, you.", result: vmad)) with { Subtype = "GREE" }]);
        var effects = new Recorder();
        var conversation = new DialogueConversation(Npc, records, new() { Effects = effects });
        var first = conversation.First!;
        Assert.Empty(effects.Ran);
        conversation.NodeStarted(first.Id);
        conversation.NodeStarted(first.Id);
        Assert.Equal(["1:begin"], effects.Ran);
        conversation.NodeFinished(first.Id);
        conversation.NodeFinished(first.Id);
        conversation.Next(first.Id, 0);
        Assert.Equal(["1:begin", "1:end"], effects.Ran);
    }

    [Fact]
    public void ABuiltButNeverShownConversationRunsNoBeginEffect()
    {
        var result = new InfoResult(30, null, false);
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hey, you.", result: result)) with { Subtype = "GREE" }]);
        var effects = new Recorder();
        _ = new DialogueConversation(Npc, records, new() { Effects = effects });
        Assert.Empty(effects.Ran);
    }

    [Fact]
    public void ThePlayerMenuAfterAnInfoIsRebuiltAfterItsEndResultRan()
    {
        var effects = new Recorder();
        var greeting = Info(1, "Hi.", result: new InfoResult(null, 5, false));
        var ask = Topic(3, "Ask", 0, Info(4, "Answer.", "Ask"));
        var records = new Fake([Topic(2, "Hello", 7, greeting) with { Subtype = "GREE" }, ask]) { Gate = i => i.Key.LocalId != 4 || effects.Ran.Contains("1:end") };
        var conversation = new DialogueConversation(Npc, records, new() { Effects = effects });
        var first = conversation.First;
        Assert.DoesNotContain(first.Choices, c => c.Text == "Ask");
        conversation.NodeFinished(first.Id);
        var after = first.ChoicesAfterFinish!();
        var asked = Assert.Single(after, c => c.Text == "Ask");
        Assert.Equal("Answer.", conversation.Next(first.Id, asked.Slot!.Value)!.Line);
    }

    [Fact]
    public void QuestTopicsAddedDuringConversationAppearAfterTheCurrentLineFinishes()
    {
        var greeting = Info(1, "Hi.", result: new InfoResult(null, 5, false));
        var topics = new List<DialogueTopicData> { Topic(2, "Hello", 7, greeting) with { Subtype = "GREE" } };
        var conversation = new DialogueConversation(Npc, new Fake(topics), new() { Effects = new Recorder() });
        var first = conversation.First;
        Assert.DoesNotContain(first.Choices, c => c.Text == "New quest");

        topics.Add(Topic(3, "New quest", 0, Info(4, "The quest started.", "New quest")));
        conversation.NodeFinished(first.Id);

        var choice = Assert.Single(first.ChoicesAfterFinish!(), c => c.Text == "New quest");
        Assert.Equal("The quest started.", conversation.Next(first.Id, choice.Slot!.Value)!.Line);
    }

    [Fact]
    public void QuestTopicsAddedDuringAPlainLineAppearWhenItFinishes()
    {
        var topics = new List<DialogueTopicData> { Topic(2, "Hello", 7, Info(1, "Hi.")) with { Subtype = "GREE" } };
        var conversation = new DialogueConversation(Npc, new Fake(topics));
        var first = conversation.First;
        topics.Add(Topic(3, "New quest", 0, Info(4, "The quest started.", "New quest")));

        conversation.NodeFinished(first.Id);

        Assert.Contains(first.ChoicesAfterFinish!(), c => c.Text == "New quest");
    }

    static DialogueConversation Greeting(IDialogueEffects effects, Func<DialogueInfoData, bool>? gate = null)
    {
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hi.", result: new InfoResult(30, 5, false))) with { Subtype = "GREE" }, Topic(3, "Ask", 0, Info(4, "Answer.", "Ask"))]) { Gate = gate };
        return new DialogueConversation(Npc, records, new() { Effects = effects });
    }

    [Fact]
    public void ASingleLineBarkRunsItsQuestEffectsOnce()
    {
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hi.", result: new InfoResult(30, 5, false))) with { Subtype = "GREE" }]);
        var effects = new Recorder();
        var conversation = new DialogueConversation(Npc, records, new() { Effects = effects });

        Assert.True(conversation.IsBarkOnly);
        Assert.Empty(effects.Ran);
        conversation.NodeStarted(conversation.First.Id);
        conversation.NodeFinished(conversation.First.Id);
        conversation.NodeStarted(conversation.First.Id);
        conversation.NodeFinished(conversation.First.Id);
        Assert.Equal(["1:begin", "1:end"], effects.Ran);
    }

    [Fact]
    public void AMultiLineGreetingWithQuestEffectsUsesTheFullDialogueLifecycle()
    {
        var greeting = Info(1, "First.", result: new InfoResult(30, 5, false));
        var response = greeting.Info.Responses[0];
        greeting = greeting with
        {
            Info = greeting.Info with { Responses = [response, response with { Number = 2 }] },
            Texts = ["First.", "Second."],
        };
        var records = new Fake([Topic(2, "Hello", 7, greeting) with { Subtype = "GREE" }]);
        var effects = new Recorder();
        var conversation = new DialogueConversation(Npc, records, new() { Effects = effects });

        Assert.False(conversation.IsBarkOnly);
        conversation.NodeStarted(conversation.First.Id);
        conversation.NodeFinished(conversation.First.Id);
        Assert.Equal(["1:begin"], effects.Ran);
        var last = conversation.Next(conversation.First.Id, 0)!;
        Assert.Equal("Second.", last.Line);
        conversation.NodeStarted(last.Id);
        conversation.NodeFinished(last.Id);
        conversation.NodeFinished(last.Id);
        Assert.Equal(["1:begin", "1:end"], effects.Ran);
    }

    [Fact]
    public void MissingEffectsRunnerReportsRefusalOnce()
    {
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hi.", result: new InfoResult(30, null, false))) with { Subtype = "GREE" }]);
        var conversation = new DialogueConversation(Npc, records);
        conversation.NodeStarted(conversation.First.Id);
        conversation.NodeStarted(conversation.First.Id);

        var outcome = Assert.Single(conversation.EffectLog).Outcome;
        Assert.Equal((EffectStatus.Refused, "info-begin"), (outcome.Status, outcome.Effect));
        Assert.Contains("no dialogue effects runner", outcome.Detail);
    }

    [Fact]
    public void AnEffectThatThrowsAtBeginIsAFailedOutcomeAndTheSceneStillStarts()
    {
        var starter = new Starter();
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hi.", result: new InfoResult(30, null, false), startScene: Scene)) with { Subtype = "GREE" }], new SceneData(Scene, []));
        var conversation = new DialogueConversation(Npc, records, new() { Effects = new Throwing(), Scenes = starter });
        conversation.NodeStarted(conversation.First.Id);
        var failed = Assert.Single(conversation.EffectLog, e => e.Outcome.Status == EffectStatus.Failed);
        Assert.Equal("info-begin", failed.Outcome.Effect);
        Assert.Contains("effect broke", failed.Outcome.Detail);
        Assert.Equal([Scene], starter.Started);
        conversation.NodeStarted(conversation.First.Id);
        Assert.Single(conversation.EffectLog, e => e.Outcome.Status == EffectStatus.Failed);
    }

    [Fact]
    public void AnEffectThatThrowsAtEndIsFailedOnceAndTheMenuIsStillRebuilt()
    {
        var effects = new Throwing(begin: false);
        var conversation = Greeting(effects, i => i.Key.LocalId != 4 || effects.Attempted);
        var first = conversation.First;
        Assert.DoesNotContain(first.Choices, c => c.Text == "Ask");
        conversation.NodeFinished(first.Id);
        conversation.NodeFinished(first.Id);
        Assert.Equal("info-end", Assert.Single(conversation.EffectLog, e => e.Outcome.Status == EffectStatus.Failed).Outcome.Effect);
        Assert.Contains(first.ChoicesAfterFinish!(), c => c.Text == "Ask");
    }

    [Fact]
    public void ASceneStarterThatThrowsIsAFailedOutcome()
    {
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hi.", result: new InfoResult(null, null, false), startScene: Scene)) with { Subtype = "GREE" }], new SceneData(Scene, []));
        var conversation = new DialogueConversation(Npc, records, new() { Scenes = new ThrowingStarter() });
        conversation.NodeStarted(conversation.First.Id);
        var outcome = Assert.Single(conversation.EffectLog).Outcome;
        Assert.Equal((EffectStatus.Failed, "scene-start"), (outcome.Status, outcome.Effect));
        Assert.Contains("scene broke", outcome.Detail);
    }

    [Fact]
    public void AMenuRebuildThatThrowsIsReportedAndTheOldMenuStillPicks()
    {
        bool broken = false;
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hi.", result: new InfoResult(null, 5, false))) with { Subtype = "GREE" }, Topic(3, "Ask", 0, Info(4, "Answer.", "Ask"))])
        {
            Gate = _ => broken ? throw new InvalidOperationException("records gone") : true,
        };
        var conversation = new DialogueConversation(Npc, records, new() { Effects = new Recorder() });
        var first = conversation.First;
        broken = true;
        conversation.NodeFinished(first.Id);
        var outcome = Assert.Single(conversation.EffectLog, e => e.Outcome.Status == EffectStatus.Failed).Outcome;
        Assert.Equal("menu-rebuild", outcome.Effect);
        Assert.Contains("records gone", outcome.Detail);
        broken = false;
        Assert.Equal("Answer.", conversation.Next(first.Id, first.Choices.Single(c => c.Text == "Ask").Slot!.Value)!.Line);
    }

    [Fact]
    public void AnEffectSinkThatThrowsNeitherEscapesNorLosesTheLog()
    {
        var effects = new Recorder();
        var conversation = Greeting(effects);
        conversation.EffectReported += (_, _) => throw new InvalidOperationException("sink broke");
        conversation.NodeStarted(conversation.First.Id);
        conversation.NodeFinished(conversation.First.Id);
        Assert.Equal(2, conversation.EffectLog.Count);
        Assert.Equal(["1:begin", "1:end"], effects.Ran);
    }

    [Fact]
    public void ASceneWhoseOptionTopicsHaveNoInfoFallsBackToTheTopicMenu()
    {
        var empty = Topic(30, null, 2);
        var phases = new List<ScenePhaseData> { new("Begin", [], [new SceneOption(SceneBranch.Positive, empty, Topic(31, null, 2))], empty) };
        var greeting = Info(1, "Hey.", result: new InfoResult(null, null, false, "Begin"), startScene: Scene);
        var records = new Fake([Topic(2, "Hello", 7, greeting) with { Subtype = "GREE" }, Topic(3, "Ask", 0, Info(4, "Answer.", "Ask"))], new SceneData(Scene, phases));
        var conversation = new DialogueConversation(Npc, records, new() { Effects = new Recorder() });
        var menu = ToFirstChoice(conversation, conversation.First);
        Assert.Contains(menu.Choices, c => c.Text == "Ask");
    }

    [Fact]
    public void EveryOutcomeIsReportedToTheEffectSink()
    {
        var (_, _, _, conversation) = Meet();
        var seen = new List<(FormKey Info, EffectStatus Status)>();
        conversation.EffectReported += (info, outcome) => seen.Add((info, outcome.Status));
        conversation.NodeStarted(conversation.First.Id);
        Assert.Equal([(Key(1), EffectStatus.Applied)], seen);
        var refused = new DialogueConversation(Npc, Meet().Records);
        var reported = new List<EffectStatus>();
        refused.EffectReported += (_, outcome) => reported.Add(outcome.Status);
        refused.NodeStarted(refused.First.Id);
        Assert.Equal([EffectStatus.Refused], reported);
    }

    sealed class HostStarter : ISceneStarter
    {
        public List<string> Calls { get; } = new();

        public EffectOutcome Start(FormKey scene)
        {
            Calls.Add("start");
            return new EffectOutcome("scene-start", EffectStatus.Applied, "started");
        }

        public EffectOutcome StartHosted(FormKey scene, out object? run)
        {
            Calls.Add("hosted");
            run = this;
            return new EffectOutcome("scene-start", EffectStatus.Applied, "hosted");
        }

        public void Phase(FormKey scene, object run, int phase) => Calls.Add($"phase {phase}");

        public void End(FormKey scene, object run) => Calls.Add("end");

        public void Cancel(FormKey scene, object run) => Calls.Add("cancel");

        public void Discard(FormKey scene, object run) => Calls.Add("discard");
    }

    static DialogueNode Finish(DialogueConversation conversation, DialogueNode node)
    {
        conversation.NodeStarted(node.Id);
        conversation.NodeFinished(node.Id);
        return node;
    }

    [Fact]
    public void AHostedSceneEntersEachPhaseWhenItsMenuIsShownAndEndsAfterTheLastReply()
    {
        var host = new HostStarter();
        var (_, _, _, conversation) = Meet(host: host);
        Assert.Empty(host.Calls);

        var greeting = Finish(conversation, conversation.First);
        Assert.Equal(["hosted", "phase 0"], host.Calls);
        var said = Finish(conversation, Pick(conversation, greeting, "Interested"));
        Assert.Equal(["hosted", "phase 0"], host.Calls);
        var reply = Finish(conversation, conversation.Next(said.Id, 0)!);
        Assert.Equal(["hosted", "phase 0", "phase 1"], host.Calls);
        Assert.Equal(["Yes", "No"], reply.Choices.Select(c => c.Text));

        var yes = Finish(conversation, Pick(conversation, reply, "Yes"));
        var lead = Finish(conversation, conversation.Next(yes.Id, 0)!);

        Assert.Equal("Lead on.", lead.Line);
        Assert.Equal(["hosted", "phase 0", "phase 1", "end"], host.Calls);
        conversation.Close();
        Assert.DoesNotContain("cancel", host.Calls);
    }

    [Fact]
    public void AReplyFlaggedEndRunningSceneEndsTheSceneAndReturnsToTheHubNotTheNextPhase()
    {
        var host = new HostStarter();
        var (_, _, _, conversation) = Meet(host: host, beginReplyFlags: DialogueConversation.EndRunningSceneFlag, hub: true);
        var greeting = Finish(conversation, conversation.First);
        var said = Finish(conversation, Pick(conversation, greeting, "Interested"));
        var reply = conversation.Next(said.Id, 0)!;
        Assert.Equal("Joking?", reply.Line);

        Finish(conversation, reply);

        Assert.Equal(["hosted", "phase 0", "end"], host.Calls);
        Assert.DoesNotContain(reply.ChoicesAfterFinish!(), c => c.Text is "Yes" or "No");
        Assert.Contains(reply.ChoicesAfterFinish!(), c => c.Text == "Ask");
        Assert.True(reply.AutoAdvance);
    }

    [Fact]
    public void ClosingTheConversationCancelsAHostedSceneOnceAndBuildingItStartsNothing()
    {
        var host = new HostStarter();
        var (_, _, _, conversation) = Meet(host: host);
        Assert.Empty(host.Calls);
        conversation.Close();
        Assert.Empty(host.Calls);

        conversation.NodeStarted(conversation.First.Id);
        conversation.Close();
        conversation.Close();

        Assert.Equal(["hosted", "cancel"], host.Calls);
    }

    [Theory]
    [InlineData(DialogueOutcome.Left, true, true, "cancel")]
    [InlineData(DialogueOutcome.Finished, true, true, "cancel")]
    [InlineData(DialogueOutcome.Aborted, true, false, "cancel")]
    [InlineData(DialogueOutcome.Aborted, true, true, "discard")]
    [InlineData(DialogueOutcome.Aborted, false, false, "discard")]
    [InlineData(DialogueOutcome.Left, false, false, "discard")]
    public void ATornDownConversationDiscardsItsHostedSceneInsteadOfCancellingIt(DialogueOutcome outcome, bool loaded, bool canTalk, string call)
    {
        var host = new HostStarter();
        var (_, _, _, conversation) = Meet(host: host);
        conversation.NodeStarted(conversation.First.Id);

        conversation.Ended(outcome, loaded, canTalk);
        conversation.Close();

        Assert.Equal(["hosted", call], host.Calls);
    }

    [Theory]
    [InlineData(true, "cancel", "discard")]
    [InlineData(false, "discard", "cancel")]
    public void ABarkCutByItsSpeakerUnloadingDiscardsItsHostedScene(bool loaded, string call, string never)
    {
        var host = new HostStarter();
        var (_, _, _, conversation) = Meet(host: host);
        conversation.NodeStarted(conversation.First.Id);

        conversation.BarkEnded(conversation.First.Id, loaded);

        Assert.Contains(call, host.Calls);
        Assert.DoesNotContain(never, host.Calls);
    }

    sealed class StageWorld : ISceneWorld
    {
        public List<int> Stages { get; } = new();

        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "absent");
        public void EndPackage(string package, string? actor, object? invocation) { }

        public bool SetStage(string quest, int stage)
        {
            Stages.Add(stage);
            return true;
        }
    }

    static SceneRuntime HostedRuntime(StageWorld world) => new(key => key != "000500:Fallout4.esm" ? null : new SceneDef(key, "000400:Fallout4.esm",
        [new(0, "Begin", 1, 2), new(1, "Last", 3, 4)], [new("PlayerDialogue#0", SceneActionKind.PlayerDialogue, 1, 0, 0, false, null, 0)], 9, 10, null, null,
        "action PlayerDialogue#0 is a player dialogue action, which only the dialogue menu runs"), world);

    [Fact]
    public void AGreetingStartsAPlayerDialogueSceneOnTheRuntimeAndTheMenuWalkCompletesIt()
    {
        var world = new StageWorld();
        var runtime = HostedRuntime(world);
        Assert.False(runtime.RunsItself("000500:Fallout4.esm"));
        var (_, _, _, conversation) = Meet(host: new SceneRuntimeStarter(runtime));

        var greeting = Finish(conversation, conversation.First);
        runtime.Tick(0.25);
        Assert.True(runtime.IsPlaying("000500:Fallout4.esm"));
        var said = Finish(conversation, Pick(conversation, greeting, "Interested"));
        var reply = Finish(conversation, conversation.Next(said.Id, 0)!);
        var yes = Finish(conversation, Pick(conversation, reply, "Yes"));
        Finish(conversation, conversation.Next(yes.Id, 0)!);
        runtime.Tick(0.25);

        Assert.Equal([9, 1, 2, 3, 4, 10], world.Stages);
        Assert.False(runtime.IsPlaying("000500:Fallout4.esm"));
        Assert.True(runtime.ReportOf("000500:Fallout4.esm")!.EndStageSet);
    }

    [Theory]
    [InlineData(SceneBranch.Positive, 0)]
    [InlineData(SceneBranch.Negative, 1)]
    [InlineData(SceneBranch.Neutral, 2)]
    [InlineData(SceneBranch.Question, 3)]
    public void FourWaySelectionDispatchesItsResponseAndCompletesTheHostedPhase(SceneBranch branch, int slot)
    {
        Assert.Equal(slot, (int)branch);
        var world = new StageWorld();
        var runtime = HostedRuntime(world);
        var options = Enum.GetValues<SceneBranch>().Select((b, i) => new SceneOption(b,
            Topic((uint)(100 + i * 4), null, 2, Info((uint)(101 + i * 4), $"Player {b}", $"Choice {b}", true)),
            Topic((uint)(102 + i * 4), null, 2, Info((uint)(103 + i * 4), $"Reply {b}")))).ToArray();
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Greeting", startScene: Scene)) with { Subtype = "GREE" }],
            new SceneData(Scene, [new ScenePhaseData("Begin", [], options, null)]));
        var conversation = new DialogueConversation(Npc, records, new() { Scenes = new SceneRuntimeStarter(runtime) });

        var greeting = Finish(conversation, conversation.First);
        Assert.Equal($"Choice {branch}", greeting.ChoicesAfterFinish!().Single(c => c.Slot == slot).Text);
        var player = Finish(conversation, conversation.Next(greeting.Id, slot)!);
        Assert.Equal($"Player {branch}", player.Line);
        var reply = Finish(conversation, conversation.Next(player.Id, 0)!);
        Assert.Equal($"Reply {branch}", reply.Line);
        runtime.Tick(0.1);
        Assert.Equal([9, 1, 2, 10], world.Stages);
        Assert.False(runtime.IsPlaying("000500:Fallout4.esm"));
    }

    [Fact]
    public void LeavingTheConversationMidSceneEndsTheSceneWithoutTheCutPhaseCompletionStageAndItCanStartAgain()
    {
        var world = new StageWorld();
        var runtime = HostedRuntime(world);
        var (_, _, _, conversation) = Meet(host: new SceneRuntimeStarter(runtime));
        Finish(conversation, conversation.First);
        runtime.Tick(0.25);

        conversation.Close();

        Assert.False(runtime.IsPlaying("000500:Fallout4.esm"));
        Assert.True(runtime.ReportOf("000500:Fallout4.esm")!.Stopped);
        Assert.Equal([9, 1, 10], world.Stages);
        var (_, _, _, again) = Meet(host: new SceneRuntimeStarter(runtime));
        again.NodeStarted(again.First.Id);
        Assert.True(runtime.IsPlaying("000500:Fallout4.esm"));
    }

    [Fact]
    public void AnEndStillQueuedAtTeardownIsDiscarded()
    {
        var world = new StageWorld();
        var runtime = HostedRuntime(world);
        var (_, _, _, conversation) = Meet(host: new SceneRuntimeStarter(runtime));
        var greeting = Finish(conversation, conversation.First);
        var said = Finish(conversation, Pick(conversation, greeting, "Interested"));
        var reply = Finish(conversation, conversation.Next(said.Id, 0)!);
        var yes = Finish(conversation, Pick(conversation, reply, "Yes"));
        Finish(conversation, conversation.Next(yes.Id, 0)!);

        conversation.Abandon();
        runtime.Tick(0.25);

        Assert.DoesNotContain(10, world.Stages);
        Assert.False(runtime.IsPlaying("000500:Fallout4.esm"));
    }

    [Fact]
    public void ASecondConversationCannotReleaseTheRunOfTheFirst()
    {
        var runtime = HostedRuntime(new StageWorld());
        var (_, _, _, first) = Meet(host: new SceneRuntimeStarter(runtime));
        Finish(first, first.First);
        var (_, _, _, second) = Meet(host: new SceneRuntimeStarter(runtime));
        Finish(second, second.First);

        second.Abandon();

        Assert.True(runtime.IsPlaying("000500:Fallout4.esm"));
    }

    sealed class SpeakWorld : ISceneWorld
    {
        public List<string> Spoken { get; } = new();

        public string? ResolveActor(string quest, int alias) => "A1:Fallout4.esm";

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Spoken.Add(topic);
            return new SpeechResult(SpeechStatus.Spoken, 1, "");
        }

        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "absent");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
    }

    [Fact]
    public void ASceneWithOnlyNpcActionsStartedFromAGreetingStillSpeaksItsLinesAndSurvivesClose()
    {
        var world = new SpeakWorld();
        var runtime = new SceneRuntime(key => key != "000500:Fallout4.esm" ? null : new SceneDef(key, "000400:Fallout4.esm", [new(0, "Only", null, null)],
            [new("Dialogue#0", SceneActionKind.Dialogue, 1, 0, 0, false, "000777:Fallout4.esm", 0)], null, 10), world);
        var (_, _, _, conversation) = Meet(host: new SceneRuntimeStarter(runtime));

        var greeting = Finish(conversation, conversation.First);
        runtime.Tick(0.25);
        conversation.Close();
        runtime.Tick(2);

        Assert.Equal(["000777:Fallout4.esm"], world.Spoken);
        Assert.False(runtime.IsPlaying("000500:Fallout4.esm"));
        Assert.True(runtime.ReportOf("000500:Fallout4.esm")!.Completed);
        Assert.False(runtime.ReportOf("000500:Fallout4.esm")!.Stopped);
        Assert.NotNull(greeting);
    }

    [Fact]
    public void APlayerLineFlaggedEndRunningSceneEndsTheSceneEvenWhenItAlsoNamesTheScene()
    {
        var host = new HostStarter();
        var (_, _, _, conversation) = Meet(host: host, beginPlayerFlags: DialogueConversation.EndRunningSceneFlag, hub: true);
        var greeting = Finish(conversation, conversation.First);

        var said = Finish(conversation, Pick(conversation, greeting, "Interested"));

        Assert.Equal(["hosted", "phase 0", "end"], host.Calls);
        Assert.DoesNotContain(said.ChoicesAfterFinish!(), c => c.Text is "Yes" or "No");
        Assert.Contains(said.ChoicesAfterFinish!(), c => c.Text == "Ask");
        Assert.True(said.AutoAdvance);
    }

    [Fact]
    public void AnNpcTopicLineFlaggedEndRunningSceneEndsTheSceneAndDoesNotGoOnToTheNextPhase()
    {
        var host = new HostStarter();
        var bye = Topic(30, null, 2, Info(31, "Bye.", flags: DialogueConversation.EndRunningSceneFlag));
        var after = Topic(32, null, 2, Info(33, "More.", "More", true));
        var phases = new List<ScenePhaseData>
        {
            new("Only", [], [], bye),
            new("Next", [], [new SceneOption(SceneBranch.Positive, after, after)], null),
        };
        var greeting = Info(1, "Hey, you.", result: new InfoResult(null, null, false, "Only"), startScene: Scene);
        var records = new Fake([Topic(2, "Hello", 7, greeting) with { Subtype = "GREE" }], new SceneData(Scene, phases));
        var conversation = new DialogueConversation(Npc, records, new() { Scenes = host });

        var first = Finish(conversation, conversation.First);
        var line = Finish(conversation, conversation.Next(first.Id, 0)!);

        Assert.Equal("Bye.", line.Line);
        Assert.Equal(["hosted", "phase 0", "end"], host.Calls);
        Assert.DoesNotContain(line.ChoicesAfterFinish!(), c => c.Text == "More");
    }

    [Fact]
    public void AnNpcOnlySceneIsSpokenOnceByTheRuntimeAndTheConversationOffersNoSecondCopyOfItsTopic()
    {
        var world = new SpeakWorld();
        var runtime = new SceneRuntime(key => key != "000500:Fallout4.esm" ? null : new SceneDef(key, "000400:Fallout4.esm", [new(0, "Only", null, null)],
            [new("Dialogue#0", SceneActionKind.Dialogue, 1, 0, 0, false, "000777:Fallout4.esm", 0)], null, 10), world);
        var topic = Topic(40, null, 2, Info(41, "Said by the scene."));
        var records = new Fake([Topic(2, "Hello", 7, Info(1, "Hey, you.", startScene: Scene)) with { Subtype = "GREE" }, Topic(3, "Ask", 0, Info(4, "Answer.", "Ask"))],
            new SceneData(Scene, [new ScenePhaseData("Only", [], [], topic)]));
        var conversation = new DialogueConversation(Npc, records, new() { Scenes = new SceneRuntimeStarter(runtime) });

        var first = Finish(conversation, conversation.First);
        runtime.Tick(0.25);
        runtime.Tick(2);

        Assert.Equal(["000777:Fallout4.esm"], world.Spoken);
        Assert.Contains(first.ChoicesAfterFinish!(), c => c.Text == "Ask");
        Assert.True(first.AutoAdvance);
    }
}

public sealed class DialogueRulesTests
{
    [Theory]
    [InlineData("Caps You Promised?", null, "Caps You Promised?")]
    [InlineData("Sarcastic", "", "Sarcastic")]
    [InlineData("Let's Get Started", "SomeEdid", "Let's Get Started")]
    [InlineData("***PLEASE MAKE AOT_DN131_1 SAY ONCE***", null, null)]
    [InlineData("DN121MinRadiantIntro", "DN121MinRadiantIntro", null)]
    [InlineData("dn121minradiantintro", "DN121MinRadiantIntro", null)]
    [InlineData("CA_CustomEvent_CompanionCrippled_Head_Gage", "CA_Event_CompanionCrippled_Head_Gage", null)]
    [InlineData("MinRecruit04RadiantSettlementIntro", null, null)]
    [InlineData("CIS_ENL_BunkerHillTopic", null, null)]
    [InlineData("Goodbye", null, "Goodbye")]
    [InlineData("", null, null)]
    [InlineData("   ", "X", null)]
    [InlineData(null, "X", null)]
    public void Menu_text_that_is_an_editor_label_or_a_developer_note_is_dropped(string? name, string? editorId, string? expected) =>
        Assert.Equal(expected, DialogueRules.MenuName(name, editorId));

    static InfoCondition Cond(ushort function) => new(new ConditionRule(0, 0, function, 0, 0), null, null);

    [Fact]
    public void A_group_member_takes_its_head_conditions_before_its_own_and_the_head_speaker_when_it_has_none()
    {
        var head = new[] { Cond(59), Cond(72) };
        var npc = new FormKey("Fallout4.esm", 0x19FD9);
        var (conditions, speaker) = DialogueRules.WithGroupHead([Cond(14)], null, head, npc);
        Assert.Equal(new ushort[] { 59, 72, 14 }, conditions.Select(c => c.Rule.Function).ToArray());
        Assert.Equal(npc, speaker);
    }

    [Fact]
    public void A_member_keeps_its_own_speaker_and_an_ungrouped_info_is_unchanged()
    {
        var own = new FormKey("Fallout4.esm", 0x1);
        var conditions = new[] { Cond(14) };
        Assert.Equal(own, DialogueRules.WithGroupHead(conditions, own, [Cond(59)], new FormKey("Fallout4.esm", 0x2)).Speaker);
        var (same, speaker) = DialogueRules.WithGroupHead(conditions, null, null, null);
        Assert.Same(conditions, same);
        Assert.Null(speaker);
    }

    static readonly FormKey VoiceA = new("Fallout4.esm", 0xA1);
    static readonly FormKey VoiceB = new("Fallout4.esm", 0xB2);

    [Theory]
    [InlineData((ushort)72, true)]
    [InlineData((ushort)69, true)]
    [InlineData((ushort)426, true)]
    [InlineData((ushort)59, false)]
    [InlineData((ushort)74, false)]
    public void Only_id_race_and_voice_type_conditions_address_an_info_to_an_npc(ushort function, bool addresses) =>
        Assert.Equal(addresses, DialogueRules.AddressesBy(function));

    sealed record Snap(QuestState State, int Stage = 0, int[]? Done = null);

    sealed class FakeQuests(Dictionary<FormKey, Snap> map) : IQuestState
    {
        public QuestState StateOf(FormKey quest) => map.TryGetValue(quest, out var s) ? s.State : QuestState.NotStarted;

        public int StageOf(FormKey quest) => map.TryGetValue(quest, out var s) ? s.Stage : 0;

        public bool StageDone(FormKey quest, int stage) => map.TryGetValue(quest, out var s) && s.Done is { } done && done.Contains(stage);
    }

    static readonly FormKey QuestA = new("Fallout4.esm", 0x100);
    static readonly FormKey QuestB = new("Fallout4.esm", 0x200);
    static readonly FormKey QuestC = new("Fallout4.esm", 0x300);

    static readonly FakeQuests Quests = new(new()
    {
        [QuestA] = new Snap(QuestState.NotStarted),
        [QuestB] = new Snap(QuestState.Running, 40, [10, 40]),
        [QuestC] = new Snap(QuestState.Running),
    });

    [Fact]
    public void Every_function_whose_first_parameter_is_a_quest_is_a_quest_function()
    {
        Assert.Equal(new[] { true, true, true, true, false, true, true },
            new ushort[] { 56, 58, 59, 543, 74, 629, 664 }.Select(ConditionFunctions.IsQuestFunction).ToArray());
    }

    [Theory]
    [InlineData(0u, false, false, ConditionTarget.Npc)]
    [InlineData(1u, false, false, ConditionTarget.Player)]
    [InlineData(0u, false, true, ConditionTarget.Player)]
    [InlineData(1u, false, true, ConditionTarget.Npc)]
    [InlineData(2u, true, false, ConditionTarget.Player)]
    [InlineData(2u, true, true, ConditionTarget.Player)]
    [InlineData(2u, false, false, ConditionTarget.Unknown)]
    [InlineData(5u, true, false, ConditionTarget.Unknown)]
    [InlineData(3u, false, true, ConditionTarget.Unknown)]
    public void A_condition_runs_on_the_npc_or_the_player_depending_on_who_speaks_the_line(uint runOn, bool referenceIsPlayer, bool playerSpoken, ConditionTarget expected) =>
        Assert.Equal(expected, DialogueRules.TargetOf(runOn, referenceIsPlayer, playerSpoken));

    [Fact]
    public void A_topic_is_available_only_while_its_quest_runs_and_nothing_is_gated_without_a_state_or_a_quest()
    {
        Assert.True(DialogueRules.QuestAllows(null, QuestA));
        Assert.True(DialogueRules.QuestAllows(Quests, null));
        Assert.False(DialogueRules.QuestAllows(Quests, QuestA));
        Assert.True(DialogueRules.QuestAllows(Quests, QuestB));
        Assert.True(DialogueRules.QuestAllows(Quests, QuestC));
        Assert.False(DialogueRules.QuestAllows(Quests, new FormKey("Fallout4.esm", 0x999)));
        var done = new FakeQuests(new() { [QuestA] = new Snap(QuestState.Completed, 200), [QuestB] = new Snap(QuestState.NotStarted, 10) });
        Assert.False(DialogueRules.QuestAllows(done, QuestA));
        Assert.False(DialogueRules.QuestAllows(done, QuestB));
    }

    static DialogueCondition Raw(ushort function, int param1 = 0, int param2 = 0, uint runOn = 0, uint reference = 0, byte flags = 0, uint comparison = 0) =>
        new(flags, comparison, function, 0, param1, param2, runOn, reference, 0, null, null);

    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static RadicleConditionParam Slot(ParamKind kind, uint id) =>
        new(kind, null, (int)id, id, null, kind == ParamKind.Form && id != 0 ? (FormKey?)Key(id) : null, false);

    static RadicleTypedCondition Typed(DialogueCondition c, ParamKind param1 = ParamKind.Form) => new(null,
        Slot(param1, (uint)c.Param1), Slot(ParamKind.Integer, (uint)c.Param2),
        (c.FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 ? Slot(ParamKind.Form, c.ComparisonRaw) : Slot(ParamKind.Float, c.ComparisonRaw),
        c.RunOn == 2 ? Slot(ParamKind.Form, c.Reference) : Slot(ParamKind.None, c.Reference));

    static InfoCondition From(DialogueCondition c, ParamKind param1 = ParamKind.Form, Func<FormKey, IReadOnlyList<FormKey>?>? lists = null) =>
        DialogueRules.ConditionFrom(c, Typed(c, param1), lists ?? (_ => null));

    [Fact]
    public void A_condition_resolves_its_form_parameter_only_for_functions_that_take_one()
    {
        Assert.Equal(Key(0x55), From(Raw(72, 0x55)).Param);
        Assert.Null(From(Raw(14, 0x55), ParamKind.Other).Param);
        Assert.Equal(Key(0x55), From(Raw(ConditionFunctions.GetIsVoiceType, 0x55)).Param);
        Assert.Equal(Key(0x55), From(Raw(ConditionFunctions.GetStageDone, 0x55, 20)).Param);
        Assert.Equal(20, From(Raw(ConditionFunctions.GetStageDone, 0x55, 20)).Param2);
        Assert.Null(From(Raw(72, 0)).Param);
    }

    [Fact]
    public void A_sex_condition_run_on_the_player_reference_targets_the_player()
    {
        var onPlayer = From(Raw(ConditionFunctions.GetIsSex, runOn: (uint)ConditionRunOn.Reference, reference: 0x14), ParamKind.Integer);

        Assert.Equal(ConditionTarget.Player, DialogueRules.TargetOf(onPlayer.Rule.RunOn, onPlayer.ReferenceIsPlayer, playerSpoken: false));
    }

    [Fact]
    public void A_parameter_the_export_reports_as_an_index_or_as_unresolved_carries_no_form_key()
    {
        var aliased = Raw(ConditionFunctions.GetIsVoiceType, 3, flags: 0x02);
        var indexed = Typed(aliased, ParamKind.Index) with { Param1 = Slot(ParamKind.Index, 3) with { Form = Key(3) } };
        var aliasedCondition = DialogueRules.ConditionFrom(aliased, indexed, _ => new[] { Key(3) });
        Assert.Null(aliasedCondition.Param);
        Assert.Null(aliasedCondition.Members);

        var outside = Raw(72, 0x01000800);
        var unresolved = Typed(outside) with { Param1 = Slot(ParamKind.Form, 0) with { FormUnresolved = true } };
        Assert.Null(DialogueRules.ConditionFrom(outside, unresolved, _ => null).Param);
    }

    [Fact]
    public void A_global_comparison_is_resolved_only_when_the_use_global_flag_is_set()
    {
        Assert.Equal(Key(0x77), From(Raw(74, 0x55, flags: ConditionFunctions.FlagUseGlobal, comparison: 0x77)).ComparisonGlobal);
        Assert.Null(From(Raw(74, 0x55, comparison: 0x77)).ComparisonGlobal);
    }

    [Fact]
    public void A_voice_type_list_parameter_expands_to_its_members_and_a_plain_record_does_not()
    {
        var list = Key(0x100);
        var members = new[] { VoiceA, VoiceB };
        IReadOnlyList<FormKey>? Lists(FormKey k) => k == list ? members : null;
        Assert.Equal(members, From(Raw(ConditionFunctions.GetIsVoiceType, 0x100), lists: Lists).Members);
        Assert.Equal(members, From(Raw(ConditionFunctions.GetIsRace, 0x100), lists: Lists).Members);
        Assert.Equal(members, From(Raw(ConditionFunctions.GetIsID, 0x100), lists: Lists).Members);
        Assert.Null(From(Raw(ConditionFunctions.GetIsVoiceType, 0x200), lists: Lists).Members);
        Assert.Null(From(Raw(ConditionFunctions.GetStage, 0x100), lists: Lists).Members);
    }

    [Fact]
    public void A_reference_condition_is_on_the_player_only_when_it_names_the_player_reference()
    {
        Assert.True(From(Raw(71, 0x55, runOn: 2, reference: 0x14)).ReferenceIsPlayer);
        Assert.False(From(Raw(71, 0x55, runOn: 2, reference: 0x15)).ReferenceIsPlayer);
        Assert.False(From(Raw(71, 0x55, runOn: 1, reference: 0x14)).ReferenceIsPlayer);
    }

    [Fact]
    public void An_ownerless_info_is_kept_only_with_an_alias_condition_and_a_parent_quest()
    {
        uint one = BitConverter.SingleToUInt32Bits(1f);
        var alias = From(Raw(ConditionFunctions.GetIsAliasRef, 1, comparison: one), ParamKind.Other);
        var stage = From(Raw(ConditionFunctions.GetStage, 0x300), ParamKind.Other);
        var addressed = From(Raw(ConditionFunctions.GetIsVoiceType, 0x200, comparison: one));
        Assert.True(DialogueRules.KeepsOwnerless(null, [alias], true));
        Assert.True(DialogueRules.KeepsOwnerless(null, [stage, alias], true));
        Assert.False(DialogueRules.KeepsOwnerless(null, [alias], false));
        Assert.False(DialogueRules.KeepsOwnerless(null, [stage], true));
        Assert.False(DialogueRules.KeepsOwnerless(null, [], true));
        Assert.False(DialogueRules.KeepsOwnerless(Key(1), [alias], true));
        Assert.False(DialogueRules.KeepsOwnerless(null, [alias, addressed], true));
    }

    [Fact]
    public void An_info_is_owned_by_its_speaker_and_by_every_member_of_a_listed_address_or_the_single_address()
    {
        var npc = Key(1);
        var list = Key(0x100);
        uint one = BitConverter.SingleToUInt32Bits(1f);
        var single = From(Raw(ConditionFunctions.GetIsVoiceType, 0x200, comparison: one));
        var listed = From(Raw(ConditionFunctions.GetIsVoiceType, 0x100, comparison: one), lists: k => k == list ? new[] { VoiceA, VoiceB } : null);
        var other = From(Raw(ConditionFunctions.GetStage, 0x300), ParamKind.Other);
        var owners = DialogueRules.OwnersOf(npc, new[] { single, listed, other }).ToHashSet();
        Assert.Equal(new HashSet<FormKey> { npc, Key(0x200), VoiceA, VoiceB }, owners);
        Assert.DoesNotContain(list, owners);
    }

    static DialogueInfoData InfoWith(FormKey? speaker, FormKey? quest) =>
        new(QuestA, new DialogueInfo(null, null, null, null, null, null, null, speaker, null, new DialogueText(Radicle.Interop.Native.NameKind.Absent, null, 0), [], []), [], null, [], quest);

    [Fact]
    public void An_info_is_admitted_for_its_speaker_and_while_its_quest_runs()
    {
        var npc = Key(1);
        Assert.True(DialogueRules.Admits(npc, InfoWith(null, null), Quests));
        Assert.True(DialogueRules.Admits(npc, InfoWith(npc, QuestB), Quests));
        Assert.False(DialogueRules.Admits(npc, InfoWith(Key(2), QuestB), Quests));
        Assert.False(DialogueRules.Admits(npc, InfoWith(npc, QuestA), Quests));
        Assert.True(DialogueRules.Admits(npc, InfoWith(npc, QuestA), null));
    }

    [Fact]
    public void A_line_recorded_for_a_stand_in_with_the_same_voice_belongs_to_the_actor()
    {
        FormKey spouse = Key(1), nameOnly = Key(2), other = Key(3), maleVoice = Key(10), femaleVoice = Key(11);
        FormKey? VoiceOf(FormKey npc) => npc == other ? femaleVoice : maleVoice;
        Assert.True(DialogueRules.SharesVoice(spouse, nameOnly, VoiceOf));
        Assert.False(DialogueRules.SharesVoice(spouse, other, VoiceOf));
        Assert.False(DialogueRules.SharesVoice(spouse, spouse, VoiceOf));
        Assert.False(DialogueRules.SharesVoice(spouse, null, VoiceOf));
        Assert.False(DialogueRules.SharesVoice(Key(4), Key(5), npc => null));
    }

    [Fact]
    public void Ownerless_alias_subject_uses_the_npc_when_no_placed_reference_is_available()
    {
        var npc = Key(1);
        var placed = Key(0x20);
        var player = Key(0x14);
        Assert.Equal(npc, DialogueRules.AliasSubjectRef(npc, null, isPlayer: false, playerRef: player));
        Assert.Equal(placed, DialogueRules.AliasSubjectRef(npc, placed, isPlayer: false, playerRef: player));
        Assert.Equal(player, DialogueRules.AliasSubjectRef(npc, null, isPlayer: true, playerRef: player));
        Assert.Null(DialogueRules.AliasSubjectRef(npc, null, isPlayer: true, playerRef: null));
    }

    [Fact]
    public void Ownerless_alias_prefilter_does_not_drop_npc_aliases_when_placed_reference_is_missing()
    {
        uint one = BitConverter.SingleToUInt32Bits(1f);
        var npc = Key(1);
        var player = Key(0x14);
        var alias = From(Raw(ConditionFunctions.GetIsAliasRef, 1, comparison: one), ParamKind.Other);
        Assert.True(DialogueRules.CanPassAliasConditions([alias], c =>
            DialogueRules.AliasSubjectRef(npc, null, isPlayer: false, playerRef: player) is not null && c.RawParam1 == 1));
    }

    [Fact]
    public void Ownerless_alias_prefilter_rejects_non_matching_or_unknown_aliases_and_preserves_or_groups()
    {
        uint one = BitConverter.SingleToUInt32Bits(1f);
        uint zero = BitConverter.SingleToUInt32Bits(0f);
        var alias1 = From(Raw(ConditionFunctions.GetIsAliasRef, 1, comparison: one), ParamKind.Other);
        var alias2 = From(Raw(ConditionFunctions.GetIsAliasRef, 2, comparison: one), ParamKind.Other);
        var alias1Or = From(Raw(ConditionFunctions.GetIsAliasRef, 1, flags: 0x01, comparison: one), ParamKind.Other);
        var negatedAlias1 = From(Raw(ConditionFunctions.GetIsAliasRef, 1, comparison: zero), ParamKind.Other);
        var stageOr = From(Raw(ConditionFunctions.GetStage, 0x300, flags: 0x01, comparison: zero), ParamKind.Other);
        var globalAlias = From(Raw(ConditionFunctions.GetIsAliasRef, 1, flags: ConditionFunctions.FlagUseGlobal, comparison: 0x50), ParamKind.Other);

        Assert.True(DialogueRules.CanPassAliasConditions([alias1], c => c.RawParam1 == 1));
        Assert.False(DialogueRules.CanPassAliasConditions([alias1], _ => false));
        Assert.False(DialogueRules.CanPassAliasConditions([alias1], _ => null));

        Assert.True(DialogueRules.CanPassAliasConditions([alias1Or, alias2], c => c.RawParam1 == 2));
        Assert.False(DialogueRules.CanPassAliasConditions([alias1Or, alias2], _ => false));
        Assert.False(DialogueRules.CanPassAliasConditions([alias1Or, alias2], _ => null));

        Assert.True(DialogueRules.CanPassAliasConditions([stageOr, alias1], _ => null));
        Assert.False(DialogueRules.CanPassAliasConditions([alias1, alias2], c => c.RawParam1 == 1));

        Assert.True(DialogueRules.CanPassAliasConditions([negatedAlias1], _ => false));
        Assert.False(DialogueRules.CanPassAliasConditions([negatedAlias1], _ => true));
        Assert.False(DialogueRules.CanPassAliasConditions([negatedAlias1], _ => null));

        Assert.True(DialogueRules.CanPassAliasConditions([globalAlias], _ => null));
    }
}

public sealed class DialogueSessionTests
{
    static DialogueChoice[] Four() => new[]
    {
        new DialogueChoice("Zero"), new DialogueChoice("One"), new DialogueChoice("Two"), new DialogueChoice("Three"),
    };

    static IEnumerable<DialogueSlotView> Views(DialogueSession s) => Enumerable.Range(0, DialogueSession.SlotCount).Select(s.Slot);

    static DialogueNode Node(string id = "n1", string line = "Hello", int ms = 0, bool exit = false, bool force = false,
        IReadOnlyList<DialogueChoice>? choices = null) =>
        new(id, "Speaker", line, choices ?? Four(), ms, exit, force);

    sealed class Probe
    {
        public readonly List<string> Cues = new();
        public readonly List<(string Id, int Slot)> Selected = new();
        public readonly List<DialogueOutcome> Outcomes = new();
        public int Skips;
        public int ChallengeDone;

        public Probe(DialogueSession session)
        {
            session.CueRequested += Cues.Add;
            session.ChoiceSelected += (id, slot) => Selected.Add((id, slot));
            session.Ended += Outcomes.Add;
            session.SkipRequested += () => Skips++;
            session.ChallengeResultDone += () => ChallengeDone++;
        }
    }

    static void Run(DialogueSession s, double seconds)
    {
        for (double t = 0; t < seconds - 1e-9; t += 0.01)
            s.Tick(0.01);
    }

    [Fact]
    public void A_line_starts_speaking_with_hidden_slots_then_shows_four_after_the_duration()
    {
        var s = new DialogueSession(Node(ms: 1000));
        Assert.Equal(DialogueState.Speaking, s.State);
        Assert.All(Views(s), v => Assert.False(v.Visible));
        Assert.False(s.Choose(0));
        Assert.Equal(DialogueState.Speaking, s.State);

        Run(s, 0.9);
        Assert.Equal(DialogueState.Speaking, s.State);
        Run(s, 0.15);

        Assert.Equal(DialogueState.Choosing, s.State);
        Assert.All(Views(s), v => Assert.True(v.Visible));
        Assert.Equal(0, s.FocusedSlot);
    }

    [Fact]
    public void Zero_duration_estimates_sixty_ms_per_character_with_a_1500_ms_floor()
    {
        Assert.Equal(6000, Node(line: new string('a', 100)).SpeakingMs);
        Assert.Equal(1500, Node(line: "short").SpeakingMs);
        Assert.Equal(0, Node(line: "").SpeakingMs);
        Assert.Equal(250, Node(line: "x", ms: 250).SpeakingMs);

        var s = new DialogueSession(Node(line: new string('a', 100)));
        Run(s, 5.9);
        Assert.Equal(DialogueState.Speaking, s.State);
        Run(s, 0.2);
        Assert.Equal(DialogueState.Choosing, s.State);
    }

    [Fact]
    public void A_silent_node_skips_speaking_and_a_node_with_nothing_finishes()
    {
        Assert.Equal(DialogueState.Choosing, new DialogueSession(Node(line: "")).State);

        var empty = new DialogueSession(Node(line: "", choices: Array.Empty<DialogueChoice>()));
        var probe = new Probe(empty);
        Assert.Equal(DialogueState.Closing, empty.State);
        Run(empty, 0.3);
        Assert.Equal(new[] { DialogueOutcome.Finished }, probe.Outcomes);
    }

    [Fact]
    public void Skip_raises_once_and_advances_at_once()
    {
        var t = new DialogueSession(Node());
        var probe = new Probe(t);
        Assert.True(t.Skip());
        Assert.False(t.Skip());
        Assert.Equal(1, probe.Skips);
        Assert.Equal(DialogueState.Choosing, t.State);
        Assert.Equal(new[] { DialogueSession.AcceptCue }, probe.Cues);
    }

    [Fact]
    public void Choosing_is_ignored_while_speaking_and_requests_one_error_cue()
    {
        var s = new DialogueSession(Node());
        var probe = new Probe(s);

        Assert.False(s.Choose(1));

        Assert.Equal(new[] { DialogueSession.ErrorCue }, probe.Cues);
        Assert.Empty(probe.Selected);
    }

    [Fact]
    public void Each_slot_selects_its_index_and_selection_is_raised_once_after_the_150_ms_fade()
    {
        for (int slot = 0; slot < 4; slot++)
        {
            var s = new DialogueSession(Node(id: "dlg", line: ""));
            var probe = new Probe(s);
            Assert.True(s.Choose(slot));
            Assert.False(s.Choose((slot + 1) % 4));
            Assert.Equal(DialogueState.Resolving, s.State);
            Run(s, 0.1);
            Assert.Empty(probe.Selected);
            Run(s, 0.1);
            Run(s, 1);
            Assert.Equal(new[] { ("dlg", slot) }, probe.Selected);
            Assert.Equal(DialogueState.Waiting, s.State);
        }
    }

    [Fact]
    public void A_double_press_selects_once_and_the_second_press_gives_no_cue()
    {
        var s = new DialogueSession(Node(line: ""));
        var probe = new Probe(s);

        Assert.True(s.Choose(2));
        Assert.False(s.Choose(2));

        Assert.Equal(new[] { DialogueSession.AcceptCue }, probe.Cues);
    }

    [Fact]
    public void Slots_fade_in_over_200_ms_and_others_fade_out_while_the_pick_holds_then_fades()
    {
        var s = new DialogueSession(Node(line: ""));
        Run(s, 0.1);
        Assert.InRange(s.Slot(0).Alpha, 0.45, 0.55);
        Run(s, 0.15);
        Assert.Equal(1.0, s.Slot(0).Alpha, 6);

        s.Choose(1);
        Run(s, 0.16);
        Assert.Equal(0.0, s.Slot(0).Alpha, 6);
        Assert.Equal(1.0, s.Slot(1).Alpha, 6);
        Run(s, 0.3);
        Assert.InRange(s.Slot(1).Alpha, 0.01, 0.99);
        Run(s, 0.3);
        Assert.Equal(0.0, s.Slot(1).Alpha, 6);
        Assert.Equal("One", s.EchoText);
    }

    [Fact]
    public void Used_and_disabled_choices_are_dimmed_and_a_disabled_choice_cannot_be_chosen_or_focused()
    {
        var choices = new[]
        {
            new DialogueChoice("Off", Enabled: false),
            new DialogueChoice("Used", Used: true),
            new DialogueChoice("Plain"),
        };
        var s = new DialogueSession(Node(line: "", choices: choices));
        var probe = new Probe(s);
        Run(s, 0.3);

        Assert.Equal(DialogueSession.DisabledAlpha, s.Slot(0).Alpha, 6);
        Assert.Equal(DialogueSession.UsedAlpha, s.Slot(1).Alpha, 6);
        Assert.Equal(1, s.FocusedSlot);
        Assert.False(s.Slot(0).Enabled);
        Assert.False(s.Choose(0));
        Assert.Equal(DialogueState.Choosing, s.State);
        Assert.Equal(new[] { DialogueSession.ErrorCue }, probe.Cues);
    }

    [Fact]
    public void An_empty_slot_cannot_be_chosen_and_hidden_slots_stay_hidden()
    {
        var s = new DialogueSession(Node(line: "", choices: new[] { new DialogueChoice("Only") }));
        var probe = new Probe(s);

        Assert.False(s.Choose(3));

        Assert.True(s.Slot(0).Visible);
        Assert.False(s.Slot(3).Visible);
        Assert.Equal(new[] { DialogueSession.ErrorCue }, probe.Cues);
    }

    [Fact]
    public void Explicit_slots_are_honoured_and_extra_choices_are_dropped()
    {
        var choices = new[]
        {
            new DialogueChoice("First", Slot: 3),
            new DialogueChoice("Second"),
            new DialogueChoice("Third"),
            new DialogueChoice("Fourth"),
            new DialogueChoice("Fifth"),
        };
        var s = new DialogueSession(Node(line: "", choices: choices));

        Assert.Equal("First", s.Slot(3).Choice?.Text);
        Assert.Equal("Second", s.Slot(1).Choice?.Text);
        Assert.Equal("Third", s.Slot(2).Choice?.Text);
        Assert.Equal("Fourth", s.Slot(0).Choice?.Text);
        Assert.DoesNotContain(Views(s), v => v.Choice?.Text == "Fifth");
    }

    [Fact]
    public void Cancel_leaves_only_when_the_node_allows_it_otherwise_one_error_cue()
    {
        var stay = new DialogueSession(Node(exit: false));
        var stayProbe = new Probe(stay);
        Assert.False(stay.Cancel());
        Assert.Equal(DialogueState.Speaking, stay.State);
        Assert.Equal(new[] { DialogueSession.ErrorCue }, stayProbe.Cues);

        var leave = new DialogueSession(Node(exit: true));
        var leaveProbe = new Probe(leave);
        Assert.True(leave.Cancel());
        Run(leave, 0.3);
        Assert.Equal(new[] { DialogueOutcome.Left }, leaveProbe.Outcomes);
    }

    [Fact]
    public void A_choiceless_auto_advance_node_raises_the_selection_for_slot_zero_once_its_line_ends_and_waits_for_the_next_node()
    {
        var first = new DialogueSession(new DialogueNode("a", "Speaker", "Line", [], 500, true) { AutoAdvance = true });
        var probe = new Probe(first);

        Run(first, 0.4);
        Assert.Empty(probe.Selected);
        Run(first, 0.2);

        Assert.Equal([("a", 0)], probe.Selected);
        Assert.Equal(DialogueState.Waiting, first.State);
        Assert.True(first.Advance(Node("b", "", 0)));
        Assert.Equal(DialogueState.Choosing, first.State);
    }

    [Fact]
    public void A_choiceless_node_without_auto_advance_and_a_choiceless_first_node_still_finish_the_dialogue()
    {
        var plain = new DialogueSession(new DialogueNode("a", "Speaker", "Line", [], 500, true));
        var plainProbe = new Probe(plain);
        Run(plain, 0.8);
        Assert.Empty(plainProbe.Selected);
        Assert.Equal([DialogueOutcome.Finished], plainProbe.Outcomes);

        var silent = new DialogueSession(new DialogueNode("a", "Speaker", "", [], 0, true) { AutoAdvance = true });
        Assert.Equal(DialogueState.Closing, silent.State);
    }

    [Fact]
    public void Pad_B_selects_an_enabled_slot_one_choice_otherwise_it_cancels()
    {
        var withExit = new DialogueSession(Node(line: "", exit: true,
            choices: new[] { new DialogueChoice("A", Slot: 0), new DialogueChoice("Bye", Kind: DialogueChoiceKind.Exit, Slot: 1) }));
        Assert.True(withExit.CancelFromPadB());
        Assert.Equal(DialogueState.Resolving, withExit.State);
        Assert.Equal("Bye", withExit.EchoText);

        var normalOne = new DialogueSession(Node(line: "", exit: true));
        Assert.True(normalOne.CancelFromPadB());
        Assert.Equal(DialogueState.Resolving, normalOne.State);
        Assert.Equal("One", normalOne.EchoText);

        var emptyOne = new DialogueSession(Node(line: "", exit: true, choices: new[] { new DialogueChoice("A", Slot: 0) }));
        Assert.True(emptyOne.CancelFromPadB());
        Assert.Equal(DialogueState.Closing, emptyOne.State);

        var disabledOne = new DialogueSession(Node(line: "", exit: true,
            choices: new[] { new DialogueChoice("A"), new DialogueChoice("B", Enabled: false) }));
        Assert.True(disabledOne.CancelFromPadB());
        Assert.Equal(DialogueState.Closing, disabledOne.State);

        var speaking = new DialogueSession(Node(exit: true));
        Assert.True(speaking.CancelFromPadB());
        Assert.Equal(DialogueState.Closing, speaking.State);
    }

    [Fact]
    public void Exit_and_trade_choices_end_with_left_and_trade_after_the_selection_is_raised()
    {
        foreach (var (kind, expected) in new[] { (DialogueChoiceKind.Exit, DialogueOutcome.Left), (DialogueChoiceKind.Trade, DialogueOutcome.Trade) })
        {
            var s = new DialogueSession(Node(line: "", choices: new[] { new DialogueChoice("Go", Kind: kind) }));
            var probe = new Probe(s);
            s.Choose(0);
            Run(s, 0.2);
            Assert.Single(probe.Selected);
            Assert.Empty(probe.Outcomes);
            Run(s, 0.3);
            Assert.Equal(new[] { expected }, probe.Outcomes);
        }
    }

    [Fact]
    public void The_outcome_is_raised_once_after_a_200_ms_fade_and_later_calls_are_ignored()
    {
        var s = new DialogueSession(Node(line: ""));
        var probe = new Probe(s);
        s.Finish();
        Run(s, 0.1);
        Assert.Empty(probe.Outcomes);
        Assert.InRange(s.PanelAlpha, 0.01, 0.99);
        Run(s, 0.2);

        Assert.Equal(new[] { DialogueOutcome.Finished }, probe.Outcomes);
        Assert.False(s.Finish());
        Assert.False(s.Advance(Node()));
        s.Abort();
        Run(s, 1);
        Assert.Single(probe.Outcomes);
        Assert.Equal(DialogueState.Ended, s.State);
    }

    [Fact]
    public void Advance_starts_the_next_node_only_while_waiting_for_the_game()
    {
        var s = new DialogueSession(Node(id: "a", line: ""));
        Assert.False(s.Advance(Node(id: "b")));
        s.Choose(0);
        s.Tick(0.2);

        Assert.Equal(DialogueState.Waiting, s.State);
        Assert.True(s.Advance(Node(id: "b", line: "Next")));

        Assert.Equal("b", s.Node.Id);
        Assert.Equal(DialogueState.Speaking, s.State);
    }

    [Fact]
    public void A_handler_can_advance_synchronously_from_the_selection_event()
    {
        var s = new DialogueSession(Node(id: "a", line: ""));
        s.ChoiceSelected += (_, _) => s.Advance(Node(id: "b", line: ""));
        s.Choose(0);
        s.Tick(0.2);

        Assert.Equal("b", s.Node.Id);
        Assert.Equal(DialogueState.Choosing, s.State);
    }

    [Fact]
    public void Waiting_notice_appears_after_five_seconds_but_the_session_stays_open()
    {
        var s = new DialogueSession(Node(line: ""));
        s.Choose(0);
        Run(s, 0.2);
        Run(s, 4.7);
        Assert.False(s.ShowWaitingNotice);
        Run(s, 0.5);

        Assert.True(s.ShowWaitingNotice);
        Assert.Equal(DialogueState.Waiting, s.State);
    }

    [Fact]
    public void Challenge_result_shows_a_one_second_banner_then_raises_done_once()
    {
        var s = new DialogueSession(Node(line: ""));
        var probe = new Probe(s);
        s.Choose(0);
        Run(s, 0.2);
        probe.Cues.Clear();

        Assert.True(s.PlayChallengeResult(true));
        Assert.False(s.Choose(1));
        Assert.False(s.Advance(Node()));
        Run(s, 0.5);
        Assert.Equal(1.0, s.BannerAlpha, 6);
        Run(s, 0.4);
        Assert.Equal(0, probe.ChallengeDone);
        Run(s, 0.2);

        Assert.Equal(1, probe.ChallengeDone);
        Assert.Equal(new[] { DialogueSession.AcceptCue }, probe.Cues);
        Assert.Equal(DialogueState.Waiting, s.State);
        Assert.True(s.ChallengeSucceeded);
        Assert.True(s.Advance(Node(id: "after", line: "")));
    }

    [Fact]
    public void A_failed_challenge_requests_the_error_cue()
    {
        var s = new DialogueSession(Node(line: ""));
        var probe = new Probe(s);
        s.Choose(0);
        Run(s, 0.2);
        probe.Cues.Clear();

        s.PlayChallengeResult(false);

        Assert.Equal(new[] { DialogueSession.ErrorCue }, probe.Cues);
        Assert.False(s.ChallengeSucceeded);
    }

    [Fact]
    public void A_false_validity_callback_aborts_at_once_with_no_fade_and_no_cue()
    {
        bool alive = true;
        var s = new DialogueSession(Node(), stillValid: () => alive);
        var probe = new Probe(s);
        s.Tick(0.01);
        Assert.Empty(probe.Outcomes);

        alive = false;
        s.Tick(0.016);

        Assert.Equal(new[] { DialogueOutcome.Aborted }, probe.Outcomes);
        Assert.Empty(probe.Cues);
        Assert.Equal(DialogueState.Ended, s.State);
    }

    [Fact]
    public void The_line_shows_only_with_subtitles_on_or_when_forced()
    {
        Assert.True(new DialogueSession(Node(), subtitles: true).LineVisible);
        Assert.False(new DialogueSession(Node(), subtitles: false).LineVisible);
        Assert.True(new DialogueSession(Node(force: true), subtitles: false).LineVisible);
        var silent = new DialogueSession(Node(line: ""), subtitles: true);
        Assert.False(silent.LineVisible);
    }

    [Fact]
    public void Focus_starts_on_the_first_enabled_slot_and_confirm_chooses_the_focused_one()
    {
        var s = new DialogueSession(Node(line: ""));

        Assert.Equal(0, s.FocusedSlot);
        s.FocusSlot(2);
        Assert.Equal(2, s.FocusedSlot);

        Assert.True(s.ConfirmFocused());
        Assert.Equal("Two", s.EchoText);
    }

    [Fact]
    public void Choices_are_snapshotted_when_the_node_starts()
    {
        var list = new List<DialogueChoice>(Four());
        var s = new DialogueSession(Node(line: "", choices: list));
        list.Clear();

        Assert.Equal(new[] { "Zero", "One", "Two", "Three" }, Views(s).Select(v => v.Choice?.Text));
        Assert.True(s.Choose(3));
    }

    [Fact]
    public void A_non_finite_tick_changes_nothing()
    {
        var s = new DialogueSession(Node(ms: 100));
        s.Tick(double.NaN);
        s.Tick(-1);
        Assert.Equal(DialogueState.Speaking, s.State);
        s.Tick(0.2);
        Assert.Equal(DialogueState.Choosing, s.State);
    }

    [Fact]
    public void Back_while_waiting_is_ignored_until_the_notice_then_leaves()
    {
        var s = new DialogueSession(Node(line: ""));
        var probe = new Probe(s);
        s.Choose(0);
        Run(s, 0.2);
        Run(s, 4.0);
        Assert.Equal(DialogueState.Waiting, s.State);
        Assert.False(s.Cancel());
        Assert.Equal(DialogueState.Waiting, s.State);

        Run(s, 1.2);
        Assert.True(s.ShowWaitingNotice);
        Assert.True(s.Cancel());
        Run(s, 0.3);

        Assert.Equal(DialogueState.Ended, s.State);
        Assert.Equal(new[] { DialogueOutcome.Left }, probe.Outcomes);
    }

    [Fact]
    public void A_node_with_every_choice_disabled_and_no_exit_allows_back_after_five_seconds()
    {
        var disabled = new[] { new DialogueChoice("A", Enabled: false), new DialogueChoice("B", Enabled: false) };
        var s = new DialogueSession(Node(line: "", exit: false, choices: disabled));
        var probe = new Probe(s);
        Assert.Equal(DialogueState.Choosing, s.State);
        Run(s, 4.0);
        Assert.False(s.Cancel());
        Assert.Equal(DialogueState.Choosing, s.State);

        Run(s, 1.2);
        Assert.True(s.Cancel());
        Run(s, 0.3);
        Assert.Equal(new[] { DialogueOutcome.Left }, probe.Outcomes);
    }

    [Fact]
    public void A_node_with_an_enabled_choice_and_no_exit_never_allows_back_in_choosing()
    {
        var s = new DialogueSession(Node(line: "", exit: false));
        Run(s, 6.0);
        Assert.False(s.Cancel());
        Assert.Equal(DialogueState.Choosing, s.State);
    }

    [Fact]
    public void NodeStarted_is_not_raised_for_the_first_node_and_is_raised_on_Advance()
    {
        var s = new DialogueSession(Node(id: "a", line: ""));
        var started = new List<string>();
        s.NodeStarted += n => started.Add(n.Id);
        Assert.Empty(started);
        s.Choose(0);
        s.Tick(0.2);
        Assert.Equal(DialogueState.Waiting, s.State);
        Assert.Empty(started);
        Assert.True(s.Advance(Node(id: "b", line: "Next")));
        Assert.Equal(["b"], started);
    }

    [Fact]
    public void NodeStarted_is_not_raised_when_Advance_is_refused()
    {
        var s = new DialogueSession(Node(id: "a", ms: 1000));
        var started = 0;
        s.NodeStarted += _ => started++;
        Assert.False(s.Advance(Node(id: "b")));
        Assert.Equal(0, started);
    }

    [Fact]
    public void Closing_is_raised_once_when_the_dialogue_is_closed()
    {
        var s = new DialogueSession(Node());
        var closing = 0;
        s.Closing += () => closing++;
        Assert.Equal(0, closing);
        Assert.True(s.Finish());
        Assert.Equal(1, closing);
        Assert.False(s.Finish());
        Assert.Equal(1, closing);
    }

    [Fact]
    public void NodeFinished_is_raised_once_when_the_line_ends_and_not_when_the_dialogue_is_aborted_mid_line()
    {
        var finished = new List<string>();
        var s = new DialogueSession(Node(id: "a", ms: 1000));
        s.NodeFinished += n => finished.Add(n.Id);
        Run(s, 0.5);
        Assert.Empty(finished);
        Run(s, 0.6);
        Assert.Equal(["a"], finished);
        Run(s, 1);
        Assert.Equal(["a"], finished);

        var aborted = new List<string>();
        var cut = new DialogueSession(Node(id: "b", ms: 1000));
        cut.NodeFinished += n => aborted.Add(n.Id);
        Run(cut, 0.5);
        cut.Abort();
        Run(cut, 2);
        Assert.Empty(aborted);
    }

    [Fact]
    public void ChoicesAfterFinish_replaces_the_slots_laid_out_for_the_node_once_it_finished()
    {
        var after = new[] { new DialogueChoice("Fresh", Slot: 0) };
        var node = Node(id: "a", ms: 1000, choices: [new DialogueChoice("Stale", Slot: 0)]) with { ChoicesAfterFinish = () => after };
        var s = new DialogueSession(node);
        Assert.Equal("Stale", s.Slot(0).Choice!.Text);
        Run(s, 1.1);
        Assert.Equal(DialogueState.Choosing, s.State);
        Assert.Equal("Fresh", s.Slot(0).Choice!.Text);
    }

    [Fact]
    public void ChoicesAfterFinish_is_read_after_the_NodeFinished_handlers_ran()
    {
        var gate = false;
        var node = Node(id: "a", ms: 1000, choices: [new DialogueChoice("Stale", Slot: 0)])
            with { ChoicesAfterFinish = () => gate ? [new DialogueChoice("Opened", Slot: 0)] : [new DialogueChoice("Closed", Slot: 0)] };
        var s = new DialogueSession(node);
        s.NodeFinished += _ => gate = true;
        Run(s, 1.1);
        Assert.Equal("Opened", s.Slot(0).Choice!.Text);
    }
}

public class TrE2eWiringTests
{
    [Theory]
    [InlineData(false, false, true, DialogueStartPlan.Start)]
    [InlineData(false, true, true, DialogueStartPlan.Start)]
    [InlineData(true, true, true, DialogueStartPlan.RefuseBusy)]
    [InlineData(true, true, false, DialogueStartPlan.RefuseBusy)]
    [InlineData(true, false, true, DialogueStartPlan.AbortStaleThenStart)]
    [InlineData(true, false, false, DialogueStartPlan.RefuseTarget)]
    [InlineData(false, false, false, DialogueStartPlan.RefuseTarget)]
    public void TheStartGateRefusesABusyLiveSessionAndAbortsOneWhoseOwnerCannotOpen(bool sessionOpen, bool ownerCanOpen, bool targetCanOpen, DialogueStartPlan expected) =>
        Assert.Equal(expected, DialogueStartGate.Plan(sessionOpen, ownerCanOpen, targetCanOpen));

    [Fact]
    public void SceneOverridesYieldFollowerControlAndReturnItWhenTheSceneEnds()
    {
        var overrides = new OpenCommonwealth.Services.Papyrus.Scenes.PackageOverrideBook<string>();
        const string actor = "follower";
        bool Controls() => OpenCommonwealth.Services.Interaction.CompanionFollowProcess.Controls(true, overrides.Of(actor) != null);
        OpenCommonwealth.Services.Interaction.CompanionFollowTick Phase() =>
            OpenCommonwealth.Services.Interaction.CompanionFollowProcess.Phase(true, false, false, true, overrides.Of(actor) != null);

        Assert.True(Controls());
        var scene = overrides.Begin(actor, "scene package", "package");
        Assert.False(Controls());
        Assert.Equal(OpenCommonwealth.Services.Interaction.CompanionFollowTick.YieldCombat, Phase());
        Assert.True(overrides.End(scene));
        Assert.True(Controls());
        Assert.Equal(OpenCommonwealth.Services.Interaction.CompanionFollowTick.PlanFollow, Phase());
    }

    [Fact]
    public void Dialogue_camera_enters_only_when_conversation_is_ready_and_exits_only_if_entered()
    {
        var log = new System.Collections.Generic.List<string>();

        Assert.False(DialogueStartGate.OpenCamera((_, _) => false, () => log.Add("enter"), () => log.Add("exit")));
        Assert.Empty(log);

        Action? onStarted = null;
        Action? onEnded = null;
        Assert.True(DialogueStartGate.OpenCamera((started, ended) => { onStarted = started; onEnded = ended; return true; }, () => log.Add("enter"), () => log.Add("exit")));
        Assert.Empty(log);
        onEnded!();
        Assert.Empty(log);

        log.Clear();
        Assert.True(DialogueStartGate.OpenCamera((started, ended) => { onStarted = started; onEnded = ended; return true; }, () => log.Add("enter"), () => log.Add("exit")));
        onStarted!();
        onStarted();
        onEnded!();
        onEnded();
        Assert.Equal(new[] { "enter", "exit" }, log);
    }
}

public sealed class LipTrackTests
{
    const int Frames = 31;

    static LipTrack Track(int preroll = 0, int phonemes = 2, int modifiers = 1, int frames = Frames)
    {
        int slots = phonemes + modifiers;
        var weights = new float[frames * slots];
        for (int f = 0; f < frames; f++)
        {
            weights[f * slots] = f % 2;
            if (slots > 1) weights[f * slots + 1] = f / 32f;
            if (slots > 2) weights[f * slots + 2] = 0.75f;
        }
        return new LipTrack(new LipAnimation(frames, preroll, phonemes, modifiers, weights));
    }

    [Theory]
    [InlineData(0, 0.0, 0.0)]
    [InlineData(0, 2.0, 60.0)]
    [InlineData(-5, 2.0, 65.0)]
    [InlineData(5, 2.0, 65.0)]
    [InlineData(-5, 0.0, 5.0)]
    [InlineData(0, -1.0, -30.0)]
    [InlineData(int.MinValue, 0.0, 2147483648.0)]
    public void The_frame_position_is_thirty_frames_a_second_plus_the_absolute_preroll(int preroll, double seconds, double expected)
    {
        Assert.Equal(expected, Track(preroll).FramePosition(seconds));
    }

    [Fact]
    public void The_slot_count_is_phonemes_plus_modifiers()
    {
        Assert.Equal(3, Track().SlotCount);
        Assert.Equal(130, Track(phonemes: 129, modifiers: 1, frames: 1).SlotCount);
    }

    [Fact]
    public void Invalid_dimensions_and_short_weights_are_rejected_at_construction()
    {
        Assert.Throws<ArgumentException>(() => new LipTrack(new LipAnimation(2, 0, 2, 1, new float[5])));
        Assert.Throws<ArgumentException>(() => new LipTrack(new LipAnimation(1, 0, -1, 1, [])));
        Assert.Throws<ArgumentException>(() => new LipTrack(new LipAnimation(1, 0, int.MaxValue, 1, [])));
        Assert.Throws<ArgumentNullException>(() => new LipTrack(null!));
    }

    [Theory]
    [InlineData(0.5, new[] { 1f, 0.46875f, 0.75f })]
    [InlineData(0.25, new[] { 0.5f, 0.234375f, 0.75f })]
    public void A_sample_returns_a_whole_frame_or_blends_two_frames_linearly(double time, float[] weights)
    {
        var slots = new float[3];

        Track().Sample(time, slots);

        Assert.Equal(weights, slots);
    }

    [Fact]
    public void A_negative_preroll_shifts_the_sample_by_its_absolute_value()
    {
        var slots = new float[3];

        Track(preroll: -5).Sample(0.25, slots);

        Assert.Equal(new[] { 0.5f, 0.390625f, 0.75f }, slots);
    }

    [Fact]
    public void The_last_frame_is_a_valid_position_and_anything_past_it_is_silent()
    {
        var slots = new float[3];

        Track().Sample(1.0, slots);
        Assert.Equal(new[] { 0f, 0.9375f, 0.75f }, slots);

        Track(preroll: 1).Sample(1.0, slots);
        Assert.Equal(new[] { 0f, 0f, 0f }, slots);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_time_outside_the_track_or_not_a_number_clears_the_slots(double seconds)
    {
        var slots = new[] { 9f, 9f, 9f };

        Track().Sample(seconds, slots);

        Assert.Equal(new[] { 0f, 0f, 0f }, slots);
    }

    [Fact]
    public void A_track_with_no_frames_clears_the_slots()
    {
        var slots = new[] { 9f, 9f, 9f };

        Track(frames: 0).Sample(0.0, slots);

        Assert.Equal(new[] { 0f, 0f, 0f }, slots);
    }

    [Fact]
    public void A_slots_span_shorter_than_the_slot_count_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => Track().Sample(0.0, new float[2]));
    }

    [Fact]
    public void A_longer_span_is_only_written_for_the_slot_count()
    {
        var slots = new[] { 9f, 9f, 9f, 9f, 9f };

        Track().Sample(0.5, slots);

        Assert.Equal(new[] { 1f, 0.46875f, 0.75f, 9f, 9f }, slots);
    }

    [Fact]
    public void The_jaw_opens_by_the_phoneme_slots_only_and_stays_shut_outside_the_track()
    {
        var track = Track();

        Assert.Equal(0.734375f, track.JawOpen(0.25));
        Assert.Equal(1f, track.JawOpen(0.5));
        Assert.Equal(0f, track.JawOpen(-1.0));
    }

    [Fact]
    public void A_track_with_more_than_128_slots_still_measures_the_jaw()
    {
        var weights = new float[130];
        weights[0] = 0.25f;
        weights[1] = 0.25f;
        weights[129] = 1f;
        var track = new LipTrack(new LipAnimation(1, 0, 129, 1, weights));

        Assert.Equal(0.5f, track.JawOpen(0.0));
    }

    [Fact]
    public void Openness_ignores_phoneme_slots_beyond_a_shorter_span()
    {
        Assert.Equal(0.5f, MouthShape.Openness([0.5f], 3));
    }
}

public class TagExpanderTests
{
    const string Quest = "000A00:A.esp";
    const string Base = "000900:A.esp";
    static readonly string Ref = RecordKey.Format("A.esp", 0x800);

    sealed class Resolver(Func<string, string?, string?, string?> answer) : ITagResolver
    {
        public List<(string Kind, string? Value, string? Sub)> Calls { get; } = new();

        public string? Resolve(string kind, string? value, string? sub)
        {
            Calls.Add((kind, value, sub));
            return answer(kind, value, sub);
        }
    }

    sealed class Names(params QuestAliasName[] aliases) : IQuestAliasNames
    {
        public IReadOnlyList<QuestAliasName>? Aliases(string questKey) => questKey == Quest ? aliases : null;
    }

    sealed class Fills(Dictionary<(string, uint), string> filled) : IAliasFills
    {
        public string? DisplayName(string questKey, uint aliasId) => filled.GetValueOrDefault((questKey, aliasId));
    }

    sealed class Display(Dictionary<string, string> quests) : ITextDisplaySource
    {
        public string? QuestFor(string refKey) => quests.GetValueOrDefault(refKey);
    }

    static ITagResolver Fixed(string answer) => new Resolver((_, _, _) => answer);

    static QuestAliasResolver Aliases(params (string Name, uint Id, string? Filled)[] rows) =>
        new(new Names(rows.Select(r => new QuestAliasName(r.Id, r.Name)).ToArray()),
            new Fills(rows.Where(r => r.Filled is not null).ToDictionary(r => (Quest, r.Id), r => r.Filled!)), Quest);

    [Fact]
    public void Text_without_a_resolver_or_without_tags_is_unchanged()
    {
        Assert.Equal("a <Alias=X> b", TagExpander.Expand("a <Alias=X> b", null));
        Assert.Equal("plain text", TagExpander.Expand("plain text", Fixed("never")));
        Assert.Equal(string.Empty, TagExpander.Expand(null, Fixed("never")));
        Assert.Equal(string.Empty, TagExpander.Expand(string.Empty, Fixed("never")));
    }

    [Fact]
    public void A_resolved_tag_is_replaced_and_the_surrounding_text_is_kept()
    {
        var resolver = new Resolver((kind, value, sub) => $"[{kind}|{value}|{sub}]");
        Assert.Equal("Go see [Alias|Nick|] now", TagExpander.Expand("Go see <Alias=Nick> now", resolver));
    }

    [Fact]
    public void Several_tags_in_one_text_are_each_resolved_in_order()
    {
        var resolver = new Resolver((_, value, _) => value!.ToUpperInvariant());
        Assert.Equal("A and B", TagExpander.Expand("<Alias=a> and <Alias=b>", resolver));
    }

    [Fact]
    public void An_unresolved_tag_stays_verbatim()
    {
        var resolver = new Resolver((_, _, _) => null);
        Assert.Equal("Hi <Alias=Nobody.Foo> there", TagExpander.Expand("Hi <Alias=Nobody.Foo> there", resolver));
    }

    [Fact]
    public void An_empty_resolver_answer_replaces_the_tag_with_nothing()
    {
        Assert.Equal("ab", TagExpander.Expand("a<Alias=X>b", Fixed(string.Empty)));
    }

    [Fact]
    public void A_sub_before_or_after_the_value_is_split_out()
    {
        var resolver = new Resolver((_, _, _) => "x");
        TagExpander.Expand("<Token=Key.Sub> <Token.Sub=Key>", resolver);
        Assert.Equal(("Token", "Key", "Sub"), resolver.Calls[0]);
        Assert.Equal(("Token", "Key", "Sub"), resolver.Calls[1]);
    }

    [Fact]
    public void A_tag_without_a_value_or_sub_passes_nulls()
    {
        var resolver = new Resolver((_, _, _) => null);
        TagExpander.Expand("<Alias=Nick> <Alias.Sub> <Alias>", resolver);
        Assert.Equal(("Alias", "Nick", null), resolver.Calls[0]);
        Assert.Equal(("Alias", null, "Sub"), resolver.Calls[1]);
        Assert.Equal(2, resolver.Calls.Count);
    }

    [Fact]
    public void Cap_is_stripped_from_the_sub_and_upper_cases_the_replacement()
    {
        var resolver = new Resolver((_, _, sub) => sub is null ? "nick" : $"sub:{sub}");
        Assert.Equal("Nick", TagExpander.Expand("<Alias.Cap=Nick>", resolver));
        Assert.Equal("Nick", TagExpander.Expand("<Alias=Nick.Cap>", resolver));
        Assert.Equal("Sub:ShortName", TagExpander.Expand("<Alias=Nick.CapShortName>", resolver));
        Assert.Equal(("Alias", "Nick", null), resolver.Calls[0]);
    }

    [Fact]
    public void Cap_leaves_an_already_upper_case_or_empty_replacement_alone()
    {
        Assert.Equal("Nick", TagExpander.Expand("<Alias.Cap=X>", Fixed("Nick")));
        Assert.Equal("1st", TagExpander.Expand("<Alias.Cap=X>", Fixed("1st")));
        Assert.Equal(string.Empty, TagExpander.Expand("<Alias.Cap=X>", Fixed(string.Empty)));
    }

    [Fact]
    public void An_unmatched_open_bracket_keeps_the_rest_of_the_text()
    {
        Assert.Equal("a <Alias=X b", TagExpander.Expand("a <Alias=X b", Fixed("no")));
        Assert.Equal("1 > 0 and no", TagExpander.Expand("1 > 0 and <Alias=X>", Fixed("no")));
    }

    [Fact]
    public void A_stray_open_bracket_does_not_swallow_a_later_tag()
    {
        Assert.Equal("a < b and no", TagExpander.Expand("a < b and <Alias=X>", Fixed("no")));
    }

    [Fact]
    public void A_tag_with_an_empty_kind_stays_verbatim_without_asking_the_resolver()
    {
        var resolver = new Resolver((_, _, _) => "x");
        Assert.Equal("<=Nick> <> <.Cap>", TagExpander.Expand("<=Nick> <> <.Cap>", resolver));
        Assert.Empty(resolver.Calls);
    }

    [Fact]
    public void The_alias_resolver_answers_the_display_name_of_a_filled_alias()
    {
        var resolver = Aliases(("Nick", 3, "Nick Valentine"), ("Other", 4, null));
        Assert.Equal("Find Nick Valentine.", TagExpander.Expand("Find <Alias=Nick>.", resolver));
        Assert.Equal("Find Nick Valentine.", TagExpander.Expand("Find <Alias=nick>.", resolver));
    }

    [Fact]
    public void The_alias_resolver_leaves_unfilled_unknown_sub_and_other_kinds_verbatim()
    {
        var resolver = Aliases(("Nick", 3, "Nick Valentine"), ("Other", 4, null));
        Assert.Equal("<Alias=Other>", TagExpander.Expand("<Alias=Other>", resolver));
        Assert.Equal("<Alias=Missing>", TagExpander.Expand("<Alias=Missing>", resolver));
        Assert.Equal("<Alias=Nick.ShortName>", TagExpander.Expand("<Alias=Nick.ShortName>", resolver));
        Assert.Equal("<Global=Nick>", TagExpander.Expand("<Global=Nick>", resolver));
        Assert.Equal("<Alias>", TagExpander.Expand("<Alias>", resolver));
    }

    [Fact]
    public void The_alias_resolver_is_per_quest_and_a_quest_with_no_alias_data_resolves_nothing()
    {
        var names = new Names(new QuestAliasName(3, "Nick"));
        var fills = new Fills(new() { [(Quest, 3u)] = "Nick Valentine" });
        Assert.Equal("Nick Valentine", TagExpander.Expand("<Alias=Nick>", new QuestAliasResolver(names, fills, Quest)));
        Assert.Equal("<Alias=Nick>", TagExpander.Expand("<Alias=Nick>", new QuestAliasResolver(names, fills, "000B00:A.esp")));
    }

    [Fact]
    public void Reference_resolvers_exist_only_for_references_bound_to_a_quest()
    {
        var resolvers = new ReferenceTagResolvers(new Display(new() { [Ref] = Quest }), new Names(new QuestAliasName(3, "Nick")),
            new Fills(new() { [(Quest, 3u)] = "Nick Valentine" }));
        Assert.Equal("Nick Valentine", TagExpander.Expand("<Alias=Nick>", resolvers.For(Ref)));
        Assert.Null(resolvers.For("000801:A.esp"));
    }

    sealed class FakeRecords : ITerminalRecords
    {
        public TerminalRecord? Terminal(string baseKey) => baseKey == Base ? Term : null;

        public TerminalPlacement? Placement(string refKey) => new(Base, TerminalLockState.Unlocked);
    }

    sealed class NoWords : IHackingWords
    {
        public IReadOnlyList<string> OfLength(int length) => [];
    }

    static UiText T(string? s) => new(default, s, 0);

    static readonly TerminalRecord Term = new(new FormKey("A.esp", 0x900), T("Name"), T("Header <Alias=Nick>"), T("Welcome <Alias=Nick>"),
        new[] { new TerminalBodyEntry(T("Find <Alias=Nick>\r\nnow"), 0) },
        new[] { new TerminalMenuEntry(T("Call <Alias=Nick>"), T("Resp <Alias=Nick>"), T("Page <Alias=Nick>"), ItemType.DisplayText, null, 4, null, null, 0) },
        Array.Empty<TerminalHolotapeEntry>());

    [Fact]
    public void A_terminal_expands_body_and_item_text_through_its_reference_resolver()
    {
        var resolvers = new ReferenceTagResolvers(new Display(new() { [Ref] = Quest }), new Names(new QuestAliasName(3, "Nick")),
            new Fills(new() { [(Quest, 3u)] = "Nick Valentine" }));
        var source = new RecordTerminalSource(new FakeRecords(), new NoWords(), () => 0, tags: resolvers.For);
        var node = source.Node(Ref, Base)!;
        Assert.Equal("Find Nick Valentine\nnow", node.Body);
        Assert.Equal("Call Nick Valentine", node.Entries[0].Text);
        Assert.Equal("Page Nick Valentine", node.Entries[0].PageText);
        Assert.Equal("Header Nick Valentine", node.Header);
        Assert.Equal("Welcome Nick Valentine", node.Welcome);
    }

    static readonly string NpcKey = RecordKey.Format("A.esp", 0xC00);

    static ReferenceTagResolvers Bound(HashSet<string> running, params AliasFill[] fills)
    {
        var binder = new AliasBinder(fills, new AliasTestHost(running, NpcKey));
        return new ReferenceTagResolvers(binder, new Names(new QuestAliasName(7, "Console"), new QuestAliasName(3, "Nick")), binder);
    }

    [Fact]
    public void A_terminal_bound_to_an_alias_of_a_running_quest_expands_another_alias_of_that_quest_and_follows_the_quest_state()
    {
        var running = new HashSet<string> { Quest };
        var resolvers = Bound(running, new AliasFill(Quest, 7, "Console", Ref, true), new AliasFill(Quest, 3, "Nick", NpcKey, false));
        var source = new RecordTerminalSource(new FakeRecords(), new NoWords(), () => 0, tags: resolvers.For);
        Assert.Equal("Find Nick Valentine\nnow", source.Node(Ref, Base)!.Body);
        Assert.Equal("Call Nick Valentine", source.Node(Ref, Base)!.Entries[0].Text);
        Assert.Equal("Find <Alias=Nick>\nnow", source.Node(RecordKey.Format("A.esp", 0x801), Base)!.Body);
        running.Remove(Quest);
        Assert.Equal("Find <Alias=Nick>\nnow", source.Node(Ref, Base)!.Body);
    }

    [Fact]
    public void Activation_text_expands_through_the_same_provider_and_stays_verbatim_for_an_unbound_reference()
    {
        var resolvers = Bound(new HashSet<string> { Quest }, new AliasFill(Quest, 7, "Console", Ref, true), new AliasFill(Quest, 3, "Nick", NpcKey, false));
        Assert.Equal("Talk to Nick Valentine", TagExpander.Expand("Talk to <Alias=Nick>", resolvers.For(Ref)));
        Assert.Equal("Talk to <Alias=Nick>", TagExpander.Expand("Talk to <Alias=Nick>", resolvers.For(RecordKey.Format("A.esp", 0x801))));
        Assert.Equal("Talk to <Alias=Unknown>", TagExpander.Expand("Talk to <Alias=Unknown>", resolvers.For(Ref)));
    }

    [Fact]
    public void A_reference_bound_in_two_running_quests_resolves_through_the_first_quest_only()
    {
        const string Other = "000B00:A.esp";
        var running = new HashSet<string> { Quest, Other };
        var resolvers = Bound(running, new AliasFill(Other, 7, "Console", Ref, true), new AliasFill(Quest, 7, "Console", Ref, true), new AliasFill(Quest, 3, "Nick", NpcKey, false));
        Assert.Equal("Nick Valentine", TagExpander.Expand("<Alias=Nick>", resolvers.For(Ref)));
        running.Remove(Quest);
        Assert.Equal("<Alias=Nick>", TagExpander.Expand("<Alias=Nick>", resolvers.For(Ref)));
    }

    [Fact]
    public void A_terminal_without_tag_wiring_or_without_a_bound_reference_shows_text_unexpanded()
    {
        var plain = new RecordTerminalSource(new FakeRecords(), new NoWords(), () => 0);
        Assert.Equal("Find <Alias=Nick>\nnow", plain.Node(Ref, Base)!.Body);
        var unbound = new RecordTerminalSource(new FakeRecords(), new NoWords(), () => 0, tags: _ => null);
        Assert.Equal("Call <Alias=Nick>", unbound.Node(Ref, Base)!.Entries[0].Text);
    }
}

public class AliasBinderTests
{
    const string QuestA = "000A00:A.esp";
    const string QuestB = "000B00:A.esp";
    static readonly FormKey Placed = new("A.esp", 0x800);
    static readonly FormKey Actor = new("A.esp", 0x900);
    static readonly string PlacedKey = RecordKey.Format(Placed);
    static readonly string ActorKey = RecordKey.Format(Actor);

    static QuestAliasFact Alias(AliasKind kind, uint? id, string? name, FillType type, FormKey? target, bool supported = true) =>
        new(kind.ToString(), id, name, supported, target is { } placed ? RecordKey.Format(placed) : null, type.ToString());

    static AliasBinder Binder(HashSet<string> running, params AliasFill[] fills) =>
        new(fills, new AliasTestHost(running, ActorKey));

    [Theory]
    [InlineData("A", "B")]
    [InlineData("B", "A")]
    public void A_stopping_quest_does_not_hide_a_running_quest_that_holds_the_same_reference(string stopping, string live)
    {
        var running = new HashSet<string> { "A", "B" };
        var binder = new AliasBinder([new AliasFill("A", 1, "One", ActorKey, true), new AliasFill("B", 1, "One", ActorKey, true)],
            new AliasTestHost(running, null, [stopping]));
        Assert.Equal(live, binder.QuestFor(ActorKey));
        running.Remove(live);
        Assert.Equal(stopping, binder.QuestFor(ActorKey));
    }

    [Fact]
    public void The_fill_table_lists_only_named_reference_aliases_with_a_specific_reference_or_unique_actor_fill()
    {
        var aliases = new[]
        {
            Alias(AliasKind.Reference, 1, "Console", FillType.SpecificReference, Placed),
            Alias(AliasKind.Reference, 2, "Nick", FillType.UniqueActor, Actor),
            Alias(AliasKind.Collection, 3, "Crowd", FillType.SpecificReference, Placed),
            Alias(AliasKind.Location, 4, "Place", FillType.SpecificReference, Placed),
            Alias(AliasKind.Reference, 5, "Search", FillType.MatchingClosest, Placed),
            Alias(AliasKind.Reference, 6, "Made", FillType.CreateReference, Placed),
            Alias(AliasKind.Reference, 7, "NoTarget", FillType.SpecificReference, null),
            Alias(AliasKind.Reference, 8, "Unsupported", FillType.SpecificReference, Placed, supported: false),
            Alias(AliasKind.Reference, null, "NoId", FillType.SpecificReference, Placed),
            Alias(AliasKind.Reference, 9, null, FillType.SpecificReference, Placed),
            Alias(AliasKind.Reference, 10, "", FillType.SpecificReference, Placed),
        };
        Assert.Equal(
            new[] { new AliasFill(QuestA, 1, "Console", PlacedKey, true), new AliasFill(QuestA, 2, "Nick", ActorKey, false) },
            AliasFillTable.From(QuestA, aliases).ToArray());
        Assert.Empty(AliasFillTable.From(QuestA, Array.Empty<QuestAliasFact>()));
    }

    [Fact]
    public void A_failed_alias_bulk_read_is_retried_instead_of_being_cached_empty()
    {
        var reader = new FakeRecordReader();
        var names = new RadicleQuestAliasNames(reader);
        Assert.Null(names.Aliases(QuestA));
        Assert.Empty(names.Fills());
        reader.QuestAliasBulkResult =
        [
            new QuestAliasBulkFact(QuestA,
            [
                new QuestAliasFact("Reference", 1, "Console", true, PlacedKey, "SpecificReference"),
                new QuestAliasFact("Collection", 3, "Crowd", true, PlacedKey, "SpecificReference"),
            ]),
        ];
        Assert.Equal(new[] { new QuestAliasName(1, "Console") }, names.Aliases(QuestA));
        Assert.Equal(new[] { new AliasFill(QuestA, 1, "Console", PlacedKey, true) }, names.Fills());
        reader.QuestAliasBulkResult = null;
        Assert.Equal(new[] { new QuestAliasName(1, "Console") }, names.Aliases(QuestA));
    }

    [Fact]
    public void A_reference_is_bound_only_while_its_quest_runs_and_the_answer_follows_start_and_stop()
    {
        var running = new HashSet<string>();
        var binder = Binder(running, new AliasFill(QuestA, 1, "Console", PlacedKey, true));
        Assert.Empty(binder.For(PlacedKey));
        Assert.Null(binder.QuestFor(PlacedKey));
        running.Add(QuestA);
        Assert.Equal(new[] { new AliasBinding(QuestA, 1, "Console") }, binder.For(PlacedKey));
        Assert.Equal(QuestA, binder.QuestFor(PlacedKey));
        running.Remove(QuestA);
        Assert.Empty(binder.For(PlacedKey));
        Assert.Null(binder.QuestFor(PlacedKey));
    }

    [Fact]
    public void An_unbound_reference_has_no_bindings()
    {
        var binder = Binder(new HashSet<string> { QuestA }, new AliasFill(QuestA, 1, "Console", PlacedKey, true));
        Assert.Empty(binder.For("000801:A.esp"));
        Assert.Null(binder.QuestFor("000801:A.esp"));
    }

    [Fact]
    public void A_reference_in_two_running_quests_belongs_to_the_first_quest_in_key_order_and_falls_through_when_it_stops()
    {
        var running = new HashSet<string> { QuestA, QuestB };
        var binder = Binder(running,
            new AliasFill(QuestB, 2, "Later", PlacedKey, true),
            new AliasFill(QuestA, 5, "Second", PlacedKey, true),
            new AliasFill(QuestA, 1, "First", PlacedKey, true));
        Assert.Equal(new[] { new AliasBinding(QuestA, 1, "First"), new AliasBinding(QuestA, 5, "Second"), new AliasBinding(QuestB, 2, "Later") }, binder.For(PlacedKey));
        Assert.Equal(QuestA, binder.QuestFor(PlacedKey));
        running.Remove(QuestA);
        Assert.Equal(QuestB, binder.QuestFor(PlacedKey));
    }

    [Fact]
    public void A_unique_actor_fill_gives_a_display_name_but_never_binds_a_reference()
    {
        var binder = Binder(new HashSet<string> { QuestA }, new AliasFill(QuestA, 2, "Nick", ActorKey, false));
        Assert.Empty(binder.For(ActorKey));
        Assert.Null(binder.QuestFor(ActorKey));
        Assert.Equal("Nick Valentine", binder.DisplayName(QuestA, 2));
    }

    [Fact]
    public void A_display_name_needs_a_known_quest_alias_and_a_name_for_its_target()
    {
        var binder = Binder(new HashSet<string>(), new AliasFill(QuestA, 1, "Console", PlacedKey, true), new AliasFill(QuestA, 2, "Nick", ActorKey, false));
        Assert.Null(binder.DisplayName(QuestA, 1));
        Assert.Null(binder.DisplayName(QuestA, 99));
        Assert.Null(binder.DisplayName(QuestB, 2));
        Assert.Equal("Nick Valentine", binder.DisplayName(QuestA, 2));
    }

    [Fact]
    public void An_alias_fill_matches_a_placed_reference_by_reference_and_a_unique_actor_by_base_form_while_the_quest_runs()
    {
        var running = new HashSet<string> { QuestA };
        var binder = Binder(running, new AliasFill(QuestA, 1, "Console", PlacedKey, true), new AliasFill(QuestA, 2, "Nick", ActorKey, false));
        Assert.True(binder.IsFilledBy(QuestA, 1, PlacedKey, ActorKey));
        Assert.False(binder.IsFilledBy(QuestA, 1, "000801:A.esp", ActorKey));
        Assert.True(binder.IsFilledBy(QuestA, 2, "000801:A.esp", ActorKey));
        Assert.False(binder.IsFilledBy(QuestA, 2, ActorKey, PlacedKey));
        Assert.Null(binder.IsFilledBy(QuestA, 99, PlacedKey, ActorKey));
        running.Clear();
        Assert.False(binder.IsFilledBy(QuestA, 2, "000801:A.esp", ActorKey));
        Assert.True(binder.IsFilledBy(QuestA, 2, "000801:A.esp", ActorKey, key => key == QuestA));
    }
}
}

namespace OpenCw.Ui.Tests
{
using System.Text;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using Radicle.Interop;
using ParamKind = Radicle.Interop.Native.ConditionParamKind;
using Xunit;


public sealed class ConditionParametersExportTests
{
    private const string PluginName = "ConditionParams.esp";

    private static readonly FormKey Target = new(PluginName, 0x801);

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        return stream.ToArray();
    }

    private static byte[] Ctda(byte flags, ushort function, int param1, uint comparison = 0, uint runOn = 0, uint reference = 0) =>
        Bytes(w =>
        {
            w.Write(flags); w.Write(new byte[3]); w.Write(comparison); w.Write(function); w.Write((ushort)0);
            w.Write(param1); w.Write(0); w.Write(runOn); w.Write(reference); w.Write(-1);
        });

    private static IReadOnlyList<RadicleTypedCondition> Typed(params byte[][] conditions)
    {
        using var file = PluginFile.Create(PluginName);
        file.SetNextFormId(0x800);
        var perk = file.CreateRawRecord("PERK", 131);
        if (perk.LocalId != 0x800) throw new InvalidOperationException($"Radicle allocated {perk.LocalId:X} instead of 800");
        file.SetSubrecordBytes(perk, "EDID", Encoding.UTF8.GetBytes("Typed\0"));
        for (var i = 0; i < conditions.Length; i++) file.SetSubrecordBytes(perk, "CTDA", conditions[i], i);
        var directory = Directory.CreateTempSubdirectory("garden-condition-params-");
        try
        {
            var path = Path.Combine(directory.FullName, PluginName);
            file.Write(path);
            using var environment = RadicleEnvironment.Load(new[] { path });
            var record = environment.Winner(new FormKey(PluginName, 0x800))!.Value;
            return environment.ConditionParameters(record, environment.Conditions(record));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void A_form_link_first_parameter_carries_its_key_and_other_functions_carry_none()
    {
        ushort[] forms = [56, 58, 59, 69, 71, 72, 73, 74, 426, 543, 560];
        ushort[] plain = [18, 46, 80];
        var typed = Typed(forms.Concat(plain).Append((ushort)57).Select(function => Ctda(0, function, 0x801)).ToArray());

        for (var i = 0; i < forms.Length; i++)
            Assert.Equal(Target, ConditionFunctions.FormOf(typed[i].Param1));
        for (var i = forms.Length; i < forms.Length + plain.Length; i++)
            Assert.Null(ConditionFunctions.FormOf(typed[i].Param1));
        Assert.Null(typed[^1].FunctionName);
        Assert.Null(ConditionFunctions.FormOf(typed[^1].Param1));
    }

    [Fact]
    public void An_alias_or_package_data_switched_slot_is_an_index_without_a_key()
    {
        var typed = Typed(Ctda(0x02, 639, 3), Ctda(0x08, 639, 3), Ctda(0, 639, 0x801));

        foreach (var switched in typed.Take(2))
        {
            Assert.Equal(ParamKind.Index, switched.Param1.Kind);
            Assert.Equal(3, switched.Param1.Raw);
            Assert.Null(ConditionFunctions.FormOf(switched.Param1));
        }
        Assert.Equal(Target, ConditionFunctions.FormOf(typed[2].Param1));
    }

    [Fact]
    public void One_unresolved_form_id_leaves_only_its_own_slot_without_a_key()
    {
        var typed = Typed(Ctda(0, 72, 0x01000800), Ctda(0, 72, 0x801));

        Assert.Equal(ParamKind.Form, typed[0].Param1.Kind);
        Assert.True(typed[0].Param1.FormUnresolved);
        Assert.Null(ConditionFunctions.FormOf(typed[0].Param1));
        Assert.Equal(Target, ConditionFunctions.FormOf(typed[1].Param1));
    }

    [Fact]
    public void The_comparison_global_and_the_reference_resolve_only_where_the_row_says_so()
    {
        var typed = Typed(
            Ctda(0x04, 80, 0, comparison: 0x802),
            Ctda(0, 80, 0, comparison: BitConverter.SingleToUInt32Bits(1f)),
            Ctda(0, 72, 0x801, runOn: 2, reference: 0x803),
            Ctda(0, 72, 0x801));

        Assert.Equal(new FormKey(PluginName, 0x802), ConditionFunctions.FormOf(typed[0].Comparison));
        Assert.Equal(ParamKind.Float, typed[1].Comparison.Kind);
        Assert.Equal(1.0, typed[1].Comparison.Number);
        Assert.Null(ConditionFunctions.FormOf(typed[1].Comparison));
        Assert.Equal(new FormKey(PluginName, 0x803), ConditionFunctions.FormOf(typed[2].Reference));
        Assert.Null(ConditionFunctions.FormOf(typed[3].Reference));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Dialogs;
using System.Text;
using Xunit;




public class DialogsEdgeTests
{
    static GameClock At(int day, int hour, int minute = 0) => new(day, hour * 60 + minute);

    [Theory]
    [InlineData(6, 5, 30, 1)]
    [InlineData(6, 5, 0, 1)]
    [InlineData(6, 4, 59, 2)]
    [InlineData(6, 22, 0, 8)]
    [InlineData(6, 6, 0, 24)]
    [InlineData(6, 6, 1, 24)]
    [InlineData(0, 23, 59, 1)]
    [InlineData(23, 0, 0, 23)]
    public void Hours_until_a_target_hour_round_up_and_the_same_hour_means_a_whole_day(int target, int hour, int minute, int expected)
    {
        Assert.Equal(expected, At(0, hour, minute).HoursUntil(target));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(24)]
    public void Hours_until_rejects_a_target_outside_the_day(int target)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => At(0, 0).HoursUntil(target));
    }

    [Fact]
    public void The_clock_reads_hour_and_minute()
    {
        Assert.Equal((13, 7), (At(2, 13, 7).Hour, At(2, 13, 7).Minute));
    }

    [Fact]
    public void Subtracting_minutes_can_cross_back_over_midnight_but_not_below_day_zero()
    {
        Assert.Equal(At(0, 23, 50), At(1, 0, 10).AddMinutes(-20));
        Assert.Equal(At(0, 0), At(0, 0, 10).AddMinutes(-10));
        Assert.Throws<ArgumentOutOfRangeException>(() => At(0, 0, 10).AddMinutes(-11));
    }

    [Fact]
    public void Adding_minutes_past_the_largest_day_overflows()
    {
        var last = new GameClock(int.MaxValue, 1439);

        Assert.Equal(new GameClock(int.MaxValue, 1439), last.AddMinutes(0));
        Assert.Throws<OverflowException>(() => last.AddMinutes(1));
    }

    [Theory]
    [InlineData(0, "Night")]
    [InlineData(4, "Night")]
    [InlineData(5, "Dawn")]
    [InlineData(7, "Dawn")]
    [InlineData(8, "Morning")]
    [InlineData(11, "Morning")]
    [InlineData(12, "Afternoon")]
    [InlineData(16, "Afternoon")]
    [InlineData(17, "Evening")]
    [InlineData(20, "Evening")]
    [InlineData(21, "Night")]
    [InlineData(23, "Night")]
    public void The_default_bands_change_exactly_at_their_start_hours(int hour, string expected)
    {
        Assert.Equal(expected, TimeBands.Default.NameAt(At(0, hour, 59)));
    }

    [Fact]
    public void Bands_must_have_names_ascending_hours_inside_the_day_and_a_midnight_start()
    {
        Assert.Throws<ArgumentNullException>(() => new TimeBands(null!));
        Assert.Throws<ArgumentException>(() => new TimeBands(Array.Empty<TimeBand>()));
        Assert.Throws<ArgumentException>(() => new TimeBands(new[] { new TimeBand("A", 0), new TimeBand(" ", 5) }));
        Assert.Throws<ArgumentException>(() => new TimeBands(new[] { new TimeBand("A", 0), new TimeBand("B", 24) }));
        Assert.Throws<ArgumentException>(() => new TimeBands(new[] { new TimeBand("A", 0), new TimeBand("B", 9), new TimeBand("C", 4) }));
        Assert.Equal("A", new TimeBands(new[] { new TimeBand("A", 0) }).NameAt(At(0, 23)));
    }

    [Fact]
    public void A_hold_completes_on_the_tick_that_lands_exactly_on_the_hold_time()
    {
        var model = new HoldToConfirmModel(2.0);
        model.Press();

        Assert.False(model.Tick(0.5));
        Assert.Equal(0.25, model.Progress);
        Assert.False(model.Tick(1.0));
        Assert.True(model.Tick(0.5));
        Assert.Equal(HoldState.Completed, model.State);
    }

    [Fact]
    public void An_armed_double_press_resets_exactly_when_the_window_is_used_up()
    {
        var model = new HoldToConfirmModel(1.0, HoldMode.DoublePress, 0.5);
        model.Press();

        model.Tick(0.25);
        Assert.Equal(HoldState.Armed, model.State);
        Assert.Equal(0.5, model.Progress);

        model.Tick(0.25);

        Assert.Equal(HoldState.Idle, model.State);
        Assert.Equal(0.0, model.Progress);
    }

    [Fact]
    public void Releasing_an_armed_double_press_keeps_it_armed_and_reset_cannot_undo_a_completed_one()
    {
        var model = new HoldToConfirmModel(1.0, HoldMode.DoublePress, 1.0);
        model.Press();
        model.Release();
        Assert.Equal(HoldState.Armed, model.State);

        Assert.True(model.Press());
        model.Reset();

        Assert.Equal(HoldState.Completed, model.State);
        Assert.Equal(1.0, model.Progress);
    }

    [Fact]
    public void A_new_hold_model_defaults_to_a_second_and_a_half_in_hold_mode()
    {
        var model = new HoldToConfirmModel();

        Assert.Equal((1.5, 1.5, HoldMode.Hold, HoldState.Idle), (model.HoldSeconds, model.DoublePressWindowSeconds, model.Mode, model.State));
    }

    [Fact]
    public void The_typed_phrase_is_trimmed_and_the_case_rule_is_kept()
    {
        var model = new TypedConfirmModel("  Erase  ", CaseRule.Insensitive);

        Assert.Equal(("Erase", CaseRule.Insensitive), (model.Phrase, model.Case));
        Assert.Equal("Type \"Erase\" to continue.", model.Prompt.Validity.Message);
    }

    [Fact]
    public void A_typed_confirmation_confirms_once_and_a_second_confirm_does_nothing()
    {
        var model = new TypedConfirmModel("erase");
        model.Prompt.Insert("erase");

        Assert.True(model.Confirm());
        Assert.False(model.Confirm());
        Assert.False(model.CanConfirm);
        Assert.Equal(DialogOutcome.Confirmed, model.Outcome);
    }

    [Fact]
    public void Adjusting_by_an_enormous_number_of_steps_lands_on_the_last_grid_point_either_way()
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { Step = 5 });

        Assert.True(model.Adjust(int.MaxValue));
        Assert.Equal(21, model.Hours);
        Assert.Equal(21, model.MaxHours);
        Assert.True(model.Adjust(int.MinValue));
        Assert.Equal(1, model.Hours);
    }

    [Fact]
    public void A_default_below_the_minimum_starts_at_the_minimum()
    {
        var model = new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { MinHours = 3, MaxHours = 12, DefaultHours = 1 });

        Assert.Equal(3, model.Hours);
    }

    [Fact]
    public void After_a_confirm_or_cancel_the_mode_and_the_clock_are_frozen()
    {
        var confirmed = new WaitDurationModel(At(1, 8));
        confirmed.Confirm();
        confirmed.SetMode(WaitMode.Sleep);
        confirmed.UpdateNow(At(5, 0));
        var cancelled = new WaitDurationModel(At(1, 8));
        cancelled.Cancel();
        cancelled.SetMode(WaitMode.Sleep);
        cancelled.UpdateNow(At(5, 0));

        Assert.Equal((WaitMode.Wait, At(1, 8)), (confirmed.Mode, confirmed.Now));
        Assert.Equal((WaitMode.Wait, At(1, 8)), (cancelled.Mode, cancelled.Now));
    }

    [Fact]
    public void Missing_preset_block_or_band_lists_are_rejected_and_a_bad_preset_index_throws()
    {
        Assert.Throws<ArgumentNullException>(() => new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { Presets = null! }));
        Assert.Throws<ArgumentNullException>(() => new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { Blocks = null! }));
        Assert.Throws<ArgumentNullException>(() => new WaitDurationModel(At(0, 0), WaitMode.Wait, new WaitOptions { Bands = null! }));
        var model = new WaitDurationModel(At(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.ResolvePreset(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.ResolvePreset(model.Presets.Count));
        Assert.Throws<ArgumentNullException>(() => model.SetActiveStates(null!));
    }

    [Fact]
    public void The_first_matching_block_decides_the_message_and_inactive_states_do_not_block()
    {
        var blocks = new List<ModeBlock>
        {
            new(WaitMode.Sleep, "combat", "Not in combat."),
            new(WaitMode.Sleep, "combat", "Second."),
            new(WaitMode.Sleep, "hostile", "Not here."),
        };
        var model = new WaitDurationModel(At(0, 0), WaitMode.Sleep, new WaitOptions { Blocks = blocks });
        Assert.True(model.CanConfirm);

        model.SetActiveStates(["hostile", "combat"]);
        Assert.Equal("Not in combat.", model.BlockMessage);
        Assert.Null(model.BlockMessageFor(WaitMode.Wait));
        Assert.Null(model.Confirm());
        Assert.Equal(DialogOutcome.Pending, model.Outcome);

        model.SetActiveStates(["calm"]);
        Assert.Null(model.BlockMessage);
        Assert.Equal(new WaitRequest(WaitMode.Sleep, 1), model.Confirm());
    }
}

}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using QuestState = OpenCommonwealth.Services.Papyrus.Quest.QuestState;
using Record = Radicle.Interop.Record;

public sealed class DialogueConditionValuesTests
{
    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static readonly FormKey Preston = Key(0x19FD9);
    static readonly FormKey Player = Key(0x7);
    static readonly FormKey PlayerRef = Key(0x14);
    static readonly FormKey Faction = Key(0x300);
    static readonly FormKey VoiceA = Key(0xA1);
    static readonly FormKey VoiceB = Key(0xB2);
    static readonly FormKey VoiceC = Key(0xC3);
    static readonly FormKey RaceA = Key(0xD1);

    static ActorFacts Npc(double? level = null) => new(Preston, RaceA, new Dictionary<FormKey, int>(), null, level, false);

    static ActorFacts Pc() => new(Player, null, new Dictionary<FormKey, int> { [Faction] = 0 }, null, null, false);

    static DialogueSource Source() => new(Npc(), 12, Pc, PlayerRef, _ => null);

    static LiveSubject On(ConditionRunOn runOn, FormKey? reference = null) => new((uint)runOn, reference, 0, 0);

    sealed class Quests(QuestState state, int stage = 0, params int[] done) : IQuestState
    {
        public QuestState StateOf(FormKey quest) => state;

        public int StageOf(FormKey quest) => stage;

        public bool StageDone(FormKey quest, int asked) => done.Contains(asked);
    }

    static IConditionLiveState State(bool playerSpoken = false, FormKey? voice = null, IQuestState? quests = null, ActorFacts? npc = null,
        IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>>? lists = null, IReadOnlyDictionary<FormKey, double?>? globals = null,
        IReadOnlyDictionary<FormKey, double?>? actorValues = null)
    {
        var store = new LiveStateStore { Quests = quests, HourOfDay = 12 };
        var facts = (npc ?? Npc()) with { Voice = voice, Values = actorValues };
        var key = DialogueConditionValues.NpcKey(facts);
        store.PutActor(key, facts);
        store.PutActor(LiveStateStore.PlayerKey, Pc());
        if (globals is not null) store.PrimeGlobals(globals.Keys, global => globals[global]);
        return DialogueConditionValues.StateFor(store, playerSpoken, PlayerRef, key, lists);
    }

    static IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>> List(FormKey list, params FormKey[] members) =>
        new Dictionary<FormKey, IReadOnlyList<FormKey>> { [list] = members };

    [Fact]
    public void An_npc_line_asks_the_npc_for_run_on_subject_and_the_player_for_run_on_target()
    {
        var state = State();
        Assert.True(state.IsId(On(ConditionRunOn.Subject), Preston));
        Assert.False(state.IsId(On(ConditionRunOn.Subject), Player));
        Assert.True(state.InFaction(On(ConditionRunOn.Target), Faction));
        Assert.False(state.InFaction(On(ConditionRunOn.Subject), Faction));
    }

    [Fact]
    public void A_player_line_swaps_the_roles_so_run_on_subject_is_the_player_and_target_is_the_npc()
    {
        var state = State(playerSpoken: true);
        Assert.True(state.IsId(On(ConditionRunOn.Subject), Player));
        Assert.True(state.IsId(On(ConditionRunOn.Target), Preston));
        Assert.False(state.IsId(On(ConditionRunOn.Subject), Preston));
    }

    [Fact]
    public void A_voice_type_list_matches_any_member_and_a_missing_voice_stays_unknown()
    {
        var list = Key(0x100);
        Assert.True(State(voice: VoiceB, lists: List(list, VoiceA, VoiceB)).IsVoiceType(On(ConditionRunOn.Subject), list));
        Assert.False(State(voice: VoiceC, lists: List(list, VoiceA, VoiceB)).IsVoiceType(On(ConditionRunOn.Subject), list));
        Assert.Null(State(voice: null, lists: List(list, VoiceA, VoiceB)).IsVoiceType(On(ConditionRunOn.Subject), list));
        Assert.Null(State(voice: VoiceA).IsVoiceType(On(ConditionRunOn.Target), VoiceA));
        Assert.True(State(voice: VoiceA).IsVoiceType(On(ConditionRunOn.Subject), VoiceA));
    }

    [Fact]
    public void A_race_list_and_an_id_list_match_any_member_and_an_empty_list_is_unknown()
    {
        var list = Key(0x100);
        Assert.True(State(lists: List(list, Key(0xD0), RaceA)).IsRace(On(ConditionRunOn.Subject), list));
        Assert.False(State(lists: List(list, Key(0xD0))).IsRace(On(ConditionRunOn.Subject), list));
        Assert.True(State(lists: List(list, Key(0x5), Preston)).IsId(On(ConditionRunOn.Subject), list));
        Assert.Null(State(lists: List(list)).IsId(On(ConditionRunOn.Subject), list));
    }

    [Fact]
    public void A_condition_on_the_player_reference_reads_the_player_and_any_other_target_is_unknown()
    {
        var state = State();
        Assert.True(state.InFaction(On(ConditionRunOn.Reference, PlayerRef), Faction));
        Assert.Null(state.InFaction(On(ConditionRunOn.Reference, Key(0x99)), Faction));
        Assert.Null(state.InFaction(On(ConditionRunOn.Reference), Faction));
        Assert.Null(state.IsId(On(ConditionRunOn.QuestAlias), Preston));
    }

    [Fact]
    public void A_quest_condition_reads_the_quest_state_and_is_unknown_without_one()
    {
        var quest = Key(0x500);
        Assert.True(State(quests: new Quests(QuestState.Running)).QuestRunning(quest));
        Assert.False(State(quests: new Quests(QuestState.NotStarted)).QuestRunning(quest));
        Assert.True(State(quests: new Quests(QuestState.Completed)).QuestCompleted(quest));
        Assert.False(State(quests: new Quests(QuestState.Running)).QuestCompleted(quest));
        Assert.Null(State().QuestRunning(quest));
        Assert.Null(State().QuestCompleted(quest));
        Assert.Null(State().QuestStage(quest));
        Assert.Null(State().QuestStageDone(quest, 1));
    }

    [Fact]
    public void A_running_quest_with_a_recorded_stage_answers_the_stage_and_each_stage_done()
    {
        var asked = State(quests: new Quests(QuestState.Running, 20, 10, 20));
        Assert.Equal(20, asked.QuestStage(Key(0x500)));
        Assert.True(asked.QuestStageDone(Key(0x500), 10));
        Assert.False(asked.QuestStageDone(Key(0x500), 15));
    }

    [Fact]
    public void Level_time_globals_and_actor_values_come_from_the_subjects_and_the_prefetched_maps()
    {
        var state = State(npc: Npc(level: 7), globals: new Dictionary<FormKey, double?> { [Key(0x40)] = 2.5 },
            actorValues: new Dictionary<FormKey, double?> { [Key(0x50)] = 9 });
        Assert.Equal(7, state.Level(On(ConditionRunOn.Subject)));
        Assert.Null(State().Level(On(ConditionRunOn.Subject)));
        Assert.Equal(12, state.CurrentTime());
        Assert.Equal(2.5, state.GlobalValue(Key(0x40)));
        Assert.Null(state.GlobalValue(Key(0x41)));
        Assert.Equal(9, state.ActorValue(On(ConditionRunOn.Subject), Key(0x50)));
        Assert.Null(state.ActorValue(On(ConditionRunOn.Target), Key(0x50)));
    }

    sealed class Aliases(bool? answer) : IAliasState
    {
        public (FormKey Quest, int Alias, FormKey Reference, FormKey? Base)? Asked;

        public bool? IsAliasRef(FormKey quest, int alias, FormKey reference, FormKey? baseForm)
        {
            Asked = (quest, alias, reference, baseForm);
            return answer;
        }
    }

    [Fact]
    public void Sex_and_item_count_are_asked_of_the_actor_the_run_on_resolves_to_and_the_player_is_not_the_npc()
    {
        var store = new LiveStateStore();
        var npc = Npc() with { Sex = 1 };
        var key = DialogueConditionValues.NpcKey(npc);
        store.PutActor(key, npc);
        store.PutActor(LiveStateStore.PlayerKey, Pc() with { Sex = 0, Items = item => item == Key(0xF) ? 3 : 0 });
        var state = DialogueConditionValues.StateFor(store, false, PlayerRef, key);

        Assert.Equal(1, state.SexOf(On(ConditionRunOn.Subject)));
        Assert.Equal(0, state.SexOf(On(ConditionRunOn.Reference, PlayerRef)));
        Assert.Null(state.ItemCount(On(ConditionRunOn.Subject), Key(0xF)));
        Assert.Equal(3, state.ItemCount(On(ConditionRunOn.Reference, PlayerRef), Key(0xF)));
        Assert.Null(state.SexOf(On(ConditionRunOn.QuestAlias)));
    }

    [Fact]
    public void An_alias_fill_is_asked_with_the_reference_of_the_resolved_actor_and_the_quest_the_info_is_evaluated_for()
    {
        var store = new LiveStateStore();
        var aliases = new Aliases(true);
        store.Aliases = aliases;
        var npcRef = Key(0x2000);
        var npc = Npc() with { Ref = npcRef };
        var key = DialogueConditionValues.NpcKey(npc);
        store.PutActor(key, npc);
        var state = DialogueConditionValues.StateFor(store, false, PlayerRef, key, quest: Key(0x400));

        Assert.True(state.IsAliasRef(On(ConditionRunOn.Subject), null, 2));
        Assert.Equal((Key(0x400), 2, npcRef, (FormKey?)Preston), aliases.Asked);
        Assert.Null(DialogueConditionValues.StateFor(store, false, PlayerRef, key).IsAliasRef(On(ConditionRunOn.Subject), null, 2));
    }

    [Fact]
    public void A_live_alias_fill_answers_first_and_the_record_fill_is_asked_only_when_the_alias_holds_nothing()
    {
        var recorded = new Aliases(true);
        var live = new LiveAliasState((_, alias) => alias == 2 ? Key(0x2000).ToString() : null, new Quests(QuestState.Running), recorded);

        Assert.Equal(Key(0x2000), live.ReferenceIn(Key(0x400), 2));
        Assert.True(live.IsAliasRef(Key(0x400), 2, Key(0x2000), null));
        Assert.False(live.IsAliasRef(Key(0x400), 2, Key(0x2001), null));
        Assert.Null(recorded.Asked);
        Assert.True(live.IsAliasRef(Key(0x400), 3, Key(0x2001), null));
        Assert.NotNull(recorded.Asked);
        Assert.Null(new LiveAliasState((_, _) => Key(0x2000).ToString(), new Quests(QuestState.NotStarted), recorded).ReferenceIn(Key(0x400), 2));
        Assert.Equal(Key(0x2000), new LiveAliasState((_, _) => Key(0x2000).ToString(), new Quests(QuestState.Stopping), recorded).ReferenceIn(Key(0x400), 2));
    }

    [Fact]
    public void In_cell_and_same_sex_as_pc_read_the_resolved_actor_cell_and_both_sexes()
    {
        var cell = Key(0x3000);
        var store = new LiveStateStore();
        var npc = Npc() with { Sex = 1, Cell = cell };
        var key = DialogueConditionValues.NpcKey(npc);
        store.PutActor(key, npc);
        store.PutActor(LiveStateStore.PlayerKey, Pc() with { Sex = 0, Cell = Key(0x3001) });
        var state = DialogueConditionValues.StateFor(store, false, PlayerRef, key);

        Assert.True(state.InCell(On(ConditionRunOn.Subject), cell));
        Assert.False(state.InCell(On(ConditionRunOn.Reference, PlayerRef), cell));
        Assert.False(state.SameSexAsPc(On(ConditionRunOn.Subject)));
        Assert.True(state.SameSexAsPc(On(ConditionRunOn.Reference, PlayerRef)));
    }
}

}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Dialogs;
using Radicle.Interop;
using NameKind = Radicle.Interop.Native.NameKind;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

public sealed class DialogueConversationTests
{
    static readonly FormKey Npc = new("Fallout4.esm", 0x19FD9);
    static readonly FormKey Voice = new("Fallout4.esm", 0x1234);

    static FormKey Key(uint id) => new("Fallout4.esm", id);

    static DialogueInfoData Info(uint id, string[] texts, string? prompt = null, FormKey? previous = null, FormKey? speaker = null, bool playerSpoken = false)
    {
        var responses = texts.Select((text, i) => new DialogueResponse(null, Key(0x900 + (uint)i), (byte)(i + 1), 0, 0, 0, 0,
            new DialogueText(NameKind.Inline, text, 0), null, null)).ToList();
        var info = new DialogueInfo(null, null, null, null, previous, null, null, speaker, null,
            new DialogueText(NameKind.Absent, null, 0), responses, []);
        return new DialogueInfoData(Key(id), info, texts, prompt, [], PlayerSpoken: playerSpoken);
    }

    static DialogueTopicData Topic(uint id, string? name, byte category, string subtype, float priority, params DialogueInfoData[] infos) =>
        new(Key(id), name, category, subtype, priority, infos);

    sealed class Fake(params DialogueTopicData[] topics) : IDialogueRecords
    {
        public HashSet<FormKey> Rejected { get; } = new();
        public List<(FormKey Npc, FormKey? Reference)> TopicLookups { get; } = new();

        public string SpeakerName(FormKey npc) => "Preston";

        public FormKey? VoiceType(FormKey npc) => Voice;

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc)
        {
            TopicLookups.Add((npc, null));
            return topics;
        }

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference)
        {
            TopicLookups.Add((npc, reference));
            return topics;
        }

        public bool Eligible(FormKey npc, DialogueInfoData info) => !Rejected.Contains(info.Key);
    }

    static string Texts(IEnumerable<DialogueChoice> choices) => string.Join("|", choices.Select(c => c.Text));

    [Fact]
    public void GreetingFirstThenHubOrderedByPriority()
    {
        var records = new Fake(
            Topic(1, "Hello", 7, "GREE", 0, Info(10, ["Welcome, General."])),
            Topic(2, "Settlements", 0, "CUST", 1, Info(20, ["Sanctuary needs help."], prompt: "Any work?")),
            Topic(3, "Rumors", 0, "CUST", 5, Info(30, ["Heard things."])));
        var first = new DialogueConversation(Npc, records).First;
        Assert.Equal("Preston", first.SpeakerName);
        Assert.Equal("Welcome, General.", first.Line);
        Assert.Equal("Rumors|Any work?", Texts(first.Choices));
        Assert.DoesNotContain(first.Choices, c => c.Kind == DialogueChoiceKind.Exit);
        Assert.DoesNotContain(first.Choices, c => c.Slot == 1);
    }

    [Fact]
    public void NodeCarriesVoiceRef()
    {
        var first = new DialogueConversation(Npc, new Fake(Topic(1, "Hello", 7, "GREE", 0, Info(10, ["Hi."])))).First;
        var voice = first.Voice!;
        Assert.Equal(Key(10), voice.Info);
        Assert.Equal(1, voice.ResponseNumber);
        Assert.Equal(Voice, voice.VoiceType);
    }

    [Fact]
    public void NodeCarriesTheSharedInfoThatOwnsTheVoiceFile()
    {
        var shared = Info(10, ["Hi."]);
        shared = shared with { Info = shared.Info with { SharedInfo = Key(0x77) } };
        var voice = new DialogueConversation(Npc, new Fake(Topic(1, "Hello", 7, "GREE", 0, shared))).First.Voice!;
        Assert.Equal(Key(0x77), voice.SharedInfo);
        Assert.Equal(Key(10), voice.Info);
    }

    [Fact]
    public void HelloIsUsedWhenThereIsNoGreeting()
    {
        var first = new DialogueConversation(Npc, new Fake(Topic(1, "Hi", 7, "HELO", 0, Info(10, ["Hello there."])))).First;
        Assert.Equal("Hello there.", first.Line);
    }

    [Fact]
    public void NoGreetingStartsOnASilentHub()
    {
        var first = new DialogueConversation(Npc, new Fake(Topic(2, "Settlements", 0, "CUST", 1, Info(20, ["Line."])))).First;
        Assert.Equal("", first.Line);
        Assert.Equal("Settlements", Texts(first.Choices));
    }

    [Fact]
    public void PickingATopicSpeaksItsResponsesInOrderThenReturnsToTheHubWithItUsed()
    {
        var conversation = new DialogueConversation(Npc, new Fake(
            Topic(2, "Settlements", 0, "CUST", 5, Info(20, ["One.", "Two."])),
            Topic(3, "Rumors", 0, "CUST", 1, Info(30, ["Heard things."]))));
        var hub = conversation.First;
        var slot = hub.Choices.First(c => c.Text == "Settlements").Slot!.Value;

        var one = conversation.Next(hub.Id, slot)!;
        Assert.Equal("One.", one.Line);
        Assert.Empty(one.Choices);
        Assert.True(one.AutoAdvance);
        var two = conversation.Next(one.Id, 0)!;
        Assert.Equal("Two.", two.Line);
        Assert.Equal(2, two.Voice!.ResponseNumber);
        Assert.Equal("Rumors|Settlements", Texts(two.Choices));
        Assert.True(two.Choices.Single(c => c.Text == "Settlements").Used);
        Assert.False(two.Choices.Single(c => c.Text == "Rumors").Used);
    }

    [Fact]
    public void ExitAndUnknownSlotsHaveNoNextNode()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Topic(2, "Settlements", 0, "CUST", 1, Info(20, ["Line."]))));
        Assert.Null(conversation.Next(conversation.First.Id, 1));
        Assert.Null(conversation.Next(conversation.First.Id, 3));
        Assert.Null(conversation.Next("missing", 0));
    }

    [Fact]
    public void IneligibleInfosAreSkippedAndTopicsWithoutAnyAreHidden()
    {
        var records = new Fake(
            Topic(2, "Settlements", 0, "CUST", 1, Info(20, ["Blocked."]), Info(21, ["Allowed."])),
            Topic(3, "Rumors", 0, "CUST", 1, Info(30, ["Blocked too."])));
        records.Rejected.Add(Key(20));
        records.Rejected.Add(Key(30));
        var conversation = new DialogueConversation(Npc, records);
        Assert.Equal("Settlements", Texts(conversation.First.Choices));
        Assert.Equal("Allowed.", conversation.Next(conversation.First.Id, conversation.First.Choices[0].Slot!.Value)!.Line);
    }

    [Fact]
    public void InfosWithoutSpokenTextAreNotOffered()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Topic(2, "Silent", 0, "CUST", 1, Info(20, [""]))));
        Assert.Empty(conversation.First.Choices);
        Assert.False(conversation.IsBarkOnly);
    }

    [Fact]
    public void GreetingWithNoChoicesIsBarkOnlyWhileRealChoicesDisableBarkMode()
    {
        var bark = new DialogueConversation(Npc, new Fake(Topic(1, "Hi", 7, "HELO", 0, Info(10, ["Good morning."]))));
        Assert.True(bark.IsBarkOnly);
        Assert.Empty(bark.First.Choices);

        var withTopic = new DialogueConversation(Npc, new Fake(
            Topic(1, "Hi", 7, "HELO", 0, Info(10, ["Good morning."])),
            Topic(2, "News", 0, "CUST", 1, Info(20, ["All quiet."]))));
        Assert.False(withTopic.IsBarkOnly);

        var withTrade = new DialogueConversation(Npc, new Fake(Topic(1, "Hi", 7, "HELO", 0, Info(10, ["Need supplies?"]))), new() { OffersTrade = true });
        Assert.False(withTrade.IsBarkOnly);

        var withCommand = new DialogueConversation(Npc, new Fake(Topic(1, "Hi", 7, "HELO", 0, Info(10, ["Ready."]))), new() { OffersCommand = true });
        Assert.False(withCommand.IsBarkOnly);
    }

    [Fact]
    public void InChainOrderFollowsPreviousInfoAndKeepsCycles()
    {
        var a = Info(1, ["a"], previous: Key(2));
        var b = Info(2, ["b"], previous: Key(3));
        var c = Info(3, ["c"]);
        Assert.Equal([Key(3), Key(2), Key(1)], DialogueConversation.InChainOrder([a, b, c]).Select(i => i.Key));
        var x = Info(7, ["x"], previous: Key(8));
        var y = Info(8, ["y"], previous: Key(7));
        Assert.Equal(2, DialogueConversation.InChainOrder([x, y]).Count);
    }

    [Fact]
    public void ConversationRunsThroughASessionToTheExit()
    {
        var conversation = new DialogueConversation(Npc, new Fake(
            Topic(1, "Hello", 7, "GREE", 0, Info(10, ["Welcome."])),
            Topic(2, "Settlements", 0, "CUST", 1, Info(20, ["Sanctuary."]))));
        var session = new DialogueSession(conversation.First);
        session.ChoiceSelected += (id, slot) =>
        {
            if (conversation.Next(id, slot) is { } next) session.Advance(next);
        };
        var lines = new List<string> { session.Node.Line };
        DialogueOutcome? outcome = null;
        session.Ended += o => outcome = o;
        void Settle()
        {
            for (int i = 0; i < 200 && session.State is not (DialogueState.Choosing or DialogueState.Ended); i++)
                session.Tick(0.1);
        }
        Settle();
        Assert.True(session.Choose(Enumerable.Range(0, DialogueSession.SlotCount).First(i => session.Slot(i).Choice?.Text == "Settlements")));
        Settle();
        lines.Add(session.Node.Line);
        Settle();
        Assert.True(session.Cancel());
        for (int i = 0; i < 20 && outcome is null; i++) session.Tick(0.1);
        Assert.Equal(["Welcome.", "Sanctuary."], lines);
        Assert.Equal(DialogueOutcome.Left, outcome);
    }

    [Fact]
    public void AMultiLineGreetingReachesItsLastLineAndTheHubWithoutAnyChoiceBeingPressed()
    {
        var conversation = new DialogueConversation(Npc, new Fake(
            Topic(1, "Hello", 7, "GREE", 0, Info(10, ["One.", "Two.", "Three."])),
            Topic(2, "Settlements", 0, "CUST", 1, Info(20, ["Sanctuary."]))));
        var session = new DialogueSession(conversation.First);
        session.NodeStarted += node => conversation.NodeStarted(node.Id);
        session.NodeFinished += node => conversation.NodeFinished(node.Id);
        session.ChoiceSelected += (id, slot) =>
        {
            if (conversation.Next(id, slot) is { } next) session.Advance(next);
            else if (session.State == DialogueState.Waiting) session.Finish();
        };
        var lines = new List<string> { session.Node.Line };
        session.NodeStarted += node => lines.Add(node.Line);

        for (int i = 0; i < 400 && session.State != DialogueState.Choosing; i++) session.Tick(0.1);

        Assert.Equal(["One.", "Two.", "Three."], lines);
        Assert.Equal(DialogueState.Choosing, session.State);
        Assert.Equal("Settlements", session.Slot(0).Choice!.Text);
    }

    [Fact]
    public void AGreetingWithLinesButNoTopicsEndsTheDialogueAfterItsLastLine()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Topic(1, "Hello", 7, "GREE", 0, Info(10, ["One.", "Two."]))));
        var session = new DialogueSession(conversation.First);
        session.ChoiceSelected += (id, slot) =>
        {
            if (conversation.Next(id, slot) is { } next) session.Advance(next);
            else if (session.State == DialogueState.Waiting) session.Finish();
        };
        DialogueOutcome? outcome = null;
        session.Ended += o => outcome = o;

        for (int i = 0; i < 400 && outcome is null; i++) session.Tick(0.1);

        Assert.Equal(DialogueOutcome.Finished, outcome);
    }

    [Fact]
    public void ANpcLineIsAttributedToTheNpcWithItsVoiceType()
    {
        var first = new DialogueConversation(Npc, new Fake(Topic(1, "Hello", 7, "GREE", 0, Info(10, ["Hi."])))).First;
        Assert.Equal("Preston", first.SpeakerName);
        Assert.False(first.Voice!.PlayerLine);
        Assert.Equal(Voice, first.Voice.VoiceType);
    }

    [Fact]
    public void APlayerSpokenLineIsAttributedToThePlayerAndNeverCarriesTheNpcVoiceType()
    {
        var conversation = new DialogueConversation(Npc, new Fake(Topic(2, "Feeling", 0, "CUST", 1, Info(20, ["How are you feeling?", "Second."], prompt: "How are you feeling?", playerSpoken: true))));
        var hub = conversation.First;
        var one = conversation.Next(hub.Id, hub.Choices.First(c => c.Text == "How are you feeling?").Slot!.Value)!;
        Assert.Equal(DialogueConversation.PlayerSpeakerName, one.SpeakerName);
        Assert.True(one.Voice!.PlayerLine);
        Assert.Null(one.Voice.VoiceType);
        var two = conversation.Next(one.Id, 0)!;
        Assert.Equal(DialogueConversation.PlayerSpeakerName, two.SpeakerName);
        Assert.True(two.Voice!.PlayerLine);
        Assert.Null(two.Voice.VoiceType);
        Assert.Equal("Preston", hub.SpeakerName);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Dialogs;
using Xunit;


public class DialogueStartGateCameraTests
{
    private static (bool Queued, List<string> Log, Action? Start, Action? End) Run(bool queued)
    {
        var log = new List<string>();
        Action? start = null, end = null;
        var result = DialogueStartGate.OpenCamera((s, e) => { start = s; end = e; return queued; }, () => log.Add("enter"), () => log.Add("exit"));
        return (result, log, start, end);
    }

    [Fact]
    public void The_camera_stays_out_until_the_dialogue_actually_starts()
    {
        var (queued, log, start, end) = Run(true);
        Assert.True(queued);
        Assert.Empty(log);
        start!();
        end!();
        Assert.Equal(["enter", "exit"], log);
    }

    [Fact]
    public void A_refused_start_never_moves_the_camera_even_if_callbacks_fire_later()
    {
        var (queued, log, start, end) = Run(false);
        Assert.False(queued);
        start!();
        end!();
        Assert.Empty(log);
    }

    [Fact]
    public void A_dialogue_that_ends_before_it_starts_never_enters_the_camera()
    {
        var (_, log, start, end) = Run(true);
        end!();
        start!();
        Assert.Empty(log);
    }

    [Fact]
    public void Repeated_start_and_end_signals_enter_and_exit_once()
    {
        var (_, log, start, end) = Run(true);
        start!();
        start!();
        end!();
        end!();
        Assert.Equal(["enter", "exit"], log);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using Radicle.Interop;
using System.Text;
using Xunit;
using AliasKind = Radicle.Interop.Native.QuestAliasKind;
using FillType = Radicle.Interop.Native.QuestFillType;
using ItemType = Radicle.Interop.Native.TerminalItemType;



    internal sealed class AliasTestHost(HashSet<string> running, string? namedKey, HashSet<string>? stopping = null) : global::OpenCommonwealth.Services.Ui.TextTags.IAliasBindingHost
    {
        public bool IsQuestRunning(string questKey) => running.Contains(questKey);
        public bool IsQuestStopping(string questKey) => stopping?.Contains(questKey) == true;
        public string? DisplayName(string targetKey) => targetKey == namedKey ? "Nick Valentine" : null;
    }
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Dialogue;
using Xunit;


public sealed class VoiceLipTests
{
    [Fact]
    public void LineMsRoundsUpAndAddsTheTail()
    {
        Assert.Equal(1150, VoiceTiming.LineMs(1.0));
        Assert.Equal(1151, VoiceTiming.LineMs(1.0001));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void LineMsIsZeroWhenTheLengthIsUnknown(double seconds) => Assert.Equal(0, VoiceTiming.LineMs(seconds));

    [Fact]
    public void OpennessClampsAndSkipsNegativeAndModifierSlots()
    {
        Assert.Equal(1f, MouthShape.Openness([0.8f, 0.7f, 0f, 0f], 3));
        Assert.Equal(0.5f, MouthShape.Openness([0.5f, -0.25f, 0f], 3), 5);
        Assert.Equal(0f, MouthShape.Openness([0f, 0f, 0f, 1f, 1f], 3));
        Assert.Equal(0f, MouthShape.Openness([], 3));
    }

    [Fact]
    public void OpennessTreatsTheSilenceSlotOfA43PhonemeFileAsClosed()
    {
        var slots = new float[MouthShape.VisemeCount + 1];
        slots[MouthShape.RestSlot] = 0.9f;
        Assert.Equal(0f, MouthShape.Openness(slots, MouthShape.VisemeCount));
        slots[5] = 0.4f;
        Assert.Equal(0.4f, MouthShape.Openness(slots, MouthShape.VisemeCount), 5);
        Assert.Equal(1f, MouthShape.Openness(slots, MouthShape.VisemeCount + 1));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.TextTags;
using Xunit;


public sealed class AliasBindingCacheTests
{
  private static (ReferenceTagResolvers Resolvers, AliasBinder Binder) EmptyPair()
  {
    var binder = new AliasBinder([], new AliasTestHost([], null));
    return (new ReferenceTagResolvers(binder, EmptyNames.Instance, binder), binder);
  }

  [Fact]
  public void Resolve_without_load_order_never_builds()
  {
    var cache = new AliasBindingCache();
    var builds = 0;
    Assert.Null(cache.Resolve(false, 1, new object(), new object(), new object(), _ => { builds++; return EmptyPair(); }));
    Assert.Equal(0, builds);
    Assert.Equal(-1, cache.SessionForTests);
  }

  [Fact]
  public void Null_active_records_yields_null_without_changing_session()
  {
    var cache = new AliasBindingCache();
    var env = new object();
    Assert.NotNull(cache.Resolve(true, 1, new object(), env, env, _ => EmptyPair()));
    Assert.Null(cache.Resolve(true, 2, null, null, env, _ => EmptyPair()));
    Assert.Equal(1, cache.SessionForTests);
  }

  [Fact]
  public void Stale_environment_yields_null_without_rebuild()
  {
    var cache = new AliasBindingCache();
    var live = new object();
    var stale = new object();
    var records = new object();
    Assert.NotNull(cache.Resolve(true, 1, records, live, live, _ => EmptyPair()));
    var builds = 0;
    Assert.Null(cache.Resolve(true, 2, records, stale, live, _ => { builds++; return EmptyPair(); }));
    Assert.Equal(0, builds);
    Assert.Equal(1, cache.SessionForTests);
  }

  [Fact]
  public void Superseded_session_rebuilds_and_reuses_build_output()
  {
    var cache = new AliasBindingCache();
    var env = new object();
    var builds = 0;
    Assert.NotNull(cache.Resolve(true, 1, new object(), env, env, _ => { builds++; return EmptyPair(); }));
    Assert.Equal(1, builds);
    Assert.NotNull(cache.Resolve(true, 2, new object(), env, env, _ => { builds++; return EmptyPair(); }));
    Assert.Equal(2, builds);
    Assert.Equal(2, cache.SessionForTests);
  }

  [Fact]
  public void Matching_session_reuses_cache_without_rebuilding()
  {
    var cache = new AliasBindingCache();
    var env = new object();
    var builds = 0;
    Assert.NotNull(cache.Resolve(true, 3, new object(), env, env, _ => { builds++; return EmptyPair(); }));
    Assert.NotNull(cache.Resolve(true, 3, null, null, env, _ => { builds++; return EmptyPair(); }));
    Assert.Equal(1, builds);
  }

  [Fact]
  public void NameFor_rejects_superseded_records_before_lookup()
  {
    var active = new object();
    var held = new object();
    var ran = false;
    Assert.Null(AliasBindingCache.NameFor(held, active, () => { ran = true; return "name"; }));
    Assert.False(ran);
    Assert.Equal("name", AliasBindingCache.NameFor(active, active, () => "name"));
  }

  [Fact]
  public void Failed_build_is_remembered_for_its_session_so_it_is_not_retried_every_call()
  {
    var cache = new AliasBindingCache();
    var env = new object();
    var builds = 0;
    (ReferenceTagResolvers Resolvers, AliasBinder Binder) Throw(object _)
    {
      builds++;
      throw new InvalidOperationException("quest alias names are unavailable");
    }

    Assert.Throws<InvalidOperationException>(() => { cache.Resolve(true, 4, new object(), env, env, Throw); });
    Assert.Null(cache.Resolve(true, 4, new object(), env, env, Throw));
    Assert.Null(cache.Resolve(true, 4, null, null, env, Throw));
    Assert.Equal(1, builds);
    Assert.Equal(4, cache.SessionForTests);

    Assert.NotNull(cache.Resolve(true, 5, new object(), env, env, _ => { builds++; return EmptyPair(); }));
    Assert.Equal(2, builds);
  }

  [Fact]
  public void ReadLocked_acquires_read_lock_when_unheld_and_skips_when_read_or_write_lock_is_already_held()
  {
    using var gate = new ReaderWriterLockSlim();

    Assert.False(gate.IsReadLockHeld);
    var insideUnheld = AliasBindingCache.ReadLocked(gate, () => gate.IsReadLockHeld);
    Assert.True(insideUnheld);
    Assert.False(gate.IsReadLockHeld);

    gate.EnterReadLock();
    try
    {
      Assert.Equal("ok", AliasBindingCache.ReadLocked(gate, () => "ok"));
      Assert.True(gate.IsReadLockHeld);
    }
    finally { gate.ExitReadLock(); }

    gate.EnterWriteLock();
    try
    {
      Assert.Equal("ok-write", AliasBindingCache.ReadLocked(gate, () => "ok-write"));
      Assert.True(gate.IsWriteLockHeld);
    }
    finally { gate.ExitWriteLock(); }

    Assert.Throws<InvalidOperationException>(() => AliasBindingCache.ReadLocked<int>(gate, () => throw new InvalidOperationException("boom")));
    Assert.False(gate.IsReadLockHeld);
  }

  [Fact]
  public async Task WarmAsync_runs_in_background_and_coalesces_concurrent_calls_for_same_session()
  {
    var cache = new AliasBindingCache();
    var env = new object();
    var records = new object();
    using var started = new ManualResetEventSlim(false);
    using var release = new ManualResetEventSlim(false);
    var runs = 0;

    void Prime()
    {
      Interlocked.Increment(ref runs);
      started.Set();
      release.Wait(TimeSpan.FromSeconds(5));
      cache.Resolve(true, 10, records, env, env, _ => EmptyPair());
    }

    var first = cache.WarmAsync(true, 10, Prime);
    Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

    var second = cache.WarmAsync(true, 10, Prime);
    Assert.Same(first, second);
    Assert.Null(cache.CachedIfCurrentSession(true, 10));

    release.Set();
    await first;

    Assert.Equal(1, Volatile.Read(ref runs));
    Assert.NotNull(cache.CachedIfCurrentSession(true, 10));

    var third = cache.WarmAsync(true, 10, Prime);
    Assert.True(third.IsCompletedSuccessfully);
    Assert.Equal(1, Volatile.Read(ref runs));
  }

  [Fact]
  public async Task WarmAsync_skips_when_no_load_order_and_rebuilds_for_new_session()
  {
    var cache = new AliasBindingCache();
    var env = new object();
    var runs = 0;

    var idle = cache.WarmAsync(false, 1, () => Interlocked.Increment(ref runs));
    Assert.True(idle.IsCompletedSuccessfully);
    Assert.Equal(0, Volatile.Read(ref runs));

    await cache.WarmAsync(true, 1, () =>
    {
      Interlocked.Increment(ref runs);
      cache.Resolve(true, 1, new object(), env, env, _ => EmptyPair());
    });
    await cache.WarmAsync(true, 2, () =>
    {
      Interlocked.Increment(ref runs);
      cache.Resolve(true, 2, new object(), env, env, _ => EmptyPair());
    });

    Assert.Equal(2, Volatile.Read(ref runs));
    Assert.Equal(2, cache.SessionForTests);
  }

  private sealed class EmptyNames : IQuestAliasNames
  {
    public static readonly EmptyNames Instance = new();
    public IReadOnlyList<QuestAliasName>? Aliases(string questKey) => null;
  }
}
}
