using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class QuestAliasDeathItems
{
    private static readonly ConditionalWeakTable<RecordSource, Dictionary<string, (string Quest, int Alias, string Item)[]>> Carriers = new();

    [ModuleInitializer]
    internal static void Install()
    {
        RadicleNpcInventoryRecords.AliasDeathItems = For;
        ActorCombat.Dying += OnDying;
    }

    private static void OnDying(Node puppet, ActorIdentity identity)
    {
        try
        {
            if (For(identity.RefKey) is { Count: > 0 }) RadicleContainerSeed.SeedCorpse(identity.RefKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Quest] corpse of {identity.RefKey} not seeded at death: {ex.Message}");
        }
    }

    private static IReadOnlyList<string>? For(string refKey)
    {
        if (OS.GetThreadCallerId() != OS.GetMainThreadId()) return null;
        var player = ActorRegistry.Player?.Node;
        if (!GodotObject.IsInstanceValid(player)) return [];
        if (ScriptRuntimeAccess.Of(player) is not { QuestAliases: { } aliases, Session: { } session }) return [];
        try
        {
            using var hold = new RecordReadScope();
            var cache = Carriers.GetOrCreateValue(hold.Records);
            var carriers = session.QuestStages.RunningOrStoppingQuests().SelectMany(quest => CarriersOf(cache, hold.Records, quest)).ToList();
            var environment = RecordEnvironmentAdapter.Of(hold.Records.Environment);
            var failed = false;
            IReadOnlyList<AliasFillDef> readFills(string quest)
            {
                if (GameLoader.TryParseKey(quest, out var form)
                    && environment.Winner(form) is not null
                    && environment.ReadQuestStructure(form)?.Structure is null)
                {
                    failed = true;
                    return [];
                }
                return RadicleSceneSource.ReadAliasFills(environment, quest);
            }
            var holders = carriers.Select(carrier => aliases.Inspect(carrier.Quest, carrier.Alias, readFills)).ToList();
            var unique = aliases.UniqueSlotsOf(refKey, SceneActorLookup.Placed(), readFills).ToList();
            if (failed) return null;
            return carriers
                .Where((carrier, i) => FormKeyComparer.Instance.Equals(holders[i], refKey)
                    || unique.Any(slot => slot.Alias == carrier.Alias && FormKeyComparer.Instance.Equals(slot.Quest, carrier.Quest)))
                .Select(carrier => carrier.Item)
                .ToList();
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException)
        {
            GD.PushWarning($"[Quest] alias death item read failed for {refKey}: {ex.Message}");
            return null;
        }
    }

    private static (string Quest, int Alias, string Item)[] CarriersOf(Dictionary<string, (string Quest, int Alias, string Item)[]> cache, RecordSource records, string questKey)
    {
        if (cache.TryGetValue(questKey, out var known)) return known;
        if (!GameLoader.TryParseKey(questKey, out var quest)) return [];
        return cache[questKey] = records.QuestDeathItems(quest).Select(link => (questKey, link.Alias, link.Item)).ToArray();
    }
}
