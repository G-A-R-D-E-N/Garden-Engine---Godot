using System;
using System.Collections.Concurrent;
using Radicle.Interop;

namespace OpenCommonwealth;

// Constraint: ids and function facts come from Radicle's condition table; tests/OpenCw.Ui.Tests and tests/OpenCw.Papyrus.Tests link this file next to DialogueRecords.cs.
public static class ConditionFunctions
{
    public const byte FlagOr = 0x01;
    public const byte FlagUseGlobal = 0x04;
    public const byte FlagsNeedingMoreContext = 0x02 | 0x08 | 0x10;

    public static readonly ushort GetCurrentTime = Id(nameof(GetCurrentTime));
    public static readonly ushort GetDead = Id(nameof(GetDead));
    public static readonly ushort IsActor = Id(nameof(IsActor));
    public static readonly ushort HasLinkedRef = Id(nameof(HasLinkedRef));
    public static readonly ushort GetQuestRunning = Id(nameof(GetQuestRunning));
    public static readonly ushort GetStage = Id(nameof(GetStage));
    public static readonly ushort GetStageDone = Id(nameof(GetStageDone));
    public static readonly ushort GetIsRace = Id(nameof(GetIsRace));
    public static readonly ushort GetInFaction = Id(nameof(GetInFaction));
    public static readonly ushort GetIsID = Id(nameof(GetIsID));
    public static readonly ushort GetFactionRank = Id(nameof(GetFactionRank));
    public static readonly ushort GetGlobalValue = Id(nameof(GetGlobalValue));
    public static readonly ushort GetLevel = Id(nameof(GetLevel));
    public static readonly ushort GetIsVoiceType = Id(nameof(GetIsVoiceType));
    public static readonly ushort GetQuestCompleted = Id(nameof(GetQuestCompleted));
    public static readonly ushort HasKeyword = Id(nameof(HasKeyword));
    public static readonly ushort GetValue = Id(nameof(GetValue));
    public static readonly ushort GetIsAliasRef = Id(nameof(GetIsAliasRef));
    public static readonly ushort GetIsSex = Id(nameof(GetIsSex));
    public static readonly ushort GetItemCount = Id(nameof(GetItemCount));
    public static readonly ushort GetInCell = Id(nameof(GetInCell));
    public static readonly ushort SameSexAsPC = Id(nameof(SameSexAsPC));
    public static readonly ushort GetVMQuestVariable = Id(nameof(GetVMQuestVariable));
    public static readonly ushort GetWithinPackageLocation = Id(nameof(GetWithinPackageLocation));
    public static readonly ushort GetNumericPackageData = Id(nameof(GetNumericPackageData));
    public static readonly ushort IsScenePlaying = Id(nameof(IsScenePlaying));
    public static readonly ushort GetInCurrentLocation = Id(nameof(GetInCurrentLocation));
    public static readonly ushort GetInWorldspace = Id(nameof(GetInWorldspace));
    public static readonly ushort GetCombatState = Id(nameof(GetCombatState));
    public static readonly ushort HasPerk = Id(nameof(HasPerk));
    public static readonly ushort DialogueHasPerk = Id(nameof(DialogueHasPerk));
    public static readonly ushort GetBaseValue = Id(nameof(GetBaseValue));
    public static readonly ushort GetPermanentValue = Id(nameof(GetPermanentValue));
    public static readonly ushort GetValuePercent = Id(nameof(GetValuePercent));
    public static readonly ushort HasKey = Id(nameof(HasKey));
    public static readonly ushort WornHasKeyword = Id(nameof(WornHasKeyword));
    public static readonly ushort GetSpeechChallengeSuccessLevel = Id(nameof(GetSpeechChallengeSuccessLevel));
    public static readonly ushort GetDetected = Id(nameof(GetDetected));
    public static readonly ushort? IsTalking = TryId(nameof(IsTalking));
    public static readonly ushort? IsInDialogueWithPlayer = TryId(nameof(IsInDialogueWithPlayer));
    public static readonly ushort? IsPlayerInConversation = TryId(nameof(IsPlayerInConversation));
    public static readonly ushort? IsMyDialogueTargetPlayer = TryId(nameof(IsMyDialogueTargetPlayer));
    public static readonly ushort? IsMyDialogueTargetActor = TryId(nameof(IsMyDialogueTargetActor));
    public static readonly ushort? GetMyDialogueTargetDistance = TryId(nameof(GetMyDialogueTargetDistance));
    public static readonly ushort? IsPlayerListening = TryId(nameof(IsPlayerListening));

    public static readonly ushort? IsRidingMount = TryId(nameof(IsRidingMount));
    public static readonly ushort? GetIsFlying = TryId(nameof(GetIsFlying));
    public static readonly ushort? GetFlyingState = TryId(nameof(GetFlyingState));
    public static readonly ushort? IsPlayerRiding = TryId(nameof(IsPlayerRiding));

    private static readonly ConcurrentDictionary<ushort, ConditionFunctionInfo?> Infos = new();

    public static bool IsQuestFunction(ushort function) => Info(function)?.FirstParamIsQuest ?? false;

    // Constraint: a slot must yield a key only when the typed export reports Form; an alias or package-data switched slot comes back Index and has none.
    public static FormKey? FormOf(RadicleConditionParam param) =>
        param.Kind == Radicle.Interop.Native.ConditionParamKind.Form ? param.Form : null;

    public static RadicleCondition ToRadicle(DialogueCondition c) => new(c.FlagsByte, c.ComparisonRaw, c.Function, c.Unknown2,
        c.Param1, c.Param2, c.RunOn, c.Reference, c.Unknown3, c.Parameter1String, c.Parameter2String);

    public static RadicleCondition ToRadicle(BehaviorCondition c) => new(c.FlagsByte, c.ComparisonRaw, c.Function, c.Unknown2,
        c.Param1, c.Param2, c.RunOn, c.Reference, c.Unknown3, c.Parameter1String, c.Parameter2String);

    private static ushort Id(string name) =>
        Radicle.Interop.ConditionFunctions.Id(name)
        ?? throw new InvalidOperationException($"Radicle's condition table has no {name}.");

    private static ushort? TryId(string name) => Radicle.Interop.ConditionFunctions.Id(name);

    private static ConditionFunctionInfo? Info(ushort function) =>
        Infos.GetOrAdd(function, f => Radicle.Interop.ConditionFunctions.Info(f));
}
