using AliasKind = global::Radicle.Interop.Native.QuestAliasKind;
using FillType = global::Radicle.Interop.Native.QuestFillType;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
using global::System.Text;

namespace OpenCommonwealth.Services.Ui.TextTags;

public sealed record AliasFill(string Quest, uint AliasId, string AliasName, string Target, bool TargetIsReference);

public sealed record AliasBinding(string Quest, uint AliasId, string AliasName);

public interface IAliasBindingHost
{
    bool IsQuestRunning(string questKey);
    bool IsQuestStopping(string questKey) => false;
    string? DisplayName(string targetKey);
}

public sealed class AliasBinder : ITextDisplaySource, IAliasFills
{
    private readonly Dictionary<string, List<AliasFill>> _byReference = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Quest, uint AliasId), AliasFill> _byAlias = new(new QuestAliasKeyComparer());
    private readonly IAliasBindingHost _host;

    public AliasBinder(IEnumerable<AliasFill> fills, IAliasBindingHost host)
    {
        ArgumentNullException.ThrowIfNull(fills);
        ArgumentNullException.ThrowIfNull(host);
        var ordered = new List<(AliasFill Fill, int Order)>();
        foreach (var fill in fills) ordered.Add((fill, ordered.Count));
        ordered.Sort(static (a, b) =>
        {
            int cmp = StringComparer.Ordinal.Compare(a.Fill.Quest, b.Fill.Quest);
            if (cmp != 0) return cmp;
            cmp = a.Fill.AliasId.CompareTo(b.Fill.AliasId);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });
        for (int i = 0; i < ordered.Count; i++)
        {
            var fill = ordered[i].Fill;
            _byAlias.TryAdd((fill.Quest, fill.AliasId), fill);
            if (!fill.TargetIsReference) continue;
            if (!_byReference.TryGetValue(fill.Target, out var list))
            {
                list = new List<AliasFill>(1);
                _byReference[fill.Target] = list;
            }
            list.Add(fill);
        }
        _host = host;
    }

    public IReadOnlyList<AliasBinding> For(string refKey)
    {
        if (!_byReference.TryGetValue(refKey, out var fills)) return Array.Empty<AliasBinding>();
        var result = new List<AliasBinding>(fills.Count);
        for (int i = 0; i < fills.Count; i++)
        {
            var fill = fills[i];
            if (_host.IsQuestRunning(fill.Quest)) result.Add(new AliasBinding(fill.Quest, fill.AliasId, fill.AliasName));
        }
        return result;
    }

    public string? QuestFor(string refKey)
    {
        if (!_byReference.TryGetValue(refKey, out var fills)) return null;
        string? stopping = null;
        for (int i = 0; i < fills.Count; i++)
        {
            var quest = fills[i].Quest;
            if (!_host.IsQuestRunning(quest)) continue;
            if (!_host.IsQuestStopping(quest)) return quest;
            stopping ??= quest;
        }
        return stopping;
    }

    public bool? IsFilledBy(string questKey, uint aliasId, string refKey, string? baseKey, Func<string, bool>? isRunning = null) =>
        !_byAlias.TryGetValue((questKey, aliasId), out var fill) ? null
        : (isRunning?.Invoke(fill.Quest) ?? _host.IsQuestRunning(fill.Quest)) && string.Equals(fill.Target, fill.TargetIsReference ? refKey : baseKey, StringComparison.OrdinalIgnoreCase);

    public string? DisplayName(string questKey, uint aliasId) =>
        _byAlias.TryGetValue((questKey, aliasId), out var fill) ? _host.DisplayName(fill.Target) : null;

    private sealed class QuestAliasKeyComparer : IEqualityComparer<(string Quest, uint AliasId)>
    {
        public bool Equals((string Quest, uint AliasId) a, (string Quest, uint AliasId) b) =>
            a.AliasId == b.AliasId && string.Equals(a.Quest, b.Quest, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Quest, uint AliasId) key) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Quest), key.AliasId);
    }
}

public sealed record QuestAliasName(uint Id, string Name);

public interface IQuestAliasNames
{
    IReadOnlyList<QuestAliasName>? Aliases(string questKey);
}

public interface IAliasFills
{
    string? DisplayName(string questKey, uint aliasId);
}

public interface ITextDisplaySource
{
    string? QuestFor(string refKey);
}

public sealed class QuestAliasResolver(IQuestAliasNames names, IAliasFills fills, string questKey) : ITagResolver
{
    public const string AliasTag = "Alias";

    public string? Resolve(string kind, string? value, string? sub)
    {
        if (!kind.Equals(AliasTag, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(value) || sub is not null)
            return null;
        if (names.Aliases(questKey) is not { } aliases)
            return null;
        QuestAliasName? alias = null;
        for (int i = 0; i < aliases.Count; i++)
        {
            if (aliases[i].Name.Equals(value, StringComparison.OrdinalIgnoreCase))
            {
                alias = aliases[i];
                break;
            }
        }
        if (alias is null) return null;
        return fills.DisplayName(questKey, alias.Id) is { Length: > 0 } display ? display : null;
    }
}

public sealed class ReferenceTagResolvers(ITextDisplaySource display, IQuestAliasNames names, IAliasFills fills)
{
    public ITagResolver? For(string refKey) =>
        display.QuestFor(refKey) is { Length: > 0 } quest ? new QuestAliasResolver(names, fills, quest) : null;
}

public interface ITagResolver
{
    string? Resolve(string kind, string? value, string? sub);
}
