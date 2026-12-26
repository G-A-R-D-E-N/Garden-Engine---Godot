using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public interface IUiMenuHost
{
    MenuModalMode GetModalMode(string menuName);
    void ShowText(string text);
    EngineValue InvokeMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments);
}

public sealed class UiMenuService(IUiMenuHost? host = null) : IUiMenuService
{
    private readonly Dictionary<string, MenuModalMode> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Menu, string Path), EngineValue> _values = new();
    private readonly Queue<Action<int>> _pending = new();

    public bool IsInMenuMode() => _open.Count > 0;

    public bool IsMenuOpen(string menuName) => !string.IsNullOrWhiteSpace(menuName) && _open.ContainsKey(menuName);

    public bool OpenMenu(string menuName)
    {
        if (string.IsNullOrWhiteSpace(menuName) || _open.ContainsKey(menuName)) return false;
        _open[menuName] = host?.GetModalMode(menuName) ?? MenuModalMode.PauseWorld;
        return true;
    }

    public bool CloseMenu(string menuName) => !string.IsNullOrWhiteSpace(menuName) && _open.Remove(menuName);

    public MenuModalMode GetActiveModalMode()
    {
        var mode = MenuModalMode.None;
        foreach (var open in _open.Values) if (open > mode) mode = open;
        return mode;
    }

    public void ShowNotification(string text) => host?.ShowText(text);

    public void ShowMessageBox(string text) => host?.ShowText(text);

    public void ShowTerminalText(string text) => host?.ShowText(text);

    public void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onAnswered);
        if (cancellationToken.IsCancellationRequested) return;
        host?.ShowText(text);
        _pending.Enqueue(answer =>
        {
            if (!cancellationToken.IsCancellationRequested) onAnswered(answer);
        });
    }

    public bool AnswerInteractiveMessage(int answer)
    {
        if (!_pending.TryDequeue(out var callback)) return false;
        callback(answer);
        return true;
    }

    public EngineValue GetMenuValue(string menuName, string memberPath) =>
        _values.GetValueOrDefault(MemberKey(menuName, memberPath));

    public void SetMenuValue(string menuName, string memberPath, EngineValue value) =>
        _values[MemberKey(menuName, memberPath)] = value;

    public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments) =>
        host is null
            ? throw StrictRefusal.Create(
                CompatibilitySurfaceKind.PapyrusNative,
                $"{menuName}.{memberPath}",
                "no menu member invoker is connected",
                RefusalReason.MissingService)
            : host.InvokeMember(menuName, memberPath, arguments);

    private static (string, string) MemberKey(string menu, string path) =>
        ((menu ?? string.Empty).ToUpperInvariant(), path ?? string.Empty);
}
