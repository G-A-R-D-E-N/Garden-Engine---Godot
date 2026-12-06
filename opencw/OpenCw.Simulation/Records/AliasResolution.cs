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
    string? DisplayName(string targetKey);
}

public sealed class AliasBinder : ITextDisplaySource, IAliasFills
{
    private readonly ILookup<string, AliasFill> _byReference;
    private readonly Dictionary<(string Quest, uint AliasId), AliasFill> _byAlias = new();
    private readonly IAliasBindingHost _host;

    public AliasBinder(IEnumerable<AliasFill> fills, IAliasBindingHost host)
    {
        ArgumentNullException.ThrowIfNull(fills);
        ArgumentNullException.ThrowIfNull(host);
        var ordered = fills.OrderBy(fill => fill.Quest, StringComparer.Ordinal).ThenBy(fill => fill.AliasId).ToArray();
        foreach (var fill in ordered)
            _byAlias.TryAdd((fill.Quest, fill.AliasId), fill);
        _byReference = ordered.Where(fill => fill.TargetIsReference).ToLookup(fill => fill.Target, StringComparer.Ordinal);
        _host = host;
    }

    public IReadOnlyList<AliasBinding> For(string refKey) =>
        _byReference[refKey].Where(fill => _host.IsQuestRunning(fill.Quest)).Select(fill => new AliasBinding(fill.Quest, fill.AliasId, fill.AliasName)).ToArray();

    public string? QuestFor(string refKey) => _byReference[refKey].FirstOrDefault(fill => _host.IsQuestRunning(fill.Quest))?.Quest;

    public bool? IsFilledBy(string questKey, uint aliasId, string refKey, string? baseKey, Func<string, bool>? isRunning = null) =>
        !_byAlias.TryGetValue((questKey, aliasId), out var fill) ? null
        : (isRunning?.Invoke(questKey) ?? _host.IsQuestRunning(questKey)) && string.Equals(fill.Target, fill.TargetIsReference ? refKey : baseKey, StringComparison.Ordinal);

    public string? DisplayName(string questKey, uint aliasId) =>
        _byAlias.TryGetValue((questKey, aliasId), out var fill) ? _host.DisplayName(fill.Target) : null;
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
        if (names.Aliases(questKey)?.FirstOrDefault(a => a.Name.Equals(value, StringComparison.OrdinalIgnoreCase)) is not { } alias)
            return null;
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
