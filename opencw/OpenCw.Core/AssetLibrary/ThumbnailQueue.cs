using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.AssetLibrary;

public sealed class ThumbnailQueue<T>
{
    private readonly Queue<(T Job, Func<bool> Stale)> _jobs = new();

    public int Count => _jobs.Count;

    public void Enqueue(T job, Func<bool> stale) => _jobs.Enqueue((job, stale));

    public bool TryDequeue(out T job)
    {
        while (_jobs.TryDequeue(out var next))
        {
            if (next.Stale()) continue;
            job = next.Job;
            return true;
        }
        job = default!;
        return false;
    }
}
