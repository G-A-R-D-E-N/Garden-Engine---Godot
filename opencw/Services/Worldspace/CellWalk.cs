namespace OpenCommonwealth.Services.Worldspace;

public static class CellWalk
{
    public readonly record struct Item(
        bool IsNode3D,
        bool HasScene,
        bool IsDecal,
        bool IsBed,
        bool Shelterable,
        string? FormKey,
        bool FormKeyHidden,
        bool BaseGameWater);

    public readonly record struct Step(
        bool HideWater,
        bool Shelter,
        bool Loosen,
        bool MovePlayer,
        bool Descend,
        string? ChildParentFormKey,
        bool WaterDone);

    public static Step Plan(Item item, string? parentFormKey, bool waterDone)
    {
        if (!item.IsNode3D) return new Step(false, false, false, false, true, parentFormKey, waterDone);

        bool hideWater = false, done = waterDone;
        if (!waterDone)
        {
            if (item.FormKeyHidden) (hideWater, done) = (true, true);
            else if (item.HasScene && item.BaseGameWater) hideWater = true;
        }

        string? childParent = item.FormKey ?? parentFormKey;
        if (item.HasScene) return new Step(hideWater, item.Shelterable, !item.IsBed, true, true, childParent, done);
        if (item.IsDecal) return new Step(hideWater, false, true, false, false, parentFormKey, done);
        return new Step(hideWater, false, false, false, true, childParent, done);
    }
}
