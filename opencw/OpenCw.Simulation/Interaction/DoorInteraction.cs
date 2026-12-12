namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Text;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;
public sealed record DoorBase(string? OpenText, string? CloseText, IReadOnlyList<string> RandomDestinations, byte Flags = 0)
{
    public const string RecordSignature = "DOOR";

    public const string OpenTextPath = "DOOR\\OpenText";

    public const string CloseTextPath = "DOOR\\CloseText";

    public const string RandomDestinationsPath = "DOOR\\RandomDestinations";

    public const string FlagsPath = "DOOR\\Flags";

    public static DoorBase From(DoorRecord door)
    {
        var raw = door.RandomDestinations;
        var destinations = new string[raw.Count];
        for (var i = 0; i < raw.Count; i++) destinations[i] = RecordKey.Format(raw[i]);
        return new(ActivationTexts.Clean(door.OpenText.Text), ActivationTexts.Clean(door.CloseText.Text),
            destinations, door.Flags ?? 0);
    }

    public static DoorBase? Read(RadicleEnvironment env, StringTables strings, Record record)
    {
        try
        {
            return env.Info(record).Signature == RecordSignature ? From(env.Door(record, strings)) : null;
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or InvalidOperationException or DecoderFallbackException)
        {
            return null;
        }
    }

    public static DoorBase? Read(IRecordReader reader, string formKey)
    {
        if (reader is null || string.IsNullOrEmpty(formKey)) return null;
        try
        {
            if (reader.Signature(formKey) != RecordSignature) return null;
            var destinations = reader.FormLinks(formKey, RandomDestinationsPath);
            var flags = byte.TryParse(reader.Scalar(formKey, FlagsPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : (byte)0;
            return new(ActivationTexts.Clean(reader.Text(formKey, OpenTextPath)), ActivationTexts.Clean(reader.Text(formKey, CloseTextPath)), destinations ?? [], flags);
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException or InvalidOperationException or DecoderFallbackException)
        {
            return null;
        }
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
public enum DoorSwingPhase { Closed, Opening, Open, Closing }

public enum DoorSwingStyle { Hinge, Slide }

public sealed record DoorSwingSequence(string Name, float Start, float Stop, float Frequency);

public sealed record DoorSwingPlan(float OpenSeconds, float CloseSeconds, DoorSwingStyle Style, bool FromSequence)
{
    public const byte SlidingFlag = 0x10;
    public const float FallbackSeconds = 1f;
    public const float FallbackHingeRadians = MathF.PI / 2;
    public const float FallbackSlideMeters = 1f;

    public static DoorSwingPlan From(IReadOnlyList<DoorSwingSequence> sequences, byte doorFlags)
    {
        var style = (doorFlags & SlidingFlag) != 0 ? DoorSwingStyle.Slide : DoorSwingStyle.Hinge;
        var open = Seconds(sequences, "Open");
        if (open is not { } opening) return new(FallbackSeconds, FallbackSeconds, style, false);
        return new(opening, Seconds(sequences, "Close") ?? opening, style, true);
    }

    private static float? Seconds(IReadOnlyList<DoorSwingSequence> sequences, string name)
    {
        foreach (var sequence in sequences)
        {
            if (!string.Equals(sequence.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            var seconds = (sequence.Stop - sequence.Start) / sequence.Frequency;
            if (float.IsFinite(seconds) && seconds > 0) return seconds;
        }
        return null;
    }
}

public sealed class DoorSwing(DoorSwingPlan plan, bool open = false)
{
    private bool _target = open;

    public float Progress { get; private set; } = open ? 1f : 0f;

    public DoorSwingPhase Phase => Progress switch
    {
        <= 0f when !_target => DoorSwingPhase.Closed,
        >= 1f when _target => DoorSwingPhase.Open,
        _ => _target ? DoorSwingPhase.Opening : DoorSwingPhase.Closing,
    };

    public bool Moving => Phase is DoorSwingPhase.Opening or DoorSwingPhase.Closing;

    public void Command(bool open) => _target = open;

    public void Snap(bool open)
    {
        _target = open;
        Progress = open ? 1f : 0f;
    }

    public bool Advance(float seconds)
    {
        if (!(seconds > 0) || !Moving) return Moving;
        var step = seconds / (_target ? plan.OpenSeconds : plan.CloseSeconds);
        Progress = _target ? Math.Min(1f, Progress + step) : Math.Max(0f, Progress - step);
        return Moving;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::Radicle.Interop;
public static class DoorSwingSequences
{
    public static IReadOnlyList<DoorSwingSequence> Read(ReadOnlySpan<byte> bytes)
    {
        using var file = NifAnimFile.FromBytes(bytes);
        return From(file.Sequences);
    }

    public static IReadOnlyList<DoorSwingSequence> From(IEnumerable<NifAnimSequenceInfo> sequences)
    {
        var result = new List<DoorSwingSequence>();
        foreach (var sequence in sequences)
            result.Add(new DoorSwingSequence(sequence.Name, sequence.StartTime, sequence.StopTime, sequence.Frequency));
        return result;
    }
}
}

namespace OpenCommonwealth.Services.Interaction
{
public static class DoorVisual
{
    public static bool SwingReplacesPlaceholder { get; set; }

    public static bool ShouldToggle(bool loadDoor, bool open, bool visible, bool hiddenByDoor) =>
        ShouldToggle(loadDoor, open, visible, hiddenByDoor, SwingReplacesPlaceholder);

    public static bool ShouldToggle(bool loadDoor, bool open, bool visible, bool hiddenByDoor, bool swingReplaces) =>
        !swingReplaces && !loadDoor && (open ? visible : !visible && hiddenByDoor);

    public static bool TogglesWithoutRecords(bool hasLoadOrder, bool sourcesAvailable) => !hasLoadOrder && !sourcesAvailable;
}
}
