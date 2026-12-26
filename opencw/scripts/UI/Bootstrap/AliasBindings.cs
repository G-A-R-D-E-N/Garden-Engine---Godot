using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.TextTags;
using System;
using System.Threading.Tasks;

namespace OpenCommonwealth.UI.Bootstrap;

public static class AliasBindings
{
    private static readonly AliasBindingCache Cache = new();

    public static Func<string, bool>? QuestRunning { get; set; }
    public static Func<string, bool>? QuestStopping { get; set; }

    public static ITagResolver? For(string refKey) => Resolvers()?.For(refKey);

    public static void Prime() => Resolvers();

    public static Task WarmAsync() =>
        GameLoader.HasLoadOrder ? Cache.WarmAsync(true, GameLoader.SessionId, Prime) : Task.CompletedTask;

    public static bool? IsAliasRef(string quest, uint alias, string refKey, string? baseKey, Func<string, bool>? isRunning = null) =>
        Resolvers() is null || Cache.Binder is null ? null : Cache.Binder.IsFilledBy(quest, alias, refKey, baseKey, isRunning);

    private static ReferenceTagResolvers? Resolvers()
    {
        if (!GameLoader.HasLoadOrder)
            return null;
        if (Cache.CachedIfCurrentSession(true, GameLoader.SessionId) is { } ready)
            return ready;
        try
        {
            return AliasBindingCache.ReadLocked(GameLoader.EnvLifetime, () =>
                !GameLoader.HasLoadOrder
                    ? null
                    : Cache.RebuildWhenStale(
                        GameLoader.SessionId,
                        GameLoader.ActiveRecords,
                        GameLoader.ActiveRecords?.Environment,
                        GameLoader.ActiveRecords?.Environment,
                        BuildAliasBinder));
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[UI] quest alias text tags are unavailable: {ex.Message}");
            return null;
        }
    }

    private static (ReferenceTagResolvers Resolvers, AliasBinder Binder) BuildAliasBinder(object recordsObject)
    {
        var records = (RecordSource)recordsObject;
        var reader = new RadicleRecordReader(records);
        var names = new RadicleQuestAliasNames(reader);
        var referenceNames = new RadicleReferenceNames(reader);
        var binder = new AliasBinder(names.Fills(), new AliasBindingHost(records, referenceNames));
        return (new ReferenceTagResolvers(binder, names, binder), binder);
    }

    private sealed class AliasBindingHost(RecordSource records, RadicleReferenceNames names) : IAliasBindingHost
    {
        public bool IsQuestRunning(string questKey) => QuestRunning?.Invoke(questKey) ?? false;

        public bool IsQuestStopping(string questKey) => QuestStopping?.Invoke(questKey) ?? false;

        public string? DisplayName(string targetKey) => NameOf(records, names, targetKey);
    }

    private static string? NameOf(RecordSource records, RadicleReferenceNames names, string key) =>
        AliasBindingCache.ReadLocked(GameLoader.EnvLifetime, () =>
            AliasBindingCache.NameFor(records, GameLoader.ActiveRecords, () => names.Name(key)));
}
