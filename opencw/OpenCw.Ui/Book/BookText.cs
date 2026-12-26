using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.TextTags;

namespace OpenCommonwealth.Services.Ui.Books;

public sealed record BookStyle(string Face, double Size, uint Rgb, bool Bold);

public sealed record BookRun(string Text, BookStyle Style);

public sealed record BookSourceLine(IReadOnlyList<BookRun> Runs, SwfAlign Align, BookStyle Style);

public static class BookText
{
    public const string LeadingParagraph = "<p align=";

    private static readonly Regex Attribute = new(@"(\w+)\s*=\s*(?:'([^']*)'|""([^""]*)""|([^\s>]+))", RegexOptions.Compiled);

    public static string Prepare(string html, ITagResolver? tags)
    {
        var text = Quoted(TagExpander.Expand(html, tags)).Replace('\r', ' ');
        return text.StartsWith(LeadingParagraph, StringComparison.Ordinal) ? " " + text : text;
    }

    private static string Quoted(string text)
    {
        var sb = new StringBuilder(text.Length);
        var inTag = false;
        foreach (var c in text)
        {
            if (c == '<')
                inTag = true;
            else if (c == '>')
                inTag = false;
            sb.Append(inTag && c == '"' ? '\'' : c);
        }
        return sb.ToString();
    }

    public static IReadOnlyList<BookSourceLine> Parse(string html, BookStyle baseStyle)
    {
        var lines = new List<BookSourceLine>();
        var styles = new Stack<BookStyle>();
        styles.Push(baseStyle);
        var runs = new List<BookRun>();
        var text = new StringBuilder();
        var align = SwfAlign.Left;

        void Flush()
        {
            if (text.Length == 0)
                return;
            runs.Add(new BookRun(text.ToString(), styles.Peek()));
            text.Clear();
        }

        void EndLine()
        {
            Flush();
            lines.Add(new BookSourceLine(runs.ToArray(), align, styles.Peek()));
            runs.Clear();
        }

        var at = 0;
        while (at < html.Length)
        {
            var open = html.IndexOf('<', at);
            var close = open < 0 ? -1 : html.IndexOf('>', open + 1);
            var end = close < 0 ? html.Length : open;
            foreach (var c in WebUtility.HtmlDecode(html.Substring(at, end - at)))
            {
                if (c == '\n')
                    EndLine();
                else
                    text.Append(c);
            }
            if (close < 0)
                break;
            at = close + 1;
            Tag(html.Substring(open + 1, close - open - 1));
        }
        if (text.Length > 0 || runs.Count > 0)
            EndLine();
        return lines;

        void Tag(string body)
        {
            var closing = body.StartsWith('/');
            var name = Regex.Match(body, @"^/?\s*(\w+)").Groups[1].Value.ToLowerInvariant();
            var attrs = new Dictionary<string, string>();
            foreach (Match m in Attribute.Matches(body))
                attrs[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
            switch (name)
            {
                case "br":
                    EndLine();
                    break;
                case "p" when closing:
                    EndLine();
                    align = SwfAlign.Left;
                    break;
                case "p":
                    Flush();
                    if (runs.Count > 0)
                        EndLine();
                    align = attrs.GetValueOrDefault("align")?.ToLowerInvariant() switch { "center" => SwfAlign.Center, "right" => SwfAlign.Right, _ => SwfAlign.Left };
                    break;
                case "font" or "b" when closing:
                    Flush();
                    if (styles.Count > 1)
                        styles.Pop();
                    break;
                case "font":
                    Flush();
                    var now = styles.Peek();
                    styles.Push(now with
                    {
                        Face = attrs.GetValueOrDefault("face") ?? now.Face,
                        Size = attrs.TryGetValue("size", out var size) && double.TryParse(size, NumberStyles.Float, CultureInfo.InvariantCulture, out var px) ? px : now.Size,
                        Rgb = attrs.TryGetValue("color", out var color) && uint.TryParse(color.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb) ? rgb & 0xFFFFFF : now.Rgb,
                    });
                    break;
                case "b":
                    Flush();
                    styles.Push(styles.Peek() with { Bold = true });
                    break;
            }
        }
    }
}
