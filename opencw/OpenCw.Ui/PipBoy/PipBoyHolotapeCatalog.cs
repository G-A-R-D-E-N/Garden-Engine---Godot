using OpenCommonwealth.Services.Ui.Records;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed record PipBoyHolotapeSources(Func<IRecordReader?> Records, Func<string, IReadOnlyList<string>> CarriedIds, Action<string>? Warn = null)
{
    public PipBoyHolotapeSources(IRecordReader? records, Func<string, IReadOnlyList<string>> carriedIds, Action<string>? warn = null)
        : this(() => records, carriedIds, warn)
    {
    }
}

public sealed class PipBoyHolotapeCatalog
{
    private readonly PipBoyHolotapeSources _sources;

    public PipBoyHolotapeCatalog(PipBoyHolotapeSources sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = sources;
    }

    public IReadOnlyList<PipBoyHolotape> Carried()
    {
        if (_sources.Records() is not { } reader)
            return Array.Empty<PipBoyHolotape>();
        try
        {
            return _sources.CarriedIds("")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(id => ReadSafe(reader, id))
                .OfType<PipBoyHolotape>()
                .OrderBy(tape => tape.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(tape => tape.Id, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Warn($"carried holotapes could not be read: {ex.Message}");
            return Array.Empty<PipBoyHolotape>();
        }
    }

    public PipBoyHolotape? Resolve(string id)
    {
        if (_sources.Records() is not { } reader || string.IsNullOrWhiteSpace(id))
            return null;
        try
        {
            return PipBoyHolotapeDecoder.Read(reader, id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Warn($"holotape {id} could not be read: {ex.Message}");
            return null;
        }
    }

    private PipBoyHolotape? ReadSafe(IRecordReader reader, string id)
    {
        try
        {
            return PipBoyHolotapeDecoder.Read(reader, id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Warn($"holotape {id} could not be read: {ex.Message}");
            return null;
        }
    }

    private void Warn(string message)
    {
        if (_sources.Warn is { } warn)
            warn(message);
        else
            Debug.WriteLine(message);
    }
}
