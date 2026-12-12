using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;

namespace OpenCw.Ui.Tests;

public class MainPauseMessageParityTests
{
    sealed class CorruptStore : ISaveSource
    {
        private readonly List<SaveSlotInfo> _slots;
        private readonly Dictionary<string, SaveHealth> _health;

        public CorruptStore(List<SaveSlotInfo> slots, Dictionary<string, SaveHealth> health)
        {
            _slots = slots;
            _health = health;
        }

        public IReadOnlyList<SaveSlotInfo> List() => _slots;
        public bool Delete(string id) => _slots.RemoveAll(s => s.Id == id) > 0;
        public SaveHealth Health(string id) => _health.TryGetValue(id, out var h) ? h : SaveHealth.Ok;
    }

    static SaveSlotInfo Slot(string id, int day) =>
        new(id, id, "Ann", 5, TimeSpan.FromHours(1), "Somewhere", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero), "");

    static CtdaRule EqOne() => new(0, BitConverter.SingleToUInt32Bits(1f), 1, 0, 0);

    static CtdaInput Known(double value) => new(true, value, false, 0, 0, 0);

    [Fact]
    public void Mesg_ctda_false_hides_all_buttons_and_true_keeps_original_indexes()
    {
        var rules = new[] { EqOne() };
        var hidden = MessageBoxModel.FromMesg("Body", new string?[] { "Yes", " ", "No" }, rules, new[] { Known(0) });
        Assert.Empty(hidden.Choices);
        var shown = MessageBoxModel.FromMesg("Body", new string?[] { "Yes", " ", "No" }, rules, new[] { Known(1) });
        Assert.Equal(new[] { ("Yes", 0), ("No", 2) }, shown.Choices);
        var unknown = MessageBoxModel.FromMesg("Body", new string?[] { "Yes" }, rules, new[] { CtdaEvaluator.Unknown });
        Assert.Equal(new[] { ("Yes", 0) }, unknown.Choices);
    }

    [Fact]
    public void Messagebox_choose_returns_original_button_index_and_help_marks_help()
    {
        var model = MessageBoxModel.FromText("Pick", new string?[] { "A", "", "C" });
        Assert.Equal(2, model.Choose(1));
        Assert.False(model.IsOpen);
        var help = MessageBoxModel.FromText("", null);
        help.ShowAsHelp("Hint");
        Assert.True(help.IsHelp);
        Assert.Equal(new[] { ("OK", 0) }, help.Choices);
        Assert.Equal(0, help.Dismiss());
    }

    [Fact]
    public void Live_save_gate_blocks_combat_airborne_survival_loading_and_writer()
    {
        Assert.Equal(LiveSaveGate.LoadingText, LiveSaveGate.ReasonFor(new LiveSaveState(true, true, true, false, true)));
        Assert.Equal(LiveSaveGate.InCombatText, LiveSaveGate.ReasonFor(new LiveSaveState(true, false, false, true, false)));
        Assert.Equal(LiveSaveGate.AirborneText, LiveSaveGate.ReasonFor(new LiveSaveState(false, true, false, true, false)));
        Assert.Equal(LiveSaveGate.SurvivalText, LiveSaveGate.ReasonFor(new LiveSaveState(false, false, true, true, false)));
        Assert.Equal(LiveSaveGate.WriterText, LiveSaveGate.ReasonFor(new LiveSaveState(false, false, false, false, false)));
        Assert.Equal("", LiveSaveGate.ReasonFor(new LiveSaveState(false, false, false, true, false)));
    }

    [Fact]
    public void Pause_entry_disabled_reason_blocks_save_selection()
    {
        var model = new PauseFlowModel { SaveAvailable = true, SaveDisabledReason = LiveSaveGate.InCombatText };
        model.Refresh(true);
        var entry = model.Entries.Single(e => e.Action == PauseAction.SaveGame);
        Assert.False(entry.Enabled);
        Assert.Equal(LiveSaveGate.InCombatText, entry.DisabledReason);
        Assert.False(model.Select(PauseAction.SaveGame));
    }

    [Fact]
    public void Most_recent_loadable_skips_corrupt_and_prefers_newest_ok()
    {
        var store = new CorruptStore(
            new List<SaveSlotInfo> { Slot("old", 1), Slot("newest", 9), Slot("mid", 5) },
            new Dictionary<string, SaveHealth> { ["newest"] = SaveHealth.Corrupt });
        Assert.Equal("mid", SaveResolution.MostRecentLoadable(store)!.Id);
        Assert.True(SaveResolution.IsLoadable(store, "mid"));
        Assert.False(SaveResolution.IsLoadable(store, "newest"));
        Assert.False(SaveResolution.IsLoadable(store, "missing"));
        var title = new MainMenuModel(store, null, true);
        Assert.Equal("mid", title.LastSave!.Id);
        var empty = new MainMenuModel(new InMemorySaveStore(), null, true);
        Assert.Null(empty.LastSave);
        Assert.DoesNotContain(empty.Entries, e => e.Action == MainMenuAction.Continue);
    }

    [Fact]
    public void Pause_quit_prompt_distinct_from_desktop_and_needs_confirmation()
    {
        var store = new InMemorySaveStore();
        var pause = new MainMenuModel(store, null, false, MainMenuMode.Pause, new SettableCanSave(), store);
        var entry = pause.Entries.Single(e => e.Action == MainMenuAction.Quit);
        Assert.True(entry.NeedsConfirmation);
        Assert.Equal(MainMenuModel.PauseQuitPromptKey, entry.ConfirmPrompt);
        Assert.NotEqual(MainMenuModel.QuitPromptKey, entry.ConfirmPrompt);
    }
}
