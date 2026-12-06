namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;

public sealed class RadicleQuestRecordSource(RadicleEnvironment env) : IQuestRecordSource
{
    public bool TryHasObjective(string quest, int objective, out bool has)
    {
        has = false;
        if (!Winner(quest, "QUST", out var form, out _) || QuestStructure.ReadEnv(env, form) is not { Structure.ObjectivesSupported: true } read) return false;
        has = read.Structure.Objectives.Any(item => item.Index == objective);
        return true;
    }

    public bool TryParentLocation(string location, out string? parent)
    {
        parent = null;
        if (!Winner(location, "LCTN", out _, out var record)) return false;
        if (env.GetField(record, "LCTN\\ParentLocation") is { Length: > 0 } text && FormKeyComparer.TryParseKey(text, out var key) && key.LocalId != 0) parent = key.ToString();
        return true;
    }

    public bool TryOwningQuest(string package, out string? quest)
    {
        quest = null;
        if (!Winner(package, "PACK", out _, out var record)) return false;
        quest = env.Package(record).OwnerQuest?.ToString();
        return true;
    }

    private bool Winner(string key, string signature, out FormKey form, out Record record)
    {
        record = default;
        if (!FormKeyComparer.TryParseKey(key, out form) || env.Winner(form) is not { } winner) return false;
        record = winner;
        return env.Info(record).Signature == signature;
    }
}
}
