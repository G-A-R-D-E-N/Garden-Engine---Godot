using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;
using LockKind = Radicle.Interop.Native.LockKind;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class WorkshopSavesUiParityTests
{
    [Fact]
    public void PipBoy_WorkshopStatistics_PopulatesLiveSettlementMetricsInsteadOfDashes()
    {
        var settlements = new PlayerSettlements();
        settlements.Note("000250FE:Fallout4.esm", "Sanctuary Hills");
        var live = new WorkshopSettlement
        {
            Values = new Dictionary<SettlementStat, int>
            {
                [SettlementStat.People] = 5,
                [SettlementStat.Food] = 6,
                [SettlementStat.Water] = 10,
                [SettlementStat.Power] = 8,
                [SettlementStat.Defense] = 12,
                [SettlementStat.Beds] = 4,
                [SettlementStat.Happiness] = 74,
            },
            Alerts = new HashSet<SettlementStat> { SettlementStat.Beds },
            HappinessTrend = 1,
        };

        var log = PlayerDataLogs.Workshops(settlements, id => id == "000250FE:Fallout4.esm" ? live : null);

        Assert.NotNull(log);
        var workshop = Assert.Single(log!.Items);
        Assert.Equal(-1, workshop.Rating);
        var lines = WorkshopLog.MetricLines(workshop);
        Assert.Equal("People  5", lines[0]);
        Assert.Equal("Food  6", lines[1]);
        Assert.Equal("Water  10", lines[2]);
        Assert.Equal("Power  8", lines[3]);
        Assert.Equal("Defense  12", lines[4]);
        Assert.Equal("Beds  4  ALERT", lines[5]);
        Assert.Equal("Happiness  74  RISING", lines[6]);
        Assert.All(lines, line => Assert.DoesNotContain(WorkshopLog.Unknown, line, StringComparison.Ordinal));
    }

    [Fact]
    public void WorkshopDeletedItems_AddFindUse_AndBinaryAndJsonSaveLoadRoundTrip()
    {
        var deleted = new WorkshopDeletedItems();
        const string ws = "000250FE:Fallout4.esm";
        const string chair = "0001A2B3:Fallout4.esm";
        const string wall = "0004C5D6:Fallout4.esm";

        // count < 1 clamps to 1; duplicate FormID merges count
        deleted.AddDeletedItem(ws, chair, 0);
        deleted.AddDeletedItem(ws, chair, 2);
        deleted.AddDeletedItem(ws, wall, 1);

        Assert.Equal(0, deleted.FindDeletedItem(ws, chair));
        Assert.Equal(1, deleted.FindDeletedItem(ws, wall));
        Assert.Equal(3u, deleted.CountOf(ws, chair));
        Assert.Equal(1u, deleted.CountOf(ws, wall));

        // UseDeletedItem decrements and removes at zero
        Assert.True(deleted.UseDeletedItem(ws, wall));
        Assert.Equal(-1, deleted.FindDeletedItem(ws, wall));
        Assert.False(deleted.UseDeletedItem(ws, wall));
        Assert.True(deleted.UseDeletedItem(ws, chair));
        Assert.Equal(2u, deleted.CountOf(ws, chair));

        // Binary SaveGame / LoadGame round-trip
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            deleted.SaveGame(ws, writer, id => id == chair ? 0x0001A2B3u : 0u);
        stream.Position = 0;
        var fromBinary = new WorkshopDeletedItems();
        using (var reader = new BinaryReader(stream))
            fromBinary.LoadGame(ws, reader, raw => raw == 0x0001A2B3u ? chair : string.Empty);
        Assert.Equal(2u, fromBinary.CountOf(ws, chair));

        // JSON section save/load
        var sections = deleted.Sections();
        var reloaded = new WorkshopDeletedItems();
        reloaded.Apply(sections);
        Assert.Equal(2u, reloaded.CountOf(ws, chair));
        Assert.Single(reloaded.ItemsOf(ws));
    }

    [Fact]
    public void ItemState_ExtraDataFields_RoundTripThroughContainerStateSaveAndDroppedItemStates()
    {
        var fullState = new ItemState(
            mods: new[] { "00010001:Fallout4.esm" },
            condition: 0.75,
            rank: 2,
            customName: "Kellogg's Backup",
            stolenOwner: "00002F1E:Fallout4.esm",
            charge: 42.5,
            enchantment: "001E73BD:Fallout4.esm",
            isQuestItem: true,
            fromAlias: "0001CC2A:Fallout4.esm#3");

        Assert.False(fullState.IsPlain);
        Assert.NotEqual(ItemStateRow.KeyOf("00004822:Fallout4.esm", ItemState.Plain), ItemStateRow.KeyOf("00004822:Fallout4.esm", fullState));

        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        player.Add("00004822:Fallout4.esm", fullState, 2);
        var chest = ledger.Freeze("000ABCDE:Fallout4.esm", Array.Empty<ItemEntry>());
        chest.Add("00004822:Fallout4.esm", fullState.WithCharge(12.25).WithStolenOwner(null), 1);

        var sections = ContainerStateSave.Sections(ledger, player);
        var loadedLedger = new ContainerLedger();
        var loadedPlayer = new PlayerItems();
        ContainerStateSave.Apply(sections, loadedLedger, loadedPlayer);

        var savedEntry = Assert.Single(loadedPlayer.Entries);
        Assert.Equal(fullState, savedEntry.State);
        Assert.Equal("00002F1E:Fallout4.esm", savedEntry.State.StolenOwner);
        Assert.Equal(42.5, savedEntry.State.Charge);
        Assert.Equal("001E73BD:Fallout4.esm", savedEntry.State.Enchantment);
        Assert.True(savedEntry.State.IsQuestItem);
        Assert.Equal("0001CC2A:Fallout4.esm#3", savedEntry.State.FromAlias);

        var loadedChestEntry = Assert.Single(loadedLedger.Find("000ABCDE:Fallout4.esm")!.Entries);
        Assert.Equal(12.25, loadedChestEntry.State.Charge);
        Assert.Null(loadedChestEntry.State.StolenOwner);

        // DroppedItemStates round-trip
        var dropped = new DroppedItemStates();
        var token = dropped.Remember(fullState);
        dropped.Place(new DroppedRef(token, "0000DD00:Fallout4.esm", "00004822:Fallout4.esm", "Weapon", 1, fullState, 1, 2, 3, 0.5));
        var dropSections = dropped.Sections();
        var loadedDropped = new DroppedItemStates();
        loadedDropped.Apply(dropSections);
        var restoredDrop = Assert.Single(loadedDropped.Placed);
        Assert.Equal(fullState, restoredDrop.State);
    }

    [Fact]
    public void ContainerTransfer_PreservesChosenModdedStack_AndStampsStolenOwner()
    {
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        var containerItems = ledger.Freeze("00050001:Fallout4.esm", Array.Empty<ItemEntry>());
        var modded = new ItemState(new[] { "00090001:Fallout4.esm" }, customName: "Silenced 10mm", fromAlias: "Q1#0");
        containerItems.Add("00004822:Fallout4.esm", ItemState.Plain, 1);
        containerItems.Add("00004822:Fallout4.esm", modded, 1);

        var records = new StubContainerRecords(new ContainerSetup("Safe", Owned: true, Locked: false, Array.Empty<InventoryStack>(), Owner: "00002F1E:Fallout4.esm"));
        var inv = PlacedContainerInventory.Open("00050001:Fallout4.esm", "00050002:Fallout4.esm", records, ledger, player, out var refusal);
        Assert.NotNull(inv);
        Assert.Equal(string.Empty, refusal);

        var itemRecords = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            ["00004822:Fallout4.esm"] = new("00004822:Fallout4.esm", "WEAP", "10mm Pistol", 50, 3.5, true),
        });
        var rules = new RecordContainerRules(inv!, itemRecords);
        var controller = new ContainerController(rules);

        var rows = controller.RowsOf(ContainerSide.Container);
        Assert.Equal(2, rows.Count);
        var moddedIndex = rows.ToList().FindIndex(r => r.Name == "Silenced 10mm");
        Assert.True(moddedIndex >= 0);

        while (controller.Rows.Selected?.Name != "Silenced 10mm")
            controller.Handle(MenuInputAction.Down);
        controller.Handle(MenuInputAction.Accept);

        // Plain stack stays in container; modded stack moved to player with StolenOwner stamped & FromAlias cleared
        var remaining = Assert.Single(containerItems.Entries);
        Assert.Equal(ItemState.Plain, remaining.State);

        var stolen = Assert.Single(player.Entries);
        Assert.Equal("Silenced 10mm", stolen.State.CustomName);
        Assert.Equal("00002F1E:Fallout4.esm", stolen.State.StolenOwner);
        Assert.Null(stolen.State.FromAlias);
    }

    [Fact]
    public void BarterCommit_PreservesChosenStack_AndClearsStolenOwner()
    {
        const string caps = "0000000F:Fallout4.esm";
        const string pistol = "00004822:Fallout4.esm";
        var ledger = new ContainerLedger();
        var player = new PlayerItems();
        player.Add(caps, 500);
        var stolenModded = new ItemState(new[] { "00090001:Fallout4.esm" }, customName: "Hot 10mm", stolenOwner: "00002F1E:Fallout4.esm", fromAlias: "Q2#1");
        player.Add(pistol, ItemState.Plain, 1);
        player.Add(pistol, stolenModded, 1);

        var vendorChest = ledger.Freeze("00060001:Fallout4.esm", Array.Empty<ItemEntry>());
        vendorChest.Add(caps, 500);

        var actorRecords = new StubActorRecords(new ActorSetup("Arturo", true, Array.Empty<InventoryStack>()));
        var chestRecords = new StubContainerRecords(new ContainerSetup("Arturo's Chest", false, false, Array.Empty<InventoryStack>()));
        var inv = ActorInventory.OpenVendor("00060000:Fallout4.esm", "00060002:Fallout4.esm",
            new VendorStock("00060001:Fallout4.esm", "00060003:Fallout4.esm", actorRecords, chestRecords),
            ledger, new TradeParty(player, caps, _ => 1.0), out var refusal);
        Assert.NotNull(inv);
        Assert.Equal(string.Empty, refusal);

        var itemRecords = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [pistol] = new(pistol, "WEAP", "10mm Pistol", 50, 3.5, true),
        });
        var rules = new RecordBarterRules(inv!, itemRecords);
        var controller = new BarterController(rules);

        Assert.Equal(2, rules.PlayerStacks.Count);
        while (controller.Rows.Selected?.Name != "Hot 10mm")
            controller.Handle(MenuInputAction.Down);
        controller.Handle(MenuInputAction.Accept); // stage
        controller.Handle(MenuInputAction.Favourite); // ask confirm
        controller.Handle(MenuInputAction.Accept); // commit

        // Player keeps plain pistol; vendor gets modded pistol with StolenOwner and FromAlias cleared
        Assert.Equal(1, player.CountOf(pistol, ItemState.Plain));
        Assert.Equal(0, player.CountOf(pistol, stolenModded));
        var sold = Assert.Single(vendorChest.Entries, e => e.Id == pistol);
        Assert.Equal("Hot 10mm", sold.State.CustomName);
        Assert.Null(sold.State.StolenOwner);
        Assert.Null(sold.State.FromAlias);
    }

    [Fact]
    public void Inventory_EquipAndDrop_PreserveExactSelectedPlainVsModdedStack()
    {
        const string pistol = "00004822:Fallout4.esm";
        var modded = new ItemState(new[] { "00090001:Fallout4.esm" }, customName: "Tactical 10mm");
        var items = new[]
        {
            new InventoryItem(pistol, "10mm Pistol", "Weapons", 3.5, 50, 1, false) { Equippable = true, State = ItemState.Plain },
            new InventoryItem(pistol, "Tactical 10mm", "Weapons", 4.0, 90, 1, false) { Equippable = true, State = modded },
        };
        var model = new InventoryModel(items);

        Assert.True(model.Select(ItemStateRow.KeyOf(pistol, ItemState.Plain)));
        var equipPlain = model.Equip();
        Assert.NotNull(equipPlain);
        // When both plain and modded stacks of the same ID exist, EventState must pass ItemState.Plain so plain equip/drop never hits the modded stack.
        Assert.Equal(ItemState.Plain, equipPlain!.State);

        Assert.True(model.Select(ItemStateRow.KeyOf(pistol, modded)));
        var equipModded = model.Equip();
        Assert.NotNull(equipModded);
        Assert.Equal(modded, equipModded!.State);

        var dropModded = model.Drop(1);
        Assert.NotNull(dropModded);
        Assert.Equal(modded, dropModded!.State);

        // Live InventoryActions check: equipped modded + unequipped plain -> activating plain equips plain; equipped plain + unequipped modded -> dropping plain drops plain.
        var playerItems = new PlayerItems();
        playerItems.Add(pistol, ItemState.Plain, 1);
        playerItems.Add(pistol, modded, 1);
        var equipment = new PlayerEquipment();
        var equippedStates = new List<ItemState>();
        var droppedItems = new List<DroppedItem>();
        var host = new StubInventoryHost(equippedStates, droppedItems);
        var itemRecords = new StubItemRecords(new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase)
        {
            [pistol] = new(pistol, "WEAP", "10mm Pistol", 50, 3.5, true),
        });
        var actions = new InventoryActions(playerItems, itemRecords, new AudioFakeRecordReader(), equipment, host);

        Assert.True(actions.Apply(equipModded).Done);
        Assert.Equal(modded, equipment.Weapon?.State);

        // Equipping plain stack replaces held weapon with plain (does not mis-treat null state as unequipping modded)
        Assert.True(actions.Apply(equipPlain).Done);
        Assert.Equal(ItemState.Plain, equipment.Weapon?.State);

        // Dropping plain stack while plain is equipped drops plain (not the unequipped modded stack)
        Assert.True(model.Select(ItemStateRow.KeyOf(pistol, ItemState.Plain)));
        var dropPlain = model.Drop(1);
        Assert.NotNull(dropPlain);
        Assert.Equal(ItemState.Plain, dropPlain!.State);
        Assert.True(actions.Apply(dropPlain).Done);
        var dropped = Assert.Single(droppedItems);
        Assert.Equal(ItemState.Plain, dropped.State);
        Assert.Equal(0, playerItems.CountOf(pistol, ItemState.Plain));
        Assert.Equal(1, playerItems.CountOf(pistol, modded));
    }

    [Fact]
    public void BrokenLock_Persists_RefusesLockGate_AndMasterKeyBypassesZeroBobbyPins()
    {
        const string lockRef = "00070001:Fallout4.esm";
        var ledger = new ContainerLedger();
        var facts = new StubLockFacts(LockKind.Novice, 25);

        Assert.Equal(LockAccess.Pick, LockGate.Decide(facts, lockRef, ledger).Access);

        // Break the lock -> LockGate refuses with Inaccessible and ContainerStateSave persists brokenLocks
        ledger.MarkLockBroken(lockRef);
        Assert.True(ledger.IsLockBroken(lockRef));
        Assert.Equal(LockAccess.Refused, LockGate.Decide(facts, lockRef, ledger).Access);
        var act = LockGate.Activate(facts, lockRef, ledger, () => true, _ => true);
        Assert.Equal(LockAccess.Refused, act.Access);
        Assert.Equal(LockMessages.Inaccessible, act.Setting);

        var sections = ContainerStateSave.Sections(ledger, new PlayerItems());
        var reloaded = new ContainerLedger();
        ContainerStateSave.Apply(sections, reloaded, new PlayerItems());
        Assert.True(reloaded.IsLockBroken(lockRef));

        // LedgerRefLocks answers IsLockBroken
        var refLocks = new LedgerRefLocks(() => facts, reloaded);
        Assert.True(refLocks.IsLockBroken(lockRef));

        // Unlocking clears broken state
        reloaded.MarkUnlocked(lockRef);
        Assert.False(reloaded.IsLockBroken(lockRef));
        Assert.False(refLocks.IsLockBroken(lockRef));

        // Master Key bypasses 0 bobby pins in BobbyPinSessions
        var emptyPins = new PlayerPinStock(new PlayerItems(), "0000000A:Fallout4.esm");
        var withoutMaster = new BobbyPinSessions(new BobbyPinSessionsConfig(emptyPins, HasMasterKey: () => false));
        Assert.Null(withoutMaster.Start(lockRef, LockLevel.Master));

        var withMaster = new BobbyPinSessions(new BobbyPinSessionsConfig(emptyPins, HasMasterKey: () => true));
        var session = withMaster.Start(lockRef, LockLevel.Master);
        Assert.NotNull(session);
        Assert.Equal(1, session!.View.PinsLeft);
    }

    [Fact]
    public void PapyrusLeveledLists_AppliesLvlmMaxCount_LvlgChanceNone_LvlsLlkcKeywords_AndCoedExtraData()
    {
        const string listKey = "00080001:Fallout4.esm";
        const string chanceGlobal = "00080010:Fallout4.esm";
        const string epicGlobal = "00080011:Fallout4.esm";
        const string kwLegend = "00080020:Fallout4.esm";

        var entries = new[]
        {
            new FormKey("Fallout4.esm", 0x101),
            new FormKey("Fallout4.esm", 0x102),
            new FormKey("Fallout4.esm", 0x103),
        };
        var extra = new LeveledEntryExtraData?[]
        {
            new LeveledEntryExtraData("00002F1E:Fallout4.esm", 2, 0.5),
            null,
            null,
        };
        var source = new StubLeveledSource(
            new LeveledListInfo(
                LeveledListKind.Item,
                LeveledListFlags.UseAll | LeveledListFlags.SpecialLoot,
                ChanceNone: 0,
                EntryLevels: new[] { 1, 1, 1 },
                MaxCount: 2,
                ChanceNoneGlobal: chanceGlobal,
                EpicLootGlobal: epicGlobal,
                FilterKeywordChances: new[] { new LeveledKeywordChance(kwLegend, 100) },
                EntryExtraData: extra),
            new LeveledPickCountOutcome(LeveledPickReason.Picked, 1, 1, 1, entries, new ushort[] { 1, 1, 1 }),
            new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                [chanceGlobal] = 0.0,
                [epicGlobal] = 100.0,
            });

        var runtime = new LeveledListRuntime(source, new EncounterZoneRuntime(source));
        var resolved = runtime.Resolve(listKey, 10, 42UL);

        // LVLM caps 3 picked entries down to MaxCount = 2
        Assert.Equal(LeveledPickReason.Picked, resolved.Reason);
        Assert.Equal(2, resolved.Entries.Count);
        // COED propagates owner/rank/condition onto entry 0
        Assert.Equal("00002F1E:Fallout4.esm", resolved.Entries[0].ExtraData?.Owner);
        Assert.Equal(2, resolved.Entries[0].ExtraData?.Rank);
        Assert.Equal(0.5, resolved.Entries[0].ExtraData?.Condition);
        // LLKC + LVSG attaches filter keyword
        Assert.All(resolved.Entries, e => Assert.Equal(kwLegend, e.FilterKeyword));

        // LVLG = 100% causes ChanceNone miss
        source.Globals[chanceGlobal] = 100.0;
        var missed = runtime.Resolve(listKey, 10, 42UL);
        Assert.Equal(LeveledPickReason.ChanceNone, missed.Reason);
        Assert.Empty(missed.Entries);

        // Single-pick COED matches the actual picked LVLO entry (not extras[0])
        var singleSource = new StubLeveledSource(
            new LeveledListInfo(
                LeveledListKind.Item,
                LeveledListFlags.None,
                ChanceNone: 0,
                EntryLevels: new[] { 1, 1, 1 },
                EntryExtraData: new LeveledEntryExtraData?[]
                {
                    new LeveledEntryExtraData("00001111:Fallout4.esm", 1, 0.2),
                    null,
                    new LeveledEntryExtraData("00002222:Fallout4.esm", 4, 0.8),
                },
                EntryForms: new[] { entries[0].ToString(), entries[1].ToString(), entries[2].ToString() }),
            new LeveledPickCountOutcome(LeveledPickReason.Picked, 1, 1, 1, new[] { entries[2] }, new ushort[] { 1 }),
            new Dictionary<string, double>());
        var singleRuntime = new LeveledListRuntime(singleSource, new EncounterZoneRuntime(singleSource));
        var singlePicked = singleRuntime.Resolve(listKey, 10, 99UL);
        var singleEntry = Assert.Single(singlePicked.Entries);
        Assert.Equal(entries[2].ToString(), singleEntry.Form);
        Assert.Equal("00002222:Fallout4.esm", singleEntry.ExtraData?.Owner);
        Assert.Equal(4, singleEntry.ExtraData?.Rank);
        Assert.Equal(0.8, singleEntry.ExtraData?.Condition);
    }

    [Theory]
    [InlineData("LVLI")]
    [InlineData("LVLN")]
    public void RadicleLeveledFormSource_ReadsOnlyPathsInTheRadicleFo4Schema(string sig)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Collect(string path) { if (!string.IsNullOrEmpty(path)) known.Add(path); }
        foreach (var entry in RecordFieldSchema.For(sig)) Collect(entry.Path);
        foreach (var entry in RecordFieldSchemaEx.For(sig)) Collect(entry.Path);
        Assert.NotEmpty(known);

        var used = OpenCommonwealth.Services.Papyrus.Host.RadicleLeveledFormSource.SchemaPaths(sig);
        var missing = used.Where(path => !known.Contains(path)).ToArray();
        Assert.True(missing.Length == 0, $"{sig} paths not in Radicle schema: {string.Join(", ", missing)}");
    }

    [Fact]
    public void MenuStack_SortsByDepthPriority_RefreshesCursor_BroadcastsStackChanges_AndRespectsPausesGame()
    {
        var stack = new MenuStack();
        var cursorEvents = new List<bool>();
        stack.CursorChanged += cursorEvents.Add;

        var hudOverlay = new PriorityMenu("HUD", depth: 0, flags: MenuFlags.None);
        var pipBoy = new PriorityMenu("PipBoy", depth: 6, flags: MenuFlags.PausesGame | MenuFlags.UsesCursor | MenuFlags.BlocksFurtherInput | MenuFlags.TopmostRenderedMenu);
        var modal = new PriorityMenu("Modal", depth: 12, flags: MenuFlags.PausesGame | MenuFlags.UsesCursor | MenuFlags.Modal | MenuFlags.BlocksFurtherInput | MenuFlags.TopmostRenderedMenu, modal: true);
        var cursorMenu = new PriorityMenu("CursorMenu", depth: 20, flags: MenuFlags.None);
        var toastOverlay = new PriorityMenu("Toast", depth: 15, flags: MenuFlags.IgnoreForCursor);

        // Non-pausing menu alone does NOT pause game
        Assert.True(stack.Push(hudOverlay));
        Assert.False(stack.PausesGame);
        Assert.False(stack.CursorVisible);

        // Push higher priority, then insert lower priority underneath it
        Assert.True(stack.Push(pipBoy));
        Assert.True(stack.PausesGame);
        Assert.True(stack.CursorVisible);
        Assert.Same(pipBoy, stack.CursorOwner);

        var lowMenu = new PriorityMenu("LowMenu", depth: 3, flags: MenuFlags.None);
        Assert.True(stack.Push(lowMenu));
        Assert.Equal(new[] { "HUD", "LowMenu", "PipBoy" }, stack.Menus.Select(m => m.Id).ToArray());
        Assert.Same(pipBoy, stack.Top);

        // Modal sorts above PipBoy, updates SetIsTopButtonBar, and broadcasts OnMenuStackChanged
        Assert.True(stack.Push(modal));
        Assert.Equal(new[] { "HUD", "LowMenu", "PipBoy", "Modal" }, stack.Menus.Select(m => m.Id).ToArray());
        Assert.False(pipBoy.IsTopButtonBar);
        Assert.True(modal.IsTopButtonBar);
        Assert.Equal(("Modal", false), pipBoy.LastStackChange);
        Assert.Equal(("Modal", true), modal.LastStackChange);

        // Depth >= 20 or IgnoreForCursor menus are skipped when selecting the cursor owner
        var nonModalCursor = new PriorityMenu("HighOverlay", depth: 20, flags: MenuFlags.Modal | MenuFlags.IgnoreForCursor, modal: true);
        Assert.True(stack.Push(nonModalCursor));
        Assert.Same(modal, stack.CursorOwner);
        Assert.True(stack.CursorVisible);

        // Popping down to non-pausing menus clears PausesGame and cursor
        stack.Clear();
        Assert.True(stack.Push(hudOverlay));
        Assert.True(stack.Push(toastOverlay));
        Assert.True(stack.Push(cursorMenu));
        Assert.False(stack.PausesGame);
        Assert.False(stack.CursorVisible);
        Assert.Contains(true, cursorEvents);
        Assert.Contains(false, cursorEvents);

        // Pushing/removing a lower-priority pausing menu beneath a higher-priority non-pausing top menu fires StackChanged even when TopChanged does not fire.
        var stack2 = new MenuStack();
        var topChanges = 0;
        var stackChanges = 0;
        stack2.TopChanged += (_, _) => topChanges++;
        stack2.StackChanged += () => stackChanges++;
        var nonPausingTop = new PriorityMenu("TopOverlay", depth: 20, flags: MenuFlags.None);
        var lowerPausing = new PriorityMenu("LowerPause", depth: 5, flags: MenuFlags.PausesGame | MenuFlags.UsesCursor);
        Assert.True(stack2.Push(nonPausingTop));
        Assert.False(stack2.PausesGame);
        var topBefore = topChanges;
        var stackBefore = stackChanges;
        Assert.True(stack2.Push(lowerPausing));
        Assert.Equal(topBefore, topChanges);
        Assert.Equal(stackBefore + 1, stackChanges);
        Assert.True(stack2.PausesGame);
        Assert.True(stack2.CursorVisible);
        Assert.True(stack2.Remove(lowerPausing));
        Assert.Equal(topBefore, topChanges);
        Assert.Equal(stackBefore + 2, stackChanges);
        Assert.False(stack2.PausesGame);
        Assert.False(stack2.CursorVisible);
    }

    private sealed class PriorityMenu : IMenu
    {
        public PriorityMenu(string id, byte depth, MenuFlags flags, bool modal = false)
        {
            Id = id;
            DepthPriority = depth;
            Flags = flags;
            IsModal = modal;
        }

        public string Id { get; }
        public bool IsModal { get; }
        public byte DepthPriority { get; }
        public MenuFlags Flags { get; }
        public bool IsTopButtonBar { get; private set; }
        public (string TopMenuId, bool PassesTopMenu) LastStackChange { get; private set; }

        public bool HandleAction(MenuInputAction action) => false;
        public void SetIsTopButtonBar(bool isTop) => IsTopButtonBar = isTop;
        public void OnMenuStackChanged(string topMenuId, bool passesTopMenu) => LastStackChange = (topMenuId, passesTopMenu);
        public int UncoveredCount { get; private set; }
        public void OnUncovered() => UncoveredCount++;
    }

    [Fact]
    public void QuickLootMovesExactStack()
    {
        var player = new PlayerItems();
        var modded = new ItemState(new[] { "00090001:Fallout4.esm" }, condition: 0.7, customName: "Scoped");
        var ledger = new ContainerLedger();
        ledger.Freeze("00011111:Fallout4.esm", Array.Empty<InventoryStack>());
        var inv = PlacedContainerInventory.Open("00011111:Fallout4.esm", "00022222:Fallout4.esm",
            new StubContainerRecords(new ContainerSetup("Crate", false, false, Array.Empty<InventoryStack>())),
            ledger, player, out _)!;
        ledger.Find("00011111:Fallout4.esm")!.Add("00004822:Fallout4.esm", ItemState.Plain, 1);
        ledger.Find("00011111:Fallout4.esm")!.Add("00004822:Fallout4.esm", modded, 1);
        var quick = new QuickLoot(new RecordContainerRules(inv, new StubItemRecords(new Dictionary<string, ItemRecord>())), new object());
        var quickModel = new OpenCommonwealth.Services.Ui.Hud.QuickContainerModel();
        quick.Fill(quickModel, force: true);
        var moddedRow = quick.RowOf("00004822:Fallout4.esm", modded, -1);
        var taken = quick.TakeShown("00004822:Fallout4.esm", modded, moddedRow);
        Assert.Equal(TransferStatus.Done, taken.Result.Status);
        Assert.Equal(1, player.CountOf("00004822:Fallout4.esm", modded));
        Assert.Equal(0, player.CountOf("00004822:Fallout4.esm", ItemState.Plain));
        Assert.Equal(1, ledger.Find("00011111:Fallout4.esm")!.CountOf("00004822:Fallout4.esm", ItemState.Plain));
    }

    [Fact]
    public void CodeRabbitRegressions_F2_F3_F4_F5_F6()
    {
        // F2: conflicting duplicate LVLO rows must not attach row 0's COED blindly
        var dupForm = new FormKey("Fallout4.esm", 0x101);
        var dupSource = new StubLeveledSource(
            new LeveledListInfo(LeveledListKind.Item, LeveledListFlags.None, 0, new[] { 1, 1 },
                EntryExtraData: new LeveledEntryExtraData?[] { new("00001111:Fallout4.esm", 1, 0.2), new("00002222:Fallout4.esm", 3, 0.9) },
                EntryForms: new[] { dupForm.ToString(), dupForm.ToString() }),
            new LeveledPickCountOutcome(LeveledPickReason.Picked, 1, 1, 1, new[] { dupForm }, new ushort[] { 1 }),
            new Dictionary<string, double>());
        var dupEntry = Assert.Single(new LeveledListRuntime(dupSource, new EncounterZoneRuntime(dupSource)).Resolve("00080001:Fallout4.esm", 10, 1UL).Entries);
        Assert.Null(dupEntry.ExtraData);

        // F3: PlacedMineRow preserves extra ItemState fields
        var mines = OpenCommonwealth.Services.Interaction.PlacedRows.NewMines();
        mines.Add(new OpenCommonwealth.Services.Interaction.PlacedMineRow("m1", "c1", "p", "w", "proj", [], 1, 0, null, 1, 2, 3, "own", 5.5, "ench", true, "q#1"));
        var roundTrip = OpenCommonwealth.Services.Interaction.PlacedRows.NewMines();
        roundTrip.Apply(mines.Sections());
        var row = Assert.Single(roundTrip.All);
        Assert.Equal(("own", 5.5, "ench", true, "q#1"), (row.StolenOwner, row.Charge, row.Enchantment, row.IsQuestItem, row.FromAlias));

        // F4: exact-stack barter lines reserve their stacks before unspecified lines
        var player = new PlayerItems();
        var vendor = new PlayerItems();
        var modded = new ItemState(new[] { "00090001:Fallout4.esm" });
        player.Add("00004822:Fallout4.esm", ItemState.Plain, 1);
        player.Add("00004822:Fallout4.esm", modded, 1);
        var commit = ActorBarterCommit.Commit(player, vendor, "0000000F:Fallout4.esm", new InventoryRevision(player, vendor),
            new[] { new BarterLine(BarterSide.Player, "00004822:Fallout4.esm", 1), new BarterLine(BarterSide.Player, "00004822:Fallout4.esm", 1, ItemState.Plain) }, 0);
        Assert.True(commit.Ok);
        Assert.Equal(1, vendor.CountOf("00004822:Fallout4.esm", modded));
        Assert.Equal(1, vendor.CountOf("00004822:Fallout4.esm", ItemState.Plain));

        // F5: replacing top with a lower-priority menu uncovers the surviving top
        var stack = new MenuStack();
        var survivor = new PriorityMenu("Survivor", depth: 6, flags: MenuFlags.UsesCursor);
        var top = new PriorityMenu("Top", depth: 10, flags: MenuFlags.UsesCursor);
        var low = new PriorityMenu("Low", depth: 2, flags: MenuFlags.UsesCursor);
        stack.Push(survivor);
        stack.Push(top);
        Assert.True(stack.Replace(low));
        Assert.Same(survivor, stack.Top);
        Assert.Equal(1, survivor.UncoveredCount);

        // F6: delimiter encoding prevents RowKey collisions
        var a = new ItemState([], customName: "A|B|||0|");
        var b = new ItemState([], customName: "A", stolenOwner: "B");
        Assert.NotEqual(ItemStateRow.KeyOf("id", a), ItemStateRow.KeyOf("id", b));
    }

    [Fact]
    public void CodeRabbitRegressions_F12_F13()
    {
        // F12: live ChanceNoneGlobal=0 replaces static ChanceNone=100 when basePick is null
        var globalKey = "00099001:Fallout4.esm";
        var source = new StubLeveledSource(
            new LeveledListInfo(LeveledListKind.Item, LeveledListFlags.None, ChanceNone: 100, EntryLevels: Array.Empty<int>(), ChanceNoneGlobal: globalKey),
            new LeveledPickCountOutcome(LeveledPickReason.NothingLive, 0, 0, 0, Array.Empty<FormKey>(), Array.Empty<ushort>()),
            new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { [globalKey] = 0 },
            listKeyFilter: "080002:Fallout4.esm");
        var runtime = new LeveledListRuntime(source, new EncounterZoneRuntime(source));
        Assert.True(runtime.AddForm("00080002:Fallout4.esm", LeveledListKind.Item, "00004822:Fallout4.esm", level: 1, count: 2));
        var resolved = runtime.Resolve("00080002:Fallout4.esm", playerLevel: 10, seed: 42UL);
        Assert.Equal(LeveledPickReason.Picked, resolved.Reason);
        var entry = Assert.Single(resolved.Entries);
        Assert.Equal("004822:Fallout4.esm", entry.Form);
        Assert.Equal(2, entry.Count);
    }

    private sealed class StubContainerRecords(ContainerSetup setup) : IContainerRecords
    {
        public ContainerSetup? Read(string refKey, string baseKey) => setup;
    }

    private sealed class StubActorRecords(ActorSetup setup) : IActorRecords
    {
        public ActorSetup? Read(string refKey, string baseKey) => setup;
    }

    private sealed class StubItemRecords(IReadOnlyDictionary<string, ItemRecord> map) : IItemRecords
    {
        public ItemRecord? Find(string id) => map.TryGetValue(id, out var found) ? found : null;
    }

    private sealed class StubInventoryHost(List<ItemState> equipped, List<DroppedItem> dropped) : IInventoryHost
    {
        public bool EquipWeapon(string id, ItemState state) { equipped.Add(state); return true; }
        public void UnequipWeapon() { }
        public bool SpawnDrop(DroppedItem drop) { dropped.Add(drop); return true; }
        public IReadOnlyList<ConsumableEffect>? EffectsOf(string id) => null;
        public bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> effects) => false;
    }

    private sealed class StubLockFacts(LockKind kind, int level) : ILockFacts
    {
        public LockKind Lock(string refKey) => kind;
        public bool HasKey(string refKey) => false;
        public int? Level(string refKey) => level;
    }

    private sealed class StubLeveledSource(
        LeveledListInfo info,
        LeveledPickCountOutcome pick,
        Dictionary<string, double> globals,
        string? listKeyFilter = null) : ILeveledListSource
    {
        public Dictionary<string, double> Globals { get; } = globals;
        public LeveledListInfo? List(string listKey) => listKeyFilter is null || string.Equals(RuntimeFormKey.Normalize(listKey) ?? listKey, listKeyFilter, StringComparison.OrdinalIgnoreCase) ? info : null;
        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) => pick;
        public EncounterZoneInfo? Zone(string zoneKey) => null;
        public int? HoursToRespawnCell => 24;
        public int? HoursToRespawnCellCleared => 48;
        public double? GlobalValue(string globalKey) => Globals.TryGetValue(globalKey, out var v) ? v : null;
    }
}
