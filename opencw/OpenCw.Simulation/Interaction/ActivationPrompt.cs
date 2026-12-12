using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services;

public enum PromptLock { None, Locked, Pickable, HasKey }

public readonly record struct ActivationPromptText(string Target, string Verb, string Icon = "", string Notice = "");

public sealed record ActivationPromptContext(
    string BaseType = "", int Count = 0, PromptLock Lock = PromptLock.None, bool? DoorOpen = null,
    bool PowerArmorFrame = false, bool Stolen = false, bool Vendor = false, string? ActivateText = null, NpcPromptKind NpcPrompt = NpcPromptKind.Talk,
    string? DoorOpenText = null, string? DoorCloseText = null);

public static class ActivationPrompt
{
    public static ActivationPromptText For(IReadOnlyCollection<string> groups, string? baseName, string fallbackName, FurnitureUse furniture) =>
        For(groups, baseName, fallbackName, furniture, new ActivationPromptContext()) ?? default;

    // Invariant: these are the groups CellCompiler.InteractiveGroup and PlacedGroups assign to references the player can act on; anything else (statics, lights, decor) is not offered.
    public static readonly IReadOnlyList<string> OfferedGroups = new[] { "furniture", "containers", "doors", "teleport_doors", "actors", "terminals", "activators" };

    public static bool Offers(IReadOnlyCollection<string> groups, string? baseType) =>
        (baseType != null && Interaction.ItemPickup.ItemBaseTypes.Contains(baseType)) || OfferedGroups.Any(groups.Contains);

    private static string Or(string? text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

    public static ActivationPromptText? For(IReadOnlyCollection<string> groups, string? baseName, string fallbackName, FurnitureUse furniture, ActivationPromptContext context)
    {
        if (!Offers(groups, context.BaseType)) return null;
        var name = string.IsNullOrWhiteSpace(baseName) ? fallbackName : baseName;
        if (Interaction.ItemPickup.ItemBaseTypes.Contains(context.BaseType))
            return new(context.Count > 1 ? $"{name} ({context.Count})" : name, context.Stolen ? "Steal" : "Take", context.Stolen ? "steal" : "take");
        if (groups.Contains("furniture") && context.PowerArmorFrame)
            return new(name, "Enter", "power_armor");
        if (groups.Contains("actors") && context.NpcPrompt != NpcPromptKind.Talk)
            return context.NpcPrompt switch
            {
                NpcPromptKind.Search => new(name, "Search", "search"),
                NpcPromptKind.SearchEmpty => new(name, "Search", "search", "Empty"),
                NpcPromptKind.Pickpocket => new(name, "Pickpocket", "pickpocket"),
                _ => null,
            };

        var (verb, icon) =
            groups.Contains("furniture") ? furniture switch
            {
                FurnitureUse.Sit => ("Sit", "sit"),
                FurnitureUse.Lay => ("Lie down", "lie"),
                FurnitureUse.Lean => ("Lean", "lean"),
                FurnitureUse.Workbench => ("Use", "workbench"),
                _ => ("Use", "use"),
            }
            : groups.Contains("containers") ? ("Search", "search")
            : groups.Contains("doors") || groups.Contains("teleport_doors") ? context.DoorOpen == true ? (Or(context.DoorCloseText, "Close"), "close") : (Or(context.DoorOpenText, "Open"), "open")
            : groups.Contains("actors") ? context.Vendor ? ("Trade", "trade") : ("Talk", "talk")
            : groups.Contains("terminals") ? ("Use", "use")
            : (string.IsNullOrWhiteSpace(context.ActivateText) ? "Activate" : context.ActivateText, "use");

        if (groups.Contains("doors") || groups.Contains("teleport_doors") || groups.Contains("containers"))
            return context.Lock switch
            {
                PromptLock.HasKey => new(name, "Unlock", "key"),
                PromptLock.Pickable => new(name, verb, "lock", "Locked"),
                PromptLock.Locked => new(name, verb, "lock", "Locked - needs a key"),
                _ => new(name, verb, icon),
            };
        return new(name, verb, icon);
    }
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
