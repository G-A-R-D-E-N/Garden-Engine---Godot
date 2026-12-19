using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

internal sealed class ConditionPassContext
{
    public ConditionPassContext(LiveStateStore store, IReadOnlyList<InfoCondition> conditions, bool playerSpoken, DialogueSource source)
    {
        Store = store;
        Conditions = conditions;
        PlayerSpoken = playerSpoken;
        Source = source;
        Values = new ConditionInput[conditions.Count];
        Targets = conditions.Select(c => DialogueRules.TargetOf(c.Rule.RunOn, c.ReferenceIsPlayer, playerSpoken)).ToArray();
        OwnSubject = new bool[conditions.Count];
        NpcKey = DialogueConditionValues.NpcKey(source.Npc);
        SpeakerIsPlayer = source.PlayerRef is { } playerRef && (source.NpcRef ?? source.Npc.Ref) == playerRef;
    }

    public LiveStateStore Store { get; }
    public IReadOnlyList<InfoCondition> Conditions { get; }
    public bool PlayerSpoken { get; }
    public DialogueSource Source { get; }
    public ConditionInput[] Values { get; }
    public ConditionTarget[] Targets { get; }
    public bool[] OwnSubject { get; }
    public string NpcKey { get; }
    public bool SpeakerIsPlayer { get; }
    public Dictionary<int, string> AliasKeys { get; } = new();
    public string? TargetKey { get; set; }
    public IConditionLiveState State { get; set; } = null!;

    public bool Facts(int i) => !ConditionFunctions.IsQuestFunction(Conditions[i].Rule.Function);

    public bool AsksSex(ConditionTarget target) => Enumerable.Range(0, Values.Length).Any(i =>
        (Conditions[i].Rule.Function == ConditionFunctions.GetIsSex || Conditions[i].Rule.Function == ConditionFunctions.SameSexAsPC) && Targets[i] == target);

    public string KeyOf(FormKey held) => held == Source.PlayerRef ? LiveStateStore.PlayerKey : held == (Source.NpcRef ?? Source.Npc.Ref) ? NpcKey : "ref:" + held;
}

internal static class ConditionSubjects
{
    public static void Resolve(ConditionPassContext pass)
    {
        for (int i = 0; i < pass.Values.Length; i++)
        {
            if (pass.Conditions[i].Row is not { } row) continue;
            var runOn = (ConditionRunOn)pass.Conditions[i].Rule.RunOn;
            var subject = runOn switch
            {
                ConditionRunOn.QuestAlias => pass.Source.Alias?.Invoke((int)row.Unknown3),
                ConditionRunOn.Target => pass.Source.Target,
                _ => null,
            };
            if (subject is not { Ref: { } held }) continue;
            pass.OwnSubject[i] = true;
            var key = pass.KeyOf(held);
            if (runOn == ConditionRunOn.Target) pass.TargetKey = key;
            else pass.AliasKeys[(int)row.Unknown3] = key;
            pass.Targets[i] = key == LiveStateStore.PlayerKey ? ConditionTarget.Player : key == pass.NpcKey ? ConditionTarget.Npc : ConditionTarget.Unknown;
            if (pass.Targets[i] == ConditionTarget.Unknown) pass.Store.PutActor(key, subject);
        }
    }
}
