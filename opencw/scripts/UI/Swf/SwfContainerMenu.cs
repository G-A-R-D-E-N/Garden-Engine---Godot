using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Swf;

public sealed partial class SwfContainerMenu : SwfListArtMenu
{
    private ContainerController _controller = null!;
    private ContainerRefreshKey? _lastRefreshKey;
    private ContainerRefreshKey? _pendingRefreshKey;

    public static SwfContainerMenu Create(ContainerController controller)
    {
        var menu = new SwfContainerMenu { Name = "ListDetailMenu", MenuId = "container_menu", _controller = controller };
        menu.Attach(controller);
        return menu;
    }

    protected override string Movie => ContainerArt.Movie;

    protected override string HintBar => ContainerArt.HintBar;

    public override IReadOnlyList<MenuHint> Hints => TradeMenuArt.Resolve(_controller.Hints, Words);

    public override IReadOnlyList<KeyBinding>? KeyOverrides => ContainerArt.KeyOverrides;

    protected override IReadOnlyList<KeyBinding>? HintKeys => _controller.Pick is null ? ContainerArt.KeyOverrides : ContainerArt.QuantityHintKeys;

    public override bool HandleAction(MenuInputAction action)
    {
        var side = _controller.Side;
        var quantity = _controller.Pick?.Quantity;
        var handled = base.HandleAction(action);
        var moved = quantity is { } before && _controller.Pick?.Quantity is { } after && after != before;
        foreach (var cue in TradeMenuArt.Sounds(side != _controller.Side, _controller.Side == ContainerSide.Container, moved))
            MenuSounds.PlayEditorId(this, cue);
        return handled;
    }

    protected override bool NeedsRefresh(Vector2 artSize)
    {
        var key = _controller.RefreshKey(
            Scroll.First(ContainerArt.ContainerAnchor),
            Scroll.First(ContainerArt.PlayerAnchor),
            artSize.X,
            artSize.Y,
            UsingController);
        _pendingRefreshKey = key;
        return _lastRefreshKey != key;
    }

    protected override void Refreshed() => _lastRefreshKey = _pendingRefreshKey;

    protected override void ArtChanged() => _lastRefreshKey = null;

    protected override SwfBindings Build() => ContainerArt.Build(_controller, Scroll, CardArt, Words, Metrics);

    protected override bool PointerActive => _controller.Pick is null;

    protected override IEnumerable<SwfListTarget> Targets()
    {
        foreach (var side in new[] { ContainerSide.Container, ContainerSide.Player })
        {
            var current = side == _controller.Side;
            var other = side == ContainerSide.Container ? MenuInputAction.Left : MenuInputAction.Right;
            yield return new SwfListTarget(ContainerArt.AnchorOf(side), Scroll.First(ContainerArt.AnchorOf(side)), _controller.RowsOf(side).Count,
                index => { if (current) _controller.Rows.Select(index); },
                index => { if (current) _controller.Rows.Activate(index); else HandleAction(other); });
        }
    }
}
