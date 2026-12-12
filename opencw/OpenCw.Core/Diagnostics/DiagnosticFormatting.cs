using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenCommonwealth.Core.Diagnostics;

public static class DiagnosticCategoryNames
{
    private static readonly char[] TokenSeparators = [',', ';', '|', ' ', '\t'];

    private static readonly (DiagnosticCategory Flag, string Name)[] OrderedFlags =
    [
        (DiagnosticCategory.FrameHitch, "FrameHitch"),
        (DiagnosticCategory.AiNav, "AiNav"),
        (DiagnosticCategory.Anim, "Anim"),
        (DiagnosticCategory.Interact, "Interact"),
        (DiagnosticCategory.Media, "Media"),
        (DiagnosticCategory.Spawn, "Spawn"),
    ];

    public static string Format(DiagnosticCategory category)
    {
        if (category == DiagnosticCategory.None)
            return "None";
        if (category == DiagnosticCategory.All)
            return "All";

        foreach (var (flag, name) in OrderedFlags)
        {
            if (category == flag)
                return name;
        }

        var parts = new List<string>(OrderedFlags.Length);
        foreach (var (flag, name) in OrderedFlags)
        {
            if ((category & flag) != 0)
                parts.Add(name);
        }

        return parts.Count > 0 ? string.Join(',', parts) : "None";
    }

    public static bool TryParse(string? raw, out DiagnosticCategory result)
    {
        result = DiagnosticCategory.None;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string[] tokens = raw.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return false;

        DiagnosticCategory mask = DiagnosticCategory.None;
        bool hasPositive = false;
        foreach (string rawToken in tokens)
        {
            bool negate = rawToken.StartsWith('-') || rawToken.StartsWith('!');
            string token = negate ? rawToken[1..] : rawToken;
            if (!TryParseSingleToken(token, out DiagnosticCategory flag))
                return false;

            if (negate)
            {
                if (!hasPositive && mask == DiagnosticCategory.None)
                    mask = DiagnosticCategory.All;
                mask &= ~flag;
            }
            else
            {
                hasPositive = true;
                mask |= flag;
            }
        }

        result = mask;
        return true;
    }

    private static bool TryParseSingleToken(string token, out DiagnosticCategory flag)
    {
        if (token.Equals("all", StringComparison.OrdinalIgnoreCase) || token.Equals("*", StringComparison.Ordinal))
        {
            flag = DiagnosticCategory.All;
            return true;
        }

        if (token.Equals("none", StringComparison.OrdinalIgnoreCase) || token.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            flag = DiagnosticCategory.None;
            return true;
        }

        foreach (var (candidate, name) in OrderedFlags)
        {
            if (token.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                flag = candidate;
                return true;
            }
        }

        flag = DiagnosticCategory.None;
        return false;
    }
}

public static class DiagnosticFormatter
{
    public static string Format(DiagnosticEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var sb = new StringBuilder(128);
        sb.Append("[Diag:");
        sb.Append(DiagnosticCategoryNames.Format(entry.Category));
        sb.Append("] [");
        sb.Append(entry.Severity);
        sb.Append("] ");
        sb.Append(Sanitize(entry.Code));
        sb.Append(": ");
        sb.Append(Sanitize(entry.Message));

        if (entry.Fields.Count > 0)
        {
            sb.Append(" |");
            for (int i = 0; i < entry.Fields.Count; i++)
            {
                var field = entry.Fields[i];
                if (string.IsNullOrWhiteSpace(field.Key))
                    continue;
                sb.Append(' ');
                sb.Append(Sanitize(field.Key));
                sb.Append('=');
                sb.Append(Sanitize(field.Value));
            }
        }

        return sb.ToString();
    }

    public static string FormatDouble(double value, string format = "F2") =>
        value.ToString(format, CultureInfo.InvariantCulture);

    public static string FormatInt(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (!value.Contains('\n', StringComparison.Ordinal) && !value.Contains('\r', StringComparison.Ordinal))
            return value;
        return value.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\n', ' ')
            .Replace('\r', ' ');
    }
}
