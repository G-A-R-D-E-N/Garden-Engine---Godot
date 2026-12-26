namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System;

public sealed record SettingsSnapshot
{
    private static readonly string[] Ids =
    {
        "graphics.view_distance",
        "controls.vibration",
        "gameplay.difficulty",
        "gameplay.autosave",
        "gameplay.autosave_interval",
        "gameplay.save_on_rest",
        "gameplay.save_on_wait",
        "gameplay.save_on_travel",
        "gameplay.save_on_pipboy",
        "gameplay.save_on_cell_transition",
        "gameplay.hints",
        "display.dialogue_camera",
    };

    public double ViewDistance { get; init; } = 0.7;

    public bool Vibration { get; init; } = true;

    public string Difficulty { get; init; } = "normal";

    public bool Autosave { get; init; } = true;

    public int AutosaveMinutes { get; init; } = 10;

    public int AutosaveIntervalMinutes => Autosave ? AutosaveMinutes : 0;

    public bool SaveOnRest { get; init; } = true;

    public bool SaveOnWait { get; init; } = true;

    public bool SaveOnTravel { get; init; } = true;

    public bool SaveOnPipBoy { get; init; } = true;

    public bool SaveOnCellTransition { get; init; } = true;

    public bool TutorialHints { get; init; } = true;

    public bool DialogueCamera { get; init; } = true;

    public static SettingsSnapshot From(Func<string, SettingValue> applied)
    {
        ArgumentNullException.ThrowIfNull(applied);
        var snapshot = new SettingsSnapshot();
        foreach (var id in Ids)
        {
            foreach (var effect in SettingsEffects.Map(id, applied(id)))
            {
                snapshot = effect switch
                {
                    SetViewDistance view => snapshot with { ViewDistance = view.Fraction },
                    SetVibration vibration => snapshot with { Vibration = vibration.Enabled },
                    SetDifficulty difficulty => snapshot with { Difficulty = difficulty.Level },
                    SetAutosave autosave => snapshot with { Autosave = autosave.Enabled },
                    SetAutosaveInterval interval => snapshot with { AutosaveMinutes = interval.Minutes },
                    SetSaveOnRest rest => snapshot with { SaveOnRest = rest.Enabled },
                    SetSaveOnWait wait => snapshot with { SaveOnWait = wait.Enabled },
                    SetSaveOnTravel travel => snapshot with { SaveOnTravel = travel.Enabled },
                    SetSaveOnPipBoy pipboy => snapshot with { SaveOnPipBoy = pipboy.Enabled },
                    SetSaveOnCellTransition transition => snapshot with { SaveOnCellTransition = transition.Enabled },
                    SetTutorialHints hints => snapshot with { TutorialHints = hints.Enabled },
                    SetStoredOption { Id: "display.dialogue_camera" } option => snapshot with { DialogueCamera = option.Value.Flag },
                    _ => snapshot,
                };
            }
        }
        // Order: after the loop, so the save_on_pipboy row cannot switch it back on.
        return snapshot.AutosaveMinutes == 0 ? snapshot with { SaveOnPipBoy = false } : snapshot;
    }
}
}
