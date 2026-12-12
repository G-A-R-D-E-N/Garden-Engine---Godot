using System.Collections.Concurrent;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public enum SilentOutcome
{
    NullCallback,
    CosmeticNoop,
}

public sealed class SilentOutcomeLog
{
    private readonly ConcurrentDictionary<(SilentOutcome Kind, string Name), int> _counts = new();

    public void Record(SilentOutcome kind, string name) => _counts.AddOrUpdate((kind, name), 1, (_, count) => count + 1);

    public int Count(SilentOutcome kind) => _counts.Where(entry => entry.Key.Kind == kind).Sum(entry => entry.Value);

    public IReadOnlyList<string> Names(SilentOutcome kind) =>
        _counts.Keys.Where(key => key.Kind == kind).Select(key => key.Name).Order(StringComparer.Ordinal).ToList();
}
