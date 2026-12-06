using Godot;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System.Linq;

namespace OpenCommonwealth.UI.MainMenu;

public partial class SaveGameMenu : ListDetailMenu
{
    private static readonly MenuInputAction[] ArtActions =
        [MenuInputAction.Up, MenuInputAction.Down, MenuInputAction.PageUp, MenuInputAction.PageDown, MenuInputAction.Accept, MenuInputAction.Back];

    private readonly GameUI _ui;
    private readonly SaveListController _saves;
    private SaveLoadArtLayer? _art;
    private SwfTranslations _words = SwfTranslations.Empty;
    private bool _asking;

    public SaveGameMenu(GameUI ui, SaveListController saves)
    {
        _ui = ui;
        _saves = saves;
        Name = "SaveGameMenu";
        MenuId = "save_menu";
        Attach(saves);
    }

    public override bool HintsInArt => _art is not null;

    public override void _Ready()
    {
        _words = SwfMovieSource.Translations();
        _art = SaveLoadArtLayer.TryCreate(this);
        if (_art is not null)
            RaiseHintsChanged();
    }

    public override void OnOpened()
    {
        _art?.Forget();
        base.OnOpened();
    }

    public override bool HandleAction(MenuInputAction action) =>
        _art is null || ArtActions.Contains(action) ? base.HandleAction(action) : true;

    public override void _Input(InputEvent input)
    {
        if (_art is null || _saves.IsConfirming || (GetParent() as MenuHost)?.TopView != this || _ui.IsModalOverlayOpen || !SaveLoadArtLayer.IsDelete(input))
            return;
        _saves.Handle(MenuInputAction.Compare);
        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_art is null || _saves.IsConfirming || _asking)
            return;
        if (input is InputEventMouseMotion motion && _art.RowAt(motion.Position) is >= 0 and var hover)
            _saves.Rows.Select(hover);
        else if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click && _art.RowAt(click.Position) is >= 0 and var row)
        {
            _saves.Rows.Activate(row);
            AcceptEvent();
        }
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_saves.IsFinished)
            return;
        if (_saves.IsConfirming && !_asking)
            Ask();
        if (_art is null)
            return;
        _saves.Rows.SetViewRows(SaveLoadArt.VisibleRows);
        if (!_art.Update(_saves.Rows.Rows.Select(row => row.Slot).ToList(), _saves.Rows.SelectedIndex, UsingController, _words, delta))
        {
            _art = null;
            RaiseHintsChanged();
        }
    }

    private void Ask()
    {
        _asking = true;
        var key = _saves.IsConfirmingDelete ? SaveLoadArt.DeletePromptKey : SaveLoadArt.OverwritePromptKey;
        if (!_ui.OpenConfirmation("", _words.Resolve(key), _words.Resolve(SaveLoadArt.ConfirmKey), _words.Resolve(SaveLoadArt.CancelKey), Answer))
            Answer(false);
    }

    private void Answer(bool confirmed)
    {
        _asking = false;
        if (IsInstanceValid(this) && !_saves.IsFinished && _saves.IsConfirming)
            _saves.Handle(confirmed ? MenuInputAction.Accept : MenuInputAction.Back);
    }
}
