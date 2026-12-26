using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Session;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCommonwealth.Net.Tests;

public sealed class PersistenceIntegrityTests
{
    [Fact]
    public void HostAndGuestsPersistLeaveRejoinAndFullWorldRestartWithoutDupingOrLoss()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ge_coop_persist_" + Guid.NewGuid().ToString("N"));
        try
        {
            const string sharedChest = "chest:sanctuary_01";
            const string fusionCore = "00075FE4:Fallout4.esm";
            const string stimpak = "00023736:Fallout4.esm";
            const string caps = "0000000F:Fallout4.esm";
            const string mainQuest = "0001CC2A:Fallout4.esm";
            const string hostAccount = "steam:76561198000000001";
            const string guestAAccount = "steam:76561198000000101";
            const string guestBAccount = "gog:user-alpha-42";

            var world = SessionWorldContext.CreateIsolated(SessionRole.ListenHost);
            world.QuestSyncMode = QuestSyncMode.SharedWorld;
            world.VatsMode = VatsMode.RealTime;
            world.PvpMode = PvpMode.Consent;
            world.AllowGuestsAdvanceMainQuest = true;
            world.SyncQuestProgressToGuests = true;

            world.GlobalVariables.Set("GameHour", 16.25);
            var chest = world.ContainerLedger.Freeze(sharedChest, new[] { new ItemEntry(fusionCore, ItemState.Plain, 2) });

            var host = world.PrimaryPlayer;
            host.AccountId = hostAccount;
            host.DisplayName = "HostNate";
            host.LastCellKey = "SanctuaryExt";
            host.Items.Add(caps, ItemState.Plain, 150);

            var guestA = world.GetOrAddPlayer(new PlayerId(2u), guestAAccount, "SteamGuestA", endurance: 6.0, agility: 5.0, level: 4);
            Assert.True(chest.Remove(fusionCore, ItemState.Plain, 1));
            guestA.Items.Add(fusionCore, ItemState.Plain, 1);
            guestA.Experience.Add(350);
            guestA.Perks.Add("0004B254:Fallout4.esm");
            guestA.LastCellKey = "Vault111Ext";
            guestA.LastTransform = new EngineTransform(
                new EngineVector3(120.0, 5.0, -45.0),
                new EngineVector3(1.0, 0.0, 0.0),
                new EngineVector3(0.0, 1.0, 0.0),
                new EngineVector3(0.0, 0.0, 1.0));

            var guestB = world.GetOrAddPlayer(new PlayerId(3u), guestBAccount, "GogGuestB", endurance: 7.0, agility: 8.0, level: 6);
            guestB.Items.Add(stimpak, ItemState.Plain, 5);
            guestB.Experience.Add(620);
            guestB.LastCellKey = "RedRocketExt";

            world.RecordSharedQuestProgress(mainQuest, stage: 30, completedObjective: 10);

            Assert.True(CoOpPersistenceCodec.SavePlayer(tempDir, guestA, nowSeconds: 100.0, extraSections: null, out var saveAError), saveAError);
            Assert.True(CoOpPersistenceCodec.SaveWorld(tempDir, world, nowSeconds: 100.0, extraSections: null, out var saveWError), saveWError);

            var restartedA = SessionWorldContext.CreateIsolated(SessionRole.ListenHost);
            Assert.True(CoOpPersistenceCodec.LoadWorld(tempDir, restartedA, nowSeconds: 105.0, out _, out var loadWError), loadWError);
            Assert.Equal(1, restartedA.ContainerLedger.Find(sharedChest)?.Entries.Sum(static e => e.Count) ?? 0);
            Assert.True(Math.Abs((restartedA.GlobalVariables.Get("GameHour") ?? 0.0) - 16.25) < 1e-6);

            var rejoinedA = restartedA.GetOrAddPlayer(new PlayerId(2u), guestAAccount, "Pending");
            Assert.True(CoOpPersistenceCodec.LoadPlayer(tempDir, guestAAccount, rejoinedA, nowSeconds: 105.0, out _, out var loadAError), loadAError);
            Assert.Equal("SteamGuestA", rejoinedA.DisplayName);
            Assert.Equal(1, rejoinedA.Items.Entries.Where(static e => e.Id == fusionCore).Sum(static e => e.Count));
            Assert.Equal(guestA.Experience.Total, rejoinedA.Experience.Total);
            Assert.Equal(guestA.Experience.Level, rejoinedA.Experience.Level);
            Assert.True(rejoinedA.Perks.Has("0004B254:Fallout4.esm"));
            Assert.Equal("Vault111Ext", rejoinedA.LastCellKey);
            Assert.True(rejoinedA.LastTransform.Origin.DistanceTo(new EngineVector3(120.0, 5.0, -45.0)) < 1e-6);
            Assert.Equal(30, rejoinedA.CoOpQuestProgress.HighestStageByQuest[mainQuest]);

            Assert.True(CoOpPersistenceCodec.SaveAll(tempDir, world, nowSeconds: 200.0, extraWorldSections: null, out var saveAllError), saveAllError);

            var restartedAll = SessionWorldContext.CreateIsolated(SessionRole.ListenHost);
            Assert.True(CoOpPersistenceCodec.LoadWorld(tempDir, restartedAll, nowSeconds: 210.0, out _, out var loadAllWError), loadAllWError);
            Assert.Equal(QuestSyncMode.SharedWorld, restartedAll.QuestSyncMode);
            Assert.Equal(VatsMode.RealTime, restartedAll.VatsMode);
            Assert.Equal(PvpMode.Consent, restartedAll.PvpMode);
            Assert.True(restartedAll.AllowGuestsAdvanceMainQuest);

            var hostReloaded = restartedAll.PrimaryPlayer;
            Assert.True(CoOpPersistenceCodec.LoadPlayer(tempDir, hostAccount, hostReloaded, nowSeconds: 210.0, out _, out var loadHostError), loadHostError);
            Assert.Equal(150, hostReloaded.Items.Entries.Where(static e => e.Id == caps).Sum(static e => e.Count));

            var guestBReloaded = restartedAll.GetOrAddPlayer(new PlayerId(3u), guestBAccount, "PendingB");
            Assert.True(CoOpPersistenceCodec.LoadPlayer(tempDir, guestBAccount, guestBReloaded, nowSeconds: 210.0, out _, out var loadBError), loadBError);
            Assert.Equal("GogGuestB", guestBReloaded.DisplayName);
            Assert.Equal(5, guestBReloaded.Items.Entries.Where(static e => e.Id == stimpak).Sum(static e => e.Count));
            Assert.Equal(guestB.Experience.Total, guestBReloaded.Experience.Total);
            Assert.Equal(30, guestBReloaded.CoOpQuestProgress.HighestStageByQuest[mainQuest]);

            var brandNew = new PlayerProfileState(new PlayerId(9u), "gog:never-joined", "Fresh");
            Assert.False(CoOpPersistenceCodec.LoadPlayer(tempDir, "gog:never-joined", brandNew, nowSeconds: 210.0, out _, out var missingErr));
            Assert.Null(missingErr);
            Assert.Equal("Fresh", brandNew.DisplayName);

            var pathSlash = CoOpPersistenceCodec.PlayerFilePath(tempDir, "gog:user/alpha");
            var pathColon = CoOpPersistenceCodec.PlayerFilePath(tempDir, "gog:user:alpha");
            Assert.NotEqual(pathSlash, pathColon);

            Assert.False(File.Exists(CoOpPersistenceCodec.WorldFilePath(tempDir) + ".tmp"));
            Assert.False(File.Exists(CoOpPersistenceCodec.PlayerFilePath(tempDir, hostAccount) + ".tmp"));
            Assert.False(File.Exists(CoOpPersistenceCodec.PlayerFilePath(tempDir, guestAAccount) + ".tmp"));
            Assert.False(File.Exists(CoOpPersistenceCodec.PlayerFilePath(tempDir, guestBAccount) + ".tmp"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
