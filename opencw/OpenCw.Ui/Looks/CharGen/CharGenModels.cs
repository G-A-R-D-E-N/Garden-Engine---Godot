using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed record CharGenPreset(string Id, string Label, string Description);

public sealed record CharGenSnapshot(string Sex, string PlayerName, string PresetId);

public static class CharGenDefaults
{
    public const string Male = PlayerBodyLooks.Male;
    public const string Female = PlayerBodyLooks.Female;
    public const string DefaultMaleName = "Nate";
    public const string DefaultFemaleName = "Nora";
    public const string DefaultPresetId = "preset_default";

    public static readonly IReadOnlyList<CharGenPreset> Presets = new CharGenPreset[]
    {
        new(DefaultPresetId, "Default", "Standard pre-war appearance."),
        new("preset_rugged", "Rugged", "Weathered features and heavier brow."),
        new("preset_classic", "Classic", "Clean-cut Sanctuary Hills look."),
    };

    public static string DefaultNameFor(string sex) =>
        string.Equals(sex, Female, StringComparison.OrdinalIgnoreCase) ? DefaultFemaleName : DefaultMaleName;

    public static string NormalizeSex(string? sex) =>
        string.Equals(sex, Female, StringComparison.OrdinalIgnoreCase) ? Female : Male;

    public static string NormalizePreset(string? presetId) =>
        Presets.Any(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase))
            ? Presets.First(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase)).Id
            : DefaultPresetId;
}

public sealed class MirrorCharGenController : CharacterMenuController
{
    private enum RowKind { Sex, Preset, Rename, Confirm }

    private static readonly RowKind[] Rows = { RowKind.Sex, RowKind.Preset, RowKind.Rename, RowKind.Confirm };

    private readonly Func<string, bool> _sexAvailable;
    private readonly Action<string>? _onSexPreview;
    private readonly IReadOnlyList<CharGenPreset> _presets;
    private int _sexIndex;
    private int _presetIndex;
    private bool _customName;

    public MirrorCharGenController(
        string? initialSex = null,
        string? initialName = null,
        string? initialPreset = null,
        Func<string, bool>? sexAvailable = null,
        Action<string>? onSexPreview = null,
        IReadOnlyList<CharGenPreset>? presets = null)
    {
        _sexAvailable = sexAvailable ?? (_ => true);
        _onSexPreview = onSexPreview;
        _presets = presets is { Count: > 0 } ? presets : CharGenDefaults.Presets;
        var sex = CharGenDefaults.NormalizeSex(initialSex);
        _sexIndex = sex == CharGenDefaults.Female ? 1 : 0;
        var normalizedPreset = initialPreset is null
            ? _presets[0].Id
            : _presets.FirstOrDefault(p => string.Equals(p.Id, initialPreset, StringComparison.OrdinalIgnoreCase))?.Id ?? _presets[0].Id;
        _presetIndex = Math.Max(0, _presets.ToList().FindIndex(p => p.Id == normalizedPreset));
        var startName = string.IsNullOrWhiteSpace(initialName) ? CharGenDefaults.DefaultNameFor(sex) : initialName.Trim();
        _customName = !string.Equals(startName, CharGenDefaults.DefaultMaleName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(startName, CharGenDefaults.DefaultFemaleName, StringComparison.OrdinalIgnoreCase);
        NameModel = new CharacterNameModel(startName, CharacterNameRules.Special);
        NameModel.Changed += Raise;
    }

    public override string Title => "Character Creation";

    public override string Header => SelectedSex == CharGenDefaults.Female ? "Mirror: Nora" : "Mirror: Nate";

    public override int RowCount => Rows.Length;

    public CharacterNameModel NameModel { get; }

    public string SelectedSex => _sexIndex == 1 ? CharGenDefaults.Female : CharGenDefaults.Male;

    public string SelectedPreset => _presets[_presetIndex].Id;

    public string PlayerName => NameModel.Name;

    public CharGenSnapshot Snapshot => new(SelectedSex, PlayerName, SelectedPreset);

    public override IReadOnlyList<MenuTextLine> SideLines
    {
        get
        {
            var lines = new List<MenuTextLine>
            {
                new("Identity", LineTone.Heading),
                new("Character: " + SexLabel(SelectedSex)),
                new("Name: " + (ShownName().Length == 0 ? "(no name)" : ShownName()), ShownName().Length == 0 ? LineTone.Muted : LineTone.Normal),
            };
            if (NameModel.CurrentCheck.Message is { } problem)
                lines.Add(new MenuTextLine(problem, LineTone.Bad));
            var preset = _presets[_presetIndex];
            lines.Add(new MenuTextLine("Appearance", LineTone.Heading));
            lines.Add(new MenuTextLine(preset.Label));
            if (preset.Description.Length > 0)
                lines.Add(new MenuTextLine(preset.Description, LineTone.Muted));
            return lines;
        }
    }

    public override IReadOnlyList<MenuHint> Hints => NameModel.IsEditing
        ? new[] { new MenuHint(MenuInputAction.Accept, "Done"), new MenuHint(MenuInputAction.Back, "Cancel edit") }
        : new[]
        {
            new MenuHint(MenuInputAction.Accept, Label(SelectedIndex)),
            new MenuHint(MenuInputAction.Left, "Previous"),
            new MenuHint(MenuInputAction.Right, "Next"),
            new MenuHint(MenuInputAction.Back, "Cancel"),
        };

    public override ValueRowKind Kind(int row) =>
        row >= 0 && row < Rows.Length && Rows[row] is RowKind.Sex or RowKind.Preset
            ? ValueRowKind.Stepper
            : ValueRowKind.Command;

    private static readonly Dictionary<RowKind, string> RowLabels = new()
    {
        [RowKind.Sex] = "Character",
        [RowKind.Preset] = "Appearance Preset",
        [RowKind.Rename] = "Player Name",
    };

    private static readonly Dictionary<RowKind, Func<MirrorCharGenController, string>> RowValues = new()
    {
        [RowKind.Sex] = static model => SexLabel(model.SelectedSex),
        [RowKind.Preset] = static model => model._presets[model._presetIndex].Label,
        [RowKind.Rename] = static model => model.ShownName(),
    };

    public override string Label(int row) =>
        Enabled(row) ? RowLabels.GetValueOrDefault(Rows[row], "Confirm") : string.Empty;

    public override string ValueText(int row) =>
        Enabled(row) && RowValues.TryGetValue(Rows[row], out var value) ? value(this) : string.Empty;

    public override double Fraction(int row) => -1;

    public override bool Enabled(int row) => row >= 0 && row < Rows.Length;

    public override bool CanStep(int row, int direction) =>
        row >= 0 && row < Rows.Length && Rows[row] is RowKind.Sex or RowKind.Preset;

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished || !NameModel.IsEditing) return base.Handle(action);
        Message = string.Empty;
        if (EditActions.TryGetValue(action, out var run)) run(this);
        return true;
    }

    private static readonly Dictionary<MenuInputAction, Action<MirrorCharGenController>> EditActions = new()
    {
        [MenuInputAction.Accept] = static model => model.FinishNameEdit(),
        [MenuInputAction.Back] = static model => model.NameModel.CancelEdit(),
        [MenuInputAction.Left] = static model => model.NameModel.Editor!.MoveCaret(-1),
        [MenuInputAction.Right] = static model => model.NameModel.Editor!.MoveCaret(1),
    };

    protected override bool UndoCore() => false;

    protected override bool RedoCore() => false;

    protected override bool SetFractionCore(int row, double fraction, bool coalesce) => false;

    private static readonly Dictionary<RowKind, Func<MirrorCharGenController, int, bool>> RowSteps = new()
    {
        [RowKind.Sex] = static (model, _) => model.ToggleSex(),
        [RowKind.Preset] = static (model, direction) => model.StepPreset(direction),
    };

    protected override bool StepCore(int row, int direction) =>
        Enabled(row) && RowSteps.TryGetValue(Rows[row], out var step) && step(this, direction);

    protected override bool ActivateCore(int row)
    {
        if (!Enabled(row)) return false;
        var kind = Rows[row];
        if (RowSteps.TryGetValue(kind, out var step)) return step(this, 1);
        if (kind != RowKind.Rename) return TryConfirm();
        if (NameModel.IsEditing) FinishNameEdit();
        else NameModel.BeginEdit();
        return true;
    }

    protected override void OnCancel() => NameModel.CancelEdit();

    public bool ToggleSex()
    {
        var nextIndex = _sexIndex == 0 ? 1 : 0;
        var nextSex = nextIndex == 1 ? CharGenDefaults.Female : CharGenDefaults.Male;
        if (!_sexAvailable(nextSex))
        {
            Message = "That character rig is not available.";
            return false;
        }
        _sexIndex = nextIndex;
        if (!_customName)
            SetNameDirect(CharGenDefaults.DefaultNameFor(nextSex));
        _onSexPreview?.Invoke(nextSex);
        return true;
    }

    public bool TryConfirm()
    {
        if (NameModel.IsEditing) FinishNameEdit();
        if (NameModel.CurrentCheck is { IsValid: false, Message: { } problem })
        {
            Message = problem;
            return false;
        }
        Finish(true);
        return true;
    }

    private bool StepPreset(int direction)
    {
        if (_presets.Count <= 1) return false;
        _presetIndex = ((_presetIndex + direction) % _presets.Count + _presets.Count) % _presets.Count;
        return true;
    }

    private void FinishNameEdit()
    {
        NameModel.EndEdit();
        _customName = !string.Equals(NameModel.Name, CharGenDefaults.DefaultMaleName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(NameModel.Name, CharGenDefaults.DefaultFemaleName, StringComparison.OrdinalIgnoreCase);
    }

    private void SetNameDirect(string name)
    {
        if (!NameModel.BeginEdit()) return;
        NameModel.Editor!.ReplaceAll(name, name.Length);
        NameModel.EndEdit();
    }

    private string ShownName() => NameModel.IsEditing ? NameModel.EditText : NameModel.Name;

    private static string SexLabel(string sex) => sex == CharGenDefaults.Female ? "Nora (Female)" : "Nate (Male)";
}

public static class SpecialAllocationFactory
{
    public const int TotalPoints = 28;
    public const int BasePerStat = 1;
    public const int DistributablePool = 21;
    public const int MaxPerStat = 10;

    public static readonly IReadOnlyList<StatDef> Stats = new StatDef[]
    {
        new("Strength", "Strength", BasePerStat, MaxPerStat, 1, "Raw physical power. Affects carry weight and melee damage."),
        new("Perception", "Perception", BasePerStat, MaxPerStat, 1, "Environmental awareness. Affects weapon accuracy in V.A.T.S."),
        new("Endurance", "Endurance", BasePerStat, MaxPerStat, 1, "Overall physical fitness. Affects total Health and sprinting drain."),
        new("Charisma", "Charisma", BasePerStat, MaxPerStat, 1, "Ability to charm and convince others. Affects persuasion and barter prices."),
        new("Intelligence", "Intelligence", BasePerStat, MaxPerStat, 1, "Overall mental acuity. Affects Experience Points earned."),
        new("Agility", "Agility", BasePerStat, MaxPerStat, 1, "Finesse and reflexes. Affects Action Points in V.A.T.S. and stealth."),
        new("Luck", "Luck", BasePerStat, MaxPerStat, 1, "Measure of general good fortune. Affects Critical Hit recharge rate."),
    };

    public static readonly IReadOnlyDictionary<string, string> CanonicalFormKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Strength"] = "0002C2:Fallout4.esm",
        ["Perception"] = "0002C3:Fallout4.esm",
        ["Endurance"] = "0002C4:Fallout4.esm",
        ["Charisma"] = "0002C5:Fallout4.esm",
        ["Intelligence"] = "0002C6:Fallout4.esm",
        ["Agility"] = "0002C7:Fallout4.esm",
        ["Luck"] = "0002C8:Fallout4.esm",
    };

    public static readonly IReadOnlyList<StatPreset> Presets = new StatPreset[]
    {
        new("Balanced", new Dictionary<string, int>
        {
            ["Strength"] = 4, ["Perception"] = 4, ["Endurance"] = 4, ["Charisma"] = 4,
            ["Intelligence"] = 4, ["Agility"] = 4, ["Luck"] = 4,
        }),
        new("Soldier", new Dictionary<string, int>
        {
            ["Strength"] = 6, ["Perception"] = 5, ["Endurance"] = 5, ["Charisma"] = 3,
            ["Intelligence"] = 3, ["Agility"] = 4, ["Luck"] = 2,
        }),
        new("Scientist", new Dictionary<string, int>
        {
            ["Strength"] = 2, ["Perception"] = 5, ["Endurance"] = 3, ["Charisma"] = 4,
            ["Intelligence"] = 8, ["Agility"] = 3, ["Luck"] = 3,
        }),
    };

    public static string FormKeyFor(string statId) =>
        CanonicalFormKeys.TryGetValue(statId, out var key) ? key : statId;

    public static StatAllocationModel CreateModel() =>
        new(Stats, DistributablePool, requireAllSpent: true, Presets);

    public static StatAllocationController CreateController(StatAllocationModel model, string? initialName = null) =>
        new(
            model,
            sheet: null,
            title: "Vault-Tec Registration Form",
            introduction: string.Create(CultureInfo.InvariantCulture, $"Allocate your S.P.E.C.I.A.L. attributes ({TotalPoints} total points)."),
            name: new CharacterNameModel(string.IsNullOrWhiteSpace(initialName) ? CharGenDefaults.DefaultMaleName : initialName, CharacterNameRules.Special));
}
