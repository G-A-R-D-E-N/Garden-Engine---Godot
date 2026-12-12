namespace OpenCommonwealth.Services.Ui.Service
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

public enum ServiceKind
{
    ModManager,
    ContentLibrary,
    Profiles,
    Setup,
}

public sealed record ServiceEntry(ServiceKind Kind, string Title, string Description);

public sealed record ServiceBackends(IModLibrary Mods, IContentLibrary Content, IProfileStore Profiles, ISetupSteps Setup);

public static class ServiceCatalog
{
    public const string Heading = "Mods and Setup";

    public static IReadOnlyList<ServiceEntry> Entries(bool setupNeeded) =>
    [
        new ServiceEntry(ServiceKind.ModManager, "Mod Manager",
            "Enable, disable and reorder installed plugins. Changes apply on the next start."),
        new ServiceEntry(ServiceKind.ContentLibrary, "Content Library",
            "Browse installed content with author, description and associated file sizes."),
        new ServiceEntry(ServiceKind.Profiles, "Profiles",
            "Choose, create, rename, delete and restore local profiles."),
        new ServiceEntry(ServiceKind.Setup, "Local Setup",
            setupNeeded
                ? "First run: find your game files and prepare menu data. Not finished yet."
                : "Check or repeat the local setup of menu data."),
    ];
}

public sealed class ServiceHubModel
{
    private readonly Func<bool> _setupNeeded;
    private readonly List<ServiceEntry> _entries = new();
    private readonly ListMenuModel<ServiceEntry> _list;

    public ServiceHubModel(Func<bool> setupNeeded)
    {
        _setupNeeded = setupNeeded;
        _list = new ListMenuModel<ServiceEntry>(_entries, e => e.Kind.ToString(), e => e.Title);
        View = new ServiceListView<ServiceEntry>(_list, e => e.Title) { Extra = Handle, HintsOf = Hints };
        Refresh();
    }

    public event Action<ServiceKind>? OpenRequested;

    public ServiceListView<ServiceEntry> View { get; }
    public IReadOnlyList<ServiceEntry> Entries => _entries;
    public ServiceEntry? Selected => _list.Selected;
    public string DetailText => Selected is { } entry ? entry.Title + "\n\n" + entry.Description : string.Empty;

    public void Refresh()
    {
        _entries.Clear();
        _entries.AddRange(ServiceCatalog.Entries(_setupNeeded()));
        _list.Refresh();
    }

    private bool Handle(MenuInputAction action)
    {
        if (action != MenuInputAction.Accept || Selected is not { } entry)
            return false;
        OpenRequested?.Invoke(entry.Kind);
        return true;
    }

    private static MenuHint[] Hints() =>
    [
        new MenuHint(MenuInputAction.Accept, "Open"),
        new MenuHint(MenuInputAction.Back, "Back"),
    ];
}
}
