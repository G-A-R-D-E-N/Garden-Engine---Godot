using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static RadicleDoorway.Ops;

namespace RadicleDoorway;

internal static class MagicRules
{
    private static readonly Regex NativeName = new Regex(@"^(lib)?radicle\.(dll|so)$", RegexOptions.IgnoreCase);
    private static readonly Regex KeyLiteral = new Regex(@"^[0-9A-Fa-f]{6,8}:[^:/\\]+\.(esm|esp|esl)$", RegexOptions.IgnoreCase);
    private static readonly Regex InterpolatedKey = new Regex(@"^:[^:/\\{}]+\.(esm|esp|esl)$", RegexOptions.IgnoreCase);

    private static readonly string[] MagicWords = { "RIFF", "WAVE", "XWMA", "FUZE", "BTDX", "TES4", "GRUP", "DDS ", "OggS" };
    private static readonly HashSet<string> MagicStrings = new HashSet<string>(MagicWords.Concat(new[] { "FWS", "CWS", "ZWS" }));
    private static readonly HashSet<long> MagicNumbers = new HashSet<long>(MagicWords.SelectMany(word => new[] { Pack(word, false), Pack(word, true) }));

    private static long Pack(string word, bool bigEndian)
    {
        long value = 0;
        for (int i = 0; i < 4; i++) value |= (long)word[bigEndian ? 3 - i : i] << (8 * i);
        return value;
    }

    internal static void OnToken(SyntaxNodeAnalysisContext context)
    {
        var tree = context.Node.SyntaxTree;
        if (Skip(tree)) return;
        switch (context.Node)
        {
            case LiteralExpressionSyntax literal:
                if (IsMagic(literal)) Report(context, Rules.Magic, literal);
                else if (literal.IsKind(SyntaxKind.StringLiteralExpression))
                {
                    string text = literal.Token.ValueText;
                    if (NativeName.IsMatch(text) && !Skip(tree, NativeAllow)) Report(context, Rules.Native, literal);
                    else if (KeyLiteral.IsMatch(text)) Report(context, Rules.FormId, literal);
                }
                break;
            case InterpolatedStringTextSyntax interpolated:
                if (InterpolatedKey.IsMatch(interpolated.TextToken.ValueText)) Report(context, Rules.FormId, interpolated);
                break;
            case InitializerExpressionSyntax initializer when initializer.IsKind(SyntaxKind.ArrayInitializerExpression):
                if (IsMagicBytes(initializer.Expressions)) Report(context, Rules.Magic, initializer);
                break;
            case CollectionExpressionSyntax collection:
                if (IsMagicBytes(collection.Elements.OfType<ExpressionElementSyntax>().Select(element => element.Expression).ToList())) Report(context, Rules.Magic, collection);
                break;
        }
    }

    internal static bool HasMagic(SyntaxNode root) =>
        root.DescendantNodes().Any(node => node switch
        {
            LiteralExpressionSyntax literal => IsMagic(literal),
            InitializerExpressionSyntax initializer when initializer.IsKind(SyntaxKind.ArrayInitializerExpression) => IsMagicBytes(initializer.Expressions),
            CollectionExpressionSyntax collection => IsMagicBytes(collection.Elements.OfType<ExpressionElementSyntax>().Select(element => element.Expression).ToList()),
            _ => false,
        });

    internal static bool IsMagic(LiteralExpressionSyntax literal)
    {
        switch (literal.Kind())
        {
            case SyntaxKind.StringLiteralExpression:
            case SyntaxKind.Utf8StringLiteralExpression:
                string text = literal.Token.ValueText;
                return MagicStrings.Contains(text) || text.StartsWith("Gamebryo File Format", StringComparison.Ordinal) || text.StartsWith("NetImmerse File Format", StringComparison.Ordinal);
            case SyntaxKind.NumericLiteralExpression:
                switch (literal.Token.Value)
                {
                    case int i: return MagicNumbers.Contains(i);
                    case uint u: return MagicNumbers.Contains(u);
                    case long l: return MagicNumbers.Contains(l);
                    default: return false;
                }
            default: return false;
        }
    }

    private static bool IsMagicBytes(IReadOnlyList<ExpressionSyntax> items)
    {
        var word = new StringBuilder();
        for (int i = 0; i < items.Count && i < 4; i++)
        {
            int code = Unwrap(items[i]) is LiteralExpressionSyntax literal ? AsciiCode(literal) : -1;
            if (code < 0) break;
            word.Append((char)code);
        }
        string text = word.ToString();
        return text.Length >= 3 && (MagicStrings.Contains(text.Substring(0, 3)) || (text.Length == 4 && Array.IndexOf(MagicWords, text) >= 0));
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized: expression = parenthesized.Expression; break;
                case CastExpressionSyntax cast when cast.Type is PredefinedTypeSyntax: expression = cast.Expression; break;
                case CheckedExpressionSyntax wrapped: expression = wrapped.Expression; break;
                default: return expression;
            }
        }
    }

    private static int AsciiCode(LiteralExpressionSyntax literal)
    {
        switch (literal.Token.Value)
        {
            case char c: return c;
            case int n when n > 0 && n < 128: return n;
            case uint n when n > 0 && n < 128: return (int)n;
            case long n when n > 0 && n < 128: return (int)n;
            case ulong n when n > 0 && n < 128: return (int)n;
            default: return -1;
        }
    }
}
