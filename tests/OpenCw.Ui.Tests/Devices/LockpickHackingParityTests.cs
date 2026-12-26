using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using LockKind = Radicle.Interop.Native.LockKind;

namespace OpenCw.Ui.Tests;

public sealed class LockpickHackingParityTests
{
    private const string Ref = "000ABC:Fallout4.esm";
    private const string Base = "000123:Fallout4.esm";
    private const string Pin = "00000A:Fallout4.esm";
    private const string KeyItem = "000050:Fallout4.esm";

    private sealed class FakePerks : IPerkTierGate
    {
        public double Locksmith { get; set; } = DevicePerkGates.NoReach;
        public double Hacker { get; set; } = DevicePerkGates.NoReach;
        public double LockpickReach(string playerKey) => Locksmith;
        public bool Complete { get; set; } = true;
        public double HackingReach(string playerKey) => Hacker;
        public bool EvidenceComplete(string playerKey, byte entry) => Complete;
    }

    private sealed class FakeWords : IHackingWords
    {
        private readonly string[] _words;
        public FakeWords(params string[] words) => _words = words;
        public IReadOnlyList<string> OfLength(int length) => _words.Where(w => w.Length == length).ToList();
    }

    private sealed class FakeHost : IRecordTerminalHost
    {
        public double Now;
        public TerminalGmstSettings? Settings;
        public double Hacker;
        public bool Complete = true;
        public double? LockoutOverride;
        public double Lockout(string terminalId, double seconds) => LockoutOverride ?? seconds;
        public double Seconds() => Now;
        public int NextRecordSeed() => 5;
        public bool IsValid(string terminalId) => true;
        public OpenCommonwealth.Services.Ui.TextTags.ITagResolver? Tags(string terminalId) => null;
        public double Guesses(string terminalId, double baseGuesses) => baseGuesses;
        public void RunEntry(TerminalEntryRun entry) { }
        public TerminalGmstSettings? Gmst() => Settings;
        public IPerkTierGate PerkTiers(string terminalId) => new FakePerks { Hacker = Hacker, Complete = Complete };
    }

    private sealed class FakeTermRecords : ITerminalRecords
    {
        public TerminalPlacement? PlacementValue;
        public Radicle.Interop.TerminalRecord? TermValue;
        public Radicle.Interop.TerminalRecord? Terminal(string baseKey) => baseKey == Base ? TermValue : null;
        public TerminalPlacement? Placement(string refKey) => refKey == Ref ? PlacementValue : null;
    }

    private static FakeRecordReader GmstReader()
    {
        var reader = new FakeRecordReader();
        void Float(string editorId, double value)
        {
            var id = "GMST-" + editorId;
            reader.Add(id, "GMST", editorId).Scalars[GmstSettings.FloatPath] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        void Int(string editorId, int value)
        {
            var id = "GMST-" + editorId;
            reader.Add(id, "GMST", editorId).Scalars[GmstSettings.IntegerPath] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        Float("fLockpickSweetSpotNovice", 4);
        Float("fLockpickSweetSpotAdvanced", 3);
        Float("fLockpickSweetSpotExpert", 2);
        Float("fLockpickSweetSpotMaster", 1);
        Float("fLockpickXPRewardEasy", 10);
        Float("fLockpickXPRewardAverage", 20);
        Float("fLockpickXPRewardHard", 30);
        Float("fLockpickXPRewardVeryHard", 40);
        Int("iHackingMaxWords", 18);
        Int("iHackingMinWords", 7);
        Float("fHackingExperienceBase", 22);
        Float("fDiffMultXPE", 0.5);
        Float("fDiffMultXPVH", 2);
        return reader;
    }

    private static LockData Locked(LockKind kind) => new(true, 25, kind, FakeRecordReader.Key(KeyItem), 0, false);

    private static Radicle.Interop.TerminalRecord Term() =>
        new(default, default, default, default, Array.Empty<Radicle.Interop.TerminalBodyEntry>(), Array.Empty<Radicle.Interop.TerminalMenuEntry>(), Array.Empty<Radicle.Interop.TerminalHolotapeEntry>());

    [Fact]
    public void Gmst_reads_lockpick_and_hacking_values_from_records()
    {
        var reader = GmstReader();
        var lockpick = LockpickGmstSettings.Read(reader);
        Assert.Equal(4, lockpick.SweetSpotWindow(LockLevel.Novice));
        Assert.Equal(1, lockpick.SweetSpotWindow(LockLevel.Master));
        Assert.Equal(40, lockpick.XpFor(LockLevel.Master));
        Assert.Equal(10, lockpick.XpFor(LockLevel.Novice));
        var terminal = TerminalGmstSettings.Read(reader);
        Assert.Equal((7, 18), terminal.WordBounds());
        Assert.Equal(11, terminal.XpForLevel(0));
        Assert.Equal(22, terminal.XpForLevel(1));
        Assert.Equal(44, terminal.XpForLevel(3));
        Assert.Equal(0, TerminalGmstSettings.Read(new FakeRecordReader()).XpForLevel(3));
    }

    [Fact]
    public void Settings_the_plugins_do_not_define_come_from_the_game_exe()
    {
        var reader = new FakeRecordReader();
        reader.EngineDefaults[TerminalGmstSettings.XpBaseSetting] = 10;
        reader.EngineDefaults[TerminalGmstSettings.MaxWordsSetting] = 20;
        var terminal = TerminalGmstSettings.Read(reader);
        Assert.Equal(10, terminal.XpForLevel(0));
        Assert.Equal(20, terminal.MaxWords);
        reader.Add("base", "GMST", TerminalGmstSettings.XpBaseSetting).Scalars[GmstSettings.FloatPath] = "7";
        Assert.Equal(7, TerminalGmstSettings.Read(reader).XpForLevel(0));
    }

    [Fact]
    public void The_lockout_time_comes_from_the_game_ini_before_the_exe()
    {
        var reader = new FakeRecordReader();
        Assert.Equal(0, TerminalGmstSettings.Read(reader).LockoutSeconds);
        reader.EngineDefaults[TerminalGmstSettings.LockoutExeSetting] = 12;
        Assert.Equal(12, TerminalGmstSettings.Read(reader).LockoutSeconds);
        var ini = Fo4IniDocument.Parse("[Gameplay]\niTerminalLockoutTime=30");
        Assert.Equal(30, TerminalGmstSettings.Read(reader, ini).LockoutSeconds);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void Unbreakable_pins_are_never_used_up(bool unbreakable, int pinsLeft)
    {
        var items = new PlayerItems();
        items.Add(Pin, 2);
        var sessions = new BobbyPinSessions(new BobbyPinSessionsConfig(new PlayerPinStock(items, Pin),
            Unbreakable: () => unbreakable));
        var session = sessions.Start(Ref, LockLevel.Master)!;
        session.MovePick(BobbyPinSessions.SweetAngle(Ref) >= 0 ? -90 : 90);
        session.Step(1, 2.0);
        Assert.Equal(pinsLeft, items.CountOf(Pin));
    }

    [Fact]
    public void Lockpick_gate_allows_levels_up_to_the_entry_point_value()
    {
        var perks = new FakePerks { Locksmith = 1 };
        Assert.True(DevicePerkGates.LockpickGate("p", LockLevel.Advanced, perks).Allowed);
        Assert.False(DevicePerkGates.LockpickGate("p", LockLevel.Expert, perks).Allowed);
        Assert.True(DevicePerkGates.LockpickGate("p", LockLevel.Novice, new FakePerks()).Allowed);
        perks.Locksmith = 3;
        Assert.True(DevicePerkGates.LockpickGate("p", LockLevel.Master, perks).Allowed);
    }

    [Fact]
    public void Record_rules_refuse_without_rank_and_allow_with_rank()
    {
        var reader = GmstReader();
        reader.Add(Ref, "REFR").Lock = Locked(LockKind.Expert);
        var items = new PlayerItems();
        items.Add(Pin, 3);
        var sessions = new BobbyPinSessions(new PlayerPinStock(items, Pin));
        var denied = new RecordLockpickRules(reader, sessions, perks: new FakePerks { Locksmith = 0 });
        var entry = denied.Begin(Ref);
        Assert.False(entry.IsReady);
        Assert.Equal(2, entry.Gate?.RequiredRank);
        var allowed = new RecordLockpickRules(reader, sessions, perks: new FakePerks { Locksmith = 2 });
        Assert.True(allowed.Begin(Ref).IsReady);
    }

    [Fact]
    public void Record_rules_report_unreadable_perk_data_instead_of_a_denial()
    {
        var reader = GmstReader();
        reader.Add(Ref, "REFR").Lock = Locked(LockKind.Expert);
        var items = new PlayerItems();
        items.Add(Pin, 3);
        var sessions = new BobbyPinSessions(new PlayerPinStock(items, Pin));
        var options = new LockpickOptions();
        var incomplete = new RecordLockpickRules(reader, sessions, options, perks: new FakePerks { Locksmith = 0, Complete = false }).Begin(Ref);
        var denied = new RecordLockpickRules(reader, sessions, options, perks: new FakePerks { Locksmith = 0 }).Begin(Ref);
        Assert.False(incomplete.IsReady);
        Assert.True(incomplete.Gate?.Incomplete);
        Assert.Equal(options.PerkUnreadableText, incomplete.Reason);
        Assert.Equal(options.PerkRefusedText, denied.Reason);
        Assert.False(denied.Gate?.Incomplete);
    }

    [Fact]
    public void Lockpick_uses_half_width_sweet_spot_deterministic_damage_and_pick_reset()
    {
        var items = new PlayerItems();
        items.Add(Pin, 3);
        var tuning = new LockpickTuning(breakSeconds: new float?[] { 2f, 2f, 2f, 0f }, sweetSpots: new float?[] { 10f, 10f, 10f, 10f }, partialPicks: new float?[] { 20f, 20f, 20f, 20f });
        var edge = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(0, 10, new BobbyPinSessionTuning(null, tuning, 0)));
        edge.MovePick(5);
        edge.Step(1, 1);
        Assert.Equal(LockpickPhase.Solved, edge.View.Phase);

        var partial = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(0, 10, new BobbyPinSessionTuning(null, tuning, 0)));
        partial.MovePick(15);
        partial.Step(1, 0.5);
        Assert.Equal(45, partial.View.TurnAngle, 6);
        Assert.Equal(75, partial.View.Condition, 6);
        Assert.Equal(3, items.CountOf(Pin));
        partial.Step(1, 1.5);
        Assert.Equal(2, items.CountOf(Pin));
        Assert.Equal(0, partial.View.PickAngle);
        Assert.Contains("pin_break", partial.DrainCues());

        var instant = new BobbyPinSession(LockLevel.Master, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(60, 10, new BobbyPinSessionTuning(null, tuning, 0)));
        instant.MovePick(-40);
        instant.Step(1, 0.01);
        Assert.Equal(1, items.CountOf(Pin));
        Assert.Equal(0, instant.View.PickAngle);
    }

    [Fact]
    public void Gmst_sweet_spot_widens_the_window()
    {
        var gmst = new LockpickGmstSettings(new LockpickRewardValues(new LockpickSweetSpots(200, 0, 0, 0), LockpickXpValues.Empty));
        var items = new PlayerItems();
        items.Add(Pin, 1);
        var narrow = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(60, 1.5));
        var wide = new BobbyPinSession(LockLevel.Novice, new PlayerPinStock(items, Pin), new BobbyPinSessionOptions(60, 1.5, new BobbyPinSessionTuning(gmst, null, 0)));
        narrow.Step(1, 1);
        wide.Step(1, 1);
        Assert.Equal(LockpickPhase.Solved, wide.View.Phase);
        Assert.NotEqual(LockpickPhase.Solved, narrow.View.Phase);
    }

    [Fact]
    public void Hacking_gate_and_word_bounds_use_gmst()
    {
        var gmst = TerminalGmstSettings.Read(GmstReader());
        Assert.False(DevicePerkGates.HackingGate("p", 2, new FakePerks { Hacker = 1 }).Allowed);
        Assert.True(DevicePerkGates.HackingGate("p", 2, new FakePerks { Hacker = 2 }).Allowed);
        Assert.Equal(7, HackingRules.WordCount(10f, gmst.WordBounds().Min, gmst.WordBounds().Max));
        Assert.Equal(18, HackingRules.WordCount(1f, gmst.WordBounds().Min, gmst.WordBounds().Max));
    }

    [Fact]
    public void Terminal_source_reports_unreadable_perk_data_instead_of_a_denial()
    {
        var host = new FakeHost { Hacker = 0, Complete = false };
        var records = new FakeTermRecords { TermValue = Term(), PlacementValue = new TerminalPlacement(Base, TerminalLockState.Password, 2) };
        var source = new RecordTerminalSource(records, new FakeWords("COLDABCD"), host);
        Assert.Equal(RecordTerminalOptions.PerkUnreadableText, source.Open(Ref).Reason);
        host.Complete = true;
        Assert.Contains("Requires Hacker rank 3", source.Open(Ref).Reason);
    }

    [Fact]
    public void Terminal_source_gates_lockout_and_awards_xp()
    {
        var host = new FakeHost { Hacker = 0, Settings = new TerminalGmstSettings(new TerminalWordBounds(18, 7), 25, new TerminalXpValues(11, 22, 33, 44)) };
        var records = new FakeTermRecords { TermValue = Term(), PlacementValue = new TerminalPlacement(Base, TerminalLockState.Password, 2) };
        var ledger = new ContainerLedger();
        var source = new RecordTerminalSource(records, new FakeWords("COLDABCD", "CORDABCD", "HOLDABCD", "FORDABCD", "WORDABCD", "BOLDABCD", "GOLDABCD", "TOLDABCD"), host, ledger: ledger);
        Assert.Equal(TerminalOpenStatus.Unavailable, source.Open(Ref).Status);
        Assert.Equal("Requires Hacker rank 3. This terminal is locked and cannot be opened without it.", source.Open(Ref).Reason);
        host.Hacker = 2;
        var opening = source.Open(Ref);
        Assert.Equal(TerminalOpenStatus.Locked, opening.Status);
        HackXpAward? award = null;
        source.HackXpAwarded += a => award = a;
        source.HackFinished(Ref, HackingOutcome.Accepted);
        Assert.Equal(33, award?.Xp);
        Assert.True(ledger.IsUnlocked(Ref));
        host.Now = 100;
        var second = new RecordTerminalSource(records, new FakeWords("COLDABCD", "CORDABCD", "HOLDABCD", "FORDABCD", "WORDABCD", "BOLDABCD", "GOLDABCD", "TOLDABCD"), host, ledger: ledger);
        second.HackFinished(Ref, HackingOutcome.LockedOut);
        Assert.Equal(125, ledger.LockedOutUntil(Ref));
        host.Now = 200;
        host.LockoutOverride = 0;
        second.HackFinished(Ref, HackingOutcome.LockedOut);
        Assert.Equal(125, ledger.LockedOutUntil(Ref));
    }
}
