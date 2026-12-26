using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public class NpcCorpseKitTests
{
    private static string Id(uint local) => $"{local:X6}:Test.esm";

    private static readonly string Npc = Id(1), Gun = Id(100), Ammo = Id(200), Ref = Id(9);

    private static FakeRecordReader Reader(int capacity = 30, params uint[] weapons)
    {
        var reader = new FakeRecordReader();
        var npc = reader.Add(Npc, "NPC_");
        var mods = weapons.Length == 0 ? new uint[] { 100 } : weapons;
        npc.Lists["NPC_\\ObjectTemplateIncludeCount"] = [mods.Length.ToString()];
        npc.Lists["NPC_\\ObjectTemplateDefault"] = ["1"];
        npc.Lists["NPC_\\ObjectTemplateParentCombinationIndex"] = ["-1"];
        npc.Lists["NPC_\\ObjectTemplateIncludeMod"] = mods.Select(weapon => (weapon + 1000).ToString()).ToArray();
        npc.Lists["NPC_\\ObjectTemplateIncludeDontUseAll"] = mods.Select(_ => "0").ToArray();
        foreach (var weapon in mods)
        {
            npc.RawForms[weapon + 1000] = Id(weapon + 1000);
            var gun = reader.Add(Id(weapon), "WEAP");
            gun.Scalars["WEAP\\Ammo"] = Ammo;
            gun.Scalars["WEAP\\Capacity"] = capacity.ToString();
            reader.Add(Id(weapon + 1000), "OMOD").OmodRows = [new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, 1, weapon, 1, 0f, new FormKey("Test.esm", weapon))];
        }
        reader.Add(Ammo, "AMMO");
        return reader;
    }

    [Fact]
    public void ATemplateWeaponComesWithItsLoadedClip()
    {
        var kit = ObjectTemplateWeapons.CorpseKit(Reader(), Npc, Ref, []);

        Assert.Equal([new InventoryStack(Gun, 1), new InventoryStack(Ammo, 30)], kit);
    }

    [Fact]
    public void AWeaponAlreadyCarriedIsNotAddedAgain()
    {
        var kit = ObjectTemplateWeapons.CorpseKit(Reader(), Npc, Ref, [new InventoryStack(Gun, 1)]);

        Assert.Equal([new InventoryStack(Ammo, 30)], kit);
    }

    [Fact]
    public void CarriedAmmoOnlyTopsUpTheClip()
    {
        Assert.Equal([new InventoryStack(Ammo, 10)], ObjectTemplateWeapons.CorpseKit(Reader(), Npc, Ref, [new InventoryStack(Gun, 1), new InventoryStack(Ammo, 20)]));
        Assert.Empty(ObjectTemplateWeapons.CorpseKit(Reader(), Npc, Ref, [new InventoryStack(Gun, 1), new InventoryStack(Ammo, 45)]));
    }

    [Fact]
    public void AWeaponWithoutAClipAddsNoAmmo()
    {
        Assert.Equal([new InventoryStack(Gun, 1)], ObjectTemplateWeapons.CorpseKit(Reader(capacity: 0), Npc, Ref, []));
    }

    [Fact]
    public void TwoTemplateWeaponsShareOneClipTopUp()
    {
        var kit = ObjectTemplateWeapons.CorpseKit(Reader(30, 100, 101), Npc, Ref, []);

        Assert.Equal([new InventoryStack(Gun, 1), new InventoryStack(Ammo, 30), new InventoryStack(Id(101), 1)], kit);
    }

    [Fact]
    public void ANpcWithoutATemplateAddsNothing()
    {
        var reader = new FakeRecordReader();
        reader.Add(Npc, "NPC_");

        Assert.Empty(ObjectTemplateWeapons.CorpseKit(reader, Npc, Ref, []));
    }

    [Fact]
    public void FailedCombatKitReadLeavesDeathSetupIncomplete()
    {
        var reader = Reader();
        reader.Records[Npc].Lists["NPC_\\ItemObject"] = [];
        reader.Records[Npc].Lists["NPC_\\ItemCount"] = [];
        reader.InventoryTemplates[Npc] = (Radicle.Interop.Native.NpcTemplateReason.Own, Npc, null);

        var ok = new RadicleNpcInventoryRecords(reader, 1, dead: true).Read(Ref, Npc);
        Assert.NotNull(ok);
        Assert.True(ok!.Complete);
        Assert.Equal([new InventoryStack(Gun, 1), new InventoryStack(Ammo, 30)], ok.DeathStacks);

        reader.Failing.Add(Gun + "|WEAP\\Capacity");
        var setup = new RadicleNpcInventoryRecords(reader, 1, dead: true).Read(Ref, Npc);

        Assert.NotNull(setup);
        Assert.False(setup!.Complete);
        Assert.Null(setup.DeathStacks);
    }
}

public class NpcPickBodyRefitCadenceTests
{
    [Fact]
    public void TheRefitFiresOnTheFirstTickThenEveryInterval()
    {
        double next = 0;

        Assert.True(NpcPickBodyRules.CorpseRefitDue(0.0, ref next));
        Assert.Equal(NpcPickBodyRules.CorpseRefitIntervalSeconds, next);
        Assert.False(NpcPickBodyRules.CorpseRefitDue(0.1, ref next));
        Assert.True(NpcPickBodyRules.CorpseRefitDue(0.2, ref next));
        Assert.Equal(0.4, next, 6);
    }

    [Fact]
    public void ALongFrameRefitsOnceAndSchedulesFromNow()
    {
        double next = 0.2;

        Assert.True(NpcPickBodyRules.CorpseRefitDue(1.0, ref next));
        Assert.Equal(1.2, next, 6);
        Assert.False(NpcPickBodyRules.CorpseRefitDue(1.1, ref next));
    }

    [Fact]
    public void ANonFiniteAgeNeverRefits()
    {
        double next = 0;

        Assert.False(NpcPickBodyRules.CorpseRefitDue(double.NaN, ref next));
        Assert.False(NpcPickBodyRules.CorpseRefitDue(double.PositiveInfinity, ref next));
        Assert.Equal(0, next);
    }
}
