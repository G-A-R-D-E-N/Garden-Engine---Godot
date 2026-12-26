namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Globalization;
using OpenCommonwealth.Services.Ui.Hud;

public enum HudNotificationSlot
{
    Message,
    Quest,
    Discovery,
    Objective,
    Tutorial,
}

public static class HudNotificationsArt
{
    public const string Notifications = HudArt.Notifications;
    public const string Experience = HudArt.Experience;
    public const string Messages = HudArt.Messages;
    public const string QuestUpdates = Notifications + "/QuestUpdates_mc";
    public const string QuestVaultBoy = Notifications + "/QuestVaultBoy_mc";
    public const string ObjectiveUpdates = Notifications + "/ObjectiveUpdates_mc";
    public const string TutorialText = Notifications + "/TutorialText_mc";
    public const string PromptMessage = Notifications + "/PromptMessageHolder_mc";

    public const double ObjectiveWidth = 344;
    public const double ObjectivePitch = 32;
    public const int ObjectiveFontSize = 20;
    public const double ObjectiveCharWidth = 0.45 * ObjectiveFontSize * SwfTextScale.Factor;
    public const double ObjectiveXpOffsetY = 65;
    public const int MaxObjectives = 4;

    private static readonly string[] ExperiencePartPaths =
    {
        Experience,
        Experience + "/LevelUPBar",
        Experience + "/LevelUpBracket",
        Experience + "/NumberText",
        Experience + "/PlusSign",
        Experience + "/xptext",
    };

    private static readonly string[] QuestUpdatePartPaths =
    {
        QuestUpdates,
        QuestUpdates + "/UpdateType_tf",
        QuestUpdates + "/QuestName_tf",
    };

    private static readonly string[] TutorialPartPaths =
    {
        TutorialText,
        TutorialText + "/TutorialText_tf",
        TutorialText + "/TutorialHeads_mc",
    };

    private static readonly (string Prefix, string Header)[] QuestPrefixes =
    {
        ("Started:", "STARTED:"),
        ("Completed:", "COMPLETED:"),
        ("Failed:", "FAILED:"),
    };

    public static HudNotificationSlot Classify(ToastView toast)
    {
        if (toast.IsHelp)
            return HudNotificationSlot.Tutorial;
        if (toast.Kind == ToastKind.Discovery)
            return HudNotificationSlot.Discovery;
        if (toast.Kind == ToastKind.Objective)
            return HudNotificationSlot.Objective;
        if (toast.Kind == ToastKind.Quest)
            return HasQuestPrefix(toast.Text) ? HudNotificationSlot.Quest : HudNotificationSlot.Objective;
        return HudNotificationSlot.Message;
    }

    public static (string UpdateType, string Title) ParseQuestBanner(ToastView toast)
    {
        var text = toast.DisplayText.Trim();
        if (toast.Kind == ToastKind.Discovery)
            return ("DISCOVERED", StripDiscoveryPrefix(text).ToUpperInvariant());
        foreach (var (prefix, header) in QuestPrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return (header, text[prefix.Length..].Trim().ToUpperInvariant());
        }
        return ("", text.ToUpperInvariant());
    }

    public static int ObjectiveLines(string text) => HudArt.WrapLines(text, ObjectiveWidth, ObjectiveCharWidth);

    private static string StripDiscoveryPrefix(string text)
    {
        if (text.StartsWith("Discovered:", StringComparison.OrdinalIgnoreCase))
            return text["Discovered:".Length..].Trim();
        if (text.StartsWith("Discovered ", StringComparison.OrdinalIgnoreCase))
            return text["Discovered ".Length..].Trim();
        return text;
    }

    public static double BannerAlpha(ToastView toast) =>
        double.IsFinite(toast.Alpha) ? Math.Clamp(toast.Alpha, 0, 1) : 0;

    private struct NotificationBuckets
    {
        public ToastView? Quest;
        public ToastView? Tutorial;
        public List<ToastView> Objectives;
        public List<ToastView> Messages;
    }

    public static void Add(SwfBindings b, HudState s)
    {
        var xp = s.Experience;
        var toasts = s.Toasts?.Visible ?? Array.Empty<ToastView>();
        var showXp = xp.Active && !s.CharGenLimited;
        var prompt = s.PromptMessage?.Trim() ?? "";
        if (s.ToastsOverMenu || !s.IsShown(HudElement.Toasts) || (!showXp && toasts.Count == 0 && prompt.Length == 0))
        {
            HideAll(b);
            return;
        }
        b.Show.Add(Notifications);
        AddPrompt(b, prompt);
        AddExperience(b, xp, showXp);
        var buckets = new NotificationBuckets
        {
            Objectives = new List<ToastView>(),
            Messages = new List<ToastView>(),
        };
        for (var i = 0; i < toasts.Count; i++)
            RouteToast(toasts[i], s.Settings.TutorialHints, ref buckets);
        AddQuestBanner(b, buckets.Quest);
        AddObjectives(b, buckets.Objectives, showXp);
        AddTutorial(b, buckets.Tutorial);
        AddMessages(b, buckets.Messages);
    }

    private static bool HasQuestPrefix(string text)
    {
        var trimmed = text.AsSpan().TrimStart();
        foreach (var (prefix, _) in QuestPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void RouteToast(ToastView toast, bool tutorialHints, ref NotificationBuckets buckets)
    {
        switch (Classify(toast))
        {
            case HudNotificationSlot.Quest:
            case HudNotificationSlot.Discovery:
                if (buckets.Quest is null)
                    buckets.Quest = toast;
                else
                    buckets.Messages.Add(toast);
                break;
            case HudNotificationSlot.Objective:
                if (buckets.Objectives.Count < MaxObjectives)
                    buckets.Objectives.Add(toast);
                else
                    buckets.Messages.Add(toast);
                break;
            case HudNotificationSlot.Tutorial:
                if (!tutorialHints)
                    break;
                if (buckets.Tutorial is null)
                    buckets.Tutorial = toast;
                else
                    buckets.Messages.Add(toast);
                break;
            default:
                buckets.Messages.Add(toast);
                break;
        }
    }

    private static void HideAll(SwfBindings b)
    {
        b.Hide.Add(Notifications);
        b.Hide.Add(QuestUpdates);
        b.Hide.Add(QuestVaultBoy);
        b.Hide.Add(ObjectiveUpdates);
        b.Hide.Add(TutorialText);
        b.Hide.Add(Messages);
        b.Hide.Add(PromptMessage);
    }

    private static void AddPrompt(SwfBindings b, string prompt)
    {
        if (prompt.Length == 0)
        {
            b.Hide.Add(PromptMessage);
            return;
        }
        b.Show.Add(PromptMessage);
        var lines = HudArt.ToastLines(prompt);
        b.Sprites.Add(new SwfSprite("", PromptMessage, 0, 0, 1,
            new SwfSpriteText(prompt, 0, 0, HudArt.ToastWidth, lines * HudArt.ToastPitch + 2, HudArt.ToastFontSize, false, Align: SwfAlign.Left, Wrap: true)));
    }

    private static void AddExperience(SwfBindings b, HudExperience xp, bool showXp)
    {
        if (!showXp)
        {
            b.Hide.Add(Experience);
            return;
        }
        for (int i = 0; i < ExperiencePartPaths.Length; i++)
            b.Show.Add(ExperiencePartPaths[i]);
        b.Alpha[Experience] = xp.Alpha;
        b.Text[Experience + "/NumberText"] = xp.LastGain.ToString(CultureInfo.InvariantCulture);
        b.FillX[Experience + "/LevelUPBar/MeterBarInternal_mc"] = xp.Progress;
        if (xp.LevelUp)
        {
            b.Show.Add(Experience + "/LeveUpTextClip");
            b.Text[Experience + "/LeveUpTextClip/textField"] = "LEVEL " + xp.Level.ToString(CultureInfo.InvariantCulture);
        }
        else
            b.Hide.Add(Experience + "/LeveUpTextClip");
    }

    private static void AddQuestBanner(SwfBindings b, ToastView? banner)
    {
        if (banner is not { } toast)
        {
            b.Hide.Add(QuestUpdates);
            b.Hide.Add(QuestVaultBoy);
            return;
        }
        var alpha = BannerAlpha(toast);
        var (updateType, title) = ParseQuestBanner(toast);
        for (int i = 0; i < QuestUpdatePartPaths.Length; i++)
            b.Show.Add(QuestUpdatePartPaths[i]);
        b.Alpha[QuestUpdates] = alpha;
        b.Text[QuestUpdates + "/UpdateType_tf"] = updateType;
        b.Text[QuestUpdates + "/QuestName_tf"] = title;
        if (Classify(toast) == HudNotificationSlot.Quest)
        {
            b.Show.Add(QuestVaultBoy);
            b.Alpha[QuestVaultBoy] = alpha;
        }
        else
            b.Hide.Add(QuestVaultBoy);
    }

    private static void AddObjectives(SwfBindings b, List<ToastView> objectives, bool showXp)
    {
        if (objectives.Count == 0)
        {
            b.Hide.Add(ObjectiveUpdates);
            return;
        }
        b.Show.Add(ObjectiveUpdates);
        if (showXp)
            b.Place[ObjectiveUpdates] = new SwfPlace(1, 0, ObjectiveXpOffsetY);
        var row = 0.0;
        for (var i = 0; i < objectives.Count; i++)
        {
            var toast = objectives[i];
            var text = toast.DisplayText;
            var lines = ObjectiveLines(text);
            b.Sprites.Add(new SwfSprite("", ObjectiveUpdates, 0, row, BannerAlpha(toast),
                new SwfSpriteText(text, 0, 0, ObjectiveWidth, lines * ObjectivePitch + 2, ObjectiveFontSize, false, Align: SwfAlign.Left, Wrap: true)));
            row += lines * ObjectivePitch;
        }
    }

    private static void AddTutorial(SwfBindings b, ToastView? banner)
    {
        if (banner is not { } toast)
        {
            b.Hide.Add(TutorialText);
            return;
        }
        for (int i = 0; i < TutorialPartPaths.Length; i++)
            b.Show.Add(TutorialPartPaths[i]);
        b.Alpha[TutorialText] = BannerAlpha(toast);
        b.Text[TutorialText + "/TutorialText_tf"] = toast.DisplayText;
    }

    private static void AddMessages(SwfBindings b, List<ToastView> messages)
    {
        if (messages.Count == 0)
        {
            b.Hide.Add(Messages);
            return;
        }
        b.Show.Add(Messages);
        var row = 0.0;
        for (var i = 0; i < messages.Count; i++)
        {
            var text = messages[i].DisplayText;
            var lines = HudArt.ToastLines(text);
            b.Sprites.Add(new SwfSprite("", Messages, 0, row, BannerAlpha(messages[i]),
                new SwfSpriteText(text, 0, 0, HudArt.ToastWidth, lines * HudArt.ToastPitch + 2, HudArt.ToastFontSize, false, Align: SwfAlign.Left, Wrap: true)));
            row += lines * HudArt.ToastPitch;
        }
    }
}
}
