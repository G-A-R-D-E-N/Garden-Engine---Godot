using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Ui.Terminals;

internal sealed class TerminalTypingBuffer(double charsPerSecond)
{
    private readonly List<(string Text, bool Skip)> _segments = new();
    private readonly TypeWriter _typing = new(charsPerSecond);
    private readonly TypeWriter _responseTyping = new(charsPerSecond);
    private string _header = string.Empty;
    private string _welcome = string.Empty;
    private string? _shownHeader;
    private string? _shownWelcome;
    private int _revealed;
    private int _total;
    private bool _looping;
    private double _busy;
    private int _responseShown;

    internal static string Normalize(string? text) => (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

    internal static IReadOnlyList<string> Paginate(string text, int columns, int pageLines)
    {
        var lines = TextWrap.Wrap(Normalize(text), columns, line => line.Length);
        if (lines.Count == 0)
            return new[] { string.Empty };
        var pages = new List<string>();
        for (int i = 0; i < lines.Count; i += pageLines)
            pages.Add(string.Join('\n', lines.Skip(i).Take(pageLines)));
        return pages;
    }

    internal void SetHeaderAndWelcome(string header, string welcome)
    {
        _header = header;
        _welcome = welcome;
    }

    internal bool BeginTyping(string bodyPage, IReadOnlyList<TerminalEntry>? visibleEntries, Action<string> sound)
    {
        StopLoop(sound);
        _segments.Clear();
        _segments.Add((_header, _header == _shownHeader));
        _segments.Add((_welcome, _welcome == _shownWelcome));
        _segments.Add((bodyPage, false));
        if (visibleEntries is not null)
        {
            foreach (TerminalEntry entry in visibleEntries)
                _segments.Add((entry.Text ?? string.Empty, false));
        }
        _total = 0;
        foreach (var segment in _segments)
            _total += segment.Skip ? 0 : segment.Text.Length;
        _revealed = 0;
        _typing.Reset();
        if (_total == 0)
        {
            FinishTyping(sound);
            return false;
        }
        _looping = true;
        sound("type_loop_start");
        return true;
    }

    internal (bool Advanced, bool Completed) AdvanceTyping(double seconds, Action<string> sound)
    {
        int count = _typing.Advance(seconds);
        if (count == 0)
            return (false, false);
        _revealed += count;
        if (_revealed >= _total)
        {
            FinishTyping(sound);
            return (true, true);
        }
        return (true, false);
    }

    internal void FinishTyping(Action<string> sound)
    {
        _revealed = _total;
        _shownHeader = _header;
        _shownWelcome = _welcome;
        StopLoop(sound);
    }

    internal void StopLoop(Action<string> sound)
    {
        if (!_looping)
            return;
        _looping = false;
        sound("type_loop_stop");
    }

    internal string Reveal(int segment)
    {
        if (segment < 0 || segment >= _segments.Count)
            return string.Empty;
        int offset = 0;
        for (int i = 0; i < segment; i++)
            offset += _segments[i].Skip ? 0 : _segments[i].Text.Length;
        var (text, skip) = _segments[segment];
        if (skip)
            return text;
        return text[..Math.Clamp(_revealed - offset, 0, text.Length)];
    }

    internal void BeginBusy()
    {
        _busy = 0;
        _responseShown = 0;
        _responseTyping.Reset();
    }

    internal (bool Advanced, bool ReadyToApply) AdvanceBusy(double seconds, string response, double busyMinimum, double busyMaximum)
    {
        _busy += seconds;
        int count = _responseTyping.Advance(seconds);
        _responseShown = Math.Min(response.Length, _responseShown + count);
        bool typed = _responseShown >= response.Length;
        bool ready = (typed && _busy >= busyMinimum) || _busy >= busyMaximum;
        return (count > 0, ready);
    }

    internal string BusyPrompt(string? response) => (response ?? string.Empty)[.._responseShown];
}
