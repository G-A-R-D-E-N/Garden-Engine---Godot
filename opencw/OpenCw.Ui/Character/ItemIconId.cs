using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Character;

public enum ItemIconId
{
    None = 0x1,
    BasicPistol = 0x2,
    LaserPistol = 0x3,
    PlasmaPistol = 0x4,
    Shotgun = 0x5,
    BasicRifle = 0x6,
    AssaultRifle = 0x7,
    GaussRifle = 0x8,
    LaserMusket = 0x9,
    LaserRifle = 0xA,
    PlasmaRifle = 0xB,
    OneHandMelee = 0xC,
    TwoHandMelee = 0xD,
    HandToHand = 0xE,
    MissileLauncher = 0xF,
    Fatman = 0x10,
    Minigun = 0x11,
    GatlingLaser = 0x12,
    Cryolator = 0x13,
    Flamer = 0x14,
    FlareGun = 0x15,
    GammaGun = 0x16,
    JunkJet = 0x17,
    RailwayRifle = 0x18,
    Syringer = 0x19,
    Broadsider = 0x1A,
    AlienBlaster = 0x1B,
    Ripper = 0x1C,
    Shishkebab = 0x1D,
    ThrownWeapon = 0x1E,
    ExplosiveMine = 0x1F,
    BottlecapMine = 0x20,
    CryoMine = 0x21,
    CryoGrenade = 0x22,
    PlasmaMine = 0x23,
    PlasmaGrenade = 0x24,
    PulseMine = 0x25,
    PulseGrenade = 0x26,
    Molotov = 0x27,
    NukaGrenade = 0x28,
    RepairKit = 0x29,
    SurgeryKit = 0x2A,
    Armor = 0x2B,
    Gloves = 0x2C,
    Helmet = 0x2D,
    Book = 0x2E,
    Clothes = 0x2F,
    Ammo = 0x30,
    Adrenaline = 0x31,
    Disease = 0x32,
    Sleep = 0x33,
    Hunger = 0x34,
    Thirst = 0x35,
    Chems = 0x36,
    Stimpak = 0x37,
    Food = 0x38,
    Alcohol = 0x39,
    StealthBoy = 0x3A,
    Unknown = 0x3B,
}

public static class ItemIconMap
{
    private static readonly ItemIconId[] WeaponKinds =
    [
        ItemIconId.MissileLauncher, ItemIconId.Fatman, ItemIconId.Minigun, ItemIconId.GatlingLaser, ItemIconId.Cryolator,
        ItemIconId.Flamer, ItemIconId.FlareGun, ItemIconId.GammaGun, ItemIconId.JunkJet, ItemIconId.RailwayRifle,
        ItemIconId.Syringer, ItemIconId.Broadsider, ItemIconId.AlienBlaster, ItemIconId.Ripper, ItemIconId.Shishkebab,
        ItemIconId.BottlecapMine, ItemIconId.CryoGrenade, ItemIconId.CryoMine, ItemIconId.PulseGrenade, ItemIconId.PulseMine,
        ItemIconId.PlasmaGrenade, ItemIconId.PlasmaMine, ItemIconId.Molotov, ItemIconId.NukaGrenade,
        ItemIconId.Shotgun, ItemIconId.AssaultRifle, ItemIconId.GaussRifle, ItemIconId.LaserMusket,
    ];

    private static readonly ItemIconId[] WeaponTail =
    [
        ItemIconId.OneHandMelee, ItemIconId.TwoHandMelee, ItemIconId.HandToHand, ItemIconId.BasicPistol, ItemIconId.BasicRifle,
        ItemIconId.ExplosiveMine, ItemIconId.ThrownWeapon,
    ];

    private static readonly ItemIconId[] ArmorKinds = [ItemIconId.Gloves, ItemIconId.Helmet, ItemIconId.Clothes];

    private static readonly ItemIconId[] AidKinds =
    [
        ItemIconId.Stimpak, ItemIconId.StealthBoy, ItemIconId.Chems, ItemIconId.Alcohol, ItemIconId.Food, ItemIconId.SurgeryKit,
        ItemIconId.Disease, ItemIconId.Hunger, ItemIconId.Sleep, ItemIconId.Thirst, ItemIconId.Adrenaline,
    ];

    public static ItemIconId Of(string signature, IReadOnlySet<ItemIconId> marks) =>
        signature switch
        {
            "ARMO" => First(ArmorKinds, marks, ItemIconId.Armor),
            "BOOK" => ItemIconId.Book,
            "AMMO" => ItemIconId.Ammo,
            "WEAP" => Weapon(marks),
            "PGRE" => ItemIconId.ThrownWeapon,
            "ALCH" => First(AidKinds, marks, ItemIconId.Chems),
            "MISC" => marks.Contains(ItemIconId.RepairKit) ? ItemIconId.RepairKit : ItemIconId.Unknown,
            _ => ItemIconId.Unknown,
        };

    private static ItemIconId Weapon(IReadOnlySet<ItemIconId> marks)
    {
        var kind = First(WeaponKinds, marks, ItemIconId.Unknown);
        if (kind != ItemIconId.Unknown) return kind;
        var rifle = marks.Contains(ItemIconId.BasicRifle);
        if (marks.Contains(ItemIconId.LaserPistol)) return rifle ? ItemIconId.LaserRifle : ItemIconId.LaserPistol;
        if (marks.Contains(ItemIconId.PlasmaPistol)) return rifle ? ItemIconId.PlasmaRifle : ItemIconId.PlasmaPistol;
        return First(WeaponTail, marks, ItemIconId.BasicPistol);
    }

    private static ItemIconId First(ItemIconId[] order, IReadOnlySet<ItemIconId> marks, ItemIconId fallback) =>
        order.FirstOrDefault(marks.Contains, fallback);
}
