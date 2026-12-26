namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed record EssentialDownSettings(float RecoverSeconds = 20f, float RegainFraction = 0.5f)
{
    public const string RecoverSecondsSetting = "fEssentialDeathTime";
    public const string RegainFractionSetting = "fEssentialHealthPercentReGain";

    public static EssentialDownSettings Default { get; } = new();

    public static EssentialDownSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = Default;
        float seconds = PickpocketSettings.Value(reader, RecoverSecondsSetting, d.RecoverSeconds);
        float regain = PickpocketSettings.Value(reader, RegainFractionSetting, d.RegainFraction);
        if (regain > 1f) regain /= 100f;
        return new EssentialDownSettings(
            seconds >= 0f ? seconds : d.RecoverSeconds,
            regain is >= 0f and <= 1f ? regain : d.RegainFraction);
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Trade;
public sealed record NpcSnapshot(
    bool Alive, bool Enabled, bool InCombat, bool Sleeping, Func<bool> HasItems,
    uint? RaceFlags = null, bool AlreadyPickpocketed = false, bool Ghost = false, bool PlayerTeammate = false,
    bool EssentialDown = false, bool CanSpeakToEssentialDown = false, int KnockState = NpcStates.NormalKnock,
    bool IsMount = false, bool HasRider = false,
    bool AliasForbidsPickpocket = false, bool AngryWithPlayer = false, bool Invulnerable = false);

public enum NpcRoute { Refused, Loot, Pickpocket, Talk }

public static class NpcInteraction
{
    public const int RaceAllowPickpocketBit = 23;

    public const int RaceAllowDialogueBit = 21;

    public const int GhostBit = 29;

    public static bool IsGhost(uint configurationFlags) => (configurationFlags & 1u << GhostBit) != 0;

    public static bool RaceAllowsPickpocket(uint? raceFlags) => raceFlags is { } flags && (flags & 1u << RaceAllowPickpocketBit) != 0;

    public static bool RaceAllowsDialogue(uint? raceFlags) => raceFlags is not { } flags || (flags & 1u << RaceAllowDialogueBit) != 0;

    public static NpcLifeState Life(NpcSnapshot s) => !s.Alive ? NpcLifeState.Dead : s.EssentialDown ? NpcLifeState.EssentialDown : NpcLifeState.Alive;

    public static bool IsComposite(NpcSnapshot s) => NpcPromptRules.IsComposite(s.IsMount, s.HasRider);

    public static NpcActivationRefusal Refusal(NpcSnapshot s) =>
        NpcActivationGate.Check(new NpcActivationState(
            Life(s), !s.Alive, s.InCombat, s.KnockState, s.Sleeping ? NpcSitSleep.IsSleeping : NpcSitSleep.Normal, s.CanSpeakToEssentialDown));

    public static bool CanEngage(NpcSnapshot s) =>
        s.Alive && s.Enabled && Refusal(s) == NpcActivationRefusal.None && !NpcStates.KnockedOut(s.KnockState) && RaceAllowsDialogue(s.RaceFlags);

    public static PickpocketTarget Target(NpcSnapshot s) =>
        new((int)Life(s), s.KnockState, RaceAllowsPickpocket(s.RaceFlags), s.AliasForbidsPickpocket, s.AngryWithPlayer, s.AlreadyPickpocketed, s.IsMount, s.Ghost, s.PlayerTeammate, s.Invulnerable);

    public static NpcPromptKind Prompt(NpcSnapshot s, bool playerSneaking)
    {
        if (!s.Enabled || (s.Alive && Refusal(s) != NpcActivationRefusal.None)) return NpcPromptKind.None;
        return NpcPromptRules.Choose(new NpcPromptState(
            !s.Alive, !s.Alive && s.HasItems(), s.IsMount, playerSneaking && !s.Ghost && s.RaceFlags is not null, PickpocketRules.AllowsPickpocket(Target(s)), RaceAllowsDialogue(s.RaceFlags), Life(s), s.CanSpeakToEssentialDown, s.PlayerTeammate));
    }

    public static NpcRoute Route(NpcSnapshot s, bool playerSneaking) => Prompt(s, playerSneaking) switch
    {
        NpcPromptKind.Search or NpcPromptKind.SearchEmpty => NpcRoute.Loot,
        NpcPromptKind.Pickpocket => NpcRoute.Pickpocket,
        NpcPromptKind.Talk => NpcStates.KnockedOut(s.KnockState) ? NpcRoute.Refused : NpcRoute.Talk,
        _ => NpcRoute.Refused,
    };
}
}

namespace OpenCommonwealth.Services.Interaction
{
public enum NpcLifeState { Alive = 0, Dying = 1, Dead = 2, Unconscious = 3, Reanimate = 4, Recycle = 5, Restrained = 6, EssentialDown = 7, Bleedout = 8 }

public enum NpcSitSleep
{
    Normal = 0, WantToSit = 1, WaitingForSitAnim = 2, IsSitting = 3, WantToStand = 4,
    WantToSleep = 5, WaitingForSleepAnim = 6, IsSleeping = 7, WantToWake = 8,
}

public enum NpcPromptKind { None, Search, SearchEmpty, Pickpocket, Talk, Unmodelled }

public sealed record NpcPromptState(
    bool Dead, bool HasItems, bool IsMount, bool PlayerSneaking, bool AllowsPickpocket, bool Talkable,
    NpcLifeState LifeState, bool CanSpeakToEssentialDown, bool PlayerTeammate = false);

public static class NpcPromptRules
{
    public static bool IsComposite(bool isMount, bool hasRider) => !isMount && hasRider;

    public static NpcPromptKind Choose(NpcPromptState s)
    {
        if (s.Dead) return s.HasItems ? NpcPromptKind.Search : NpcPromptKind.SearchEmpty;
        if (s.IsMount) return NpcPromptKind.Unmodelled;
        if (s.PlayerSneaking && !s.PlayerTeammate) return s.AllowsPickpocket ? NpcPromptKind.Pickpocket : NpcPromptKind.None;
        bool downBlocked = s.LifeState == NpcLifeState.EssentialDown && !s.CanSpeakToEssentialDown;
        return s.Talkable && !downBlocked ? NpcPromptKind.Talk : NpcPromptKind.None;
    }
}

public enum NpcActivationRefusal { None, Unconscious, Reanimate, InCombat, EssentialDown, SitSleepTransition }

public sealed record NpcActivationState(
    NpcLifeState LifeState, bool Dead, bool InCombat, int KnockState, NpcSitSleep SitSleep, bool CanSpeakToEssentialDown);

public static class NpcActivationGate
{
    public static NpcActivationRefusal Check(NpcActivationState s)
    {
        if (!s.Dead && s.LifeState == NpcLifeState.Unconscious) return NpcActivationRefusal.Unconscious;
        bool essentialDown = s.LifeState == NpcLifeState.EssentialDown;
        if (essentialDown && !s.CanSpeakToEssentialDown) return NpcActivationRefusal.EssentialDown;
        if (s.InCombat && !essentialDown && !NpcStates.KnockedOut(s.KnockState)) return NpcActivationRefusal.InCombat;
        if (s.SitSleep is not (NpcSitSleep.Normal or NpcSitSleep.IsSitting or NpcSitSleep.IsSleeping))
            return NpcActivationRefusal.SitSleepTransition;
        return s.LifeState == NpcLifeState.Reanimate ? NpcActivationRefusal.Reanimate : NpcActivationRefusal.None;
    }
}
}
