namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;

public readonly record struct ProtectedAlias(int Alias, bool Essential);

public static class QuestAliasProtection
{
    // True: a running or stopping quest holds the reference in an essential alias. False: only in protected ones. Null: neither.
    public static bool? EssentialOf(QuestAliasResolver aliases, IEnumerable<string> heldQuests, Func<string, IReadOnlyList<ProtectedAlias>> protectedAliases, string refKey)
    {
        bool? held = null;
        foreach (var quest in heldQuests)
            foreach (var (alias, essential) in protectedAliases(quest))
            {
                if (!FormKeyComparer.Instance.Equals(aliases.Inspect(quest, alias) ?? "", refKey)
                    && !aliases.Members(quest, alias).Contains(refKey, FormKeyComparer.Instance)) continue;
                if (essential) return true;
                held = false;
            }
        return held;
    }
}
}
