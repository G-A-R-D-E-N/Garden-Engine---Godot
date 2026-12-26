namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Text;
using OpenCommonwealth.Services.Ui.Terminals;

public sealed record HackingMark(int Line, int Column, string Text);

public abstract class HackingStage
{
    public abstract bool Origin(string path, out double x, out double y);

    public abstract bool HackingStageSize(string path, out double width, out double height);
}

public sealed record HackingMarkFrame((double X, double Y) Text, (double X, double Y) Border, double BorderWidth);

public sealed record HackingFrame(
    (double X, double Y) Board,
    (double X, double Y) Display,
    (double X, double Y) Cursor,
    (double X, double Y) Prompt,
    (double X, double Y) Response,
    (double X, double Y) Log,
    IReadOnlyList<HackingMarkFrame> Marks);

public static class HackingArt
{
    public const string Header = "Welcome to ROBCO Industries";
    public const string Welcome = "Password Required";
    public const string AttemptsKey = "$AttemptsRemaining:";
    public const string LogPrefix = ">";
    public const string Attempts = TerminalArt.Root + "HackingAttempts_tf";
    public const string Log = TerminalArt.Root + "ResponseLog_tf";
    public const string HighlightText = "/HackingHighlightText_tf";
    public const string HighlightBorder = "/HackingHighlightBorder_mc";
    public const int Guesses = 5;
    public const int MarkClips = 2;
    public const double BoardPad = 6;
    public const double MarkInset = 2;
    public const double BorderPad = 4;
    public const int ResponseChars = 13;
    public const double ResponsePad = 5;
    public const double LogLeading = 0.5;

    public static readonly string[] Required = BuildRequired();

    public static string Guess(int number) => TerminalArt.Root + "HackingGuess" + number + "_mc";

    public static string Highlight(int number) => TerminalArt.Root + "HackingHighlight" + number + "_mc";

    private static string[] BuildRequired()
    {
        var paths = new List<string> { Attempts, Log, TerminalArt.DisplayField, TerminalArt.ResponsePrompt };
        for (var i = 1; i <= Guesses; i++)
            paths.Add(Guess(i));
        for (var i = 1; i <= MarkClips; i++)
        {
            paths.Add(Highlight(i));
            paths.Add(Highlight(i) + HighlightText);
            paths.Add(Highlight(i) + HighlightBorder);
        }
        return paths.ToArray();
    }

    public static HackingFrame? Read(HackingStage stage)
    {
        if (!Point(stage, Highlight(1), out var board) || !Point(stage, TerminalArt.DisplayField, out var display)
            || !Point(stage, TerminalArt.Cursor, out var cursor) || !Point(stage, TerminalArt.ResponsePrompt, out var prompt)
            || !Point(stage, TerminalArt.ResponseField, out var response) || !Point(stage, Log, out var log))
            return null;
        if (!Point(stage, Highlight(2), out var second) || second != board)
            return null;
        var marks = new List<HackingMarkFrame>(MarkClips);
        for (var i = 1; i <= MarkClips; i++)
        {
            var clip = Highlight(i);
            if (!Point(stage, clip + HighlightText, out var text) || !Point(stage, clip + HighlightBorder, out var border)
                || !stage.HackingStageSize(clip + HighlightBorder, out var width, out _) || width <= 0)
                return null;
            marks.Add(new HackingMarkFrame(text, border, width));
        }
        return new HackingFrame(board, display, cursor, prompt, response, log, marks);
    }

    private static bool Point(HackingStage stage, string path, out (double X, double Y) point)
    {
        var found = stage.Origin(path, out var x, out var y);
        point = (x, y);
        return found;
    }

    public static double Advance(TerminalMetrics metrics) => metrics.TerminalTextWidth("0000000000") / 10;

    public static bool IsMonospace(TerminalMetrics metrics) =>
        Advance(metrics) > 0 && Math.Abs(metrics.TerminalTextWidth("iiiiiiiiii") - metrics.TerminalTextWidth("MMMMMMMMMM")) < 0.5;

    public static int LogColumns(double advance) =>
        advance > 0 ? Math.Max(1, (int)Math.Floor(((ResponseChars + 1) * advance + ResponsePad - 2 * TerminalArt.TextGutter) / advance)) : 1;

    public static HackingOptions Options(HackingOptions basis, TerminalMetrics metrics) =>
        basis with
        {
            LogColumns = LogColumns(Advance(metrics)),
            LogPrefix = LogPrefix,
            Strings = basis.Strings with
            {
                Header = Header,
                Welcome = Welcome,
                Denied = "Entry denied",
                Likeness = "Likeness={0}",
                Granted = "Password Accepted.",
                LockedOut = "Init Lockout",
                DudRemoved = "Dud Removed",
                Restored = "Tries Reset",
            },
        };

    public static IReadOnlyList<string> Lines(HackingMenuModel model)
    {
        var g = model.Geometry;
        var lines = new List<string>(g.RowsPerColumn);
        for (var row = 0; row < g.RowsPerColumn; row++)
        {
            var sb = new StringBuilder(g.LineChars);
            for (var column = 0; column < g.Columns; column++)
            {
                var first = column * g.CellsPerColumn + row * g.CellsPerRow;
                if (column > 0)
                    sb.Append(' ');
                sb.Append(HackingGeometry.Address(first));
                for (var x = 0; x < g.CellsPerRow; x++)
                    sb.Append(model.CellAt(first + x));
            }
            lines.Add(sb.ToString());
        }
        return lines;
    }

    public static string BoardText(HackingMenuModel model, IReadOnlyList<string> lines) =>
        string.Join('\n', lines)[..model.BoardTyped];

    public static IReadOnlyList<HackingMark> Marks(HackingMenuModel model)
    {
        var marks = new List<HackingMark>();
        if (model.Phase != HackingPhase.Playing || model.Cursor < 0)
            return marks;
        var g = model.Geometry;
        var (start, length) = model.Highlight is { } hit ? (hit.Start, hit.Length) : (model.Cursor, 1);
        for (var first = start; first < start + length && marks.Count < MarkClips;)
        {
            var to = Math.Min(start + length, (first / g.CellsPerRow + 1) * g.CellsPerRow);
            var display = g.DisplayIndex(first);
            var line = display / (g.LineChars + 1);
            marks.Add(new HackingMark(line, display - line * (g.LineChars + 1), model.TextOf(new HackingHit(first, to - first, HackingHitKind.Word))));
            first = to;
        }
        return marks;
    }

    public static int CellAt(HackingGeometry geometry, double x, double y, TerminalMetrics metrics)
    {
        var advance = Advance(metrics);
        var local = (X: x - TerminalArt.TextGutter, Y: y - TerminalArt.TextGutter);
        if (advance <= 0 || metrics.LineHeight <= 0 || local.X < 0 || local.Y < 0)
            return -1;
        return geometry.CellAtDisplay((int)(local.Y / metrics.LineHeight), (int)(local.X / advance));
    }

    public static (double X, double Y) PromptAt(HackingGeometry geometry, TerminalMetrics metrics, HackingFrame frame)
    {
        var advance = Advance(metrics);
        var height = geometry.RowsPerColumn * metrics.LineHeight + 1;
        return (frame.Board.X + geometry.LineChars * advance + BoardPad + advance, frame.Board.Y + height - metrics.LineHeight - 1);
    }

    public static (double X, double Y) CursorTarget(HackingMenuModel model, IReadOnlyList<string> lines, TerminalMetrics metrics, HackingFrame frame, string response)
    {
        var (promptX, promptY) = PromptAt(model.Geometry, metrics, frame);
        if (model.Phase != HackingPhase.Typing)
            return TerminalArt.TextEnd(promptX + Advance(metrics), promptY, response, metrics);
        if (model.BoardTyped > 0)
        {
            var typed = BoardText(model, lines).Split('\n');
            return (frame.Board.X + TerminalArt.TextGutter + metrics.TerminalTextWidth(typed[^1]), frame.Board.Y + TerminalArt.TextGutter + (typed.Length - 1) * metrics.LineHeight);
        }
        if (model.Welcome.Length > 0)
            return TerminalArt.TextEnd(TerminalArt.WelcomeX, TerminalArt.WelcomeY, model.Welcome, metrics);
        return TerminalArt.TextEnd(TerminalArt.HeaderX, TerminalArt.HeaderY, model.Header, metrics);
    }

    public static SwfBindings Build(HackingMenuModel model, TerminalMetrics metrics, HackingFrame frame, SwfTranslations words, bool cursorOn)
    {
        var b = new SwfBindings();
        var lines = Lines(model);
        b.Show.Add(TerminalArt.RootClip);
        b.Show.Add(TerminalArt.HeaderField);
        b.Show.Add(TerminalArt.WelcomeField);
        b.Show.Add(TerminalArt.DisplayField);
        b.Show.Add(TerminalArt.ResponseField);
        foreach (var clip in TerminalArt.HackingClips)
            b.Hide.Add(clip);
        b.Hide.Add(TerminalArt.List);
        b.Text[TerminalArt.HeaderField] = model.Header;
        b.Text[TerminalArt.WelcomeField] = model.Welcome;
        b.Text[TerminalArt.DisplayField] = BoardText(model, lines);
        b.Text[TerminalArt.ResponseField] = string.Empty;
        b.Place[TerminalArt.DisplayField] = new SwfPlace(1, frame.Board.X - frame.Display.X, frame.Board.Y - frame.Display.Y);
        var typing = model.Phase == HackingPhase.Typing;
        var marks = Marks(model);
        var response = string.Concat(marks.Select(m => m.Text));
        var (cursorX, cursorY) = CursorTarget(model, lines, metrics, frame, response);
        b.Place[TerminalArt.Cursor] = new SwfPlace(1, cursorX - frame.Cursor.X, cursorY - frame.Cursor.Y);
        if (typing)
            b.Hide.Add(TerminalArt.ResponsePrompt);
        else
            b.Show.Add(TerminalArt.ResponsePrompt);
        if (!cursorOn)
            b.Hide.Add(TerminalArt.Cursor);
        else
            b.Show.Add(TerminalArt.Cursor);
        if (!typing)
        {
            AddAttempts(b, model, words);
            AddResponse(b, model, metrics, frame, response);
        }
        AddMarks(b, lines, marks, metrics, frame);
        return b;
    }

    private static void Reveal(SwfBindings b, string path)
    {
        b.Hide.Remove(path);
        b.Show.Add(path);
    }

    private static void AddAttempts(SwfBindings b, HackingMenuModel model, SwfTranslations words)
    {
        if (words.TryResolve(AttemptsKey, out var label))
        {
            Reveal(b, Attempts);
            b.Text[Attempts] = label;
        }
        for (var i = 1; i <= Guesses; i++)
            if (i <= model.AttemptsRemaining)
                Reveal(b, Guess(i));
    }

    private static void AddResponse(SwfBindings b, HackingMenuModel model, TerminalMetrics metrics, HackingFrame frame, string response)
    {
        var advance = Advance(metrics);
        var (promptX, promptY) = PromptAt(model.Geometry, metrics, frame);
        b.Text[TerminalArt.ResponseField] = response;
        b.Place[TerminalArt.ResponsePrompt] = new SwfPlace(1, promptX - frame.Prompt.X, promptY - frame.Prompt.Y);
        b.Place[TerminalArt.ResponseField] = new SwfPlace(1, promptX + advance - frame.Response.X, promptY - frame.Response.Y);
        if (model.Log.Count == 0)
            return;
        var height = (metrics.LineHeight + LogLeading) * model.Log.Count + 1;
        Reveal(b, Log);
        b.Text[Log] = string.Join('\n', model.Log);
        b.Place[Log] = new SwfPlace(1, promptX - frame.Log.X, promptY - height - frame.Log.Y);
    }

    private static void AddMarks(SwfBindings b, IReadOnlyList<string> lines, IReadOnlyList<HackingMark> marks, TerminalMetrics metrics, HackingFrame frame)
    {
        for (var i = 0; i < marks.Count; i++)
        {
            var mark = marks[i];
            var clip = Highlight(i + 1);
            var frameOf = frame.Marks[i];
            var x = TerminalArt.TextGutter + metrics.TerminalTextWidth(lines[mark.Line][..mark.Column]) - MarkInset;
            var y = TerminalArt.TextGutter + mark.Line * metrics.LineHeight - MarkInset;
            Reveal(b, clip);
            Reveal(b, clip + HighlightText);
            Reveal(b, clip + HighlightBorder);
            b.Text[clip + HighlightText] = mark.Text;
            b.Place[clip + HighlightText] = new SwfPlace(1, x - frameOf.Text.X, y - frameOf.Text.Y);
            b.Place[clip + HighlightBorder] = new SwfPlace(1, x - frameOf.Border.X, y - frameOf.Border.Y);
            b.FillX[clip + HighlightBorder] = Math.Min(1, (metrics.TerminalTextWidth(mark.Text) + BorderPad) / frameOf.BorderWidth);
        }
    }
}
}
