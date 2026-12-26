using System.Globalization;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using LockKind = Radicle.Interop.Native.LockKind;
using RadicleCondition = Radicle.Interop.RadicleCondition;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;
using RecipeCondition = Radicle.Interop.RecipeCondition;

namespace OpenCw.Ui.Tests;

public sealed class DeviceLockLevelTests
{
    private const string Ref = "000ABC:Fallout4.esm";
    private const string Base = "000123:Fallout4.esm";

    private static FakeRecordReader Settings(bool allBands = true)
    {
        var reader = new FakeRecordReader();
        string[] bands =
        [
            LockLevelRules.MaxEasySetting, LockLevelRules.MaxAverageSetting, LockLevelRules.MaxHardSetting, LockLevelRules.MaxVeryHardSetting,
            LockLevelRules.MaxBarredSetting, LockLevelRules.MaxChainedSetting, LockLevelRules.MaxTerminalSetting, LockLevelRules.MaxInaccessibleSetting,
        ];
        for (var i = 0; i < bands.Length - (allBands ? 0 : 1); i++)
            Add(reader, bands[i], GmstSettings.IntegerPath, (i + 1) * 10);
        Add(reader, LockLevelRules.ImpossibleSetting, GmstSettings.IntegerPath, 200);
        Add(reader, LockLevelRules.LeveledMultSetting, GmstSettings.FloatPath, 2.5);
        Add(reader, LockLevelRules.HackLevelMultSetting, GmstSettings.FloatPath, 0.25);
        return reader;
    }

    private static void Add(FakeRecordReader reader, string editorId, string path, double value) =>
        reader.Add("GMST-" + editorId, "GMST", editorId).Scalars[path] = value.ToString(CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(0, LockKind.Novice)]
    [InlineData(10, LockKind.Novice)]
    [InlineData(11, LockKind.Advanced)]
    [InlineData(40, LockKind.Master)]
    [InlineData(41, LockKind.Barred)]
    [InlineData(60, LockKind.Chained)]
    [InlineData(70, LockKind.RequiresTerminal)]
    [InlineData(80, LockKind.Inaccessible)]
    [InlineData(81, LockKind.RequiresKey)]
    public void Category_comes_from_the_game_settings(int level, LockKind expected) =>
        Assert.Equal(expected, LockLevelRules.Read(Settings())!.Kind(level));

    [Fact]
    public void A_missing_band_setting_gives_no_rules() => Assert.Null(LockLevelRules.Read(Settings(allBands: false)));

    [Theory]
    [InlineData(5, true, 3, 11)]
    [InlineData(5, true, 0, 7)]
    [InlineData(90, true, 10, 99)]
    [InlineData(200, true, 10, 200)]
    [InlineData(5, false, 10, 5)]
    public void Leveled_lock_adds_the_whole_multiplier_per_reference_level(int stored, bool leveled, int referenceLevel, int expected) =>
        Assert.Equal(expected, LockLevelRules.Read(Settings())!.Effective(stored, leveled, () => referenceLevel));

    [Theory]
    [InlineData(true, 12, 3)]
    [InlineData(true, 3, 0)]
    [InlineData(false, 12, 0)]
    public void Leveled_terminal_gets_the_hack_level_step(bool leveled, int referenceLevel, int expected) =>
        Assert.Equal(expected, LockLevelRules.Read(Settings())!.HackBonus(leveled, () => referenceLevel));

    private sealed class Facts : ILockFacts
    {
        public LockKind Kind;
        public LockKind Scripted = LockKind.Inaccessible;
        public int Bonus;
        public bool Held;
        public string? Key;
        public bool Door;

        public LockKind Lock(string refKey) => Kind;
        public bool HasKey(string refKey) => Held;
        public string? KeyName(string refKey) => Key;
        public bool Automatic(string refKey) => Door;
        public int HackLevelBonus(string refKey) => Bonus;
        public LockKind ScriptLockedKind(string refKey) => Scripted;
    }

    private sealed class Placements : ITerminalRecords
    {
        public Radicle.Interop.TerminalRecord? Terminal(string baseKey) => null;
        public TerminalPlacement? Placement(string refKey) => new(Base, TerminalLockState.Password);
    }

    [Theory]
    [InlineData(LockKind.None, 0, TerminalLockState.Unlocked, 0)]
    [InlineData(LockKind.Novice, 0, TerminalLockState.Password, 0)]
    [InlineData(LockKind.Advanced, 5, TerminalLockState.Password, 3)]
    [InlineData(LockKind.Barred, 0, TerminalLockState.Refused, 0)]
    public void Terminal_difficulty_follows_the_lock_category(LockKind kind, int bonus, TerminalLockState state, int level)
    {
        var records = new LockRatedTerminalRecords(new Placements(), new Facts { Kind = kind, Bonus = bonus });

        var placement = records.Placement(Ref)!;

        Assert.Equal(state, placement.Lock);
        Assert.Equal(level, placement.HackLevel);
    }

    [Fact]
    public void A_script_locked_reference_without_lock_data_takes_the_scripted_category()
    {
        var ledger = new ContainerLedger();
        ledger.MarkLocked(Ref);

        Assert.Equal(LockKind.Advanced, LockGate.Current(new Facts { Kind = LockKind.None, Scripted = LockKind.Advanced }, Ref, ledger));
        Assert.Equal(LockKind.Inaccessible, LockGate.Current(new Facts { Kind = LockKind.None }, Ref, ledger));
    }

    [Theory]
    [InlineData(LockKind.RequiresKey, false, "Cell Key", true, true, LockMessages.KeyOnly)]
    [InlineData(LockKind.RequiresKey, false, null, true, true, LockMessages.NoKey)]
    [InlineData(LockKind.Barred, false, null, true, true, LockMessages.Inaccessible)]
    [InlineData(LockKind.RequiresTerminal, false, null, true, true, LockMessages.TerminalOnly)]
    [InlineData(LockKind.Novice, false, null, false, false, LockMessages.NoPicks)]
    [InlineData(LockKind.Novice, false, null, true, false, LockMessages.GateFail)]
    [InlineData(LockKind.Novice, false, null, true, true, null)]
    [InlineData(LockKind.Barred, true, "Cell Key", false, false, LockMessages.OpenedWithKey)]
    public void Activating_a_lock_picks_the_first_message_that_applies(LockKind kind, bool held, string? key, bool pick, bool perk, string? setting)
    {
        var activation = LockGate.Activate(new Facts { Kind = kind, Held = held, Key = key }, Ref, new ContainerLedger(), () => pick, _ => perk);

        Assert.Equal(setting, activation.Setting);
        Assert.Equal(setting is not null && !held, activation.Stops);
    }

    [Fact]
    public void An_automatic_door_is_never_blocked_and_an_inaccessible_terminal_says_nothing()
    {
        var door = new Facts { Kind = LockKind.Barred, Door = true };
        Assert.Equal(LockAccess.Open, LockGate.Decide(door, Ref, new ContainerLedger()).Access);

        var records = new LockRatedTerminalRecords(new Placements(), new Facts { Kind = LockKind.Inaccessible, Held = true });
        var placement = records.Placement(Ref)!;
        Assert.Equal((TerminalLockState.Sealed, false), (placement.Lock, placement.HasKey));
    }

    private sealed class NoPlayerFacts : IRecipeFacts
    {
        public double? Level => null;
        public bool? HasPerk(FormKey perk) => null;
        public bool? HasKeyword(FormKey keyword) => null;
        public double? Global(FormKey global) => null;
        public int ItemCount(FormKey item) => 0;
    }

    private static RecordCondition OnSubject(string function, FormKey? param) => RecordCondition.From(new RecipeCondition(
        new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, 0, 0, 0, null, null),
        null, param, null, null));

    [Fact]
    public void Rows_on_the_terminal_are_answered_by_the_terminal_reference()
    {
        const string terminalBase = "000900:A.esm";
        var keyword = new FormKey("A.esm", 0x700);
        var reader = new FakeRecordReader();
        reader.Add(terminalBase, "TERM").Links["KWDA"] = [RecordKey.Format(keyword)];
        reader.Add(Ref, "REFR").PlacedBase = terminalBase;
        var subject = new TerminalSubject(reader, Ref, terminalBase);
        var conditions = new PlayerTerminalConditions(new NoPlayerFacts());

        Assert.Equal(CtdaVerdict.True, conditions.Evaluate([OnSubject("GetIsID", new FormKey("A.esm", 0x900))], subject));
        Assert.Equal(CtdaVerdict.False, conditions.Evaluate([OnSubject("GetIsID", new FormKey("A.esm", 0x901))], subject));
        Assert.Equal(CtdaVerdict.True, conditions.Evaluate([OnSubject("HasKeyword", keyword)], subject));
        Assert.Equal(CtdaVerdict.Unevaluable, conditions.Evaluate([OnSubject("HasKeyword", keyword)]));
    }

    [Fact]
    public void A_lockout_ends_when_game_time_passes_it()
    {
        var state = new NativeWorldState();
        new GameHourLockouts(state, 100, 20).LockOut(Ref, 360);

        Assert.True(new GameHourLockouts(state, 101.9, 20).Locked(Ref));
        Assert.False(new GameHourLockouts(state, 102, 20).Locked(Ref));
        Assert.True(state.IsEmpty);
    }

    private const string Native = "000002:A.esm";

    [Fact]
    public void Each_native_terminal_of_an_enabled_linked_reference_is_borrowed_once()
    {
        var reader = new FakeRecordReader();
        reader.Add(Ref, "REFR").Links["XLKR"] = ["000010:A.esm", "000011:A.esm", "000012:A.esm", "000013:A.esm"];
        foreach (var (turret, turretBase) in new[] { ("000011:A.esm", "000020:A.esm"), ("000012:A.esm", "000020:A.esm"), ("000013:A.esm", "000021:A.esm") })
            reader.Add(turret, "ACHR").PlacedBase = turretBase;
        reader.Add("000020:A.esm", "NPC_").Scalars["NPC_\\NativeTerminal"] = Native;
        reader.Add("000021:A.esm", "NPC_").Scalars["NPC_\\NativeTerminal"] = "000003:A.esm";

        Assert.Equal(new[] { Native }, BorrowedTerminals.Of(reader, Ref, reader.PlacedBase, key => key != "000013:A.esm"));
    }

    private sealed class NoWords : IHackingWords
    {
        public IReadOnlyList<string> OfLength(int length) => [];
    }

    private sealed class Lending : ITerminalRecords
    {
        public Radicle.Interop.TerminalRecord? Terminal(string baseKey) => baseKey == Base ? Menu(1) : baseKey == Native ? Menu(7) : null;
        public TerminalPlacement? Placement(string refKey) => new(Base, TerminalLockState.Unlocked);
        public IReadOnlyList<string> Borrowed(string refKey) => [Native];
    }

    private static Radicle.Interop.TerminalRecord Menu(ushort item)
    {
        var text = new Radicle.Interop.UiText(default, "text", 0);
        return new(new FormKey("A.esm", 1), text, text, text, [],
            [new Radicle.Interop.TerminalMenuEntry(text, text, text, Radicle.Interop.Native.TerminalItemType.DisplayText, null, item, null, null, 0)], []);
    }

    [Fact]
    public void A_borrowed_item_runs_on_the_terminal_that_lent_it()
    {
        var source = new RecordTerminalSource(new Lending(), new NoWords(), () => 0);
        var runs = new List<TerminalEntryRun>();
        source.EntryRunRequested += runs.Add;

        var entries = source.Node(Ref, Base)!.Entries;
        foreach (var entry in entries)
            source.EntryRun(Ref, Base, entry.Id);

        Assert.Equal(new[] { new TerminalEntryRun(Ref, Base, 1), new TerminalEntryRun(Ref, Native, 7) }, runs);
    }
}
