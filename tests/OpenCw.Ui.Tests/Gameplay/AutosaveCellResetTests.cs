using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Simulation;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using PlacedRefFlags = OpenCommonwealth.Services.PlacedRefFlags;
using SchemaRecordFlags = OpenCommonwealth.Services.Combat.SchemaRecordFlags;

namespace OpenCw.Ui.Tests;

public sealed class AutosaveCellResetTests
{
    private const string RespawnCell = "000001:Test.esm";
    private const string RespawnCleared = "000002:Test.esm";
    private const string Zone = "000003:Test.esm";
    private const string ZoneOpen = "000004:Test.esm";
    private const string Cell = "000010:Test.esm";
    private const string CellCleared = "000011:Test.esm";

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(RespawnCell, "GMST", "iHoursToRespawnCell").Scalars["GMST\\IntegerValue"] = "48";
        reader.Add(RespawnCleared, "GMST", "iHoursToRespawnCellCleared").Scalars["GMST\\IntegerValue"] = "120";
        reader.Add(Zone, "ECZN").Scalars["ECZN\\Flags"] = "1";
        reader.Add(ZoneOpen, "ECZN").Scalars["ECZN\\Flags"] = "0";
        reader.Add(Cell, "CELL").Scalars["CELL\\EncounterZone"] = ZoneOpen;
        reader.Add(CellCleared, "CELL").Scalars["CELL\\EncounterZone"] = ZoneOpen;
        return reader;
    }

    private static AutosavePreferences Prefs() => new(true, 10, true, true, true, true, true);

    [Fact]
    public void RespawnHoursComeFromGmstsViaReader()
    {
        var service = new AutosaveCellResetService(Reader());
        Assert.Equal(48, service.Hours.RespawnHours);
        Assert.Equal(120, service.Hours.RespawnClearedHours);
    }

    [Fact]
    public void MissingGmstsMeanNoReset()
    {
        var service = new AutosaveCellResetService(new FakeRecordReader());
        service.RecordCellDeparted(Cell, 0);
        Assert.False(service.RecordCellEntered(Cell, 100000));
        Assert.False(service.EvaluateCellReset(Cell, 100000).ShouldReset);
    }

    [Fact]
    public void NormalCellResetsOnlyAfterRespawnHoursSinceDeparture()
    {
        var service = new AutosaveCellResetService(Reader());
        Assert.True(service.RecordCellDeparted(Cell, 100));
        Assert.False(service.EvaluateCellReset(Cell, 148).ShouldReset);
        Assert.True(service.RecordCellEntered(Cell, 149));
        Assert.Null(service.VisitOf(Cell));
    }

    [Theory]
    [InlineData(10.9, 178.95, false)]
    [InlineData(10.9, 179.0, true)]
    [InlineData(10.0, 178.5, false)]
    public void RespawnCountsWholeGameHours(double left, double now, bool due)
    {
        var reader = Reader();
        reader.Records[RespawnCell].Scalars["GMST\\IntegerValue"] = "168";
        var service = new AutosaveCellResetService(reader);
        Assert.True(service.RecordCellDeparted(Cell, left));

        var evaluation = service.EvaluateCellReset(Cell, now);

        Assert.Equal(due, evaluation.ShouldReset);
        Assert.Equal(now - left, evaluation.ElapsedHours);
    }

    [Fact]
    public void AnOccupiedCellDoesNotResetAfterASaveAndLoad()
    {
        var saved = new AutosaveCellResetService(Reader());
        saved.RecordCellDeparted(Cell, 100);
        Assert.False(saved.RecordCellEntered(Cell, 120));

        var loaded = new AutosaveCellResetService(Reader());
        loaded.Apply(saved.Sections());

        Assert.False(loaded.RecordCellEntered(Cell, 200));
    }

    [Fact]
    public void ClearedCellUsesClearedRespawnHours()
    {
        var service = new AutosaveCellResetService(Reader());
        Assert.True(service.RecordCellDeparted(CellCleared, 0, cleared: true));
        Assert.False(service.EvaluateCellReset(CellCleared, 120).ShouldReset);
        Assert.True(service.RecordCellEntered(CellCleared, 121));
    }

    [Fact]
    public void NeverResetsZoneKeepsItsReferencesButNotTheCellTimer()
    {
        var service = new AutosaveCellResetService(Reader());
        Assert.True(service.NeverResets(Zone));
        Assert.False(service.NeverResets(ZoneOpen));
        Assert.True(service.RecordCellDeparted(Cell, 0, Zone));
        Assert.False(service.RecordCellEntered(Cell, 10000));
        Assert.Null(service.VisitOf(Cell));
    }

    [Fact]
    public void AnUnrecordedReferenceUsesTheCellsZoneAndARecordedOneItsOwn()
    {
        var reader = Reader();
        reader.Records[Cell].Scalars["CELL\\EncounterZone"] = Zone;
        reader.Add("000021:Test.esm", "REFR").Scalars["REFR\\EncounterZone"] = ZoneOpen;
        var service = new AutosaveCellResetService(reader);

        var plants = new HarvestedPlants();
        plants.Mark("000020:Test.esm", Cell);
        plants.Mark("000021:Test.esm", Cell);
        plants.Regrow(Cell, refKey => service.ZoneNeverResets(refKey, Cell));

        Assert.True(plants.Has("000020:Test.esm"));
        Assert.False(plants.Has("000021:Test.esm"));
    }

    [Fact]
    public void EncounterZoneIsResolvedFromCellRecord()
    {
        var service = new AutosaveCellResetService(Reader());
        Assert.Equal(ZoneOpen, service.EncounterZoneOf(Cell));
        Assert.True(service.RecordCellDeparted(Cell, 10));
        Assert.Equal(ZoneOpen, service.VisitOf(Cell)?.EncounterZoneKey);
        Assert.Null(service.LastEnteredAtHours(Cell));
        Assert.False(service.RecordCellEntered(Cell, 10));
        Assert.Equal(10, service.LastEnteredAtHours(Cell) ?? -1);
    }

    [Theory]
    [InlineData(AutosaveTrigger.Rest)]
    [InlineData(AutosaveTrigger.Wait)]
    [InlineData(AutosaveTrigger.Travel)]
    [InlineData(AutosaveTrigger.PipBoy)]
    [InlineData(AutosaveTrigger.CellTransition)]
    public void EachTriggerAutosavesWhenEnabled(AutosaveTrigger trigger)
    {
        var service = new AutosaveCellResetService(null);
        var decision = service.EvaluateAutosave(trigger, Prefs(), inCombat: false, playerDead: false);
        Assert.True(decision.ShouldSave);
        Assert.Equal("autosave", decision.Slot);
    }

    [Fact]
    public void CombatSuppressesOnlyThePipBoyAutosaveAndDeathSuppressesAll()
    {
        var service = new AutosaveCellResetService(null);
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.PipBoy, Prefs(), inCombat: true, playerDead: false).ShouldSave);
        Assert.True(service.EvaluateAutosave(AutosaveTrigger.Travel, Prefs(), inCombat: true, playerDead: false).ShouldSave);
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.Rest, Prefs(), inCombat: false, playerDead: true).ShouldSave);
        Assert.Equal("autosave", service.PeekNextAutosaveSlot());
    }

    [Fact]
    public void AutosaveRespectEachPreferenceToggle()
    {
        var service = new AutosaveCellResetService(null);
        var prefs = Prefs() with { SaveOnWait = false, SaveOnRest = false };
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.Wait, prefs, false, false).ShouldSave);
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.Rest, prefs, false, false).ShouldSave);
        Assert.True(service.EvaluateAutosave(AutosaveTrigger.Travel, prefs, false, false).ShouldSave);
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.Travel, Prefs() with { Enabled = false }, false, false).ShouldSave);
    }

    [Fact]
    public void RollingSlotsCycleAutosaveAutosave1Autosave2()
    {
        var service = new AutosaveCellResetService(null);
        Assert.Equal("autosave", service.NextAutosaveSlot());
        Assert.Equal("autosave_1", service.NextAutosaveSlot());
        Assert.Equal("autosave_2", service.NextAutosaveSlot());
        Assert.Equal("autosave", service.NextAutosaveSlot());
    }

    [Fact]
    public void RollingSlotsReuseTheMissingThenOldestSaveAfterARestart()
    {
        var written = new Dictionary<string, DateTimeOffset>
        {
            ["autosave"] = DateTimeOffset.UnixEpoch.AddHours(3),
            ["autosave_1"] = DateTimeOffset.UnixEpoch.AddHours(2),
        };
        var service = new AutosaveCellResetService(null, slot => written.TryGetValue(slot, out var at) ? at : null);
        Assert.Equal("autosave_2", service.PeekNextAutosaveSlot());
        written["autosave_2"] = DateTimeOffset.UnixEpoch.AddHours(4);
        Assert.Equal("autosave_1", service.PeekNextAutosaveSlot());
    }

    [Fact]
    public void PipBoyAutosaveWaitsForTheIntervalAfterTheLastOne()
    {
        var now = 1000.0;
        var service = new AutosaveCellResetService(null, realSeconds: () => now);
        Assert.True(service.TryExecuteAutosave(AutosaveTrigger.PipBoy, Prefs(), false, false, _ => true).ShouldSave);
        now += 600;
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.PipBoy, Prefs(), false, false).ShouldSave);
        Assert.True(service.EvaluateAutosave(AutosaveTrigger.Travel, Prefs(), false, false).ShouldSave);
        now += 1;
        Assert.True(service.EvaluateAutosave(AutosaveTrigger.PipBoy, Prefs(), false, false).ShouldSave);
    }

    [Fact]
    public void GameSettingsGiveTheSlotCountAndCanDisableAutosaves()
    {
        var settings = new Dictionary<string, int> { ["iAutoSaveCount:SaveGame"] = 2 };
        var service = new AutosaveCellResetService(null, setting: name => settings.TryGetValue(name, out var value) ? value : null);
        Assert.Equal(new[] { "autosave", "autosave_1" }, service.Slots);
        settings["bAllowScriptedAutosave:SaveGame"] = 0;
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.Script, Prefs(), false, false).ShouldSave);
        Assert.True(service.EvaluateAutosave(AutosaveTrigger.Rest, Prefs(), false, false).ShouldSave);
        settings["bDisableAutoSave:SaveGame"] = 1;
        Assert.False(service.EvaluateAutosave(AutosaveTrigger.Rest, Prefs(), false, false).ShouldSave);
    }

    [Fact]
    public void SettingsSnapshotCarriesAutosaveToggles()
    {
        var values = new Dictionary<string, SettingValue>
        {
            ["gameplay.autosave"] = SettingValue.Toggle(true),
            ["gameplay.autosave_interval"] = SettingValue.Choice("15"),
            ["gameplay.save_on_rest"] = SettingValue.Toggle(false),
            ["gameplay.save_on_wait"] = SettingValue.Toggle(false),
            ["gameplay.save_on_travel"] = SettingValue.Toggle(true),
            ["gameplay.save_on_pipboy"] = SettingValue.Toggle(false),
            ["gameplay.save_on_cell_transition"] = SettingValue.Toggle(true),
        };
        var snapshot = SettingsSnapshot.From(id => values.TryGetValue(id, out var v) ? v : SettingValue.Toggle(true));
        Assert.True(snapshot.Autosave);
        Assert.Equal(15, snapshot.AutosaveMinutes);
        Assert.False(snapshot.SaveOnRest);
        Assert.False(snapshot.SaveOnWait);
        Assert.True(snapshot.SaveOnTravel);
        Assert.False(snapshot.SaveOnPipBoy);
        Assert.True(snapshot.SaveOnCellTransition);
    }

    [Fact]
    public void FailedAutosaveDoesNotAdvanceRollingSlotCounter()
    {
        var service = new AutosaveCellResetService(null);
        var evaluated = service.EvaluateAutosave(AutosaveTrigger.CellTransition, Prefs(), inCombat: false, playerDead: false);
        Assert.True(evaluated.ShouldSave);
        Assert.Equal("autosave", evaluated.Slot);
        Assert.Equal("autosave", service.PeekNextAutosaveSlot());

        var failed = service.TryExecuteAutosave(AutosaveTrigger.CellTransition, Prefs(), inCombat: false, playerDead: false, _ => false);
        Assert.False(failed.ShouldSave);
        Assert.Equal("save-failed", failed.Reason);
        Assert.Equal("autosave", service.PeekNextAutosaveSlot());

        var savedSlots = new List<string>();
        var first = service.TryExecuteAutosave(AutosaveTrigger.CellTransition, Prefs(), inCombat: false, playerDead: false, slot => { savedSlots.Add(slot); return true; });
        var second = service.TryExecuteAutosave(AutosaveTrigger.CellTransition, Prefs(), inCombat: false, playerDead: false, slot => { savedSlots.Add(slot); return true; });
        Assert.True(first.ShouldSave);
        Assert.True(second.ShouldSave);
        Assert.Equal(new[] { "autosave", "autosave_1" }, savedSlots);
        Assert.Equal("autosave_2", service.PeekNextAutosaveSlot());
    }

    [Fact]
    public void SingleDoorTransitionTriggersAtMostOneRollingAutosave()
    {
        var service = new AutosaveCellResetService(null);
        var savedSlots = new List<string>();
        using (service.BeginCellTransition())
        {
            var depart = service.TryExecuteAutosave(AutosaveTrigger.CellTransition, Prefs(), inCombat: false, playerDead: false, slot => { savedSlots.Add(slot); return true; });
            var leaveInterior = service.TryExecuteAutosave(AutosaveTrigger.CellTransition, Prefs(), inCombat: false, playerDead: false, slot => { savedSlots.Add(slot); return true; });
            Assert.True(depart.ShouldSave);
            Assert.False(leaveInterior.ShouldSave);
            Assert.Equal("transition-already-saved", leaveInterior.Reason);
        }
        Assert.Single(savedSlots);
        Assert.Equal("autosave", savedSlots[0]);
        Assert.Equal("autosave_1", service.PeekNextAutosaveSlot());

        using (service.BeginCellTransition())
        {
            var nextTravel = service.TryExecuteAutosave(AutosaveTrigger.CellTransition, Prefs(), inCombat: false, playerDead: false, slot => { savedSlots.Add(slot); return true; });
            Assert.True(nextTravel.ShouldSave);
            Assert.Equal("autosave_1", nextTravel.Slot);
        }
        Assert.Equal(new[] { "autosave", "autosave_1" }, savedSlots);
    }

    [Fact]
    public void ScriptAutosaveRefusalNeverWritesFallbackSave()
    {
        var service = new AutosaveCellResetService(null);
        var slotCalls = 0;
        var fallbackCalls = 0;

        Assert.False(service.TryExecuteScriptAutosave(Prefs(), inCombat: false, playerDead: true, hasCellRoot: true, _ => { slotCalls++; return true; }, () => fallbackCalls++).ShouldSave);
        Assert.False(service.TryExecuteScriptAutosave(Prefs() with { Enabled = false }, inCombat: false, playerDead: false, hasCellRoot: true, _ => { slotCalls++; return true; }, () => fallbackCalls++).ShouldSave);
        Assert.False(service.TryExecuteScriptAutosave(Prefs(), inCombat: false, playerDead: false, hasCellRoot: true, _ => { slotCalls++; return false; }, () => fallbackCalls++).ShouldSave);
        Assert.Equal(1, slotCalls);
        Assert.Equal(0, fallbackCalls);
        Assert.Equal("autosave", service.PeekNextAutosaveSlot());

        Assert.True(service.TryExecuteScriptAutosave(Prefs(), inCombat: false, playerDead: false, hasCellRoot: false, _ => { slotCalls++; return true; }, () => fallbackCalls++).ShouldSave);
        Assert.Equal(1, fallbackCalls);
    }

    [Fact]
    public void OnlyRecordFlaggedActorsAndContainersReset()
    {
        var ground = PlacedBit("REFR", "CONT", PlacedRefFlags.Ground);
        var startsDead = PlacedBit("ACHR", "NPC_", PlacedRefFlags.StartsDead);
        using var file = PluginFile.Create("CellReset.esp");
        var respawningNpc = BaseRecord(file, "NPC_", "ACBS", Acbs(NpcRespawn));
        var uniqueNpc = BaseRecord(file, "NPC_", "ACBS", Acbs(0));
        var respawningChest = BaseRecord(file, "CONT", "DATA", Container(ContainerRespawns));
        var keptChest = BaseRecord(file, "CONT", "DATA", Container(0));
        var item = BaseRecord(file, "MISC", "DATA", new byte[8]);
        var cell = file.CreateInteriorCell("ResetCell");
        var frozenZone = BaseRecord(file, "ECZN", "DATA", new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0 });
        var openZone = BaseRecord(file, "ECZN", "DATA", new byte[12]);
        var frozenCell = file.CreateInteriorCell("FrozenCell");
        Zoned(file, frozenCell, frozenZone);
        var frozenRaider = Placed(file, frozenCell, "ACHR", respawningNpc, 0);
        var ownZoneRaider = Placed(file, frozenCell, "ACHR", respawningNpc, 0);
        Zoned(file, ownZoneRaider, openZone);
        var zeroZoneRaider = Placed(file, frozenCell, "ACHR", respawningNpc, 0);
        file.SetSubrecordBytes(zeroZoneRaider, "XEZN", new byte[4]);
        var frozenChest = Placed(file, frozenCell, "REFR", respawningChest, 0);
        var ownZoneChest = Placed(file, frozenCell, "REFR", respawningChest, 0);
        Zoned(file, ownZoneChest, openZone);
        var raider = Placed(file, cell, "ACHR", respawningNpc, 0);
        var chest = Placed(file, cell, "REFR", respawningChest, 0);
        var groundedChest = Placed(file, cell, "REFR", respawningChest, ground);
        var kept = new[]
        {
            ("an actor whose base does not respawn", Placed(file, cell, "ACHR", uniqueNpc, 0)),
            ("a respawning actor that starts dead", Placed(file, cell, "ACHR", respawningNpc, startsDead)),
            ("a container that does not respawn", Placed(file, cell, "REFR", keptChest, 0)),
            ("an item", Placed(file, cell, "REFR", item, 0)),
        };
        var directory = Directory.CreateTempSubdirectory("garden-cell-reset-");
        try
        {
            var path = Path.Combine(directory.FullName, "CellReset.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var service = new AutosaveCellResetService(new RadicleRecordReader(environment));

            Assert.True(service.ResetsReference(RecordKey.Format(raider)));
            Assert.True(service.ResetsReference(RecordKey.Format(chest)));
            Assert.True(service.ResetsReference(RecordKey.Format(groundedChest)));
            Assert.False(service.ResetsReference(RecordKey.Format(frozenRaider)));
            Assert.True(service.ResetsReference(RecordKey.Format(ownZoneRaider)));
            Assert.False(service.ResetsReference(RecordKey.Format(zeroZoneRaider)));
            Assert.False(service.ResetsReference(RecordKey.Format(frozenChest)));
            Assert.True(service.ResetsReference(RecordKey.Format(ownZoneChest)));
            Assert.Empty(Mismatches(service, kept, expected: false));
            Assert.False(service.ResetsReference("000FFF:CellReset.esp"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void DoorsAndTerminalsRestoreUnlessFlaggedNoRespawnOrInAFrozenZone()
    {
        var noRespawn = PlacedBit("REFR", "DOOR", PlacedRefFlags.NoRespawn);
        using var file = PluginFile.Create("CellRestore.esp");
        var door = BaseRecord(file, "DOOR", "FNAM", new byte[1]);
        var terminal = BaseRecord(file, "TERM", "FNAM", new byte[2]);
        var item = BaseRecord(file, "MISC", "DATA", new byte[8]);
        var cell = file.CreateInteriorCell("RestoreCell");
        var frozenZone = BaseRecord(file, "ECZN", "DATA", new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0 });
        var placedDoor = Placed(file, cell, "REFR", door, 0);
        var placedTerminal = Placed(file, cell, "REFR", terminal, 0);
        var keptDoor = Placed(file, cell, "REFR", door, noRespawn);
        var keptTerminal = Placed(file, cell, "REFR", terminal, noRespawn);
        var frozenDoor = Placed(file, cell, "REFR", door, 0);
        Zoned(file, frozenDoor, frozenZone);
        var placedItem = Placed(file, cell, "REFR", item, 0);
        var directory = Directory.CreateTempSubdirectory("garden-cell-restore-");
        try
        {
            var path = Path.Combine(directory.FullName, "CellRestore.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var service = new AutosaveCellResetService(new RadicleRecordReader(environment));

            Assert.True(service.RestoresReference(RecordKey.Format(placedDoor)));
            Assert.True(service.RestoresReference(RecordKey.Format(placedTerminal)));
            Assert.False(service.RestoresReference(RecordKey.Format(keptDoor)));
            Assert.False(service.RestoresReference(RecordKey.Format(keptTerminal)));
            Assert.False(service.RestoresReference(RecordKey.Format(frozenDoor)));
            Assert.False(service.RestoresReference(RecordKey.Format(placedItem)));
            Assert.True(service.FlaggedNoRespawn(RecordKey.Format(keptDoor)));
            Assert.False(service.FlaggedNoRespawn(RecordKey.Format(placedItem)));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void RestoringAuthoredStateDropsSavedDoorAndLockChanges()
    {
        var ledger = new ContainerLedger();
        ledger.SetOpened("door", true);
        ledger.MarkUnlocked("door");
        ledger.LockOut("door", 5);

        ledger.RestoreAuthoredState("door");

        Assert.False(ledger.IsOpened("door"));
        Assert.False(ledger.IsUnlocked("door"));
        Assert.Null(ledger.LockedOutUntil("door"));

        var changed = new System.Collections.Generic.List<string>();
        ledger.MarkLocked("safe");
        ledger.LockStateChanged += changed.Add;
        ledger.RestoreAuthoredState("safe");

        Assert.Equal("safe", Assert.Single(changed));
    }

    [Fact]
    public void ANeverResetsCellClearsSpawnPinsOnlyForActorsTheLedgerResets()
    {
        using var file = PluginFile.Create("CellPins.esp");
        var respawningNpc = BaseRecord(file, "NPC_", "ACBS", Acbs(NpcRespawn));
        var uniqueNpc = BaseRecord(file, "NPC_", "ACBS", Acbs(0));
        var frozenZone = BaseRecord(file, "ECZN", "DATA", new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0 });
        var openZone = BaseRecord(file, "ECZN", "DATA", new byte[12]);
        var frozenCell = file.CreateInteriorCell("FrozenCell");
        Zoned(file, frozenCell, frozenZone);
        var openCell = file.CreateInteriorCell("OpenCell");
        var respawning = Placed(file, frozenCell, "ACHR", respawningNpc, 0);
        var unique = Placed(file, frozenCell, "ACHR", uniqueNpc, 0);
        var holder = Placed(file, frozenCell, "ACHR", respawningNpc, 0);
        foreach (var actor in new[] { respawning, unique, holder }) Zoned(file, actor, openZone);
        var cellZoned = Placed(file, frozenCell, "ACHR", respawningNpc, 0);
        var openUnique = Placed(file, openCell, "ACHR", uniqueNpc, 0);
        var openHolder = Placed(file, openCell, "ACHR", respawningNpc, 0);
        var ledger = new ContainerLedger();
        ledger.HeldReferences["000020:Test.esm"] = (RecordKey.Format(holder), "000021:Test.esm", 1);
        ledger.HeldReferences["000022:Test.esm"] = (RecordKey.Format(openHolder), "000021:Test.esm", 1);
        var directory = Directory.CreateTempSubdirectory("garden-cell-pins-");
        try
        {
            var path = Path.Combine(directory.FullName, "CellPins.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var service = new AutosaveCellResetService(new RadicleRecordReader(environment));
            bool Clears(FormKey cell, FormKey actor) =>
                service.ClearsSpawnPins(RecordKey.Format(cell), RecordKey.Format(actor), ledger.HoldsTrackedReference);

            Assert.True(Clears(frozenCell, respawning));
            Assert.False(Clears(frozenCell, unique));
            Assert.False(Clears(frozenCell, holder));
            Assert.False(Clears(frozenCell, cellZoned));
            Assert.False(service.ClearsSpawnPins(RecordKey.Format(frozenCell), "spawned", ledger.HoldsTrackedReference));
            Assert.True(Clears(openCell, openUnique));
            Assert.True(Clears(openCell, openHolder));
            Assert.True(service.ClearsSpawnPins(RecordKey.Format(openCell), "spawned", ledger.HoldsTrackedReference));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void CellVisitsSurviveASaveAndAnEmptySaveClearsThem()
    {
        var saved = new AutosaveCellResetService(Reader());
        Assert.Empty(saved.Sections());
        saved.RecordCellDeparted(Cell, 100);

        var loaded = new AutosaveCellResetService(Reader());
        loaded.RecordCellDeparted(CellCleared, 1);
        loaded.Apply(saved.Sections());

        Assert.Equal(saved.VisitOf(Cell), loaded.VisitOf(Cell));
        Assert.Null(loaded.VisitOf(CellCleared));
        Assert.True(loaded.RecordCellEntered(Cell, 149));

        loaded.RecordCellDeparted(Cell, 200);
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.Equal(0, loaded.TrackedCells);
    }

    [Fact]
    public void ActorsTakeTheRespawnFlagFromTheirBaseDataTemplate()
    {
        var baseData = TemplateSlot("Base Data");
        var traits = checked((ushort)OpenCommonwealth.NpcTemplates.TraitsFlag);
        using var file = PluginFile.Create("CellResetTemplates.esp");
        var respawning = BaseRecord(file, "NPC_", "ACBS", Acbs(NpcRespawn));
        var unique = BaseRecord(file, "NPC_", "ACBS", Acbs(0));
        var inherits = Templated(file, 0, baseData, respawning);
        var chained = Templated(file, 0, baseData, inherits);
        var overridden = Templated(file, NpcRespawn, baseData, unique);
        var everyRespawns = LeveledList(file, respawning, inherits);
        var nested = LeveledList(file, everyRespawns, respawning);
        var mixed = LeveledList(file, respawning, unique);
        var fromList = Templated(file, 0, baseData, nested);
        var fromMixedList = Templated(file, NpcRespawn, baseData, mixed);
        var otherSlot = Templated(file, NpcRespawn, traits, unique);
        var cell = file.CreateInteriorCell("TemplateCell");
        var reset = new[] { ("inherits", inherits), ("chained", chained), ("other slot", otherSlot), ("from list", fromList) }
            .Select(npc => (npc.Item1, Placed(file, cell, "ACHR", npc.Item2, 0))).ToArray();
        var kept = new[] { ("overridden", overridden), ("from mixed list", fromMixedList) }
            .Select(npc => (npc.Item1, Placed(file, cell, "ACHR", npc.Item2, 0))).ToArray();
        var directory = Directory.CreateTempSubdirectory("garden-cell-templates-");
        try
        {
            var path = Path.Combine(directory.FullName, "CellResetTemplates.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var service = new AutosaveCellResetService(new RadicleRecordReader(environment));

            Assert.Empty(Mismatches(service, reset, expected: true));
            Assert.Empty(Mismatches(service, kept, expected: false));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void EnteredAtSurvivesASaveAndAnEmptySaveClearsIt()
    {
        var saved = new AutosaveCellResetService(Reader());
        saved.RecordCellEntered(Cell, 90);
        saved.RecordCellDeparted(Cell, 100);

        var loaded = new AutosaveCellResetService(Reader());
        loaded.Apply(saved.Sections());
        Assert.Equal(90, loaded.LastEnteredAtHours(Cell));

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.Null(loaded.LastEnteredAtHours(Cell));
        Assert.Null(loaded.VisitOf(Cell));
    }

    [Fact]
    public void ADepthCutOffDoesNotPoisonLaterShallowerLookups()
    {
        var baseData = TemplateSlot("Base Data");
        using var file = PluginFile.Create("CellResetDepth.esp");
        var respawning = BaseRecord(file, "NPC_", "ACBS", Acbs(NpcRespawn));
        var lists = new List<FormKey> { LeveledList(file, respawning) };
        for (var i = 0; i < 9; i++) lists.Add(LeveledList(file, lists[^1]));
        var deep = Templated(file, 0, baseData, lists[^1]);
        var shallow = Templated(file, 0, baseData, lists[2]);
        var cell = file.CreateInteriorCell("DepthCell");
        var deepRef = Placed(file, cell, "ACHR", deep, 0);
        var shallowRef = Placed(file, cell, "ACHR", shallow, 0);
        var directory = Directory.CreateTempSubdirectory("garden-cell-depth-");
        try
        {
            var path = Path.Combine(directory.FullName, "CellResetDepth.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var service = new AutosaveCellResetService(new RadicleRecordReader(environment));

            Assert.False(service.ResetsReference(RecordKey.Format(deepRef)));
            Assert.True(service.ResetsReference(RecordKey.Format(shallowRef)));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void UnfinishedCellResetsAreKeptPerCellAndDroppedByALoadOrAClear()
    {
        var service = new AutosaveCellResetService(null);
        Assert.Null(service.PendingResets(Cell));

        service.SetPendingResets(Cell, ["000100:Test.esm"]);
        Assert.True(service.PendingResets(Cell)!.Contains("000100:TEST.esm"));
        Assert.Null(service.PendingResets(CellCleared));

        service.SetPendingResets(Cell, []);
        Assert.Null(service.PendingResets(Cell));

        service.SetPendingResets(Cell, ["000100:Test.esm"]);
        service.Apply(new Dictionary<string, byte[]>());
        Assert.Null(service.PendingResets(Cell));

        service.SetPendingResets(Cell, ["000100:Test.esm"]);
        service.Clear();
        Assert.Null(service.PendingResets(Cell));
    }

    [Fact]
    public void UnfinishedCellResetsSurviveASaveEvenWithNoCellVisits()
    {
        var saved = new AutosaveCellResetService(null);
        saved.SetPendingResets(Cell, ["000100:Test.esm"]);
        saved.SetPendingResets(CellCleared, ["000101:Test.esm"]);
        saved.SetPendingResets(CellCleared, []);

        var loaded = new AutosaveCellResetService(null);
        loaded.Apply(saved.Sections());

        Assert.Equal(["000100:Test.esm"], loaded.PendingResets(Cell)!);
        Assert.Null(loaded.PendingResets(CellCleared));
    }

    [Fact]
    public void ARestoredRetryDropsReferencesWhoseZoneNeverResets()
    {
        var reader = Reader();
        reader.Add("000022:Test.esm", "REFR").Scalars["REFR\\EncounterZone"] = Zone;
        reader.Add("000023:Test.esm", "ACHR").Scalars["ACHR\\EncounterZone"] = ZoneOpen;
        var saved = new AutosaveCellResetService(null);
        saved.SetPendingResets(Cell, ["000022:Test.esm", "000023:Test.esm"]);

        var loaded = new AutosaveCellResetService(reader);
        loaded.Apply(saved.Sections());

        Assert.Equal("000023:Test.esm", Assert.Single(loaded.PendingResets(Cell)!));
    }

    [Theory]
    [InlineData("[")]
    [InlineData("{\"cell\":null}")]
    [InlineData("{\"cell\":[\" \"]}")]
    public void MalformedUnfinishedCellResetsRefuseTheLoadAndKeepTheState(string payload)
    {
        var service = new AutosaveCellResetService(null);
        service.SetPendingResets(Cell, ["000100:Test.esm"]);
        var sections = new Dictionary<string, byte[]>
        {
            [AutosaveCellResetService.PendingSectionName] = System.Text.Encoding.UTF8.GetBytes(payload),
        };

        Assert.Throws<FormatException>(() => service.Apply(sections));
        Assert.NotNull(service.PendingResets(Cell));
    }

    [Fact]
    public void ResettingAContainerForgetsItsContentsUnlessItHoldsAReference()
    {
        var ledger = new ContainerLedger();
        foreach (var key in new[] { Cell, CellCleared })
        {
            ledger.Freeze(key, Array.Empty<ItemEntry>());
            ledger.MarkDeathLoot(key);
            ledger.SetOpened(key, true);
        }
        ledger.HeldReferences["000020:Test.esm"] = (CellCleared, "000021:Test.esm", 1);

        Assert.True(ledger.ResetContainer(Cell));
        Assert.False(ledger.ResetContainer(CellCleared));

        Assert.Null(ledger.Find(Cell));
        Assert.False(ledger.HasDeathLoot(Cell));
        Assert.False(ledger.IsOpened(Cell));
        Assert.NotNull(ledger.Find(CellCleared));
        Assert.True(ledger.HasDeathLoot(CellCleared));
    }

    private static readonly uint NpcRespawn = Mask("NPC_", "NPC_\\ConfigurationFlags", "Respawn");
    private static readonly uint ContainerRespawns = Mask("CONT", "CONT\\Flags", "Respawns");

    private static uint Mask(string signature, string path, string name)
    {
        var mask = SchemaRecordFlags.MaskOf(signature, path, name);
        Assert.NotEqual(0u, mask);
        return mask;
    }

    private static ushort TemplateSlot(string name) => checked((ushort)RecordFieldSchemaEx.ValueOf("NPC_", "NPC_\\TemplateFlags", name)!.Value);

    private static uint PlacedBit(string placed, string baseSignature, string name) =>
        1u << Assert.Single(PlacedRefFlags.Applicable(placed, baseSignature), flag => flag.Name == name).Bit;

    private static byte[] Container(uint flags) => [checked((byte)flags), 0, 0, 0, 0];

    private static IEnumerable<string> Mismatches(AutosaveCellResetService service, IEnumerable<(string Name, FormKey Key)> cases, bool expected) =>
        cases.Where(c => service.ResetsReference(RecordKey.Format(c.Key)) != expected).Select(c => c.Name);

    private static FormKey BaseRecord(PluginFile file, string signature, string subrecord, byte[] data)
    {
        var key = file.CreateRawRecord(signature);
        file.SetSubrecordBytes(key, subrecord, data);
        return key;
    }

    private static byte[] Acbs(uint flags, ushort template = 0)
    {
        var data = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(data, flags);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), template);
        return data;
    }

    private static void Zoned(PluginFile file, FormKey record, FormKey zone)
    {
        var link = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(link, zone.LocalId);
        file.SetSubrecordBytes(record, "XEZN", link);
    }

    private static FormKey LeveledList(PluginFile file, params FormKey[] entries)
    {
        var key = file.CreateRawRecord("LVLN");
        for (var i = 0; i < entries.Length; i++)
        {
            var row = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(row, 1);
            BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(4), entries[i].LocalId);
            BinaryPrimitives.WriteUInt16LittleEndian(row.AsSpan(8), 1);

            file.SetSubrecordBytes(key, "LVLO", row, i);
        }
        return key;
    }

    private static FormKey Templated(PluginFile file, uint flags, ushort template, FormKey source)
    {
        var key = BaseRecord(file, "NPC_", "ACBS", Acbs(flags, template));
        var link = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(link, source.LocalId);
        file.SetSubrecordBytes(key, "TPLT", link);
        return key;
    }

    private static FormKey Placed(PluginFile file, FormKey cell, string signature, FormKey baseKey, uint flags)
    {
        var key = file.CreateRawCellChild(cell, signature, persistent: false);
        var name = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(name, baseKey.LocalId);
        file.SetSubrecordBytes(key, "NAME", name);
        if (flags != 0) file.SetRecordFlagsDetailed(key, flags);
        return key;
    }
}
