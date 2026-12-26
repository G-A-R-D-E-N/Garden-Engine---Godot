using System;

namespace OpenCommonwealth.Services.Interaction;

public enum CompanionOrderKind
{
    None,
    Move,
    Stay,
    Attack,
    Inspect,
    Fetch,
    Lockpick,
    Hack,
}

public sealed record CompanionCommandTargetFacts(
    string? RefKey,
    bool IsGround,
    bool IsEnemy,
    bool IsContainer,
    bool IsLooseItem,
    bool IsLockedDoorOrSafe,
    bool IsTerminal,
    bool IsCompanionSelf);

public sealed record CompanionOrder(
    CompanionOrderKind Kind,
    string CompanionRefKey,
    string? TargetRefKey,
    float X,
    float Y,
    float Z,
    string Label);

public static class CompanionCommandClassifier
{
    public static (CompanionOrderKind Kind, string Prompt) Classify(CompanionCommandTargetFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.IsCompanionSelf) return (CompanionOrderKind.Stay, "Stay");
        if (facts.IsEnemy) return (CompanionOrderKind.Attack, "Attack");
        if (facts.IsTerminal) return (CompanionOrderKind.Hack, "Hack");
        if (facts.IsLockedDoorOrSafe) return (CompanionOrderKind.Lockpick, "Lockpick");
        if (facts.IsLooseItem) return (CompanionOrderKind.Fetch, "Fetch");
        if (facts.IsContainer) return (CompanionOrderKind.Inspect, "Inspect");
        if (facts.IsGround) return (CompanionOrderKind.Move, "Go");
        return (CompanionOrderKind.None, string.Empty);
    }
}

public sealed class CompanionCommandSession
{
    public static CompanionCommandSession Current { get; } = new();

    public string? ActiveCompanionRefKey { get; private set; }

    public bool IsActive => !string.IsNullOrEmpty(ActiveCompanionRefKey);

    public CompanionOrder? LastOrder { get; private set; }

    public event Action<CompanionOrder>? OrderIssued;

    public bool Enter(string companionRefKey)
    {
        if (string.IsNullOrWhiteSpace(companionRefKey)) return false;
        ActiveCompanionRefKey = companionRefKey;
        return true;
    }

    public void Cancel() => ActiveCompanionRefKey = null;

    public void Clear()
    {
        ActiveCompanionRefKey = null;
        LastOrder = null;
    }

    public CompanionOrder? Issue(CompanionCommandTargetFacts target, float x, float y, float z)
    {
        if (ActiveCompanionRefKey is not { } companionRefKey) return null;
        var (kind, prompt) = CompanionCommandClassifier.Classify(target);
        if (kind == CompanionOrderKind.None) return null;
        var order = new CompanionOrder(kind, companionRefKey, target.RefKey, x, y, z, prompt);
        LastOrder = order;
        ActiveCompanionRefKey = null;
        OrderIssued?.Invoke(order);
        return order;
    }
}

public static class CompanionCommandRules
{
    public static (bool Allowed, string Message) EvaluateLockpick(
        bool isDogmeat,
        bool isLocked,
        bool hasBobbyPin,
        int lockLevelTier,
        double lockpickSkill)
    {
        if (isDogmeat) return (false, "Dogmeat cannot pick locks.");
        if (!isLocked) return (false, "Target is already unlocked.");
        if (!hasBobbyPin) return (false, "Companion needs a bobby pin to pick this lock.");
        var required = lockLevelTier switch
        {
            >= 3 => 100.0,
            2 => 75.0,
            1 => 50.0,
            _ => 0.0,
        };
        if (lockpickSkill < required) return (false, "This lock is too complex for your companion.");
        return (true, "Companion unlocked the target.");
    }

    public static (bool Allowed, string Message) EvaluateHack(bool isDogmeat, bool isLocked)
    {
        if (isDogmeat) return (false, "Dogmeat cannot hack terminals.");
        if (!isLocked) return (false, "Terminal is already unlocked.");
        return (true, "Companion hacked the terminal.");
    }
}
