#if TOOLS
using System;
using Godot;

namespace OpenCommonwealth.Addons.HkxImporter;

internal static class MainThreadCall
{
    internal static void Run(Action work) => Run<bool>(() => { work(); return true; });

    internal static T Run<T>(Func<T> work)
    {
        var done = new System.Threading.Tasks.TaskCompletionSource<T>();
        Callable.From(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception failure) { done.SetException(failure); }
        }).CallDeferred();
        return done.Task.GetAwaiter().GetResult();
    }
}
#endif
