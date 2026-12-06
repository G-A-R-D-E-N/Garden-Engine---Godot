using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Service;

public sealed record ProfileInfo(string Id, string Name, bool IsDefault = false);

public sealed record ProfileResult(bool Ok, string Message, ProfileInfo? Profile = null);

public interface IProfileStore
{
    string ActiveId { get; }

    IReadOnlyList<ProfileInfo> List();

    IReadOnlyList<ProfileInfo> Deleted();

    ProfileResult Create(string name);

    ServiceResult Rename(string id, string name);

    ServiceResult Delete(string id);

    ServiceResult Restore(string id);

    ServiceResult Choose(string id);
}

public enum ProfilePending
{
    None,
    Delete,
    Switch,
}

public enum NameRequestKind
{
    Create,
    Rename,
}

public sealed record NameRequest(NameRequestKind Kind, string Initial);

public sealed record ConfirmRequest(string Title, string Body, string ConfirmLabel);

public static class ProfileNames
{
    public const int MaxLength = 64;

    public static string NameHint => FormattableString.Invariant($"Profile names are plain text, 1 to {MaxLength} characters.");

    public static string Normalize(string? name) => (name ?? string.Empty).Trim();

    public static string? Check(string? name)
    {
        var text = Normalize(name);
        if (text.Length == 0) return "Enter a profile name.";
        var runes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) return "Names cannot contain control characters.";
            runes++;
        }
        return runes > MaxLength ? "Names are limited to " + MaxLength + " characters." : null;
    }
}

public sealed class InMemoryProfileStore : IProfileStore
{
    public const string DefaultId = "default";

    private const string WriteFailed = "The profile data could not be written.";

    private readonly List<ProfileInfo> _live = new() { new ProfileInfo(DefaultId, "Default", true) };
    private readonly List<ProfileInfo> _deleted = new();
    private int _next = 1;

    public string ActiveId { get; private set; } = DefaultId;

    public bool FailWrites { get; set; }

    public List<string> ChosenIds { get; } = new();

    public IReadOnlyList<ProfileInfo> List() => _live.ToList();

    public IReadOnlyList<ProfileInfo> Deleted() => _deleted.ToList();

    public ProfileResult Create(string name)
    {
        if (FailWrites) return new ProfileResult(false, WriteFailed);
        if (ProfileNames.Check(name) is { } error) return new ProfileResult(false, error);
        var profile = new ProfileInfo("p" + _next++, ProfileNames.Normalize(name));
        _live.Add(profile);
        return new ProfileResult(true, "Created.", profile);
    }

    public ServiceResult Rename(string id, string name)
    {
        if (FailWrites) return ServiceResult.Fail(WriteFailed);
        if (ProfileNames.Check(name) is { } error) return ServiceResult.Fail(error);
        var index = _live.FindIndex(p => p.Id == id);
        if (index < 0) return ServiceResult.Fail("That profile no longer exists.");
        _live[index] = _live[index] with { Name = ProfileNames.Normalize(name) };
        return ServiceResult.Success();
    }

    public ServiceResult Delete(string id)
    {
        if (FailWrites) return ServiceResult.Fail(WriteFailed);
        var profile = _live.FirstOrDefault(p => p.Id == id);
        if (profile is null) return ServiceResult.Fail("That profile no longer exists.");
        if (profile.IsDefault || id == ActiveId) return ServiceResult.Fail("The default and active profiles cannot be deleted.");
        _live.Remove(profile);
        _deleted.Add(profile);
        return ServiceResult.Success();
    }

    public ServiceResult Restore(string id)
    {
        if (FailWrites) return ServiceResult.Fail(WriteFailed);
        var profile = _deleted.FirstOrDefault(p => p.Id == id);
        if (profile is null) return ServiceResult.Fail("That profile is not in Deleted.");
        _deleted.Remove(profile);
        _live.Add(profile);
        return ServiceResult.Success();
    }

    public ServiceResult Choose(string id)
    {
        if (FailWrites) return ServiceResult.Fail(WriteFailed);
        if (_live.All(p => p.Id != id)) return ServiceResult.Fail("That profile no longer exists.");
        ActiveId = id;
        ChosenIds.Add(id);
        return ServiceResult.Success();
    }
}

internal static class ProfilePickerView
{
    internal static string Summary(bool showingDeleted, int rowCount, string activeName) => showingDeleted
        ? FormattableString.Invariant($"{rowCount} deleted profile(s)")
        : FormattableString.Invariant($"{rowCount} profile(s), active: {activeName}");

    internal static string DetailText(ProfileInfo? selected, bool showingDeleted, string activeId, string status)
    {
        var text = new StringBuilder();
        if (selected is { } p)
        {
            text.AppendLine(p.Name);
            text.AppendLine(showingDeleted ? "State: deleted (can be restored)"
                : p.Id == activeId ? "State: active" : "State: not active");
            if (p.IsDefault) text.AppendLine("This is the default profile and cannot be deleted.");
        }
        else
        {
            text.AppendLine(showingDeleted ? "No deleted profiles." : "No profiles.");
        }
        if (status.Length > 0) text.AppendLine().Append(status);
        return text.ToString().TrimEnd();
    }

    internal static IReadOnlyList<MenuHint> Hints(ProfilePending pending, bool showingDeleted)
    {
        if (pending != ProfilePending.None)
            return [new MenuHint(MenuInputAction.Accept, "Confirm"), new MenuHint(MenuInputAction.Back, "Cancel")];
        if (showingDeleted)
            return
            [
                new MenuHint(MenuInputAction.Accept, "Restore"),
                new MenuHint(MenuInputAction.Back, "Show profiles"),
                new MenuHint(MenuInputAction.Search, "Search"),
                new MenuHint(MenuInputAction.TabPrev, "Show profiles"),
            ];
        return
        [
            new MenuHint(MenuInputAction.Accept, "Choose"),
            new MenuHint(MenuInputAction.Back, "Back"),
            new MenuHint(MenuInputAction.Search, "Search"),
            new MenuHint(MenuInputAction.Compare, "New profile"),
            new MenuHint(MenuInputAction.Favourite, "Rename"),
            new MenuHint(MenuInputAction.TabNext, "Delete"),
            new MenuHint(MenuInputAction.TabPrev, "Show deleted"),
        ];
    }

    internal static string RowText(ProfileInfo profile, bool showingDeleted, string activeId)
    {
        if (showingDeleted) return profile.Name + " (deleted)";
        var active = profile.Id == activeId;
        return (active ? "* " : "  ") + profile.Name + (profile.IsDefault ? " (default)" : string.Empty) + (active ? " (active)" : string.Empty);
    }
}
