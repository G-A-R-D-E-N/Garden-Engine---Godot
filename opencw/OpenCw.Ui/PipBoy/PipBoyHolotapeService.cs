using OpenCommonwealth.Services.Ui.Records;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public interface IPipBoyHolotapePlayback
{
    bool TryPlay(PipBoyHolotape tape);
}

public sealed class PipBoyHolotapeService
{
    private readonly PipBoyHolotapeCatalog _catalog;
    private readonly IPipBoyHolotapePlayback? _playback;

    public PipBoyHolotapeService(IRecordReader? records, Func<string, IReadOnlyList<string>> carriedIds)
        : this(new PipBoyHolotapeSources(records, carriedIds))
    {
    }

    public PipBoyHolotapeService(Func<IRecordReader?> records, Func<string, IReadOnlyList<string>> carriedIds)
        : this(new PipBoyHolotapeSources(records, carriedIds))
    {
    }

    public PipBoyHolotapeService(PipBoyHolotapeSources sources, IPipBoyHolotapePlayback? playback = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _catalog = new PipBoyHolotapeCatalog(sources);
        _playback = playback;
    }

    public PipBoyHolotape? Playing { get; private set; }

    public PipBoyHolotape? Inspected { get; private set; }

    public string? Error { get; private set; }

    public bool HasActivePlayback => Playing is not null;

    public event Action<PipBoyHolotapeEvent>? Changed;

    public bool IsPlaying(string id) =>
        Playing is { } tape && string.Equals(tape.Id, id, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<PipBoyHolotape> Carried() => _catalog.Carried();

    public IReadOnlyList<Note> Notes()
    {
        var notes = new List<Note>();
        var index = 0;
        foreach (var tape in Carried())
            notes.Add(tape.ToNote() with { Recent = ++index });
        return notes;
    }

    public PipBoyHolotape? Resolve(string id) => _catalog.Resolve(id);

    public PipBoyHolotapeEvent? Play(string id) =>
        Resolve(id) is { } tape ? Play(tape) : Refuse(id);

    public PipBoyHolotapeEvent? Play(PipBoyHolotape tape)
    {
        ArgumentNullException.ThrowIfNull(tape);
        if (!tape.IsPlayableAudio)
            return RefuseTape(tape);
        if (_playback is not null && !_playback.TryPlay(tape))
        {
            Error = "This holotape cannot be played.";
            return null;
        }
        Playing = tape;
        Inspected = tape;
        Error = null;
        return Emit(new PipBoyHolotapeEvent(PipBoyHolotapeEventKind.Play, tape));
    }

    public PipBoyHolotapeEvent? Inspect(string id) =>
        Resolve(id) is { } tape ? Inspect(tape) : null;

    public PipBoyHolotapeEvent? Inspect(PipBoyHolotape tape)
    {
        ArgumentNullException.ThrowIfNull(tape);
        Inspected = tape;
        Error = null;
        return Emit(new PipBoyHolotapeEvent(PipBoyHolotapeEventKind.Inspect, tape));
    }

    public PipBoyHolotapeEvent? Stop()
    {
        if (Playing is not { } tape)
            return null;
        Playing = null;
        Error = null;
        return Emit(new PipBoyHolotapeEvent(PipBoyHolotapeEventKind.Stop, tape));
    }

    public PipBoyHolotapeEvent? Toggle(string id) =>
        IsPlaying(id) ? Stop() : Play(id);

    public RadioTape? ToRadioTape() =>
        Playing is { } tape ? new RadioTape(tape.Id, tape.Title) : null;

    public void ClearError() => Error = null;

    private PipBoyHolotapeEvent? RefuseTape(PipBoyHolotape tape)
    {
        Error = tape.Kind == PipBoyHolotapeKind.Program
            ? "This holotape holds a program."
            : "This holotape cannot be played.";
        return null;
    }

    private PipBoyHolotapeEvent? Refuse(string id)
    {
        Error = string.IsNullOrWhiteSpace(id) ? "No holotape selected." : "That holotape cannot be read.";
        return null;
    }

    private PipBoyHolotapeEvent Emit(PipBoyHolotapeEvent raised)
    {
        Changed?.Invoke(raised);
        return raised;
    }
}
