using OpenCommonwealth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavDoorNavcutAndWorkshopTests
{
    private sealed class AlwaysOpenVerdict : IDoorVerdictSource
    {
        public DoorVerdict DoorVerdictFor(string doorFormKey, string? npcKey) => DoorVerdict.NeedsOpening;
    }

    [Fact]
    public void TeleportDoorRespectsLedgerLockAndUnlockWithoutPhysicalCut()
    {
        const string key = "00020001:Fallout4.esm";
        var ledger = new ContainerLedger { LockedByDefault = _ => true };
        var verdicts = new AlwaysOpenVerdict();

        var lockedState = NavDoorObstaclePolicy.Resolve(key, ledger, verdicts, teleport: true);
        Assert.False(lockedState.RegionEnabled);
        Assert.False(lockedState.CutObstacle);

        ledger.MarkUnlocked(key);
        var unlockedState = NavDoorObstaclePolicy.Resolve(key, ledger, verdicts, teleport: true);
        Assert.True(unlockedState.RegionEnabled);
        Assert.False(unlockedState.CutObstacle);

        ledger.MarkLocked(key);
        var relockedState = NavDoorObstaclePolicy.Resolve(key, ledger, verdicts, teleport: true);
        Assert.False(relockedState.RegionEnabled);
        Assert.False(relockedState.CutObstacle);
    }

    [Fact]
    public void BuiltObjectLedgerFurnitureAndCompanionKeysAreMonotonicAndCaseInsensitive()
    {
        var ledger = new BuiltObjectLedger();
        long r0 = ledger.Revision;
        var a = ledger.Add("cell1", "recA", "baseA", 0, 0, 0, 0);
        long r1 = ledger.Revision;
        Assert.True(r1 > r0);
        Assert.True(ledger.Remove(a.Token));
        var b = ledger.Add("cell1", "recB", "baseB", 1, 0, 1, 0.5);
        Assert.True(ledger.Revision > r1);
        long r2 = ledger.Revision;
        Assert.True(ledger.TryMove(b.Token, 2, 0, 3, 1.0));
        Assert.True(ledger.Revision > r2);
        long r3 = ledger.Revision;
        ledger.Clear();
        Assert.True(ledger.Revision > r3);

        var table = new FurnitureReservationTable();
        Assert.True(table.Reserve("000012ab:Fallout4.esm", 0, "npc1"));
        Assert.True(table.Release("000012AB:FALLOUT4.ESM", 0, "npc1"));
        Assert.True(table.Reserve("000012ab:Fallout4.esm", 0, "npc2"));
        Assert.Equal(0, table.ReleaseActor("npc1"));
        Assert.False(table.IsFree("000012ab:Fallout4.esm", 0));
        Assert.True(table.Release("000012ab:Fallout4.esm", 0, "npc2"));
        Assert.True(table.IsFree("000012ab:Fallout4.esm", 0));

        var lifecycle = new CompanionFollowerLifecycle();
        Assert.Equal(CompanionProcessAction.StepFollow, lifecycle.BeginProcess(true, true, "0001d162:fallout4.esm", "0001D162:Fallout4.esm", false, 0.1f));
    }

    [Fact]
    public void DynamicNavcutUsesExact3DSlabAndFurnitureOccupancyEvictsCleanly()
    {
        var mesh = new NavmeshData("SlantedMesh", [0f, 0f, 0f, 4f, 4f, 0f, 4f, 4f, 2f], [0, 1, 2], []);
        var registry = new DynamicNavcutRegistry();
        registry.Register(new NavcutFootprint("upper1", "cellA", new NavAabb(0.5f, 3.0f, 0.0f, 1.5f, 4.0f, 1.0f), 0f, Blocks: true));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 0, registry, "cellA"));
        Assert.False(NavcutBlocking.IsEdgeBlocked(mesh, 0, 0, registry, "cellA"));

        var stairHitBox = new NavAabb(1.8f, 1.5f, -0.5f, 2.2f, 2.5f, 0.5f);
        registry.Register(new NavcutFootprint("stair1", "cellA", stairHitBox, 0f, Blocks: true));
        Assert.True(NavcutBlocking.IsBlocked(mesh, 0, registry, "cellA"));
        Assert.True(NavcutBlocking.IsEdgeBlocked(mesh, 0, 0, registry, "cellA"));

        var tiltedMesh = new NavmeshData("TiltedMesh", [0f, 0f, -2f, 4f, 3f, -2f, 4f, 3f, 4f], [0, 1, 2], []);
        var straddleReg = new DynamicNavcutRegistry();
        straddleReg.Register(new NavcutFootprint("mid", "cellA", new NavAabb(0.5f, 1.6f, 0.2f, 3.5f, 1.9f, 0.8f), 0f, Blocks: true));
        Assert.True(NavcutBlocking.IsBlocked(tiltedMesh, 0, straddleReg, "cellA"));

        long revBefore = registry.Revision;
        registry.Register(new NavcutFootprint("stair1", "cellA", stairHitBox, 0f, Blocks: false));
        Assert.True(registry.Revision > revBefore);
        Assert.False(registry.TryGet("stair1", out _));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 0, registry, "cellA"));

        var occ = new FurnitureOccupancy();
        Assert.True(occ.TryReserve(10, 0, 1, exit: null));
        Assert.False(occ.IsFree(10, 0, 2));
        occ.Evict(10);
        Assert.True(occ.IsFree(10, 0, 2));
        Assert.True(occ.TryReserve(10, 0, 2, exit: null));
    }
}
