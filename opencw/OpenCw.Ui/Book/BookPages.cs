using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.TextTags;

namespace OpenCommonwealth.Services.Ui.Books;

public interface IBookFont
{
    double BookFontWidth(BookStyle style, string text);

    double BookFontHeight(BookStyle style);
}

public sealed record BookPiece(string Text, BookStyle Style, double X, double Width);

public sealed record BookLine(IReadOnlyList<BookPiece> Pieces, double Top, double Height)
{
    public const string PageBreak = "[pagebreak]";

    public double Bottom => Top + Height;

    public string Text => string.Concat(Pieces.Select(p => p.Text));

    public bool IsPageBreak => string.Equals(Text.Trim(' ', '\n', '\r', '\t'), PageBreak, StringComparison.OrdinalIgnoreCase);
}

public readonly record struct BookPageRange(int Start, int End);

public static class BookLayout
{
    public const double Gutter = 2;

    public static IReadOnlyList<BookLine> Lines(IReadOnlyList<BookSourceLine> source, IBookFont font, double width)
    {
        var avail = Math.Max(1, width - 2 * Gutter);
        var lines = new List<BookLine>();
        var top = Gutter;
        foreach (var line in source)
        {
            foreach (var wrapped in Wrap(line, font, avail))
            {
                var height = wrapped.Pieces.Count == 0 ? font.BookFontHeight(line.Style) : wrapped.Pieces.Max(p => font.BookFontHeight(p.Style));
                var shift = line.Align switch { SwfAlign.Center => (avail - wrapped.Width) / 2, SwfAlign.Right => avail - wrapped.Width, _ => 0 };
                lines.Add(new BookLine(wrapped.Pieces.Select(p => p with { X = p.X + Math.Max(0, shift) }).ToArray(), top, height));
                top += height;
            }
        }
        return lines;
    }

    private static IEnumerable<(IReadOnlyList<BookPiece> Pieces, double Width)> Wrap(BookSourceLine line, IBookFont font, double avail)
    {
        var pieces = new List<BookPiece>();
        double x = 0, inked = 0;
        foreach (var run in line.Runs)
        {
            foreach (var word in Words(run.Text))
            {
                var width = font.BookFontWidth(run.Style, word);
                var ink = font.BookFontWidth(run.Style, word.TrimEnd(' '));
                var blank = word.Trim(' ').Length == 0;
                if (!blank && x + ink > avail && pieces.Count > 0)
                {
                    yield return (pieces.ToArray(), inked);
                    pieces.Clear();
                    x = inked = 0;
                }
                pieces.Add(new BookPiece(word, run.Style, x, width));
                if (!blank)
                    inked = x + ink;
                x += width;
            }
        }
        yield return (pieces.ToArray(), inked);
    }

    private static IEnumerable<string> Words(string text)
    {
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i == text.Length || (text[i] != ' ' && text[i - 1] == ' '))
            {
                yield return text[start..i];
                start = i;
            }
        }
    }

    public static IReadOnlyList<BookPageRange> Paginate(IReadOnlyList<BookLine> lines, double maxPageHeight)
    {
        var pages = new List<BookPageRange> { new(0, -1) };
        var nextBreak = maxPageHeight;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var pageBreak = line.IsPageBreak;
            if (line.Bottom < nextBreak && !pageBreak)
                continue;
            var start = i;
            if (pageBreak)
            {
                nextBreak = (i + 1 < lines.Count ? lines[i + 1].Top : line.Bottom) + maxPageHeight;
                start++;
            }
            else
                nextBreak = line.Top + maxPageHeight;
            pages[^1] = pages[^1] with { End = i - 1 };
            pages.Add(new BookPageRange(start, -1));
        }
        return pages;
    }
}

public sealed class BookModel
{
    private BookModel(IReadOnlyList<BookLine> lines, IReadOnlyList<BookPageRange> pages, SwfTextField field, double offsetX, double offsetY, bool canTake)
    {
        Lines = lines;
        Pages = pages;
        Field = field;
        OffsetX = offsetX;
        OffsetY = offsetY;
        CanTake = canTake;
    }

    public IReadOnlyList<BookLine> Lines { get; }

    public IReadOnlyList<BookPageRange> Pages { get; }

    public SwfTextField Field { get; }

    public double OffsetX { get; }

    public double OffsetY { get; }

    public bool CanTake { get; }

    public int Page { get; private set; }

    public bool CanPrev => Page > 0;

    public bool CanNext => Page < Pages.Count - 1;

    public bool Turn(int delta)
    {
        var target = Page + delta;
        if (target < 0 || target >= Pages.Count)
            return false;
        Page = target;
        return true;
    }

    public IReadOnlyList<BookLine> PageLines()
    {
        var range = Pages[Page];
        var last = range.End < 0 && Page == Pages.Count - 1 ? Lines.Count - 1 : range.End;
        return range.Start > last ? [] : Lines.Skip(range.Start).Take(last - range.Start + 1).ToArray();
    }

    public static BookModel Create(BookContent content, ITagResolver? tags, SwfTextField field, IBookFont font, bool canTake)
    {
        var width = Math.Truncate(field.Width);
        var height = Math.Truncate(field.Height);
        var style = new BookStyle(field.FontClass, field.FontSize, field.Rgb, false);
        var source = BookText.Parse(BookText.Prepare(content.Html, tags), style);
        var lines = BookLayout.Lines(source, font, width - content.TextOffsetX);
        var pages = BookLayout.Paginate(lines, Math.Min(height, height - content.TextOffsetY));
        return new BookModel(lines, pages, field, content.TextOffsetX, content.TextOffsetY, canTake);
    }
}
