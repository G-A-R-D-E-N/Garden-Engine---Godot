using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

public partial class StatusTab : ListTabView
{
    private const int BarWidth = 12;

    private readonly PlayerStatusModel _model;
    private readonly StatusListView _status;

    public StatusTab(PlayerStatusModel model)
    {
        _model = model;
        _status = new StatusListView(model);
        Bind(_status);
    }

    public PlayerStatusModel Model => _model;

    public event Action? PerkChartRequested
    {
        add => _status.PerkChartRequested += value;
        remove => _status.PerkChartRequested -= value;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _status.Dispose();
        base.Dispose(disposing);
    }

    public override PipBoyTab Tab => PipBoyTab.Stats;

    public override IPipBoyTabSource Source => _model;

    public override bool CapturesBack => _model.EffectsShown;

    public override bool HandleAction(MenuInputAction action)
    {
        switch (action)
        {
            case MenuInputAction.Back: return _model.Back();
            case MenuInputAction.Compare: return _status.PrevRank();
            case MenuInputAction.Up when _model.EffectsShown: return Scroll(-1);
            case MenuInputAction.Down when _model.EffectsShown: return Scroll(1);
            default: return base.HandleAction(action);
        }
    }

    public override void OnShown() => Refresh();

    protected override void RefreshModel() => _model.Refresh();

    private bool Scroll(int delta)
    {
        _model.ScrollEffects(delta);
        return true;
    }

    protected override void FillDetail(VBoxContainer box)
    {
        switch (_model.SubTab)
        {
            case StatusSubTab.Status:
                FillStatus(box);
                break;
            case StatusSubTab.Special:
                FillSpecial(box);
                break;
            default:
                FillPerks(box);
                break;
        }
    }

    private static string Bar(double fraction, double pending)
    {
        var solid = (int)Math.Round(fraction * BarWidth);
        var extra = Math.Max(0, (int)Math.Round(pending * BarWidth) - solid);
        var rest = Math.Max(0, BarWidth - solid - extra);
        return "[" + new string('#', solid) + new string('+', extra) + new string('.', rest) + "]";
    }

    private void FillStatus(VBoxContainer box)
    {
        if (_model.Heading.Length > 0)
            box.AddChild(PipBoyStyle.Line(_model.Heading, PipBoyStyle.Accent, 22, true));
        foreach (var row in _model.Condition)
            box.AddChild(PipBoyStyle.Line($"{row.Label}  {Bar(row.Fraction, row.PendingFraction)}  {row.Text}",
                                          row.Crippled ? PipBoyStyle.Bad : PipBoyStyle.TextColor));
        if (_model.RadiationFraction is { } radiation)
            box.AddChild(PipBoyStyle.Line($"Radiation  {Bar(radiation, radiation)}", PipBoyStyle.Bad));
        foreach (var fact in _model.Facts)
            box.AddChild(PipBoyStyle.Line($"{fact.Label}  {fact.Value}", PipBoyStyle.TextColor));
        if (_model.DamageLine is { } damage)
            box.AddChild(PipBoyStyle.Line("Damage  " + damage, PipBoyStyle.Muted, 15, true));
        if (_model.ResistLine is { } resist)
            box.AddChild(PipBoyStyle.Line("Resistance  " + resist, PipBoyStyle.Muted, 15, true));
        foreach (var action in _model.Aid)
            box.AddChild(PipBoyStyle.Line(action.Label, action.Enabled ? PipBoyStyle.Good : PipBoyStyle.Muted));
        if (!_model.EffectsShown)
            return;
        var lines = _model.ActiveEffectLines;
        var rows = Math.Max(_model.EffectViewRows, 1);
        foreach (var line in lines.Skip(_model.EffectScroll).Take(rows))
            box.AddChild(PipBoyStyle.Line(line, line.EndsWith(':') ? PipBoyStyle.Accent : PipBoyStyle.TextColor));
    }

    private void FillSpecial(VBoxContainer box)
    {
        if (_model.SelectedSpecial is not { } special)
        {
            box.AddChild(PipBoyStyle.Line("Nothing to show", PipBoyStyle.Muted));
            return;
        }
        box.AddChild(PipBoyStyle.Line(special.Name, PipBoyStyle.Accent, 22, true));
        box.AddChild(PipBoyStyle.Line(_model.View.Current?.Value ?? string.Empty, PipBoyStyle.TextColor, 26, true));
        if (special.Description.Length > 0)
            box.AddChild(PipBoyStyle.Line(special.Description, PipBoyStyle.Muted, 15, true));
    }

    private void FillPerks(VBoxContainer box)
    {
        if (_model.EmptyMessage.Length > 0)
        {
            box.AddChild(PipBoyStyle.Line(_model.EmptyMessage, PipBoyStyle.Muted));
            return;
        }
        if (_model.SelectedPerk is not { } perk)
            return;
        box.AddChild(PipBoyStyle.Line(perk.Name, PipBoyStyle.Accent, 22, true));
        if (_model.RankLine.Length > 0)
            box.AddChild(PipBoyStyle.Line(_model.RankLine, PipBoyStyle.TextColor));
        box.AddChild(PipBoyStyle.Line(_model.SelectedDescription, PipBoyStyle.Muted, 15, true));
    }
}
