using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Terminals;

public sealed class HackingMenuModel
{
    private delegate void InputCommand(HackingMenuModel menu);
    private static readonly IReadOnlyDictionary<MenuInputAction, InputCommand> PlayingCommands =
        new Dictionary<MenuInputAction, InputCommand>
        {
            [MenuInputAction.Left] = menu => menu.MoveCursor(MenuInputAction.Left),
            [MenuInputAction.Right] = menu => menu.MoveCursor(MenuInputAction.Right),
            [MenuInputAction.Up] = menu => menu.MoveCursor(MenuInputAction.Up),
            [MenuInputAction.Down] = menu => menu.MoveCursor(MenuInputAction.Down),
            [MenuInputAction.Accept] = menu => menu.Guess(),
        };

    private delegate int CursorCommand(HackingMenuModel menu, int column, int row, int x);
    private static readonly IReadOnlyDictionary<MenuInputAction, CursorCommand> CursorCommands =
        new Dictionary<MenuInputAction, CursorCommand>
        {
            [MenuInputAction.Left] = (m, column, row, x) => x > 0 ? m.Cursor - 1 : column > 0 ? (column - 1) * m._geometry.CellsPerColumn + row * m._geometry.CellsPerRow + m._geometry.CellsPerRow - 1 : m.Cursor,
            [MenuInputAction.Right] = (m, column, row, x) => x < m._geometry.CellsPerRow - 1 ? m.Cursor + 1 : column < m._geometry.Columns - 1 ? (column + 1) * m._geometry.CellsPerColumn + row * m._geometry.CellsPerRow : m.Cursor,
            [MenuInputAction.Up] = (m, column, row, x) => row > 0 ? m.Cursor - m._geometry.CellsPerRow : m.Cursor,
            [MenuInputAction.Down] = (m, column, row, x) => row < m._geometry.RowsPerColumn - 1 ? m.Cursor + m._geometry.CellsPerRow : m.Cursor,
        };

    private delegate void GuessCommand(HackingMenuModel menu, string word, HackingGuess guess);
    private static readonly IReadOnlyDictionary<HackingGuessKind, GuessCommand> GuessCommands =
        new Dictionary<HackingGuessKind, GuessCommand>
        {
            [HackingGuessKind.Correct] = (m, word, _) => { m.AddLog(word); m.AddLog(m._options.Strings.Granted); m.Phase = HackingPhase.Accepted; m._hold = 0; m.Sound("password_good"); m.PasswordGuessed?.Invoke(true); },
            [HackingGuessKind.Wrong] = (m, word, guess) => { m.AddLog(word); m.AddLog(m._options.Strings.Denied); m.AddLog(m._options.Strings.Likeness.Replace("{0}", guess.Likeness.ToString())); m.PasswordGuessed?.Invoke(false); },
            [HackingGuessKind.LockedOut] = (m, word, _) => { m.AddLog(word); m.AddLog(m._options.Strings.Denied); m.AddLog(m._options.Strings.LockedOut); m.Phase = HackingPhase.LockedOut; m._hold = 0; m.Sound("password_bad"); m.PasswordGuessed?.Invoke(false); },
            [HackingGuessKind.DudRemoved] = (m, _, guess) => { m.AddLog(m._options.Strings.DudRemoved); m.Sound("help_dud"); m.HelpUsed?.Invoke(guess.Kind); },
            [HackingGuessKind.AttemptsRestored] = (m, _, guess) => { m.AddLog(m._options.Strings.Restored); m.Sound("help_attempts"); m.HelpUsed?.Invoke(guess.Kind); },
        };

    private readonly IHackingSession _session;
    private HackingOptions _options;
    private readonly HackingGeometry _geometry;
    private TypeWriter _typing;
    private readonly List<string> _log = new();
    private int _typed;
    private double _hold;

    public HackingMenuModel(IHackingSession session, HackingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _options = options ?? new HackingOptions();
        _geometry = session.Geometry;
        _typing = new TypeWriter(_options.CharsPerSecond);
    }

    public event Action? Changed;

    public event Action<HackingOutcome>? Finished;

    public event Action<HackingGuessKind>? HelpUsed;

    public event Action<bool>? PasswordGuessed;

    public event Action<string>? SoundRequested;

    public HackingPhase Phase { get; private set; } = HackingPhase.Typing;

    public HackingGeometry Geometry => _geometry;

    public int Cursor { get; private set; } = -1;

    public HackingOptions Options => _options;

    public int TypedTotal => _options.Strings.Header.Length + _options.Strings.Welcome.Length + _geometry.DisplayChars;

    public string Header => Typed(_options.Strings.Header, 0);

    public string Welcome => Typed(_options.Strings.Welcome, _options.Strings.Header.Length);

    public int BoardTyped => Math.Clamp(_typed - _options.Strings.Header.Length - _options.Strings.Welcome.Length, 0, _geometry.DisplayChars);

    public IReadOnlyList<string> Log => _log;

    public int AttemptsRemaining => _session.AttemptsRemaining;

    public int MaxAttempts => _session.MaxAttempts;

    public string AttemptsText => $"{_session.AttemptsRemaining} {_options.Strings.Attempts}";

    public HackingHit? Highlight => Phase == HackingPhase.Playing && Cursor >= 0 ? _session.HitAt(Cursor) : null;

    public string Prompt => Highlight is { } hit ? TextOf(hit) : string.Empty;

    public char CellAt(int index) => _session.CellAt(index);

    public IReadOnlyList<MenuHint> Hints { get; } = new[]
    {
        new MenuHint(MenuInputAction.Accept, "Select"),
        new MenuHint(MenuInputAction.Back, "Exit"),
    };

    public void Tick(double seconds)
    {
        if (Phase == HackingPhase.Closed || !double.IsFinite(seconds) || seconds <= 0)
            return;
        if (!_session.StillValid)
        {
            Finish(HackingOutcome.Cancelled);
            return;
        }
        switch (Phase)
        {
            case HackingPhase.Typing:
                int count = _typing.Advance(seconds);
                if (count > 0)
                {
                    _typed = Math.Min(TypedTotal, _typed + count);
                    if (_typed >= TypedTotal)
                        EndTyping();
                    Raise();
                }
                break;
            case HackingPhase.Accepted:
                _hold += seconds;
                if (_hold >= _options.AcceptedHold)
                    Finish(HackingOutcome.Accepted);
                break;
            case HackingPhase.LockedOut:
                _hold += seconds;
                if (_hold >= _options.LockedOutHold)
                    Finish(HackingOutcome.LockedOut);
                break;
        }
    }

    public bool Handle(MenuInputAction action)
    {
        if (Phase == HackingPhase.Closed)
            return false;
        if (Phase is HackingPhase.Accepted or HackingPhase.LockedOut)
            return true;
        if (action == MenuInputAction.Back)
        {
            Finish(HackingOutcome.Cancelled);
            return true;
        }
        if (Phase == HackingPhase.Typing)
        {
            if (action == MenuInputAction.Accept)
            {
                Sound("type_skip");
                EndTyping();
                Raise();
            }
            return true;
        }
        if (!PlayingCommands.TryGetValue(action, out var command))
            return false;
        command(this);
        return true;
    }

    public void Cancel() => Finish(HackingOutcome.Cancelled);

    public void Adopt(HackingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_typed == 0)
        {
            var nextTyping = new TypeWriter(options.CharsPerSecond);
            _options = options;
            _typing = nextTyping;
        }
    }

    public bool IsRevealed(int cell) => _geometry.DisplayIndex(cell) < BoardTyped;

    public bool Hover(int index)
    {
        if (Phase != HackingPhase.Playing || index < 0 || index >= _geometry.Cells)
            return false;
        SetCursor(index);
        return true;
    }

    public string TextOf(HackingHit hit)
    {
        var chars = new char[hit.Length];
        for (int i = 0; i < hit.Length; i++)
            chars[i] = _session.CellAt(hit.Start + i);
        return new string(chars);
    }

    private void EndTyping()
    {
        _typed = TypedTotal;
        Phase = HackingPhase.Playing;
        Cursor = 0;
    }

    private string Typed(string text, int before) => text[..Math.Clamp(_typed - before, 0, text.Length)];

    private void MoveCursor(MenuInputAction action)
    {
        int width = _geometry.CellsPerRow;
        int perColumn = _geometry.CellsPerColumn;
        int column = Cursor / perColumn;
        int within = Cursor % perColumn;
        int row = within / width;
        int x = within % width;
        if (CursorCommands.TryGetValue(action, out var command))
            SetCursor(command(this, column, row, x));
    }

    private void SetCursor(int index)
    {
        if (index == Cursor)
            return;
        Cursor = index;
        if (_session.HitAt(index) is not null)
            Sound("hover_word");
        Raise();
    }

    private void Guess()
    {
        if (Highlight is not { } hit)
        {
            if (Cursor >= 0 && Cursor < _geometry.Cells)
            {
                AddLog(_options.Strings.Error);
                Raise();
            }
            return;
        }
        string word = TextOf(hit);
        HackingGuess guess = _session.Select(hit);
        if (!GuessCommands.TryGetValue(guess.Kind, out var command))
            return;
        command(this, word, guess);
        Sound("terminal.accept");
        Raise();
    }

    private void AddLog(string message)
    {
        _log.AddRange(TextWrap.Wrap(_options.LogPrefix + message, _options.LogColumns, line => line.Length));
        if (_log.Count > _options.LogLines)
            _log.RemoveRange(0, _log.Count - _options.LogLines);
    }

    private void Finish(HackingOutcome outcome)
    {
        if (Phase == HackingPhase.Closed)
            return;
        Phase = HackingPhase.Closed;
        Finished?.Invoke(outcome);
        Raise();
    }

    private void Sound(string name) => SoundRequested?.Invoke(name);

    private void Raise() => Changed?.Invoke();
}
