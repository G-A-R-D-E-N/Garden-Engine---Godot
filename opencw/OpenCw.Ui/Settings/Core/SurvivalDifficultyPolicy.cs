using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Settings
{
public enum SurvivalTransitionKind
{
    None,
    EnterSurvival,
    ExitSurvival,
    BlockedOptedOut,
}

public sealed record SurvivalConfirmationSpec(string Title, string Body, string ConfirmLabel, string CancelLabel);

public static class SurvivalDifficultyPolicy
{
    public const string DifficultySettingId = "gameplay.difficulty";
    public const string SurvivalChoiceId = "survival";
    public const string EnterConfirmKey = "$SetToSurvivalConfirmMessage";
    public const string ExitConfirmKey = "$ExitSurvivalConfirmMessage";
    public const string YesKey = "$Yes";
    public const string NoKey = "$No";
    public const string EnterFallbackBody = "Switch to Survival difficulty?";
    public const string ExitFallbackBody = "Exit Survival difficulty? You will not be able to re-enable Survival mode on this character.";
    public const string YesFallback = "Yes";
    public const string NoFallback = "No";

    public static bool IsSurvival(string? choiceId) =>
        string.Equals(choiceId, SurvivalChoiceId, StringComparison.OrdinalIgnoreCase);

    public static bool IsSurvivalAvailable(bool inGamePause, bool survivalOptedOut) =>
        !inGamePause || !survivalOptedOut;

    public static SurvivalTransitionKind ClassifyTransition(string? currentChoice, string? targetChoice, bool inGamePause, bool survivalOptedOut)
    {
        if (!inGamePause)
            return SurvivalTransitionKind.None;
        var currentlySurvival = IsSurvival(currentChoice);
        var targetingSurvival = IsSurvival(targetChoice);
        if (!currentlySurvival && targetingSurvival)
            return survivalOptedOut ? SurvivalTransitionKind.BlockedOptedOut : SurvivalTransitionKind.EnterSurvival;
        if (currentlySurvival && !targetingSurvival)
            return SurvivalTransitionKind.ExitSurvival;
        return SurvivalTransitionKind.None;
    }

    public static IReadOnlyList<SettingChoice> AvailableChoices(IReadOnlyList<SettingChoice> choices, bool inGamePause, bool survivalOptedOut)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (IsSurvivalAvailable(inGamePause, survivalOptedOut))
            return choices;
        return choices.Where(choice => !IsSurvival(choice.Id)).ToArray();
    }

    public static SurvivalConfirmationSpec? ConfirmationFor(SurvivalTransitionKind kind, Func<string, string>? resolveText = null)
    {
        if (kind == SurvivalTransitionKind.EnterSurvival)
        {
            return new SurvivalConfirmationSpec(
                string.Empty,
                ResolveText(EnterConfirmKey, EnterFallbackBody, resolveText),
                ResolveText(YesKey, YesFallback, resolveText),
                ResolveText(NoKey, NoFallback, resolveText));
        }
        if (kind == SurvivalTransitionKind.ExitSurvival)
        {
            return new SurvivalConfirmationSpec(
                string.Empty,
                ResolveText(ExitConfirmKey, ExitFallbackBody, resolveText),
                ResolveText(YesKey, YesFallback, resolveText),
                ResolveText(NoKey, NoFallback, resolveText));
        }
        return null;
    }

    public static bool ShouldLockOutOnExit(SurvivalTransitionKind kind, bool confirmed) =>
        kind == SurvivalTransitionKind.ExitSurvival && confirmed;

    public static string ResolveText(string key, string fallback, Func<string, string>? resolveText)
    {
        if (resolveText is null)
            return fallback;
        var resolved = resolveText(key);
        if (string.IsNullOrWhiteSpace(resolved) || string.Equals(resolved, key, StringComparison.Ordinal))
            return fallback;
        return resolved;
    }
}
}
