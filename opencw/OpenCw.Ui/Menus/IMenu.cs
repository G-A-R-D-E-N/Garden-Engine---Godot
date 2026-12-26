using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Ui.Menus
{

[Flags]
public enum MenuFlags : uint
{
    None = 0,
    PausesGame = 0x0001,
    UsesCursor = 0x0004,
    BlocksFurtherInput = 0x0010,
    FreezeFrameBackground = 0x0020,
    DisablePauseMenu = 0x0080,
    Modal = 0x0200,
    ItemMenu = 0x2000,
    IgnoreForCursor = 0x4000,
    TopmostRenderedMenu = 0x40000,
}

public interface IMenu
{
    public const byte DefaultDepthPriority = 6;
    public const byte ModalDepthPriority = 10;
    public const byte ButtonBarDepthCutoff = 16;
    public const byte CursorDepthCutoff = 20;

    string Id { get; }

    bool IsModal => false;

    bool CloseOnBack => true;

    byte DepthPriority => IsModal ? ModalDepthPriority : DefaultDepthPriority;

    MenuFlags Flags => MenuFlags.PausesGame
        | MenuFlags.UsesCursor
        | MenuFlags.BlocksFurtherInput
        | (IsModal ? MenuFlags.Modal | MenuFlags.TopmostRenderedMenu : MenuFlags.None);

    bool HandleAction(MenuInputAction action);

    void OnOpened()
    {
    }

    void OnCovered()
    {
    }

    void OnUncovered()
    {
    }

    void OnClosed()
    {
    }

    void SetIsTopButtonBar(bool isTop)
    {
    }

    void OnMenuStackChanged(string topMenuId, bool passesTopMenu)
    {
    }
}

public interface IMenuModalHost
{
    bool ShowMessage(string body, IReadOnlyList<(string Text, int ButtonIndex)> choices, Action<int> result);
    bool ShowConfirmation(string title, string body, string confirmLabel, string cancelLabel, Action<bool> result);
}

public interface IDialogUiHost : IMenuModalHost
{
    HudState HudState { get; }
    bool UsingController { get; }
    void RemoveMenu(IMenu menu);
}
}
