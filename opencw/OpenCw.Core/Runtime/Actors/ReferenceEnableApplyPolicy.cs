namespace OpenCommonwealth.Core;

public enum ReferenceEnableAction
{
    NoChange,
    RestoreOriginal,
    ApplyOverride,
}

public enum CollisionBodyAction
{
    NoChange,
    RestoreSaved,
    SaveAndDisable,
    DisableOnly,
}

public readonly record struct ReferenceEnableSnapshot(
    bool? AppliedOverride,
    bool WasVisible,
    bool WasProcessDisabled,
    bool EnabledByMeta,
    bool HasOwnOverride,
    bool WithOverrides,
    bool IsLight);

public readonly record struct ReferenceEnableDecision(
    ReferenceEnableAction Action,
    bool WantEnabled,
    bool ShouldEvictFurniture,
    bool ShouldSaveOriginals);

public static class ReferenceEnableApplyPolicy
{
    public static ReferenceEnableDecision Decide(ReferenceEnableSnapshot snapshot, bool isFurniture)
    {
        bool compiled = snapshot.EnabledByMeta && (snapshot.WasVisible || !snapshot.WasProcessDisabled);
        bool want = snapshot.HasOwnOverride || snapshot.WithOverrides != snapshot.EnabledByMeta
            ? snapshot.WithOverrides
            : compiled;
        bool evictFurniture = !want && isFurniture;
        if (want == compiled && (!snapshot.IsLight || want))
        {
            return new(
                snapshot.AppliedOverride.HasValue
                    ? ReferenceEnableAction.RestoreOriginal
                    : ReferenceEnableAction.NoChange,
                want,
                evictFurniture,
                ShouldSaveOriginals: false);
        }
        if (snapshot.AppliedOverride is { } previous && previous == want)
        {
            return new(ReferenceEnableAction.NoChange, want, evictFurniture, ShouldSaveOriginals: false);
        }
        return new(
            ReferenceEnableAction.ApplyOverride,
            want,
            evictFurniture,
            ShouldSaveOriginals: !snapshot.AppliedOverride.HasValue);
    }

    public static CollisionBodyAction DecideBodyAction(bool enable, bool hasSavedMasks)
    {
        if (enable)
        {
            return hasSavedMasks ? CollisionBodyAction.RestoreSaved : CollisionBodyAction.NoChange;
        }
        return hasSavedMasks ? CollisionBodyAction.DisableOnly : CollisionBodyAction.SaveAndDisable;
    }

    public static bool CanDeferRegistration(
        bool hasParent,
        bool initiallyDisabled,
        bool hasOverride,
        bool visible,
        bool processDisabled,
        bool hasAppliedMeta) =>
        !hasParent && !initiallyDisabled && !hasOverride && visible && !processDisabled && !hasAppliedMeta;
}
