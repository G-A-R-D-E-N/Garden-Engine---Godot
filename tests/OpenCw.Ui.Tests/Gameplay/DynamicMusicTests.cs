using System.Linq;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class DynamicMusicTests
{
    private const string CellId = "000001:Test.esm";
    private const string LocationId = "000002:Test.esm";
    private const string ParentLocationId = "000003:Test.esm";
    private const string WorldId = "000004:Test.esm";
    private const string ExploreId = "000010:Test.esm";
    private const string CombatId = "000011:Test.esm";
    private const string ScriptedId = "000012:Test.esm";
    private const string FinaleId = "000013:Test.esm";
    private const string RegionAId = "000020:Test.esm";
    private const string RegionBId = "000021:Test.esm";

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        var cell = reader.Add(CellId, "CELL");
        cell.Scalars["CELL\\Location"] = LocationId;
        var location = reader.Add(LocationId, "LCTN");
        location.Scalars["LCTN\\ParentLocation"] = ParentLocationId;
        var parent = reader.Add(ParentLocationId, "LCTN");
        parent.Scalars["LCTN\\Music"] = ExploreId;
        var world = reader.Add(WorldId, "WRLD");
        world.Scalars["WRLD\\Music"] = ExploreId;
        var regionA = reader.Add(RegionAId, "REGN");
        var regionB = reader.Add(RegionBId, "REGN");
        regionB.Scalars["REGN\\Music"] = ExploreId;
        AddMusicType(reader, ExploreId, "10", "4", "200", "0", "000100:Test.esm", "000101:Test.esm");
        AddMusicType(reader, CombatId, "5", "2", "0", "0", "000110:Test.esm");
        AddMusicType(reader, ScriptedId, "1", "1", "600", "1", "000120:Test.esm");
        AddMusicType(reader, FinaleId, "0", "0.5", "0", "0", "000130:Test.esm");
        AddTrack(reader, "000100:Test.esm", "music\\explore_a.xwm", "1", "120", "3", "10,30,20");
        AddTrack(reader, "000101:Test.esm", "music\\explore_b.xwm", "2", "90", "2", "");
        AddTrack(reader, "000110:Test.esm", "music\\combat_a.xwm", "1", "60", "1", "5");
        AddTrack(reader, "000120:Test.esm", "music\\scripted_a.xwm", "1", "30", "0.5", "");
        AddTrack(reader, "000130:Test.esm", "music\\finale_a.xwm", "3", "45", "1", "0,15");
        return reader;
    }

    private static void AddMusicType(FakeRecordReader reader, string id, string priority, string fade, string ducking, string flags, params string[] tracks)
    {
        var record = reader.Add(id, "MUSC", "ed_" + id);
        record.Scalars["MUSC\\Priority"] = priority;
        record.Scalars["MUSC\\FadeDuration"] = fade;
        record.Scalars["MUSC\\Ducking"] = ducking;
        record.Scalars["MUSC\\Flags"] = flags;
        record.Lists["MUSC\\Tracks"] = tracks;
    }

    private static void AddTrack(FakeRecordReader reader, string id, string file, string type, string duration, string fadeOut, string cues)
    {
        var record = reader.Add(id, "MUST", "ed_" + id);
        record.Scalars["MUST\\TrackFileName"] = file;
        record.Scalars["MUST\\TrackType"] = type;
        record.Scalars["MUST\\Duration"] = duration;
        record.Scalars["MUST\\FadeOut"] = fadeOut;
        record.Lists["MUST\\CuePoints"] = cues.Length == 0 ? [] : cues.Split(',');
    }

    private static MusicTypeFacts Explore(FakeRecordReader reader) => MusicRecordReader.ReadMusicType(reader, ExploreId)!;

    private static MusicTypeFacts Combat(FakeRecordReader reader) => MusicRecordReader.ReadMusicType(reader, CombatId)!;

    private static MusicTypeFacts Scripted(FakeRecordReader reader) => MusicRecordReader.ReadMusicType(reader, ScriptedId)!;

    private static MusicTypeFacts Finale(FakeRecordReader reader) => MusicRecordReader.ReadMusicType(reader, FinaleId)!;

    [Fact]
    public void ReadMusicType_UsesMuscPriorityFadeDuckingFlagsAndMustTracks()
    {
        var reader = Reader();
        var explore = Explore(reader);
        Assert.Equal(10f, explore.Priority);
        Assert.Equal(4f, explore.FadeDurationSeconds);
        Assert.Equal(0.206f, explore.Ducking, 3);
        Assert.Equal(0u, explore.Flags);
        Assert.False(explore.PlaysOnce);
        Assert.Equal(2, explore.Tracks.Count);
        Assert.Equal("music\\explore_a.xwm", explore.Tracks[0].FilePath);
        Assert.Equal(1, explore.Tracks[0].TrackType);
        Assert.Equal(120f, explore.Tracks[0].DurationSeconds);
        Assert.Equal(3f, explore.Tracks[0].FadeOutSeconds);
        Assert.Equal([10f, 20f, 30f], explore.Tracks[0].CuePoints);
        Assert.Equal(3, Finale(reader).Tracks[0].TrackType);
        Assert.True(Scripted(reader).PlaysOnce);
    }

    [Fact]
    public void LocationMusic_WalksParentChainBeforeWorldspace()
    {
        var reader = Reader();
        Assert.Equal(ExploreId, MusicRecordReader.LocationMusic(reader, CellId, WorldId));
        Assert.Equal(ExploreId, MusicRecordReader.RegionMusic(reader, [RegionAId, RegionBId]));
    }

    [Fact]
    public void Director_CombatEntryCrossfadesByEachTypesFade()
    {
        var reader = Reader();
        var director = new MusicDirector(0f);
        director.SetAmbient(Explore(reader));
        director.SetCombat(Combat(reader));
        director.SetThreatened(true);
        Assert.Equal(MusicDirectorEvents.CombatStarted, director.Step(1f));
        Assert.True(director.Fighting);
        Assert.Equal(0.5f, director.CombatGain);
        Assert.Equal(0.75f, director.ExploreGain);
        Assert.Equal(0f, director.ScriptedGain);
        Assert.Equal(0.75f, director.EffectiveGain(MusicLayerKind.Explore), 3);
        Assert.Equal(0.5f, director.EffectiveGain(MusicLayerKind.Combat), 3);
    }

    [Fact]
    public void Director_CombatExitAfterCalmRestoresExplore()
    {
        var reader = Reader();
        var director = new MusicDirector(0f);
        director.SetAmbient(Explore(reader));
        director.SetCombat(Combat(reader));
        director.SetThreatened(true);
        director.Step(10f);
        Assert.Equal(1f, director.CombatGain);
        Assert.Equal(0f, director.ExploreGain);
        director.SetThreatened(false);
        Assert.Equal(MusicDirectorEvents.CombatEnded, director.Step(0f));
        Assert.False(director.Fighting);
        director.Step(4f);
        Assert.Equal(1f, director.ExploreGain);
        Assert.Equal(0f, director.CombatGain);
    }

    [Fact]
    public void Director_AnOldAmbientSongStillDucksAfterTheAreaChanges()
    {
        var reader = Reader();
        var director = new MusicDirector(0f);
        var first = Explore(reader);
        director.SetAmbient(first);
        var background = director.IsBackground(first);
        director.SetAmbient(Combat(reader));
        var scripted = Scripted(reader);
        director.AddScripted(scripted);

        Assert.True(director.DuckFor(background) < 1f);
        Assert.False(director.IsBackground(scripted));
        Assert.Equal(1f, director.DuckFor(director.IsBackground(scripted)));
    }

    [Fact]
    public void Director_AmbientNeverDucksItself()
    {
        var director = new MusicDirector(0f);
        director.SetAmbient(Explore(Reader()));
        Assert.Equal(0f, director.Ducking);
        Assert.Equal(1f, director.EffectiveGain(MusicLayerKind.Explore));
    }

    [Fact]
    public void ReadMusicType_ExpandsPaletteSubtracksAndKeepsSilence()
    {
        var reader = Reader();
        AddMusicType(reader, "000200:Test.esm", "1", "1", "0", "8", "000201:Test.esm", "000202:Test.esm", "000204:Test.esm");
        reader.Add("000201:Test.esm", "MUST").Lists["MUST\\Tracks"] = ["000203:Test.esm", "000201:Test.esm"];
        reader.Add("000202:Test.esm", "MUST").Scalars["MUST\\Duration"] = "12";
        AddTrack(reader, "000203:Test.esm", "music\\stem.xwm", "1", "5", "0", "");
        reader.Add("000204:Test.esm", "MUST");

        var type = MusicRecordReader.ReadMusicType(reader, "000200:Test.esm")!;

        Assert.Equal(["music\\stem.xwm", ""], type.Tracks.Select(t => t.FilePath));
        Assert.Equal("000201:Test.esm", type.Tracks[0].PaletteKey);
        Assert.Equal(12f, type.Tracks[1].DurationSeconds);
        Assert.Equal(2, type.PlayableTracks().Count);
    }

    [Fact]
    public void NextTrack_DrawsAnotherTrackAndSkipsBlockedOnes()
    {
        var type = Playlist(0u);
        Assert.Equal(0, type.NextTrack(-1, _ => true, _ => 0));
        Assert.Equal(1, type.NextTrack(0, _ => true, _ => 0));
        Assert.Equal(2, type.NextTrack(0, _ => true, count => count - 1));
        Assert.Equal(2, type.NextTrack(0, t => t.Key != "b", _ => 0));
        Assert.Equal(0, type.NextTrack(0, t => t.Key == "a", _ => 0));
        Assert.Equal(-1, type.NextTrack(0, _ => false, _ => 0));
    }

    [Fact]
    public void NextTrack_WalksTheListWhenTheTypeKeepsTrackOrder()
    {
        var type = Playlist(MusicTypeFacts.MaintainTrackOrderFlag);
        Assert.Equal(0, type.NextTrack(-1, _ => true, _ => 2));
        Assert.Equal(1, type.NextTrack(0, _ => true, _ => 2));
        Assert.Equal(0, type.NextTrack(2, _ => true, _ => 2));
        Assert.Equal(2, type.NextTrack(0, t => t.Key != "b", _ => 0));
    }

    private static MusicTypeFacts Playlist(uint flags) => new("list", 1f, 0f, 0f, flags,
        [.. new[] { "a", "b", "c" }.Select(key => new MusicTrackFacts(key, key + ".xwm", 0, 1f, 0f, []))]);

    [Fact]
    public void Director_ScriptedTopWinsByPriorityAndDuckingAppliesToAmbient()
    {
        var reader = Reader();
        var director = new MusicDirector(0f);
        director.SetAmbient(Explore(reader));
        var scripted = Scripted(reader);
        var combat = Combat(reader);
        director.AddScripted(scripted);
        Assert.Equal(ScriptedId, director.ScriptedTop?.Key);
        Assert.Equal(0.499f, director.Ducking, 3);
        Assert.Equal(MusicDirectorEvents.None, director.Step(1f));
        Assert.Equal(1f, director.ScriptedGain);
        Assert.Equal(0f, director.CombatGain);
        Assert.Equal(0.75f, director.ExploreGain);
        Assert.True(director.IsActive(scripted));
        Assert.False(director.IsActive(combat));
    }

    [Fact]
    public void Director_FinaleOverridesAndFinishesByTrackDuration()
    {
        var reader = Reader();
        var director = new MusicDirector(0f);
        director.SetAmbient(Explore(reader));
        director.PlayFinale(Finale(reader));
        Assert.True(director.HasFinale);
        Assert.Equal(MusicDirectorEvents.None, director.Step(0.5f));
        Assert.Equal(1f, director.FinaleGain);
        Assert.Equal(0.875f, director.ExploreGain);
        Assert.Equal(MusicDirectorEvents.FinaleFinished, director.Step(45f));
        Assert.False(director.HasFinale);
        Assert.Null(director.FinaleType);
        director.Step(4f);
        Assert.Equal(1f, director.ExploreGain);
    }

    [Fact]
    public void Move_RampsGainOverTheFadeDuration()
    {
        Assert.Equal(0.75f, MusicDirector.Move(1f, 0f, 1f, 4f));
        Assert.Equal(0.25f, MusicDirector.Move(0f, 1f, 1f, 4f));
        Assert.Equal(0f, MusicDirector.Move(0.25f, 0f, 9f, 4f));
        Assert.Equal(1f, MusicDirector.Move(0.75f, 1f, 9f, 4f));
        Assert.Equal(0.5f, MusicDirector.Move(0.5f, 0f, 0f, 4f));
        Assert.Equal(0f, MusicDirector.Move(1f, 0f, 0f, 0f));
        Assert.Equal(1f, MusicDirector.Move(0f, 1f, 0f, float.NaN));
    }

    [Fact]
    public void Director_PriorityDecidesBetweenScriptCombatAndAmbient()
    {
        var director = new MusicDirector(0f);
        director.SetAmbient(Typed("explore", 90f, 0u));
        director.SetCombat(Typed("combat", 8f, 0u));
        var dread = Typed("dread", 50f, 0u);
        Assert.True(director.AddScripted(dread));
        Assert.Same(dread, director.Top);
        director.SetThreatened(true);
        director.Step(1f);
        Assert.Equal("combat", director.Top?.Key);
        Assert.Equal(1f, director.CombatGain);
        Assert.Equal(0f, director.ScriptedGain);
        Assert.False(director.AddScripted(Typed("reward", 50f, MusicTypeFacts.DoesNotQueueFlag)));
        Assert.True(director.AddScripted(Typed("stinger", 5f, MusicTypeFacts.DoesNotQueueFlag)));
        Assert.Equal("stinger", director.Top?.Key);
    }

    private static MusicTypeFacts Typed(string key, float priority, uint flags) => new(key, priority, 0f, 0f, flags,
        [new MusicTrackFacts(key, key + ".xwm", 0, 1f, 0f, [])]);

    [Fact]
    public void RegionMusic_TakesTheHighestSoundDataPriority()
    {
        var reader = Reader();
        AddRegion(reader, "000022:Test.esm", ExploreId, "55");
        AddRegion(reader, "000023:Test.esm", CombatId, "51");
        Assert.Equal(ExploreId, MusicRecordReader.RegionMusic(reader, ["000023:Test.esm", "000022:Test.esm"]));
    }

    private static void AddRegion(FakeRecordReader reader, string id, string music, string priority)
    {
        var region = reader.Add(id, "REGN");
        region.Scalars["REGN\\Music"] = music;
        region.Lists["REGN\\RegionDataType"] = ["3", "7"];
        region.Lists["REGN\\RegionDataPriority"] = ["99", priority];
    }

    [Fact]
    public void RegionMusic_SkipsLinksThatAreNotMusicTypes()
    {
        var reader = Reader();
        AddRegion(reader, "000022:Test.esm", ExploreId, "51");
        AddRegion(reader, "000023:Test.esm", CellId, "60");
        Assert.Equal(ExploreId, MusicRecordReader.RegionMusic(reader, ["000022:Test.esm", "000023:Test.esm"]));
    }

    [Fact]
    public void ReadMusicType_RepeatsSharedPalettesThatEmitAndVisitsBarrenOnesOnce()
    {
        var reader = Reader();
        AddMusicType(reader, "000300:Test.esm", "1", "1", "0", "0", "000301:Test.esm", "000302:Test.esm", "000400:Test.esm");
        reader.Add("000301:Test.esm", "MUST").Lists["MUST\\Tracks"] = ["000303:Test.esm"];
        reader.Add("000302:Test.esm", "MUST").Lists["MUST\\Tracks"] = ["000303:Test.esm"];
        reader.Add("000303:Test.esm", "MUST").Lists["MUST\\Tracks"] = ["000100:Test.esm"];
        for (int level = 0; level < 12; level++)
        {
            string[] below = [$"{0x401 + level * 2:X6}:Test.esm", $"{0x402 + level * 2:X6}:Test.esm"];
            foreach (var id in level == 0 ? new[] { "000400:Test.esm" } : new[] { $"{0x3FF + level * 2:X6}:Test.esm", $"{0x400 + level * 2:X6}:Test.esm" })
                reader.Add(id, "MUST").Lists["MUST\\Tracks"] = below;
        }

        var type = MusicRecordReader.ReadMusicType(reader, "000300:Test.esm")!;

        Assert.Equal(["music\\explore_a.xwm", "music\\explore_a.xwm"], type.Tracks.Select(t => t.FilePath));
        Assert.InRange(reader.SignatureCalls, 1, 200);
    }

    [Fact]
    public void ReadMusicType_KeepsTracksReachedThroughAPaletteCycle()
    {
        var reader = Reader();
        AddMusicType(reader, "000300:Test.esm", "1", "1", "0", "0", "000301:Test.esm", "000302:Test.esm");
        reader.Add("000301:Test.esm", "MUST").Lists["MUST\\Tracks"] = ["000302:Test.esm", "000100:Test.esm"];
        reader.Add("000302:Test.esm", "MUST").Lists["MUST\\Tracks"] = ["000301:Test.esm"];

        var type = MusicRecordReader.ReadMusicType(reader, "000300:Test.esm")!;

        Assert.Equal(["000301:Test.esm", "000302:Test.esm"], type.Tracks.Select(t => t.PaletteKey));
    }

    [Fact]
    public void Director_BlockedTypeYieldsToTheNextOneUntilItCanPlay()
    {
        var director = new MusicDirector(0f);
        var ambient = Typed("explore", 90f, 0u);
        var high = Typed("high", 5f, 0u);
        director.SetAmbient(ambient);
        director.AddScripted(high);
        director.Block(high);
        Assert.Same(ambient, director.Top);
        Assert.False(director.Unblock(_ => false));
        Assert.True(director.Unblock(_ => true));
        Assert.Same(high, director.Top);
    }

    [Fact]
    public void Director_TimedSilenceIsAUsableSelection()
    {
        var director = new MusicDirector(0f);
        var silence = new MusicTypeFacts("silence", 1f, 0f, 0f, 0u, [new MusicTrackFacts("quiet", "", 0, 12f, 0f, [])]);
        director.SetAmbient(silence);
        Assert.Same(silence, director.Ambient);
        Assert.True(director.AddScripted(silence));
        Assert.Same(silence, director.ScriptedTop);
    }

    [Fact]
    public void Director_DisplacedTypesStayActiveUntilTheyLeave()
    {
        var director = new MusicDirector(0f);
        var ambient = Typed("explore", 90f, 0u);
        var low = Typed("low", 50f, 0u);
        director.SetAmbient(ambient);
        director.AddScripted(low);
        director.AddScripted(Typed("high", 5f, 0u));
        director.SetAmbient(Typed("explore", 90f, 0u));
        Assert.True(director.IsActive(ambient));
        Assert.True(director.IsActive(low));
        director.RemoveScripted("low");
        director.SetAmbient(null);
        Assert.False(director.IsActive(ambient));
        Assert.False(director.IsActive(low));
    }

    [Fact]
    public void ReadMusicTrack_ReadsTheFinaleFile()
    {
        var reader = Reader();
        reader.Records["000110:Test.esm"].Scalars["MUST\\FinaleFileName"] = "music\\combat_a_finale.wav";
        Assert.Equal("music\\combat_a_finale.wav", Combat(reader).Tracks[0].FinaleFile);
        Assert.Equal("", Explore(reader).Tracks[0].FinaleFile);
    }

    [Fact]
    public void Director_EmptyTypeNeverBecomesActive()
    {
        var reader = Reader();
        var empty = reader.Add("000099:Test.esm", "MUSC");
        empty.Scalars["MUSC\\Priority"] = "1";
        var facts = MusicRecordReader.ReadMusicType(reader, "000099:Test.esm")!;
        Assert.Empty(facts.PlayableTracks());
        var director = new MusicDirector();
        director.SetAmbient(facts);
        Assert.Null(director.Ambient);
        director.AddScripted(facts);
        Assert.Null(director.ScriptedTop);
    }
}
}
