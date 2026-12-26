using System;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth.Services.Papyrus.Events;

public sealed class PlayerLocationEvents
{
    public const int RetryCalls = 600;

    private readonly Func<string?> _playerCell;
    private readonly Func<string, string?> _locationOfCell;
    private GameSession? _session;
    private string? _cell;
    private string? _unreadable;
    private int _wait;
    private string _location = "";
    private string _previousLocation = "";

    public string PreviousLocation => _previousLocation;
    public string CurrentLocation => _location;

    public PlayerLocationEvents(Func<string?> playerCell, Func<string, string?> locationOfCell)
    {
        _playerCell = playerCell;
        _locationOfCell = locationOfCell;
    }

    public EventBatch? Deliver(GameSession session, PapyrusOwnerId player)
    {
        if (_playerCell() is not { } cell) return null;
        if (WaitingForUnreadable(cell)) return null;
        var first = !ReferenceEquals(_session, session);
        if (!first && cell.Equals(_cell, StringComparison.OrdinalIgnoreCase)) return null;
        if (_locationOfCell(cell) is not { } location)
        {
            MarkUnreadable(cell);
            return null;
        }
        var old = _location;
        _previousLocation = old;
        (_session, _cell, _location) = (session, cell, location);
        return first || location.Equals(old, StringComparison.OrdinalIgnoreCase)
            ? null
            : session.LocationChanged(player, old, location);
    }

    private bool WaitingForUnreadable(string cell) =>
        _wait > 0 && cell.Equals(_unreadable, StringComparison.OrdinalIgnoreCase) && --_wait > 0;

    private void MarkUnreadable(string cell) => (_unreadable, _wait) = (cell, RetryCalls);
}
