namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System.Collections.Generic;
using global::System.Linq;

public enum PanelControl
{
    Scrollbar,
    Stepper,
    Checkbox,
}

public sealed record PanelOption(string Label, string Id);

public sealed record PanelRow(int NativeId, string Label, PanelControl Control, string DefId, IReadOnlyList<PanelOption> Options);

public static class SettingsPanelRows
{
    public const int GameplayCategory = 0;
    public const int ControlsCategory = 1;
    public const int DisplayCategory = 2;
    public const int AudioCategory = 3;
    public const string SurvivalChoice = "survival";

    public static readonly IReadOnlyList<string> Categories = new[] { "$GAMEPLAY", "$CONTROLS", "$DISPLAY", "$AUDIO" };

    private static readonly int[] RestrictedSaveRowIds = { 5, 6, 7, 8 };

    private static readonly PanelRow[] Display =
    {
        Bar(10, "$Actor Fade", "display.actor_fade"),
        Bar(11, "$Item Fade", "display.item_fade"),
        Bar(12, "$Object Fade", "display.object_fade"),
        Bar(13, "$Grass Fade", "display.grass_fade"),
        Box(14, "$Crosshair", "display.crosshair"),
        Box(15, "$Dialogue Camera", "display.dialogue_camera"),
        Box(16, "$Dialogue Subtitles", "access.subtitles"),
        Box(17, "$General Subtitles", "display.general_subtitles"),
        Box(18, "$Show Floating Markers", "display.floating_markers"),
        Step(19, "$Show Active Effects On HUD", "display.active_effects", O("$Disabled", "off"), O("$Detrimental", "detrimental"), O("$All", "all")),
        Bar(20, "$HUD Opacity", "display.hud_opacity"),
        Bar(21, "$HUDColorR", "display.hud_color_r"),
        Bar(22, "$HUDColorG", "display.hud_color_g"),
        Bar(23, "$HUDColorB", "display.hud_color_b"),
        Bar(24, "$PipboyColorR", "display.pipboy_color_r"),
        Bar(25, "$PipboyColorG", "display.pipboy_color_g"),
        Bar(26, "$PipboyColorB", "display.pipboy_color_b"),
        Box(28, "Full Dialogue Replies", "access.full_replies"),
    };

    private static readonly PanelRow[] Audio = { Bar(27, "$Master", "audio.master") };

    public static IReadOnlyList<PanelRow> Rows(int category, bool pause, string difficulty, bool survivalAvailable = true, bool allowSurvivalSaves = false) => category switch
    {
        GameplayCategory => Gameplay(pause, difficulty, survivalAvailable, allowSurvivalSaves),
        DisplayCategory => Display,
        AudioCategory => Audio,
        _ => [],
    };

    public static bool HasRows(int category) => category is GameplayCategory or ControlsCategory or DisplayCategory or AudioCategory;

    public static IReadOnlyList<string> BackedDefIds() =>
        Gameplay(false, "normal", true).Concat(Display).Concat(Audio).Select(r => r.DefId).ToList();

    private static IReadOnlyList<PanelRow> Gameplay(bool pause, string difficulty, bool survivalAvailable, bool allowSurvivalSaves = false)
    {
        var difficultyOptions = pause && !survivalAvailable
            ? new[] { O("$Very Easy", "very_easy"), O("$Easy", "easy"), O("$Normal", "normal"), O("$Hard", "hard"), O("$Very Hard", "very_hard") }
            : new[] { O("$Very Easy", "very_easy"), O("$Easy", "easy"), O("$Normal", "normal"), O("$Hard", "hard"), O("$Very Hard", "very_hard"), O("$Survival", SurvivalChoice) };
        var rows = new List<PanelRow>
        {
            Step(0, pause ? "$Difficulty" : "$New Game Difficulty", "gameplay.difficulty", difficultyOptions),
            Box(1, "$Invert Y", "controls.invert_y"),
            Bar(2, "$Look Sensitivity", "controls.mouse_sensitivity"),
            Box(3, "$Vibration", "controls.vibration"),
            Box(4, "$Controller", "gameplay.controller"),
            Box(5, "$Save on Rest", "gameplay.save_on_rest"),
            Box(6, "$Save on Wait", "gameplay.save_on_wait"),
            Box(7, "$Save on Travel", "gameplay.save_on_travel"),
            Step(8, "$Save in Pipboy", "gameplay.autosave_interval", O("$5 Mins", "5"), O("$10 Mins", "10"), O("$15 Mins", "15"),
                O("$30 Mins", "30"), O("$45 Mins", "45"), O("$60 Mins", "60"), O("$Disabled", "off")),
            Box(9, "$Companion Enabled", "gameplay.companion_enabled"),
        };
        return difficulty == SurvivalChoice && !allowSurvivalSaves
            ? rows.Where(r => !RestrictedSaveRowIds.Contains(r.NativeId)).ToList()
            : rows;
    }

    private static PanelRow Bar(int id, string label, string def) => new(id, label, PanelControl.Scrollbar, def, []);

    private static PanelRow Box(int id, string label, string def) => new(id, label, PanelControl.Checkbox, def, []);

    private static PanelRow Step(int id, string label, string def, params PanelOption[] options) =>
        new(id, label, PanelControl.Stepper, def, options);

    private static PanelOption O(string label, string id) => new(label, id);
}
}
