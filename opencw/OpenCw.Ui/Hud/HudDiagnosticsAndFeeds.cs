using System.Collections.Generic;
using System.Globalization;
using System;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Ui.Hud;

public sealed class LiveDiagnosticsModel
{
    public bool Visible { get; private set; }

    public bool Toggle(bool pressed, bool echo, bool f3)
    {
        if (!pressed || echo || !f3) return false;
        Visible = !Visible;
        return true;
    }

    public static string Format(string? failure, int questCount, int queued, IEnumerable<string> quests, int sceneCount, IEnumerable<string> scenes, IEnumerable<string> trace, IEnumerable<string>? emptyAliases = null)
    {
        var text = new System.Text.StringBuilder("Live quest / scene diagnostics (~)\n");
        if (failure is not null) return text.Append(failure).ToString();
        text.AppendLine($"Quests: {questCount}  Queued fragments: {queued}");
        foreach (var quest in System.Linq.Enumerable.Take(quests, 12)) text.AppendLine(quest);
        if (emptyAliases is not null)
            foreach (var alias in System.Linq.Enumerable.Take(emptyAliases, 12)) text.AppendLine($"[EMPTY ALIAS] {alias}");
        text.AppendLine($"Scenes: {sceneCount}");
        foreach (var scene in System.Linq.Enumerable.Take(scenes, 8)) text.AppendLine(scene);
        foreach (var entry in System.Linq.Enumerable.TakeLast(trace, 4)) text.AppendLine(entry);
        return text.ToString();
    }
}

public sealed class CharGenHudSuppression
{
    private HudState? _hud;
    private int? _hideToken;

    public bool InCharGen { get; private set; }
    public int HudMode { get; private set; }
    public bool MenuOpen { get; private set; }
    public bool IsSuppressed => MenuOpen || HudMode == 3 || InCharGen && HudMode == 0;

    public void Attach(HudState? hud)
    {
        if (!ReferenceEquals(_hud, hud))
        {
            ReleaseToken();
            if (_hud is not null)
            {
                _hud.CharGenHudMode = 0;
                _hud.ToastsOverMenu = false;
            }
            _hud = hud;
        }
        Sync();
    }

    public void SetInCharGen(bool active)
    {
        InCharGen = active;
        Sync();
    }

    public void SetHudMode(int mode)
    {
        HudMode = mode is 1 or 2 or 3 ? mode : 0;
        Sync();
    }

    public void SetMenuOpen(bool open)
    {
        MenuOpen = open;
        Sync();
    }

    public void Reset()
    {
        InCharGen = false;
        HudMode = 0;
        MenuOpen = false;
        Sync();
    }

    private void Sync()
    {
        if (_hud is null) return;
        _hud.CharGenHudMode = HudMode;
        _hud.ToastsOverMenu = MenuOpen && HudMode != 3;
        if (IsSuppressed)
        {
            _hideToken ??= _hud.PushHidden();
            return;
        }
        ReleaseToken();
    }

    private void ReleaseToken()
    {
        if (_hud is not null && _hideToken is { } token)
            _hud.PopHidden(token);
        _hideToken = null;
    }
}

public sealed class HudVitalsFeed
{
    private bool _attached;

    public void Reset() => _attached = false;

    public void Push(HudState state, PlayerVitals? vitals)
    {
        if (vitals is null)
        {
            _attached = false;
            return;
        }
        if (!_attached)
        {
            _attached = true;
            state.Settings.SetEnabled(HudElement.Health, true);
        }
        state.SetHealth(vitals.Health, vitals.EffectiveMaxHealth);
        state.Instruments.SetRadiation(vitals.RadiatedFraction);
    }
}

public static class HudQuestToastPolicy
{
    public const int NoneQuestType = 0;
    public const int UnknownQuestType = -1;

    private static readonly string[] InternalMarkers =
    [
        "shared lines",
        "freeform master",
        "master quest",
        "default player",
        "rumor line",
        "refaction",
        "dialogue ",
        "radiant ",
        "workshopparent",
        "companions ",
    ];

    public static bool IsPlayerFacingName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var trimmed = name.Trim();
        if (trimmed.Contains(':')
            || trimmed.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("_esm", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("_esp", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith("_esl", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var marker in InternalMarkers)
        {
            if (trimmed.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    public static bool TryParseQuestType(string? raw, long? noneSchemaValue, out int questType)
    {
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            questType = UnknownQuestType;
            return false;
        }
        questType = noneSchemaValue.HasValue && parsed == noneSchemaValue.Value ? NoneQuestType : parsed;
        return true;
    }

    public static bool ShouldToastStarted(string? name, bool duringStartup, bool startGameEnabled, bool hasObjectives = true, int questType = UnknownQuestType) =>
        !duringStartup && !startGameEnabled && (questType != NoneQuestType || hasObjectives) && IsPlayerFacingName(name);

    public static bool ShouldToastCompleted(string? name, bool startGameEnabled, bool objectiveDisplayed, bool hasObjectives = true, int questType = UnknownQuestType) =>
        (!startGameEnabled || objectiveDisplayed) && (questType != NoneQuestType || hasObjectives) && IsPlayerFacingName(name);
}
