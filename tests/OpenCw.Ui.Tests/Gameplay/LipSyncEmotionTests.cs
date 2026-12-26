using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class LipSyncEmotionTests
{
    [Fact]
    public void EmotionBlendScalesStrengthFromInfoValue()
    {
        var blend = FaceEmotionBlend.FromNames("Happy", 25f, null, 0f);

        Assert.Equal(FaceEmotion.Happy, blend.Emotion);
        Assert.Equal(0.25f, blend.Strength);
        Assert.Equal(0.25f, blend.WeightFor("MouthSmileLeft"));
        Assert.Equal(0f, blend.WeightFor("BrowDownRight"));
    }

    [Fact]
    public void EmotionBlendAddsMoodWhenBothMatch()
    {
        var blend = FaceEmotionBlend.FromNames("Angry", 0.4f, "Sad", 0.3f);

        Assert.Equal(0.7f, blend.WeightFor("BrowDownRight"), 3);
        Assert.Equal(0.4f, blend.WeightFor("UpperLipRaiserLeft"), 3);
    }

    [Fact]
    public void EmotionBlendParsesSchemaNames()
    {
        Assert.Equal(FaceEmotion.Angry, FaceEmotionBlend.Parse("Anger"));
        Assert.Equal(FaceEmotion.Surprise, FaceEmotionBlend.Parse("AnimFaceArchetypeQuestion"));
        Assert.Equal(0.5f, FaceEmotionBlend.FromNames("Anger", 50f, null, 0f).Strength);
    }

    [Fact]
    public void MixWithAppliesInfoEmotionOnlyToTriMorphs()
    {
        var (smile, _) = SmileSlot();
        var mixer = SmileMixer(smile);
        var weights = new float[mixer.Morphs.Count];
        var slots = new float[mixer.SlotCount];

        mixer.MixWith(slots, mixer.SlotCount, weights, FaceEmotionBlend.FromNames("Happy", 0.5f, null, 0f));

        Assert.Equal(0.5f, weights[mixer.IndexOf(smile)]);
        Assert.Equal(0f, weights[mixer.IndexOf("JawOpen")]);
    }

    [Fact]
    public void MixWithAddsLipSlotsBeforeEmotion()
    {
        var (smile, slot) = SmileSlot();
        var mixer = SmileMixer(smile);
        var weights = new float[mixer.Morphs.Count];
        var slots = new float[mixer.SlotCount];
        slots[slot] = 0.3f;

        mixer.MixWith(slots, mixer.SlotCount, weights, FaceEmotionBlend.FromNames("Happy", 0.5f, null, 0f));

        Assert.Equal(0.8f, weights[mixer.IndexOf(smile)], 3);
    }

    private static LipMorphMixer SmileMixer(string smileMorph) =>
        new(new HashSet<string> { "JawOpen", smileMorph }, LipFaceMorphTable.Instance);

    private sealed class FakeEmotionSource : IInfoEmotionSource
    {
        private readonly FakeRecordReader _inner;

        public FakeEmotionSource(FakeRecordReader inner) => _inner = inner;

        public string? Signature(string id) => _inner.Signature(id);

        public string? Scalar(string id, string path) => _inner.Scalar(id, path);

        public IReadOnlyList<string>? List(string id, string path) => _inner.List(id, path);
    }

    private static (string Morph, int Slot) SmileSlot()
    {
        for (int slot = 0; slot < LipFaceMorphs.Count; slot++)
        {
            string name = LipFaceMorphs.Name(slot);
            if (FaceEmotionBlend.Matches(name, FaceEmotion.Happy)) return (name, slot);
        }
        throw new InvalidOperationException("No Happy lip morph slot exists in the shipped table.");
    }

    [Fact]
    public void InfoEmotionReaderReadsFakeRecordScalarsBySchemaPath()
    {
        var paths = InfoEmotionReader.DiscoverPaths();
        Assert.True(paths.Any, "INFO emotion schema paths must be discovered from the Radicle schema.");
        Assert.NotNull(paths.EmotionType);

        var reader = new FakeRecordReader();
        var record = reader.Add("000100:Test.esm", "INFO", "TestInfo");
        SetScalar(record, paths.EmotionType, "Happy");
        SetScalar(record, paths.EmotionValue, "50");
        SetScalar(record, paths.MoodType, "Angry");
        SetScalar(record, paths.MoodValue, "25");

        FaceEmotionBlend blend = InfoEmotionReader.Read(new FakeEmotionSource(reader), "000100:Test.esm", 1);

        Assert.Equal(FaceEmotion.Happy, blend.Emotion);
        Assert.Equal(paths.EmotionValue is null ? 1f : 0.5f, blend.Strength, 3);
        if (paths.MoodType is not null)
        {
            Assert.Equal(FaceEmotion.Angry, blend.Mood);
            Assert.Equal(paths.MoodValue is null ? 1f : 0.25f, blend.MoodStrength, 3);
        }

        FaceEmotionBlend explicitBlend = InfoEmotionReader.FromValues("Happy", "50", "Angry", "25");
        Assert.Equal(FaceEmotion.Happy, explicitBlend.Emotion);
        Assert.Equal(FaceEmotion.Angry, explicitBlend.Mood);
        Assert.Equal(0.5f, explicitBlend.Strength, 3);
        Assert.Equal(0.25f, explicitBlend.MoodStrength, 3);
    }

    private static void SetScalar(FakeRecord record, string? path, string value)
    {
        if (path is not null) record.Scalars[path] = value;
    }

    [Fact]
    public void InfoEmotionReaderFallsBackPastTargetZero()
    {
        var paths = InfoEmotionReader.DiscoverPaths();
        Assert.True(paths.Any, "INFO emotion schema paths must be discovered from the Radicle schema.");
        Assert.True(paths.EmotionType is not null || paths.EmotionValue is not null);

        var reader = new FakeRecordReader();
        var record = reader.Add("000200:Test.esm", "INFO", "FallbackInfo");
        SetScalar(record, paths.EmotionType, "Sad");
        SetScalar(record, paths.EmotionValue, "80");
        SetScalar(record, paths.MoodType, "Happy");
        SetScalar(record, paths.MoodValue, "40");

        var blend = InfoEmotionReader.Read(
            new FakeEmotionSource(reader), "000200:Test.esm", 2,
            (_, _, _) => null,
            (_, path) => IndexedList(record, path));

        Assert.Equal(FaceEmotion.Sad, blend.Emotion);
        Assert.True(blend.Strength > 0f);
    }

    private static IReadOnlyList<string>? IndexedList(FakeRecord record, string path)
    {
        if (!record.Scalars.TryGetValue(path, out var value)) return null;
        return [string.Empty, value];
    }

    [Fact]
    public void InfoEmotionReaderReturnsNeutralWhenRecordMissing()
    {
        var reader = new FakeRecordReader();

        Assert.Equal(FaceEmotionBlend.None, InfoEmotionReader.Read(new FakeEmotionSource(reader), "000999:Test.esm", 1));
    }

    [Fact]
    public void LipTrackSamplesRealLipAnimationAtAudioTime()
    {
        var weights = new float[] { 1f, 0f, 0.5f, 0f };
        var track = new LipTrack(new LipAnimation(2, 0, 2, 0, weights));
        var slots = new float[2];

        track.Sample(0.0, slots);

        Assert.Equal(new[] { 1f, 0f }, slots);
    }

}
