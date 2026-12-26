namespace OpenCommonwealth.Core;

public enum FactionStance { Neutral, Friend, Ally, Enemy }

public sealed class FactionStances
{
    private readonly Dictionary<(string From, string To), FactionStance> _rows = new();
    private int _version;

    public static FactionStances Current { get; } = new();

    public int Version => Volatile.Read(ref _version);

    public bool IsEmpty { get { lock (_rows) return _rows.Count == 0; } }

    public void Set(string from, string to, FactionStance stance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        ArgumentException.ThrowIfNullOrWhiteSpace(to);
        lock (_rows) _rows[Key(from, to)] = stance;
        Interlocked.Increment(ref _version);
    }

    public bool Remove(string from, string to)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) return false;
        bool removed;
        lock (_rows) removed = _rows.Remove(Key(from, to));
        if (removed) Interlocked.Increment(ref _version);
        return removed;
    }

    /* ponytail: any scripted pair outranks every record relation of the two actors; merge per pair if Radicle ever exposes its modifiers. */
    public FactionStance? Strongest(IEnumerable<string> from, IReadOnlyCollection<string> to)
    {
        lock (_rows)
        {
            FactionStance? strongest = null;
            if (_rows.Count == 0) return strongest;
            foreach (var actor in from)
                foreach (var target in to)
                    if (_rows.TryGetValue(Key(actor, target), out var stance) && (strongest is null || stance > strongest)) strongest = stance;
            return strongest;
        }
    }

    public IReadOnlyList<(string From, string To, FactionStance Stance)> Rows()
    {
        lock (_rows)
            return _rows.Select(row => (row.Key.From, row.Key.To, row.Value))
                .OrderBy(row => row.From, StringComparer.Ordinal).ThenBy(row => row.To, StringComparer.Ordinal).ToList();
    }

    public void Replace(IEnumerable<(string From, string To, FactionStance Stance)> rows)
    {
        lock (_rows)
        {
            _rows.Clear();
            foreach (var (from, to, stance) in rows) _rows[Key(from, to)] = stance;
        }
        Interlocked.Increment(ref _version);
    }

    public void Clear() => Replace([]);

    private static (string, string) Key(string from, string to) => (Canonical(from), Canonical(to));

    private static string Canonical(string form) => (EngineFormKey.TryParse(form, out var key) ? key.ToString() : form.Trim()).ToUpperInvariant();
}
