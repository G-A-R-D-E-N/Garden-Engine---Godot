using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Ui.Menus
{

public interface IMenu
{
    string Id { get; }

    bool IsModal => false;

    bool CloseOnBack => true;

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
