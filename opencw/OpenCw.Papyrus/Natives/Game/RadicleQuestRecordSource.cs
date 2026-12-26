namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;

public sealed class RadicleQuestRecordSource : IQuestRecordSource
{
    private readonly IRecordEnvironment _env;

    public RadicleQuestRecordSource(IRecordEnvironment env) =>
        _env = env ?? throw new ArgumentNullException(nameof(env));

    public bool TryHasObjective(string quest, int objective, out bool has)
    {
        has = false;
        if (!Winner(quest, "QUST", out var form, out _) || _env.ReadQuestStructure(form) is not { } read) return false;
        if (!read.ObjectivesSupported) return false;
        has = read.ObjectiveIndices.Contains(objective);
        return true;
    }

    public bool TryOwningQuest(string package, out string? quest)
    {
        quest = null;
        if (!Winner(package, "PACK", out _, out var record)) return false;
        quest = _env.PackageRecord(record).OwnerQuest?.ToString();
        return true;
    }

    private bool Winner(string key, string signature, out FormKey form, out Record record)
    {
        record = default;
        if (!FormKeyComparer.TryParseKey(key, out form) || _env.Winner(form) is not { } winner) return false;
        record = winner;
        return _env.Info(record).Signature == signature;
    }
}
}
