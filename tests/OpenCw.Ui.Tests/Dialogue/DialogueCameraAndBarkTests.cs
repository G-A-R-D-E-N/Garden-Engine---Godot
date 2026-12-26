using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Dialogs;
using Radicle.Interop;
using Xunit;
using DialogueInfo = Radicle.Interop.DialogueInfo;

namespace OpenCw.Ui.Tests;

public sealed class DialogueCameraAndBarkTests
{
    private static readonly FormKey Npc = new("Fallout4.esm", 0x19FD9);
    private static readonly FormKey Player = new("Fallout4.esm", 0x7);

    private static FormKey Key(uint id) => new("Fallout4.esm", id);

    private static DialogueInfoData Info(uint id, string text, string subtype = "GREE", bool player = false)
    {
        var responses = new List<DialogueResponse> { new(null, Key(0x900), 1, 0, 0, 0, 0, new DialogueText(Radicle.Interop.Native.NameKind.Inline, text, 0), null, null) };
        var info = new DialogueInfo(null, null, null, null, null, null, null, null, null, new DialogueText(Radicle.Interop.Native.NameKind.Absent, null, 0), responses, []);
        return new DialogueInfoData(Key(id), info, [text], null, [], null, player);
    }

    [Fact]
    public void A_line_carries_the_idles_its_response_names()
    {
        var plain = Info(10, "Hello.");
        var idled = plain with { Info = plain.Info with { Responses = [plain.Info.Responses[0] with { SpeakerIdle = Key(0x41), ListenerIdle = Key(0x42) }] } };

        var voice = new DialogueConversation(Npc, new FakeRecords(Topic(1, "GREE", idled))).First.Voice!;

        Assert.Equal(Key(0x41), voice.SpeakerIdle);
        Assert.Equal(Key(0x42), voice.ListenerIdle);
    }

    private static DialogueTopicData Topic(uint id, string subtype, params DialogueInfoData[] infos) =>
        new(Key(id), subtype, DialogueConversation.MiscCategory, subtype, 0, infos);

    private sealed class FakeRecords : IDialogueRecords
    {
        private readonly IReadOnlyList<DialogueTopicData> _topics;

        public FakeRecords(params DialogueTopicData[] topics) => _topics = topics;

        public DialogueCameraSettings CameraSettings { get; set; } = DialogueCameraSettings.Default;

        public string SpeakerName(FormKey npc) => "Tester";

        public FormKey? VoiceType(FormKey npc) => null;

        public IReadOnlyList<DialogueTopicData> Topics(FormKey npc) => _topics;

        public bool Eligible(FormKey npc, DialogueInfoData info) => true;
    }

    [Fact]
    public void Settings_read_GMST_values_and_keep_defaults_for_missing()
    {
        var values = new Dictionary<string, double?>
        {
            ["fAIGreetingTimer"] = 7,
            ["fAIMinGreetingDistance"] = 140,
            ["bDialogueCameraEnable:Interface"] = 0,
        };
        var read = DialogueCameraSettings.Read(name => values.GetValueOrDefault(name));
        Assert.Equal(7f, read.GreetingCooldownValue);
        Assert.Equal(2f, read.ProximityRangeValue, 3);
        Assert.False(read.Enabled);
        Assert.True(DialogueCameraSettings.Read(_ => null).Enabled);
        Assert.Equal(DialogueCameraSettings.Default.IdleChatterPauseValue, read.IdleChatterPauseValue);
    }

    [Fact]
    public void Zero_greeting_distance_disables_proximity_greetings()
    {
        var read = DialogueCameraSettings.Read(name => name == "fAIMinGreetingDistance" ? 0 : null);
        Assert.Equal(0f, read.ProximityRangeValue);
    }

    [Fact]
    public void Idle_chatter_waits_for_its_own_timer_and_the_shared_pause()
    {
        var scheduler = new BarkScheduler(DialogueCameraSettings.Default with { IdleChatterPause = 4f });
        Assert.True(scheduler.TryChatter("a", 0, () => (10f, 20f), 0.5, () => true));
        Assert.False(scheduler.TryChatter("b", 3, () => (10f, 20f), 0.5, () => true));
        Assert.True(scheduler.TryChatter("b", 4, () => (10f, 20f), 0.5, () => true));
        Assert.False(scheduler.TryChatter("A", 14, () => (10f, 20f), 0.5, () => true));
        Assert.True(scheduler.TryChatter("a", 15, () => (10f, 20f), 0.5, () => true));
    }

    [Fact]
    public void Rejected_chatter_leaves_the_shared_pause_free()
    {
        var scheduler = new BarkScheduler(DialogueCameraSettings.Default with { IdleChatterPause = 4f });
        Assert.False(scheduler.TryChatter("a", 0, () => (10f, 20f), 0.5, () => false));
        Assert.True(scheduler.TryChatter("b", 0, () => (10f, 20f), 0.5, () => true));
        Assert.False(scheduler.TryChatter("a", 4, () => (10f, 20f), 0.5, () => true));
        Assert.True(scheduler.TryChatter("a", 15, () => (10f, 20f), 0.5, () => true));
    }

    [Fact]
    public void Only_one_greeting_speaks_inside_the_exclusive_window()
    {
        var scheduler = new BarkScheduler(DialogueCameraSettings.Default with { ExclusiveGreetingCooldown = 2f });
        Assert.True(scheduler.TryTake("a", BarkKind.Proximity, 0));
        Assert.False(scheduler.TryTake("b", BarkKind.Proximity, 1));
        Assert.True(scheduler.TryTake("b", BarkKind.Proximity, 2));
    }

    [Fact]
    public void Planner_cuts_to_player_shot_when_player_speaks_and_exits_beyond_range()
    {
        var settings = DialogueCameraSettings.Default with { FovDeg = 60f };
        var npcShot = DialogueCameraPlanner.Plan(settings, false, 3f);
        var playerShot = DialogueCameraPlanner.Plan(settings, true, 3f);
        Assert.False(npcShot.LookAtPlayer);
        Assert.True(playerShot.LookAtPlayer);
        Assert.Equal(60f, playerShot.FovDeg);
        Assert.True(DialogueCameraPlanner.Plan(settings, false, settings.MaxDistanceValue + 1f).Exit);
        Assert.True(DialogueCameraPlanner.Plan(settings, false, float.NaN).Exit);
    }

    [Fact]
    public void Planner_uses_frontal_shot_when_actors_are_too_close()
    {
        var shot = DialogueCameraPlanner.Plan(null, true, 0.5f);
        Assert.Equal(0f, shot.Side);
        Assert.Equal(0f, shot.Back);
        Assert.False(shot.Exit);
    }

    [Fact]
    public void Bark_scheduler_enforces_per_kind_cooldown_and_cancel()
    {
        var scheduler = new BarkScheduler(DialogueCameraSettings.Default with { GreetingCooldown = 10f });
        Assert.True(scheduler.TryTake("ref", BarkKind.Greeting, 0));
        Assert.False(scheduler.TryTake("ref", BarkKind.Greeting, 5));
        Assert.True(scheduler.TryTake("ref", BarkKind.Combat, 5));
        Assert.True(scheduler.TryTake("other", BarkKind.Greeting, 5));
        scheduler.Cancel("ref", BarkKind.Greeting);
        Assert.True(scheduler.TryTake("ref", BarkKind.Greeting, 6));
    }

    [Fact]
    public void Bark_kinds_map_to_DIAL_subtypes()
    {
        Assert.Equal("GREE", BarkKindRules.CodeFor(BarkKind.Greeting));
        Assert.Equal("GBYE", BarkKindRules.CodeFor(BarkKind.Goodbye));
        Assert.Equal("NOTC", BarkKindRules.CodeFor(BarkKind.Combat));
        Assert.Equal("HIT_", BarkKindRules.CodeFor(BarkKind.Pain));
        Assert.Equal("DETH", BarkKindRules.CodeFor(BarkKind.Death));
        Assert.Equal("IDLE", BarkKindRules.CodeFor(BarkKind.Idle));
        Assert.Equal(BarkKind.Goodbye, BarkKindRules.KindForCode("GBYE"));
        Assert.Equal(BarkKind.Combat, BarkKindRules.KindForCode("NOTC"));
    }

    [Theory]
    [InlineData(BarkKind.Combat, "NOTC", 5)]
    [InlineData(BarkKind.Pain, "HIT_", 3)]
    [InlineData(BarkKind.Death, "DETH", 3)]
    public void Conversation_opens_shout_from_its_combat_or_detection_topic(BarkKind kind, string code, byte category)
    {
        var records = new FakeRecords(Topic(1, code, Info(10, "Fight text.", code)) with { Category = category });
        var conversation = new DialogueConversation(Npc, records, new() { OffersTrade = true, BarkOnly = true, BarkKind = kind });
        Assert.True(conversation.IsBarkOnly);
        Assert.Equal("Fight text.", conversation.First.Line);
        Assert.Empty(conversation.First.Choices);
    }

    [Fact]
    public void A_shout_that_would_start_a_scene_is_not_spoken()
    {
        var info = Info(14, "Scene line.", "DETH");
        info = info with { Info = info.Info with { StartScene = Npc } };
        var conversation = new DialogueConversation(Npc, new FakeRecords(Topic(1, "DETH", info) with { Category = 3 }),
            new() { BarkOnly = true, BarkKind = BarkKind.Death });

        Assert.NotEqual("Scene line.", conversation.First.Line);
    }

    [Fact]
    public void Two_line_shout_runs_its_end_result_only_after_its_last_line()
    {
        var info = Info(13, "First.", "DETH");
        info = info with
        {
            Info = info.Info with { Responses = [info.Info.Responses[0], info.Info.Responses[0]] },
            Texts = ["First.", "Second."],
            Result = new InfoResult(null, 5, false),
        };
        var effects = new CountingEnds();
        var conversation = new DialogueConversation(Npc, new FakeRecords(Topic(1, "DETH", info) with { Category = 3 }),
            new() { Effects = effects, BarkOnly = true, BarkKind = BarkKind.Death });

        var lines = conversation.Heard(conversation.First);

        Assert.Equal(["First.", "Second."], lines.Select(l => l.Line));
        Assert.Equal(0, effects.Ends);
        conversation.NodeFinished(lines[^1].Id);
        Assert.Equal(1, effects.Ends);
    }

    [Theory]
    [InlineData("played out", new[] { 2001, 3001, 4001 }, new[] { "b", "c" }, 1)]
    [InlineData("cut off", new[] { 2001 }, new string[0], 1)]
    [InlineData("loaded over", new[] { 2001 }, new string[0], 0)]
    public void Shout_lines_wait_their_turn_and_end_once(string how, int[] waits, string[] said, int ends)
    {
        DialogueNode[] lines = [new("a", "N", "One.", [], 2000), new("b", "N", "Two.", [], 3000), new("c", "N", "Three.", [], 4000)];
        var timers = new Queue<(int Ms, Action Then)>();
        var waited = new List<int>();
        var heard = new List<string>();
        int stops = 0, done = 0;
        bool current = true;

        BarkRun.Play(lines[0] with { LineDurationMs = 2001 }, lines,
            (ms, then) => timers.Enqueue((ms, then)), () => current, () => stops,
            line => { heard.Add(line.Id); return line with { LineDurationMs = line.LineDurationMs + 1 }; },
            () => done++);
        if (how == "cut off") stops++;
        if (how == "loaded over") current = false;
        while (timers.TryDequeue(out var timer))
        {
            waited.Add(timer.Ms);
            timer.Then();
        }

        Assert.Equal(waits, waited);
        Assert.Equal(said, heard);
        Assert.Equal(ends, done);
    }

    [Fact]
    public void Single_line_shout_ends_after_its_line_plays()
    {
        var line = new DialogueNode("a", "N", "One.", [], 2000);
        var timers = new Queue<(int Ms, Action Then)>();
        int done = 0;

        BarkRun.Play(line, new[] { line }, (ms, then) => timers.Enqueue((ms, then)), () => true, () => 0, n => n, () => done++);
        Assert.Equal(0, done);
        timers.Dequeue().Then();
        Assert.Equal(1, done);
    }

    private sealed class CountingEnds : IDialogueEffects
    {
        public int Ends { get; private set; }

        public IReadOnlyList<EffectOutcome> RunEffects(DialogueInfoData info, bool end)
        {
            if (end) Ends++;
            return [];
        }
    }

    [Fact]
    public void Conversation_opens_goodbye_bark_from_GOOD_topic()
    {
        var records = new FakeRecords(Topic(1, "GBYE", Info(11, "Farewell text.", "GBYE")));
        var conversation = new DialogueConversation(Npc, records, new() { BarkOnly = true, BarkKind = BarkKind.Goodbye });
        Assert.Equal("Farewell text.", conversation.First.Line);
    }

    [Fact]
    public void Conversation_player_line_carries_player_voice_flag_for_camera_cut()
    {
        var records = new FakeRecords(Topic(1, "GREE", Info(12, "Player asks.", "GREE", player: true)));
        var conversation = new DialogueConversation(Npc, records);
        var node = conversation.First;
        Assert.True(node.Voice?.PlayerLine == true || node.SpeakerName == DialogueConversation.PlayerSpeakerName);
    }

    [Fact]
    public void Conversation_uses_speaker_name_override_for_alias_named_npcs()
    {
        var records = new FakeRecords(Topic(1, "GREE", Info(15, "Just getting ready.", "GREE")));
        var withOverride = new DialogueConversation(Npc, records, new() { BarkOnly = true, SpeakerNameOverride = "  Nora  " });
        Assert.Equal("Nora", withOverride.First.SpeakerName);

        var blankOverride = new DialogueConversation(Npc, records, new() { BarkOnly = true, SpeakerNameOverride = "   " });
        Assert.Equal(records.SpeakerName(Npc), blankOverride.First.SpeakerName);
    }

    [Fact]
    public void Conversation_uses_live_player_display_name_reader_for_player_lines()
    {
        var previous = DialogueConversation.PlayerDisplayNameReader;
        try
        {
            var records = new FakeRecords(Topic(1, "GREE", Info(16, "Hello there.", "GREE", player: true)));
            DialogueConversation.PlayerDisplayNameReader = () => "  Sole Survivor  ";
            var conversation = new DialogueConversation(Npc, records);
            Assert.Equal("Sole Survivor", conversation.First.SpeakerName);

            DialogueConversation.PlayerDisplayNameReader = () => "   ";
            var fallback = new DialogueConversation(Npc, records);
            Assert.Equal(DialogueConversation.PlayerSpeakerName, fallback.First.SpeakerName);
        }
        finally
        {
            DialogueConversation.PlayerDisplayNameReader = previous;
        }
    }
}
