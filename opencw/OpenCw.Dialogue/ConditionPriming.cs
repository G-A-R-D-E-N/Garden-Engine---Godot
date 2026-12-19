using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

internal static class PlayerPriming
{
    public static void Prime(ConditionPassContext pass)
    {
        bool asksSameSex = pass.Conditions.Any(c => c.Rule.Function == ConditionFunctions.SameSexAsPC);
        if (!asksSameSex && !(pass.SpeakerIsPlayer && pass.Conditions.Any(c => c.Rule.Function == ConditionFunctions.HasKey))
            && !Enumerable.Range(0, pass.Values.Length).Any(i => pass.Facts(i) && pass.Targets[i] == ConditionTarget.Player))
            return;
        var player = pass.Source.Player();
        bool wantsPlayerSex = asksSameSex || pass.AsksSex(ConditionTarget.Player);
        pass.Store.PutActor(LiveStateStore.PlayerKey, player with
        {
            Ref = player.Ref ?? pass.Source.PlayerRef,
            Sex = wantsPlayerSex ? DialogueConditionValues.SexOf(pass.Source.PlayerSex) ?? player.Sex : player.Sex,
        });
    }
}

internal static class ConditionInputs
{
    public static (HashSet<FormKey> Globals, Dictionary<FormKey, double?> ActorValues) Collect(ConditionPassContext pass)
    {
        var globals = new HashSet<FormKey>();
        var actorValues = new Dictionary<FormKey, double?>();
        for (int i = 0; i < pass.Values.Length; i++)
        {
            var c = pass.Conditions[i];
            if (c.Rule.Function == ConditionFunctions.GetGlobalValue && c.Param is { } glob) globals.Add(glob);
            if ((c.Rule.FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 && c.ComparisonGlobal is { } comparison) globals.Add(comparison);
            if (c.Rule.Function == ConditionFunctions.GetValue && c.Param is { } actorValue && pass.Facts(i) && pass.Targets[i] == ConditionTarget.Npc
                && pass.Source.NpcValue is { } valueOf && !actorValues.ContainsKey(actorValue))
                actorValues[actorValue] = valueOf(actorValue);
        }
        return (globals, actorValues);
    }
}

internal static class NpcAndGlobalPriming
{
    public static void Prime(ConditionPassContext pass)
    {
        var source = pass.Source;
        var npcSex = pass.AsksSex(ConditionTarget.Npc) ? DialogueConditionValues.SexOf(source.NpcSex) : null;
        var (globals, actorValues) = ConditionInputs.Collect(pass);
        pass.Store.HourOfDay = source.HourOfDay;
        pass.Store.PrimeGlobals(globals, source.Global);
        pass.Store.PutActor(pass.NpcKey, source.Npc with { Values = actorValues.Count == 0 ? source.Npc.Values : actorValues, Sex = npcSex ?? source.Npc.Sex, Ref = source.NpcRef ?? source.Npc.Ref });
        var lists = pass.Conditions.Where(c => c.Param is not null && c.Members is not null).DistinctBy(c => c.Param!.Value).ToDictionary(c => c.Param!.Value, c => c.Members!);
        if (pass.Conditions.Any(c => c.Rule.Function == ConditionFunctions.GetIsAliasRef)) pass.Store.CurrentAliases?.Prime();
        pass.State = DialogueConditionValues.StateFor(pass.Store, pass.PlayerSpoken, source.PlayerRef, pass.NpcKey, lists, source.Quest, pass.AliasKeys, pass.TargetKey);
    }
}
