using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public sealed partial class SwfBarterListMenu : SwfListArtMenu
{
    public const string YesKey = "$YES";
    public const string NoKey = "$NO";

    private BarterController _controller = null!;
    private IBarterRules _rules = null!;
    private IMenuModalHost? _modals;
    private bool _boxOpen;

    public static SwfBarterListMenu Create(BarterController controller, IBarterRules rules, IMenuModalHost? modals = null)
    {
        var menu = new SwfBarterListMenu { Name = "ListDetailMenu", MenuId = "barter_menu", _controller = controller, _rules = rules, _modals = modals };
        menu.Attach(controller);
        controller.BoxRequested += menu.OnBox;
        return menu;
    }

    private void OnBox(string key)
    {
        var modals = _modals;
        if (key == BarterController.VendorCapsTooLowWord)
        {
            if (Words.Has(key))
                modals?.OpenMessage(Words.Resolve(key), new[] { ("OK", 0) }, _ => { });
            return;
        }
        var body = key == BarterController.InvestConfirmSetting ? _rules.InvestPrompt : Words.Has(key) ? Words.Resolve(key) : string.Empty;
        _boxOpen = modals is not null && body.Length > 0 && Words.Has(YesKey) && Words.Has(NoKey)
            && modals.OpenConfirmation(string.Empty, body, Words.Resolve(YesKey), Words.Resolve(NoKey), AnswerBox);
        if (!_boxOpen)
            _controller.BoxNotShown();
    }

    private void AnswerBox(bool confirmed)
    {
        _boxOpen = false;
        if (!IsInsideTree() || IsQueuedForDeletion())
            return;
        if (_controller.IsConfirming)
            _controller.Handle(confirmed ? MenuInputAction.Accept : MenuInputAction.Back);
        else
            RaiseHintsChanged();
    }

    protected override string Movie => BarterArt.Movie;

    protected override string HintBar => BarterArt.HintBar;

    public override IReadOnlyList<MenuHint> Hints => _boxOpen ? Array.Empty<MenuHint>() : TradeMenuArt.Resolve(_controller.Hints, Words);

    public override IReadOnlyList<KeyBinding>? KeyOverrides => BarterArt.KeyOverrides;

    public override bool HandleAction(MenuInputAction action)
    {
        var side = _controller.Side;
        var handled = base.HandleAction(action);
        foreach (var cue in TradeMenuArt.Sounds(side != _controller.Side, _controller.Side == BarterSide.Vendor, false))
            MenuSounds.PlayEditorId(this, cue);
        return handled;
    }

    protected override SwfBindings Build() => BarterArt.Build(_controller, _rules, Scroll, CardArt, Words);

    protected override bool PointerActive => !_controller.IsConfirming;

    protected override IEnumerable<SwfListTarget> Targets()
    {
        foreach (var side in new[] { BarterSide.Vendor, BarterSide.Player })
        {
            var current = side == _controller.Side;
            var other = side == BarterSide.Vendor ? MenuInputAction.Right : MenuInputAction.Left;
            var anchor = side == BarterSide.Vendor ? BarterArt.VendorAnchor : BarterArt.PlayerAnchor;
            var stacks = side == BarterSide.Vendor ? _rules.VendorStacks : _rules.PlayerStacks;
            yield return new SwfListTarget(anchor, Scroll.First(anchor), stacks.Count(s => !string.IsNullOrWhiteSpace(s.Id) && s.Count > 0),
                index => { if (current) _controller.Rows.Select(index); },
                index => { if (current) _controller.Rows.Activate(index); else HandleAction(other); });
        }
    }
}
