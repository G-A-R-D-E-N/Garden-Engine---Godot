namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using System.Linq;
using InteropScriptSet = Radicle.Interop.ScriptSet;

public sealed class OpenedScriptSet : IDisposable
{
    private readonly InteropScriptSet _set;

    private OpenedScriptSet(InteropScriptSet set, IReadOnlyList<(string Name, ScriptSourceCandidate Winner, int Replaced)> winners,
        IReadOnlyList<string> unavailable, IReadOnlyList<string> archives)
    {
        _set = set;
        Winners = winners;
        Unavailable = unavailable;
        Archives = archives;
    }

    public IReadOnlyList<string> Archives { get; }

    public IReadOnlyList<(string Name, ScriptSourceCandidate Winner, int Replaced)> Winners { get; }

    public IReadOnlyList<string> Unavailable { get; }

    public static OpenedScriptSet Open(IReadOnlyList<string> dataRoots, IReadOnlyList<string> archives)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);
        ArgumentNullException.ThrowIfNull(archives);
        var set = InteropScriptSet.Open(dataRoots.Reverse(), archives, Radicle.Interop.ArchiveFailurePolicy.Skip);
        try
        {
            var skipped = set.Failures.Select(failure => failure.ArchiveIndex).ToHashSet();
            var opened = Enumerable.Range(0, archives.Count).Where(index => !skipped.Contains(index)).ToArray();
            var winners = new List<(string, ScriptSourceCandidate, int)>(set.Count);
            for (var index = 0; index < set.Count; index++)
            {
                var wanted = index;
                var winner = set.Winner(wanted);
                var loose = winner.Origin == Radicle.Interop.Native.AssetOrigin.Loose;
                winners.Add((winner.Name, new ScriptSourceCandidate(winner.Name,
                    loose ? ScriptSourceKind.Loose : ScriptSourceKind.Archive, winner.Container,
                    loose ? winner.LoadIndex : opened[winner.LoadIndex], (long)winner.Size, () => set.Read(wanted)),
                    winner.Replaced));
            }

            var unavailable = set.Failures
                .Select(failure => $"{failure.Path}: Radicle could not open the archive: {failure.Message}").ToArray();
            return new OpenedScriptSet(set, winners, unavailable, archives);
        }
        catch
        {
            set.Dispose();
            throw;
        }
    }

    public void Dispose() => _set.Dispose();
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using InteropScriptSet = Radicle.Interop.ScriptSet;

public enum ScriptSourceKind
{
    Archive = 0,

    Loose = 1,
}

public sealed record ScriptSourceCandidate(
    string Name,
    ScriptSourceKind Kind,
    string ContainerPath,
    int LoadIndex,
    long ByteSize,
    Func<byte[]> Read);

public sealed class LooseScriptSource : IDisposable
{
    public const string ScriptsFolderName = "Scripts";

    private readonly List<InteropScriptSet> _sets = new();
    private readonly List<ScriptSourceCandidate> _candidates = new();

    private LooseScriptSource()
    {
    }

    public IReadOnlyList<ScriptSourceCandidate> Candidates => _candidates;

    public static LooseScriptSource Open(IEnumerable<(string DataRoot, int LoadIndex)> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var batch = new LooseScriptSource();
        try
        {
            foreach (var (dataRoot, loadIndex) in roots)
            {
                var set = InteropScriptSet.Open(new[] { dataRoot }, Array.Empty<string>());
                batch._sets.Add(set);
                for (var index = 0; index < set.Count; index++)
                {
                    var wanted = index;
                    var winner = set.Winner(wanted);
                    batch._candidates.Add(new ScriptSourceCandidate(winner.Name, ScriptSourceKind.Loose,
                        winner.Container, loadIndex, (long)winner.Size, () => set.Read(wanted)));
                }
            }
        }
        catch
        {
            batch.Dispose();
            throw;
        }
        return batch;
    }

    public void Dispose()
    {
        foreach (var set in _sets)
        {
            set.Dispose();
        }
        _sets.Clear();
    }
}
}
