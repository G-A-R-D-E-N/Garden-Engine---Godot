namespace OpenCommonwealth.Services.Combat;

public static class NpcGroupAlertRules
{
    public static bool Joins(int assistance, bool allyOfSource, bool friendOfSource, bool allyOrFriendOfTarget, bool inSight) =>
        inSight && !allyOrFriendOfTarget && (allyOfSource && assistance >= 1 || friendOfSource && assistance >= 2);
}
