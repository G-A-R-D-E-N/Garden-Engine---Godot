using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services;

public enum PromptLock { None, Locked, Pickable, HasKey }

public readonly record struct ActivationPromptText(string Target, string Verb, string Icon = "", string Notice = "");

public sealed record ActivationPromptContext(
    string BaseType = "", int Count = 0, PromptLock Lock = PromptLock.None, bool? DoorOpen = null,
    bool PowerArmorFrame = false, bool Stolen = false, bool Vendor = false, string? ActivateText = null, NpcPromptKind NpcPrompt = NpcPromptKind.Talk,
    string? DoorOpenText = null, string? DoorCloseText = null,
    bool Empty = false, string? EmptyText = null, string? StealText = null);

public static class ActivationPrompt
{
    public static ActivationPromptText For(IReadOnlyCollection<string> groups, string? baseName, string fallbackName, FurnitureUse furniture) =>
        For(groups, baseName, fallbackName, furniture, new ActivationPromptContext()) ?? default;

    // Invariant: these are the groups CellCompiler.InteractiveGroup and PlacedGroups assign to references the player can act on; anything else (statics, lights, decor) is not offered.
    public static readonly IReadOnlyList<string> OfferedGroups = new[] { "furniture", "containers", "doors", "teleport_doors", "actors", "terminals", "activators", "flora" };

    public static bool Offers(IReadOnlyCollection<string> groups, string? baseType) =>
        baseType == Interaction.FloraProduce.BaseType
        || (baseType != null && Interaction.ItemPickup.ItemBaseTypes.Contains(baseType)) || OfferedGroups.Any(groups.Contains);

    private static string Or(string? text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

    public static ActivationPromptText? For(IReadOnlyCollection<string> groups, string? baseName, string fallbackName, FurnitureUse furniture, ActivationPromptContext context)
    {
        if (!Offers(groups, context.BaseType)) return null;
        var name = string.IsNullOrWhiteSpace(baseName) ? fallbackName : baseName;
        if (DirectPrompt(groups, name, context) is { } direct) return direct;
        if (groups.Contains("actors") && context.NpcPrompt != NpcPromptKind.Talk)
            return NpcPrompt(name, context.NpcPrompt);

        var (verb, icon) = ActionFor(groups, furniture, context);
        if (groups.Contains("containers") && context.Stolen) (verb, icon) = (Or(context.StealText, GameText.Of("sSteal", "Steal")), "steal");
        if (groups.Contains("containers") && context.Empty && context.Lock == PromptLock.None) name = $"{name} ({Or(context.EmptyText, GameText.Of("sEmpty", "Empty"))})";

        return IsLockable(groups) ? ApplyLock(name, verb, icon, context.Lock) : new(name, verb, icon);
    }

    private static ActivationPromptText? DirectPrompt(IReadOnlyCollection<string> groups, string name, ActivationPromptContext context)
    {
        if (Interaction.ItemPickup.ItemBaseTypes.Contains(context.BaseType))
            return new(context.Count > 1 ? $"{name} ({context.Count})" : name, context.Stolen ? GameText.Of("sSteal", "Steal") : GameText.Of("sTake", "Take"), context.Stolen ? "steal" : "take");
        if (Interaction.FloraProduce.IsPlant(context.BaseType, groups))
            return context.Stolen ? new(name, Or(context.StealText, GameText.Of("sSteal", "Steal")), "steal") : new(name, Or(context.ActivateText, "Harvest"), "take");
        if (groups.Contains("furniture") && context.PowerArmorFrame)
            return new(name, GameText.Of("sHUDCommandEnter", "Enter"), "power_armor");
        return null;
    }

    private static ActivationPromptText? NpcPrompt(string name, NpcPromptKind kind) => kind switch
    {
        NpcPromptKind.Search => new(name, GameText.Of("sSearch", "Search"), "search"),
        NpcPromptKind.SearchEmpty => new(name, GameText.Of("sSearch", "Search"), "search", GameText.Of("sEmpty", "Empty")),
        NpcPromptKind.Pickpocket => new(name, GameText.Of("sPickpocket", "Pickpocket"), "pickpocket"),
        _ => null,
    };

    private static (string Verb, string Icon) ActionFor(IReadOnlyCollection<string> groups, FurnitureUse furniture, ActivationPromptContext context)
    {
        if (groups.Contains("furniture")) return FurnitureAction(furniture);
        if (groups.Contains("containers")) return (GameText.Of("sSearch", "Search"), "search");
        if (groups.Contains("doors") || groups.Contains("teleport_doors"))
            return context.DoorOpen == true
                ? (Or(context.DoorCloseText, GameText.Of("sClose", "Close")), "close")
                : (Or(context.DoorOpenText, GameText.Of("sOpen", "Open")), "open");
        if (groups.Contains("actors")) return context.Vendor ? ("Trade", "trade") : (GameText.Of("sTalk", "Talk"), "talk");
        if (groups.Contains("terminals")) return (GameText.Of("sUse", "Use"), "use");
        return (Or(context.ActivateText, GameText.Of("sActivate", "Activate")), "use");
    }

    private static (string Verb, string Icon) FurnitureAction(FurnitureUse furniture) => furniture switch
    {
        FurnitureUse.Sit => (GameText.Of("sSit", "Sit"), "sit"),
        FurnitureUse.Lay => ("Lie down", "lie"),
        FurnitureUse.Lean => ("Lean", "lean"),
        FurnitureUse.Workbench => (GameText.Of("sUse", "Use"), "workbench"),
        _ => (GameText.Of("sUse", "Use"), "use"),
    };

    private static bool IsLockable(IReadOnlyCollection<string> groups) =>
        groups.Contains("doors") || groups.Contains("teleport_doors") || groups.Contains("containers");

    private static ActivationPromptText ApplyLock(string name, string verb, string icon, PromptLock promptLock) => promptLock switch
    {
        PromptLock.HasKey => new(name, GameText.Of("sUnlock", "Unlock"), "key"),
        PromptLock.Pickable => new(name, verb, "lock", GameText.Of("sLocked", "Locked")),
        PromptLock.Locked => new(name, verb, "lock", $"{GameText.Of("sLocked", "Locked")} - {GameText.Of("sLockLevelNameImpossible", "needs a key")}"),
        _ => new(name, verb, icon),
    };
}

public static class ActivationNotice
{
    public const string Blocked = "You can't do that right now.";
    public const string Refused = "It won't open.";

    public static string ForBlocked(bool hidesText) => hidesText ? "" : Blocked;
}

public static class ActivationHold
{
    public const double MinShowSeconds = 0.15;

    public static double Progress(double heldSeconds, double thresholdSeconds, bool canHold)
    {
        if (!canHold || thresholdSeconds <= 0 || !double.IsFinite(heldSeconds) || heldSeconds < MinShowSeconds) return 0;
        return Math.Clamp(heldSeconds / thresholdSeconds, 0, 1);
    }
}
