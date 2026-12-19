namespace OpenCommonwealth.Services.Ui.Workbench;

public static class BenchKinds
{
    public const int Weapons = (int)Radicle.Interop.FurnitureBenchType.Weapons;
    public const int Alchemy = (int)Radicle.Interop.FurnitureBenchType.Alchemy;
    public const int Armor = (int)Radicle.Interop.FurnitureBenchType.Armor;
    public const int PowerArmor = (int)Radicle.Interop.FurnitureBenchType.PowerArmor;
    public const int RobotMod = (int)Radicle.Interop.FurnitureBenchType.RobotMod;
    public const string RobotNotice = "The robot builder is not available yet.";

    public static string? ItemSignature(int? benchType) => benchType switch
    {
        Weapons => "WEAP",
        Armor or PowerArmor => "ARMO",
        _ => null,
    };
}
