using System.Globalization;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class AudioFakeRecordReader : IRecordReader
{
    private readonly Dictionary<string, string?> _signatures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _scalars = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _editors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _links = new(StringComparer.OrdinalIgnoreCase);

    public long FailureCount => 0;

    public List<(string Id, string? Signature)> EditorIdLookups { get; } = new();

    public AudioFakeRecordReader WithSignature(string id, string signature)
    {
        _signatures[id] = signature;
        return this;
    }

    public AudioFakeRecordReader WithScalar(string id, string path, string? value)
    {
        _scalars[Key(id, path)] = value;
        return this;
    }

    public AudioFakeRecordReader WithEditorId(string editorId, string? id)
    {
        _editors[editorId] = id;
        return this;
    }

    public AudioFakeRecordReader WithLink(string id, string path, string target)
    {
        _links[Key(id, path)] = target;
        return this;
    }

    private static string Key(string id, string path) => id + "|" + path;

    public string? Signature(string id) => _signatures.TryGetValue(id, out var value) ? value : null;

    public string? EditorId(string id) => null;

    public string? Name(string id) => null;

    public string? Scalar(string id, string path) => _scalars.TryGetValue(Key(id, path), out var value) ? value : null;

    public string? Text(string id, string path) => Scalar(id, path);

    public string? Description(string id) => null;

    public IReadOnlyList<string>? List(string id, string path) => Scalar(id, path) is { } value ? [value] : null;

    public string? ResolveFormId(string id, uint rawFormId) => null;

    public IReadOnlyList<string> FormLinks(string id, string subrecord) =>
        _links.TryGetValue(Key(id, subrecord), out var target) ? [target] : [];

    public IReadOnlyList<RecordCondition>? RecipeConditions(string id) => null;

    public IReadOnlyList<RecordCondition>? Conditions(string id) => null;

    public int? ConditionCount(string id) => null;

    public LockData? Lock(string id) => null;

    public IReadOnlyList<string> Winners(string signature) => [];

    public string? FindEditorId(string editorId, string? signature = null)
    {
        EditorIdLookups.Add((editorId, signature));
        return _editors.TryGetValue(editorId, out var value) ? value : null;
    }

    public IReadOnlyList<AliasDisplay> AliasDisplays(string questId) => [];

    public IReadOnlyList<string> WorldspaceMapMarkers(string worldspaceId) => [];

    public int? BenchTypeOf(string id) => null;

    public bool IsPowerArmorFrame(string id) => false;

    public IReadOnlyList<string> KeywordsOf(string id) => [];

    public RadioReceiverFacts? RadioReceiver(string transmitterId) => null;

    public IReadOnlyList<RadioBroadcastFacts>? RadioBroadcasts(string questId) => null;

    public IReadOnlyList<OmodPropertyEntry>? OmodProperties(string id) => null;
}

public class AudioRecordRowsTests
{
    private const string SpaceId = "000100:Test.esm";
    private const string LoopId = "000101:Test.esm";
    private const string ReverbId = "000102:Test.esm";
    private const string DescriptorId = "000200:Test.esm";
    private const string SoundId = "000201:Test.esm";
    private const string CellId = "000300:Test.esm";

    private static AudioFakeRecordReader SpaceReader() => new AudioFakeRecordReader()
        .WithSignature(SpaceId, AcousticRecords.AcousticSignature)
        .WithSignature(ReverbId, AcousticRecords.ReverbSignature)
        .WithScalar(SpaceId, AcousticRecords.AcousticSpaceIsInteriorPath, "1")
        .WithScalar(SpaceId, AcousticRecords.AcousticSpaceWeatherAttenuationPath, "250")
        .WithScalar(SpaceId, AcousticRecords.AcousticSpaceLoopingSoundPath, LoopId)
        .WithScalar(SpaceId, AcousticRecords.AcousticSpaceEnvironmentTypePath, ReverbId)
        .WithScalar(ReverbId, "REVB\\DecayTime", "1500.6")
        .WithScalar(ReverbId, "REVB\\HFReference", "200.4")
        .WithScalar(ReverbId, "REVB\\Diffusion", "80");

    [Theory]
    [InlineData("1", true)]
    [InlineData("True", true)]
    [InlineData("true", true)]
    [InlineData("0", false)]
    [InlineData("False", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsInterior_only_accepts_one_or_true(string? text, bool expected) =>
        Assert.Equal(expected, AcousticRecords.IsInterior(text));

    [Fact]
    public void AcousticSpace_reads_interior_weather_loop_and_reverb_through_reader()
    {
        var facts = AcousticRecords.Of(SpaceReader(), SpaceId);

        Assert.NotNull(facts);
        Assert.Equal(SpaceId, facts!.Key);
        Assert.True(facts.IsInterior);
        Assert.Equal(2.5, facts.WeatherAttenuationDb);
        Assert.Equal(LoopId, facts.LoopingSound);
        Assert.NotNull(facts.Reverb);
        Assert.Equal(1501, facts.Reverb!.DecayMs);
        Assert.Equal(200, facts.Reverb.HfReferenceHz);
        Assert.Equal(100, facts.Reverb.DecayHfRatioHundredths);
        Assert.Equal(100, facts.Reverb.DensityPercent);
        Assert.Equal(80, facts.Reverb.DiffusionPercent);
        Assert.Equal(0, facts.Reverb.RoomFilterDb);
    }

    [Fact]
    public void AcousticSpace_missing_record_is_null()
    {
        var reader = new AudioFakeRecordReader();

        Assert.Null(AcousticRecords.Of(reader, SpaceId));
    }

    [Fact]
    public void AcousticSpace_present_row_without_optional_fields_uses_defaults()
    {
        var reader = new AudioFakeRecordReader().WithSignature(SpaceId, AcousticRecords.AcousticSignature);

        var facts = AcousticRecords.Of(reader, SpaceId);

        Assert.NotNull(facts);
        Assert.False(facts!.IsInterior);
        Assert.Equal(0, facts.WeatherAttenuationDb);
        Assert.Null(facts.LoopingSound);
        Assert.Null(facts.Reverb);
    }

    [Fact]
    public void Reverb_without_decay_time_is_null()
    {
        var reader = new AudioFakeRecordReader().WithSignature(ReverbId, AcousticRecords.ReverbSignature);

        Assert.Null(AcousticRecords.ReverbOf(reader, ReverbId));
    }

    [Fact]
    public void DescriptorIdOf_sndr_returns_itself()
    {
        var reader = new AudioFakeRecordReader().WithSignature(DescriptorId, AudioRecordRows.DescriptorSignature);

        Assert.Equal(DescriptorId, AcousticRecords.DescriptorIdOf(reader, DescriptorId));
    }

    [Fact]
    public void DescriptorIdOf_soun_follows_sound_descriptor_link()
    {
        var reader = new AudioFakeRecordReader()
            .WithSignature(SoundId, AudioRecordRows.SoundSignature)
            .WithScalar(SoundId, AudioRecordRows.SoundDescriptorPath, DescriptorId);

        Assert.Equal(DescriptorId, AcousticRecords.DescriptorIdOf(reader, SoundId));
    }

    [Fact]
    public void DescriptorIdOf_soun_with_zero_link_is_null()
    {
        var reader = new AudioFakeRecordReader()
            .WithSignature(SoundId, AudioRecordRows.SoundSignature)
            .WithScalar(SoundId, AudioRecordRows.SoundDescriptorPath, "00000000:Test.esm");

        Assert.Null(AcousticRecords.DescriptorIdOf(reader, SoundId));
    }

    [Theory]
    [InlineData("MUST")]
    [InlineData(null)]
    public void DescriptorIdOf_other_or_missing_signature_is_null(string? signature)
    {
        var reader = signature is null
            ? new AudioFakeRecordReader()
            : new AudioFakeRecordReader().WithSignature(DescriptorId, signature);

        Assert.Null(AcousticRecords.DescriptorIdOf(reader, DescriptorId));
    }

    [Theory]
    [InlineData("12.5", 12.5)]
    [InlineData("-3", -3.0)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Number_parses_finite_numbers_only(string? text, double? expected) =>
        Assert.Equal(expected, AcousticRecords.Number(text));

    [Fact]
    public void Number_rejects_non_finite_values()
    {
        Assert.Null(AcousticRecords.Number(double.NaN.ToString(CultureInfo.InvariantCulture)));
        Assert.Null(AcousticRecords.Number(double.PositiveInfinity.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Production_descriptor_lookup_forwards_the_editor_id_and_sndr_signature()
    {
        var reader = new AudioFakeRecordReader().WithEditorId("SomeSound", DescriptorId);

        Assert.Equal(DescriptorId, AudioRecordRows.DescriptorEditorId(reader, "SomeSound"));
        Assert.Equal(("SomeSound", AudioRecordRows.DescriptorSignature), reader.EditorIdLookups[^1]);
        Assert.Equal("SNDR", AudioRecordRows.DescriptorSignature);
    }

    [Fact]
    public void Production_descriptor_lookup_returns_null_for_an_unknown_editor_id()
    {
        var reader = new AudioFakeRecordReader();

        Assert.Null(AudioRecordRows.DescriptorEditorId(reader, "Missing"));
        Assert.Equal(("Missing", AudioRecordRows.DescriptorSignature), reader.EditorIdLookups[^1]);
    }

    [Fact]
    public void WorldAudio_cell_space_parses_interior_loop_and_reverb_through_the_reader()
    {
        var reader = SpaceReader()
            .WithSignature(CellId, "CELL")
            .WithLink(CellId, "CELL\\AcousticSpace", SpaceId);

        var facts = AcousticRecords.FromCell(reader, CellId);

        Assert.NotNull(facts);
        Assert.Equal(SpaceId, facts!.Key);
        Assert.True(facts.IsInterior);
        Assert.Equal(LoopId, facts.LoopingSound);
        Assert.Equal(1501, facts.Reverb!.DecayMs);
    }

    [Fact]
    public void WorldAudio_cell_space_is_null_when_the_cell_links_no_space()
    {
        var reader = new AudioFakeRecordReader().WithSignature(CellId, "CELL");

        Assert.Null(AcousticRecords.FromCell(reader, CellId));
    }
}
