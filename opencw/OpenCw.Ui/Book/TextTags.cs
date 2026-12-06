namespace OpenCommonwealth.Services.Ui.TextTags
{
using global::System.Text;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
using AliasKind = global::Radicle.Interop.Native.QuestAliasKind;
using FillType = global::Radicle.Interop.Native.QuestFillType;

public static class AliasFillTable
{
    public static IEnumerable<AliasFill> From(string quest, IReadOnlyList<QuestStoredAlias> aliases)
    {
        foreach (var alias in aliases)
        {
            if (alias.Kind != AliasKind.Reference || alias.Id is not { } id || alias.NameBytes is not { Length: > 0 } name
                || !alias.Fill.Supported || alias.Fill.Target is not { } target)
                continue;
            if (alias.Fill.Type is not (FillType.SpecificReference or FillType.UniqueActor))
                continue;
            yield return new AliasFill(quest, id, Encoding.UTF8.GetString(name), RecordKey.Format(target), alias.Fill.Type == FillType.SpecificReference);
        }
    }
}
}

namespace OpenCommonwealth.Services.Ui.TextTags
{
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
using AliasKind = global::Radicle.Interop.Native.QuestAliasKind;

public sealed class RadicleQuestAliasNames(IRecordSource source) : IQuestAliasNames
{
    private readonly object _gate = new();
    private (Dictionary<string, IReadOnlyList<QuestAliasName>> Names, List<AliasFill> Fills)? _quests;

    private (Dictionary<string, IReadOnlyList<QuestAliasName>> Names, List<AliasFill> Fills) Quests
    {
        get
        {
            lock (_gate) return _quests ??= Load(source.Environment);
        }
    }

    public IReadOnlyList<QuestAliasName>? Aliases(string questKey) => Quests.Names.GetValueOrDefault(questKey);

    public IReadOnlyList<AliasFill> Fills() => Quests.Fills;

    private static (Dictionary<string, IReadOnlyList<QuestAliasName>> Names, List<AliasFill> Fills) Load(RadicleEnvironment env)
    {
        var quests = new Dictionary<string, IReadOnlyList<QuestAliasName>>(StringComparer.Ordinal);
        var fills = new List<AliasFill>();
        foreach (var row in EnvQuestBulk.Read(env))
        {
            string quest = RecordKey.Format(row.Key);
            quests[quest] = row.Structure.Aliases
                .Where(a => a.Kind != AliasKind.Collection && a.Id is not null && a.NameBytes is { Length: > 0 })
                .Select(a => new QuestAliasName(a.Id!.Value, System.Text.Encoding.UTF8.GetString(a.NameBytes!)))
                .ToArray();
            fills.AddRange(AliasFillTable.From(quest, row.Structure.Aliases));
        }
        return (quests, fills);
    }
}
}

namespace OpenCommonwealth.Services.Ui.TextTags
{
using global::System.Text;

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
