namespace OpenCommonwealth.Services.Ui.Menus
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Character;

public interface IListDetailController
{
    event Action? Changed;

    event Action<bool>? Finished;

    event Action<string>? SoundRequested;

    string Title { get; }

    string Header { get; }

    string Message { get; }

    IListMenuView List { get; }

    IReadOnlyList<MenuTextLine> DetailLines { get; }

    IReadOnlyList<MenuHint> Hints { get; }

    bool IsFinished { get; }

    bool Handle(MenuInputAction action);

    void Tick(double deltaSeconds);
}
}
