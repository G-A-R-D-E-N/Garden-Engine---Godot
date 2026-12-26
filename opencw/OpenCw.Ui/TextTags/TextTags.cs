namespace OpenCommonwealth.Services.Ui.TextTags
{
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Records;

public static class AliasFillTable
{
    public static IEnumerable<AliasFill> From(string quest, IReadOnlyList<QuestAliasFact> aliases)
    {
        foreach (var alias in aliases)
        {
            if (alias.Kind != "Reference" || alias.Id is not { } id || alias.Name is not { Length: > 0 } name
                || !alias.FillSupported || alias.FillTarget is not { } target)
                continue;
            if (alias.FillType is not ("SpecificReference" or "UniqueActor"))
                continue;
            yield return new AliasFill(quest, id, name, target, alias.FillType == "SpecificReference");
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.TextTags
{
using global::OpenCommonwealth.Services.Ui.Records;
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public sealed class RadicleQuestAliasNames : IQuestAliasNames
{
    private readonly IRecordReader _reader;
    private readonly object _gate = new();
    private (Dictionary<string, IReadOnlyList<QuestAliasName>> Names, List<AliasFill> Fills)? _quests;

    public RadicleQuestAliasNames(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    private (Dictionary<string, IReadOnlyList<QuestAliasName>> Names, List<AliasFill> Fills) Quests
    {
        get
        {
            lock (_gate)
            {
                if (_quests is { } cached) return cached;
                var loaded = Load(_reader);
                if (loaded is not null) _quests = loaded;
                return loaded ?? (new Dictionary<string, IReadOnlyList<QuestAliasName>>(StringComparer.OrdinalIgnoreCase), new List<AliasFill>());
            }
        }
    }

    public IReadOnlyList<QuestAliasName>? Aliases(string questKey) => Quests.Names.GetValueOrDefault(questKey);

    public IReadOnlyList<AliasFill> Fills() => Quests.Fills;

    private static (Dictionary<string, IReadOnlyList<QuestAliasName>> Names, List<AliasFill> Fills)? Load(IRecordReader reader)
    {
        var bulk = reader.QuestAliasBulk();
        if (bulk is null) return null;
        var quests = new Dictionary<string, IReadOnlyList<QuestAliasName>>(StringComparer.OrdinalIgnoreCase);
        var fills = new List<AliasFill>();
        foreach (var row in bulk)
        {
            string quest = row.QuestKey;
            quests[quest] = row.Aliases
                .Where(a => a.Kind != "Collection" && a.Id is not null && a.Name is { Length: > 0 })
                .Select(a => new QuestAliasName(a.Id!.Value, a.Name!))
                .ToArray();
            fills.AddRange(AliasFillTable.From(quest, row.Aliases));
        }
        return (quests, fills);
    }
}
}

namespace OpenCommonwealth.Services.Ui.TextTags
{
using global::System.Text;

// Fills quest text from live state; an unanswered tag stays as written.
public sealed class QuestTextResolver(Func<string, string?> aliasName, Func<string, double?> global) : ITagResolver
{
    public string? Resolve(string kind, string? value, string? sub)
    {
        if (string.IsNullOrEmpty(value) || sub is not null)
            return null;
        if (kind.Equals(QuestAliasResolver.AliasTag, StringComparison.OrdinalIgnoreCase))
            return aliasName(value) is { Length: > 0 } name ? name : null;
        if (!kind.Equals("Global", StringComparison.OrdinalIgnoreCase))
            return null;
        return global(value) is { } number ? Math.Truncate(number).ToString("0", System.Globalization.CultureInfo.InvariantCulture) : null;
    }
}

// <Token.Name=X> is the name of the form a script put behind X; other tags go to the next resolvers.
public sealed class TokenTextResolver(Func<string, string?> tokenName, params ITagResolver?[] others) : ITagResolver
{
    public string? Resolve(string kind, string? value, string? sub)
    {
        if (kind.Equals("Token", StringComparison.OrdinalIgnoreCase))
            return value is not null && "Name".Equals(sub, StringComparison.OrdinalIgnoreCase) && tokenName(value) is { Length: > 0 } name
                ? name
                : null;
        foreach (var other in others)
            if (other?.Resolve(kind, value, sub) is { } found) return found;
        return null;
    }
}

public static class TagExpander
{
    public const string CapSub = "Cap";

    public static string Expand(string? text, ITagResolver? resolver)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        if (resolver is null)
            return text;
        var result = new StringBuilder(text.Length);
        int at = 0;
        while (at < text.Length)
        {
            int open = text.IndexOf('<', at);
            int close = open < 0 ? -1 : text.IndexOf('>', open + 1);
            if (close < 0)
                break;
            open = text.LastIndexOf('<', close, close - open + 1);
            result.Append(text, at, open - at);
            string inner = text.Substring(open + 1, close - open - 1);
            result.Append(Replace(inner, resolver) ?? text.Substring(open, close - open + 1));
            at = close + 1;
        }
        result.Append(text, at, text.Length - at);
        return result.ToString();
    }

    private static string? Replace(string inner, ITagResolver resolver)
    {
        int dot = inner.IndexOf('.');
        int equals = inner.IndexOf('=');
        int first = dot < 0 ? equals : equals < 0 ? dot : Math.Min(dot, equals);
        if (first <= 0)
            return null;
        string kind = inner[..first];
        string? value = null;
        string? sub = null;
        if (dot >= 0 && (equals < 0 || dot < equals))
        {
            sub = inner[(dot + 1)..(equals < 0 ? inner.Length : equals)];
            value = equals < 0 ? null : inner[(equals + 1)..];
        }
        else
        {
            value = inner[(equals + 1)..(dot < 0 ? inner.Length : dot)];
            sub = dot < 0 ? null : inner[(dot + 1)..];
        }
        bool capitalize = sub is not null && sub.Contains(CapSub, StringComparison.Ordinal);
        if (capitalize)
            sub = sub!.Replace(CapSub, string.Empty, StringComparison.Ordinal);
        if (string.IsNullOrEmpty(sub))
            sub = null;
        string? replacement = resolver.Resolve(kind, value, sub);
        return capitalize && !string.IsNullOrEmpty(replacement) && char.IsLower(replacement[0])
            ? char.ToUpperInvariant(replacement[0]) + replacement[1..]
            : replacement;
    }
}
}
