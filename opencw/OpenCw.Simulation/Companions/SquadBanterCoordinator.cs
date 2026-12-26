using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Situational squad voice/subtitle callout triggers with anti-spam cooldowns.
/// </summary>
public enum SquadBanterEvent
{
    CombatStart = 0,
    CombatEnd = 1,
    AllyDowned = 2,
    AllyRevived = 3,
    SandboxSit = 4,
    SandboxWork = 5,
    SandboxPatrol = 6,
    DogSniff = 7,
    CatchUp = 8,
    MedShared = 9,
}

/// <summary>
/// Emitted callout displayed on subtitles/HUD and driving the speaking icon on Squad HUD cards.
/// </summary>
public sealed record SquadBanterLine(
    string SpeakerRefKey,
    string SpeakerName,
    SquadBanterEvent Event,
    string Text,
    double DurationSeconds);

/// <summary>
/// Cooldown-gated situational callout generator keeping a large squad lively without spamming dialogue.
/// </summary>
public sealed class SquadBanterCoordinator
{
    public const double GlobalCooldownSeconds = 6.0;
    public const double EventCooldownSeconds = 22.0;

    private static readonly IReadOnlyDictionary<SquadBanterEvent, string[]> Lines =
        new Dictionary<SquadBanterEvent, string[]>
        {
            [SquadBanterEvent.CombatStart] = ["Contacts! Weapons hot.", "Stay sharp, we've got company.", "Moving to engage."],
            [SquadBanterEvent.CombatEnd] = ["Area clear.", "That's the last of them.", "Catch your breath."],
            [SquadBanterEvent.AllyDowned] = ["Man down! Moving in!", "Someone get to them!", "Covering!"],
            [SquadBanterEvent.AllyRevived] = ["Back on your feet.", "Got you patched up.", "Stay with me."],
            [SquadBanterEvent.SandboxSit] = ["Taking five.", "Good spot to rest.", "I'll hold here for a bit."],
            [SquadBanterEvent.SandboxWork] = ["Checking out this bench.", "Giving my gear a look.", "Seeing what's here."],
            [SquadBanterEvent.SandboxPatrol] = ["Checking the perimeter.", "Keeping an eye out.", "Walking the line."],
            [SquadBanterEvent.DogSniff] = ["*sniffing around*", "*happy bark*", "*nose to the ground*"],
            [SquadBanterEvent.CatchUp] = ["Right behind you.", "Caught up!", "Sorry, lost line of sight."],
            [SquadBanterEvent.MedShared] = ["Here, take a stimpak.", "Topped up your meds.", "Got a spare patch for you."],
        };

    private readonly object _gate = new();
    private readonly Dictionary<SquadBanterEvent, double> _lastEventAt = new();
    private double _lastGlobalAt = double.NegativeInfinity;
    private int _pickCounter;

    public SquadBanterLine? TryEmit(
        SquadMemberEntry speaker,
        SquadBanterEvent banterEvent,
        double nowSeconds,
        bool banterEnabled)
    {
        ArgumentNullException.ThrowIfNull(speaker);
        if (!banterEnabled || !double.IsFinite(nowSeconds)) return null;

        lock (_gate)
        {
            if (nowSeconds - _lastGlobalAt < GlobalCooldownSeconds) return null;
            if (_lastEventAt.TryGetValue(banterEvent, out var prev) && nowSeconds - prev < EventCooldownSeconds)
                return null;
            if (!Lines.TryGetValue(banterEvent, out var pool) || pool.Length == 0) return null;

            var line = pool[Math.Abs(_pickCounter++) % pool.Length];
            _lastGlobalAt = nowSeconds;
            _lastEventAt[banterEvent] = nowSeconds;
            return new SquadBanterLine(
                SpeakerRefKey: speaker.RefKey,
                SpeakerName: speaker.DisplayName,
                Event: banterEvent,
                Text: line,
                DurationSeconds: 2.6);
        }
    }

    public static SquadBanterEvent EventForSandbox(SquadSandboxActivity activity)
    {
        if (activity == SquadSandboxActivity.Workbench) return SquadBanterEvent.SandboxWork;
        if (activity is SquadSandboxActivity.Sit or SquadSandboxActivity.Rest) return SquadBanterEvent.SandboxSit;
        if (activity == SquadSandboxActivity.DogSniff) return SquadBanterEvent.DogSniff;
        return SquadBanterEvent.SandboxPatrol;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _lastEventAt.Clear();
            _lastGlobalAt = double.NegativeInfinity;
        }
    }
}
