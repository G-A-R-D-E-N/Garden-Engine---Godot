using System;
using System.Runtime.CompilerServices;

namespace OpenCommonwealth.Services.Navigation;

public static class NavGlobalMapCache
{
    private static readonly ConditionalWeakTable<object, NavGlobalMap> Maps = new();

    public static NavGlobalMap GetOrBuild(object owner, Func<NavGlobalMap> build)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(build);
        return Maps.GetValue(owner, _ => BuildRequired(owner, build));
    }

    public static NavGlobalMap? Find(object? owner) =>
        owner is not null && Maps.TryGetValue(owner, out var map) ? map : null;

    public static bool Remove(object? owner) => owner is not null && Maps.Remove(owner);

    public static void Clear() => Maps.Clear();

    private static NavGlobalMap BuildRequired(object owner, Func<NavGlobalMap> build) =>
        build() ?? throw new InvalidOperationException($"Global nav map build for {owner.GetType().Name} returned null.");
}
