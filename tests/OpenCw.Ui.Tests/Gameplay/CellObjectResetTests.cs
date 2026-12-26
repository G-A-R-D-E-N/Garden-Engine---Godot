using System;
using System.Buffers.Binary;
using System.IO;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Simulation;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using PlacedRefFlags = OpenCommonwealth.Services.PlacedRefFlags;
using SchemaRecordFlags = OpenCommonwealth.Services.Combat.SchemaRecordFlags;

namespace OpenCw.Ui.Tests;

public sealed class CellObjectResetTests
{
    [Fact]
    public void DueCellReturnsItsTakenAndMovedObjectsAndRelocksRespawningContainers()
    {
        using var file = PluginFile.Create("CellObjects.esp");
        var item = Base(file, "MISC", "DATA", new byte[8]);
        var respawns = (byte)SchemaRecordFlags.MaskOf("CONT", "CONT\\Flags", "Respawns");
        var chest = Base(file, "CONT", "DATA", new byte[] { respawns, 0, 0, 0, 0 });
        var stash = Base(file, "CONT", "DATA", new byte[5]);
        var cell = file.CreateInteriorCell("ObjectCell");
        var other = file.CreateInteriorCell("OtherCell");
        var plain = Placed(file, cell, item, 0);
        var moved = Placed(file, cell, item, 0);
        var persistent = Placed(file, cell, item, Bit("MISC", PlacedRefFlags.Persistent));
        var noRespawn = Placed(file, cell, item, Bit("MISC", PlacedRefFlags.NoRespawn));
        var elsewhere = Placed(file, other, item, 0);
        var lockedChest = Placed(file, cell, chest, 0);
        var lockedStash = Placed(file, cell, stash, 0);
        var levelledChest = Placed(file, cell, chest, 0);
        var directory = Directory.CreateTempSubdirectory("garden-cell-objects-");
        try
        {
            var path = Path.Combine(directory.FullName, "CellObjects.esp");
            File.WriteAllBytes(path, file.ToBytes());
            using var environment = RadicleEnvironment.Load(new[] { path });
            var service = new AutosaveCellResetService(new RadicleRecordReader(environment));
            var ledger = new ContainerLedger();
            foreach (var taken in new[] { plain, persistent, noRespawn, elsewhere }) ledger.MarkTaken(RecordKey.Format(taken));
            ledger.MarkUnlocked(RecordKey.Format(lockedChest));
            ledger.MarkUnlocked(RecordKey.Format(lockedStash));
            ScriptedLockLevels.Current.Set(RecordKey.Format(levelledChest), 75, null);
            MovedReferences.Change(RecordKey.Format(moved), RecordKey.Format(item), new ReferenceRecordPose(0, 0, 0, 0, 0, 0, 1),
                row => row with { Position = new double[] { 100, 0, 0 } });

            var reset = service.ResetCellObjects(RecordKey.Format(cell), ledger);

            Assert.Equal(4, reset.Count);
            Assert.False(ScriptedLockLevels.Current.TryGet(RecordKey.Format(levelledChest), out _));
            Assert.False(ledger.IsTaken(RecordKey.Format(plain)));
            Assert.True(ledger.IsTaken(RecordKey.Format(persistent)));
            Assert.True(ledger.IsTaken(RecordKey.Format(noRespawn)));
            Assert.True(ledger.IsTaken(RecordKey.Format(elsewhere)));
            Assert.Null(MovedReferences.Find(RecordKey.Format(moved)));
            Assert.False(ledger.IsUnlocked(RecordKey.Format(lockedChest)));
            Assert.True(ledger.IsUnlocked(RecordKey.Format(lockedStash)));

            Assert.True(service.SendsReset(RecordKey.Format(persistent), false));
            Assert.False(service.SendsReset(RecordKey.Format(noRespawn), false));
            Assert.False(service.SendsReset(RecordKey.Format(lockedChest), false));
            Assert.True(service.SendsReset(RecordKey.Format(lockedChest), true));
            Assert.False(service.SendsReset(RecordKey.Format(lockedStash), true));
        }
        finally { directory.Delete(true); }
    }

    private static uint Bit(string baseSignature, string name) =>
        1u << Assert.Single(PlacedRefFlags.Applicable("REFR", baseSignature), flag => flag.Name == name).Bit;

    private static FormKey Base(PluginFile file, string signature, string subrecord, byte[] data)
    {
        var key = file.CreateRawRecord(signature);
        file.SetSubrecordBytes(key, subrecord, data);
        return key;
    }

    private static FormKey Placed(PluginFile file, FormKey cell, FormKey baseKey, uint flags)
    {
        var key = file.CreateRawCellChild(cell, "REFR", persistent: false);
        var name = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(name, baseKey.LocalId);
        file.SetSubrecordBytes(key, "NAME", name);
        if (flags != 0) file.SetRecordFlagsDetailed(key, flags);
        return key;
    }
}
