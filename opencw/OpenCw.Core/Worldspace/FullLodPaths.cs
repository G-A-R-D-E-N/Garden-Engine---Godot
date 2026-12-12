namespace OpenCommonwealth.Services.Worldspace;

public enum FullLodStep { Inflight, Request, Wait }

public static class FullLodPaths
{
    public static bool Pending(int inflightRequests) => inflightRequests > 0;

    public static bool ReclaimInflight(string path, IList<string> orphanLoads, ICollection<string> abandoned)
    {
        int i = orphanLoads.IndexOf(path);
        if (i >= 0)
        {
            orphanLoads.RemoveAt(i);
            return true;
        }
        return abandoned.Remove(path);
    }

    public static FullLodStep Admit(bool reclaimed, bool statusInvalid) =>
        reclaimed ? FullLodStep.Inflight : statusInvalid ? FullLodStep.Request : FullLodStep.Wait;

    public static void Abandon(IEnumerable<string> paths, ICollection<string> abandoned, IList<string> inflight)
    {
        foreach (var path in paths) abandoned.Add(path);
        inflight.Clear();
    }
}