using System;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public sealed class LipTrack
{
    public LipTrack(LipAnimation lip)
    {
        ArgumentNullException.ThrowIfNull(lip);
        long slots = (long)lip.PhonemeCount + lip.ModifierCount + lip.FaceMorphCount;
        if (lip.FrameCount < 0 || lip.PhonemeCount < 0 || lip.ModifierCount < 0 || lip.FaceMorphCount < 0 || slots > int.MaxValue ||
            lip.Weights is null || (long)lip.FrameCount * slots > lip.Weights.Length)
            throw new ArgumentException("lip animation dimensions do not match its weights", nameof(lip));
        Lip = lip;
    }

    public LipAnimation Lip { get; }

    public int SlotCount => Lip.SlotCount;

    public int DrivingSlots => Lip.FaceMorphCount > 0 ? Lip.FaceMorphCount : Lip.PhonemeCount;

    // TODO: verify frame = t * 30 + |PrerollFrames| against the engine, see CodeNotes LipTrack.
    public double FramePosition(double audioSeconds) => audioSeconds * LipAnimation.FramesPerSecond + Math.Abs((long)Lip.PrerollFrames);

    public void Sample(double audioSeconds, Span<float> slots)
    {
        if (slots.Length < SlotCount) throw new ArgumentException("slots is shorter than the slot count", nameof(slots));
        slots = slots[..SlotCount];
        slots.Clear();
        double position = FramePosition(audioSeconds);
        if (Lip.FrameCount == 0 || double.IsNaN(position) || position < 0 || position > Lip.FrameCount - 1) return;
        int frame = Math.Min((int)position, Lip.FrameCount - 1);
        int next = Math.Min(frame + 1, Lip.FrameCount - 1);
        float blend = (float)(position - frame);
        var weights = Lip.Weights.AsSpan();
        var a = weights.Slice(frame * SlotCount, SlotCount);
        var b = weights.Slice(next * SlotCount, SlotCount);
        for (int i = 0; i < slots.Length; i++)
            slots[i] = a[i] + (b[i] - a[i]) * blend;
    }

    public float JawOpen(double audioSeconds)
    {
        Span<float> slots = SlotCount <= 128 ? stackalloc float[SlotCount] : new float[SlotCount];
        Sample(audioSeconds, slots);
        return Lip.FaceMorphCount > MouthShape.FaceJawOpenSlot
            ? Math.Clamp(slots[MouthShape.FaceJawOpenSlot], 0f, 1f)
            : MouthShape.Openness(slots, Lip.PhonemeCount);
    }
}

public static class MouthShape
{
    public const int VisemeCount = 43;
    public const int RestSlot = 40;
    // Invariant: Radicle LipFaceMorphs.Name(2) is JawOpen.
    public const int FaceJawOpenSlot = 2;

    // Constraint: no LIP slot name table exists; RestSlot is the slot measured as the silence pose, not a name.
    public static float Openness(ReadOnlySpan<float> slots, int phonemeCount)
    {
        float sum = 0;
        int rest = phonemeCount == VisemeCount ? RestSlot : -1;
        for (int i = 0; i < Math.Min(phonemeCount, slots.Length); i++)
            if (i != rest && slots[i] > 0) sum += slots[i];
        return Math.Clamp(sum, 0f, 1f);
    }
}
