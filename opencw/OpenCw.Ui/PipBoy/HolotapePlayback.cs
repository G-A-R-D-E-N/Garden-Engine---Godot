namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Terminals;

public enum PipBoyHolotapeKind
{
    Text,
    Sound,
    Scene,
    Program,
    Terminal,
    Unknown,
}

public sealed record PipBoyHolotape(string Id, string Title, PipBoyHolotapeKind Kind, string Text = "",
    string? Target = null, string? Program = null, string? EditorId = null)
{
    public const string Signature = "NOTE";

    public const string TypePath = "NOTE\\Type";

    public const string ProgramPath = "NOTE\\ProgramFile";

    public const string TargetLink = "SNAM";

    public bool IsGameProgram => Kind == PipBoyHolotapeKind.Program;

    public bool IsPlayableAudio => (Kind is PipBoyHolotapeKind.Sound or PipBoyHolotapeKind.Scene) && !string.IsNullOrEmpty(Target);

    public string DisplayText =>
        Kind switch
        {
            PipBoyHolotapeKind.Program => Program ?? string.Empty,
            PipBoyHolotapeKind.Unknown => Text,
            _ => Text.Length > 0 ? Text : Title,
        };

    public static PipBoyHolotape? Read(IRecordReader reader, string id) => PipBoyHolotapeDecoder.Read(reader, id);

    public Note ToNote() => new(Id, Title, DisplayText, Holotape: this);

    public Holotape ToTerminalTape() => ToTerminalTapeFor(Kind);

    private Holotape ToTerminalTapeFor(PipBoyHolotapeKind kind) => kind switch
    {
        PipBoyHolotapeKind.Sound => new Holotape(Id, Title, HolotapeKind.Sound, Target),
        PipBoyHolotapeKind.Scene => new Holotape(Id, Title, HolotapeKind.Scene, Target),
        PipBoyHolotapeKind.Program => new Holotape(Id, Title, HolotapeKind.Program, null, Program),
        PipBoyHolotapeKind.Terminal => new Holotape(Id, Title, HolotapeKind.Terminal, Target),
        _ => new Holotape(Id, Title, HolotapeKind.Unknown, Target),
    };
}

public enum PipBoyHolotapeEventKind
{
    Play,
    Stop,
    Inspect,
    Run,
}

public sealed record PipBoyHolotapeEvent(PipBoyHolotapeEventKind Kind, PipBoyHolotape Tape);
}
