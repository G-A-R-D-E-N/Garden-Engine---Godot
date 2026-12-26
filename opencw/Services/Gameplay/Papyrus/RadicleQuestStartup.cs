using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;
using QuestStartupInput = OpenCommonwealth.Services.Papyrus.Quest.QuestStartupInput;

namespace OpenCommonwealth.Services.Papyrus;

public static partial class RadicleQuestStartup
{
    private static IReadOnlyList<QuestDefinition> Table(RadicleEnvironment env) =>
        RadicleQuestStartupCore.Table(env);

    public static void ReadQuestTable(RadicleEnvironment env) => Table(env);

    public static string? DiscoveredStartMarker(RadicleEnvironment env, string? questKey = null)
    {
        return RadicleQuestStartupCore.DiscoveredStartMarker(env, questKey);
    }

    public static IReadOnlyList<QuestStartupInput> Build(RadicleEnvironment env, IReadOnlySet<string>? alsoQuests = null)
    {
        return RadicleQuestStartupCore.Build(env, alsoQuests);
    }

    public static QuestStartupInput? BuildOne(RadicleEnvironment env, string quest)
    {
        return RadicleQuestStartupCore.BuildOne(env, quest);
    }

    public static IReadOnlyList<QuestStartupInput> BuildFor(RadicleEnvironment env, IReadOnlySet<string> quests)
    {
        return RadicleQuestStartupCore.BuildFor(env, quests);
    }

    public static string? StartMarkerOf(RadicleEnvironment env, string questKey)
    {
        return RadicleQuestStartupCore.StartMarkerOf(env, questKey);
    }
}
