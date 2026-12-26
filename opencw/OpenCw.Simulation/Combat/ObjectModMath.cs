using System;
using System.Collections.Generic;
using System.Linq;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;
using OmodValueType = global::Radicle.Interop.OmodValueType;

namespace OpenCommonwealth.Services.Combat;

public interface IObjectModRecords
{
    IReadOnlyList<OmodPropertyEntry>? Properties(string modKey);

    double? AmmoDamage(string ammoKey) => null;

    float? ZoomFovMultiplier(string zoomKey) => null;

    WeaponAimModelData? AimModelData(string aimModelKey) => null;

    byte Priority(string modKey) => 0;

    OmodModProperties? Mod(string modKey) => Properties(modKey) is { } rows ? new OmodModProperties(null, rows, Priority(modKey)) : null;
}

public sealed record OmodModProperties(string? FormType, IReadOnlyList<OmodPropertyEntry> Rows, byte Priority = 0);

public readonly record struct RankedOmodRow(OmodPropertyEntry Row, int Rank = 1);

public static class WeaponProperty
{
    public const ushort Speed = 0;
    public const ushort Reach = 1;
    public const ushort MinRange = 2;
    public const ushort MaxRange = 3;
    public const ushort AttackDelaySec = 4;
    public const ushort OutOfRangeDamageMult = 6;
    public const ushort SecondaryDamage = 7;
    public const ushort CriticalChargeBonus = 8;
    public const ushort AmmoCapacity = 12;
    public const ushort CritEffectOnDeath = 21;
    public const ushort IsAutomatic = 25;
    public const ushort AttackDamage = 28;
    public const ushort Value = 29;
    public const ushort Weight = 30;
    public const ushort Keywords = 31;
    public const ushort AimModel = 32;
    public const ushort AimModelMinConeDegrees = 33;
    public const ushort AimModelMaxConeDegrees = 34;
    public const ushort AimModelConeIncreasePerShot = 35;
    public const ushort AimModelConeDecreasePerSec = 36;
    public const ushort AimModelConeDecreaseDelayMs = 37;
    public const ushort AimModelConeSneakMult = 38;
    public const ushort AimModelRecoilDiminishSpringForce = 39;
    public const ushort AimModelRecoilDiminishSightsMult = 40;
    public const ushort AimModelRecoilMaxDegPerShot = 41;
    public const ushort AimModelRecoilMinDegPerShot = 42;
    public const ushort AimModelRecoilHipMult = 43;
    public const ushort AimModelRecoilShotsForRunaway = 44;
    public const ushort AimModelRecoilArcDeg = 45;
    public const ushort AimModelRecoilArcRotateDeg = 46;
    public const ushort AimModelConeIronSightsMult = 47;
    public const ushort HasScope = 48;
    public const ushort FovMult = 49;
    public const ushort FireSeconds = 50;
    public const ushort NumProjectiles = 51;
    public const ushort AttackSound = 52;
    public const ushort AttackSound2D = 53;
    public const ushort AttackFailSound = 55;
    public const ushort SoundLevel = 59;
    public const ushort ImpactDataSet = 60;
    public const ushort Ammo = 61;
    public const ushort CritEffect = 62;
    public const ushort BlockBashImpactData = 63;
    public const ushort BlockBashMaterial = 64;
    public const ushort Enchantments = 65;
    public const ushort AimModelBaseStability = 66;
    public const ushort ZoomData = 67;
    public const ushort SoundLevelMult = 74;
    public const ushort ReloadSpeed = 76;
    public const ushort AccuracyBonus = 78;
    public const ushort AttackActionPointCost = 79;
    public const ushort OverrideProjectile = 80;
    public const ushort BoltAction = 81;
    public const ushort StaggerValue = 82;
    public const ushort SightedTransitionSeconds = 83;
    public const ushort FullPowerSeconds = 84;
    public const ushort HoldInputToPower = 85;
    public const ushort RepeatableSingleFire = 86;
    public const ushort MinPowerPerShot = 87;
    public const ushort ColorRemappingIndex = 88;
    public const ushort MaterialSwaps = 89;
    public const ushort CriticalDamageMult = 90;
    public const ushort DisableShells = 92;
    public const ushort ChargeAttack = 93;
    public const ushort ActorValues = 94;
}

public static class ArmorProperty
{
    public const ushort Enchantments = 0;
    public const ushort BlockBashImpactData = 1;
    public const ushort BlockBashMaterial = 2;
    public const ushort Keywords = 3;
    public const ushort Weight = 4;
    public const ushort Value = 5;
    public const ushort Rating = 6;
    public const ushort AddonIndex = 7;
    public const ushort DamageTypeValues = 9;
    public const ushort ActorValues = 10;
    public const ushort Health = 11;
    public const ushort ColorRemappingIndex = 12;
    public const ushort MaterialSwaps = 13;
}

public static class ItemProperty
{
    public const ushort Weight = 0;
    public const ushort Value = 2;
}

public readonly record struct ItemFacts(double Weight, double Value);

public static class ObjectModMath
{
    public const string WeaponFormType = "1346454871";
    public const string ArmorFormType = "1330467393";
    public const string NoFormType = "1162760014";

    private sealed class WeaponApplyState
    {
        public WeaponInfo Base { get; }
        public WeaponInfo Current { get; set; }
        public Dictionary<string, double> BaseActorValues { get; }
        public Dictionary<string, double> ActorValues { get; }
        public List<string> ActorValueOrder { get; }

        public WeaponApplyState(WeaponInfo basis)
        {
            Base = basis;
            Current = basis;
            BaseActorValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            ActorValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            ActorValueOrder = new List<string>();
            foreach (var (av, amount) in basis.Links.ActorValues)
            {
                if (!ActorValues.ContainsKey(av))
                    ActorValueOrder.Add(av);
                BaseActorValues[av] = BaseActorValues.GetValueOrDefault(av) + amount;
                ActorValues[av] = ActorValues.GetValueOrDefault(av) + amount;
            }
        }

        public WeaponInfo Finish()
        {
            if (ActorValueOrder.Count == 0 && Current.Links.ActorValues.Count == 0)
                return Current;
            var list = new List<(string, double)>(ActorValueOrder.Count);
            foreach (var av in ActorValueOrder)
            {
                if (ActorValues.TryGetValue(av, out var amount))
                    list.Add((av, amount));
            }
            return Current with { Links = Current.Links with { ActorValues = list } };
        }
    }

    private delegate void WeaponPropertyHandler(WeaponApplyState state, OmodPropertyEntry row, int rank);

    private static readonly Dictionary<ushort, WeaponPropertyHandler> WeaponHandlers = new()
    {
        [WeaponProperty.AttackDamage] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { BaseDamage = ApplyNumeric(s.Current.BaseDamage, s.Base.BaseDamage, r, rk) } },
        [WeaponProperty.SecondaryDamage] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { SecondaryDamage = ApplyNumeric(s.Current.SecondaryDamage, s.Base.SecondaryDamage, r, rk) } },
        [WeaponProperty.Reach] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { Reach = ApplyNumeric(s.Current.Reach, s.Base.Reach, r, rk) } },
        [WeaponProperty.MinRange] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { MinRange = ModDouble(s.Current.Core.MinRange, s.Base.Core.MinRange, r, rk) } },
        [WeaponProperty.MaxRange] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { MaxRange = ApplyNumeric(s.Current.MaxRange, s.Base.MaxRange, r, rk) } },
        [WeaponProperty.OutOfRangeDamageMult] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { OutOfRangeDamageMult = ModDouble(s.Current.Core.OutOfRangeDamageMult, s.Base.Core.OutOfRangeDamageMult, r, rk) } },
        [WeaponProperty.AmmoCapacity] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { Capacity = ToInt(ApplyNumeric(s.Current.Capacity, s.Base.Capacity, r, rk)) } },
        [WeaponProperty.NumProjectiles] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { ProjectileCount = ToInt(ApplyNumeric(s.Current.ProjectileCount, s.Base.ProjectileCount, r, rk)) } },
        [WeaponProperty.Weight] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { Weight = ApplyNumeric(s.Current.Weight, s.Base.Weight, r, rk) } },
        [WeaponProperty.Value] = (s, r, rk) => s.Current = s.Current with { Core = s.Current.Core with { Value = ApplyNumeric(s.Current.Core.Value, s.Base.Core.Value, r, rk) } },
        [WeaponProperty.IsAutomatic] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { Automatic = Flag(s.Current.Automatic, r) }); },
        [WeaponProperty.HasScope] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { HasScope = Flag(s.Current.HasScope, r) }); },
        [WeaponProperty.CritEffectOnDeath] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { CritEffectOnDeath = Flag(s.Current.CritEffectOnDeath, r) }); },
        [WeaponProperty.BoltAction] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { BoltAction = Flag(s.Current.Timing.Flags.BoltAction, r) }); },
        [WeaponProperty.HoldInputToPower] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { HoldInputToPower = Flag(s.Current.Timing.Flags.HoldInputToPower, r) }); },
        [WeaponProperty.RepeatableSingleFire] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { RepeatableSingleFire = Flag(s.Current.Timing.Flags.RepeatableSingleFire, r) }); },
        [WeaponProperty.ChargeAttack] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { ChargeAttack = Flag(s.Current.Timing.Flags.ChargeAttack, r) }); },
        [WeaponProperty.DisableShells] = (s, r, _) => { if (r.Kind == OmodValueType.Bool) s.Current = Flags(s.Current, s.Current.Timing.Flags with { DisableShells = Flag(s.Current.Timing.Flags.DisableShells, r) }); },
        [WeaponProperty.ZoomData] = (s, r, _) => { if (r.Form is { } zoom && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { ZoomKey = zoom.ToString() } }; },
        [WeaponProperty.AimModel] = (s, r, _) => { if (r.Form is { } aim && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { AimModelKey = aim.ToString() } }; },
        [WeaponProperty.Speed] = (s, r, rk) => s.Current = Performance(s.Current, s.Current.Timing.Performance with { Speed = ApplyNumeric(s.Current.Speed, s.Base.Speed, r, rk) }),
        [WeaponProperty.AttackDelaySec] = (s, r, rk) => s.Current = Animation(s.Current, s.Current.Timing.Animation with { AttackDelaySeconds = ApplyNumeric(s.Current.AttackDelaySeconds, s.Base.AttackDelaySeconds, r, rk) }),
        [WeaponProperty.FireSeconds] = (s, r, rk) => s.Current = Animation(s.Current, s.Current.Timing.Animation with { FireSeconds = ApplyNumeric(s.Current.FireSeconds, s.Base.FireSeconds, r, rk) }),
        [WeaponProperty.ReloadSpeed] = (s, r, rk) => s.Current = Performance(s.Current, s.Current.Timing.Performance with { ReloadSpeed = ApplyNumeric(s.Current.Timing.Performance.ReloadSpeed, s.Base.Timing.Performance.ReloadSpeed, r, rk) }),
        [WeaponProperty.AttackActionPointCost] = (s, r, rk) => s.Current = Performance(s.Current, s.Current.Timing.Performance with { ActionPointCost = ApplyNumeric(s.Current.ActionPointCost, s.Base.ActionPointCost, r, rk) }),
        [WeaponProperty.CriticalDamageMult] = (s, r, rk) => s.Current = Performance(s.Current, s.Current.Timing.Performance with { CriticalDamageMult = ApplyNumeric(s.Current.CriticalDamageMult, s.Base.CriticalDamageMult, r, rk) }),
        [WeaponProperty.CriticalChargeBonus] = (s, r, rk) => s.Current = Performance(s.Current, s.Current.Timing.Performance with { CriticalChargeBonus = ApplySignedNumeric(s.Current.CriticalChargeBonus, s.Base.CriticalChargeBonus, r, rk) }),
        [WeaponProperty.Ammo] = (s, r, _) => { if (r.Form is { } ammo && r.FunctionType == 0) s.Current = s.Current with { Core = s.Current.Core with { AmmoKey = ammo.ToString() } }; },
        [WeaponProperty.CritEffect] = (s, r, _) => { if (r.Form is { } critSpell && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { CritEffectKey = critSpell.ToString() } }; },
        [WeaponProperty.OverrideProjectile] = (s, r, _) => { if (r.Form is { } projectile && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { ProjectileKey = projectile.ToString() } }; },
        [WeaponProperty.AttackSound] = (s, r, _) => { if (r.Form is { } snd && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { AttackSound = snd.ToString() } }; },
        [WeaponProperty.AttackSound2D] = (s, r, _) => { if (r.Form is { } snd && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { AttackSound2D = snd.ToString() } }; },
        [WeaponProperty.AttackFailSound] = (s, r, _) => { if (r.Form is { } snd && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { AttackFailSound = snd.ToString() } }; },
        [WeaponProperty.ImpactDataSet] = (s, r, _) => { if (r.Form is { } ipds && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { ImpactDataSet = ipds.ToString() } }; },
        [WeaponProperty.BlockBashImpactData] = (s, r, _) => { if (r.Form is { } ipds && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { BlockBashImpactData = ipds.ToString() } }; },
        [WeaponProperty.BlockBashMaterial] = (s, r, _) => { if (r.Form is { } mat && r.FunctionType == 0) s.Current = s.Current with { Links = s.Current.Links with { BlockBashMaterial = mat.ToString() } }; },
        [WeaponProperty.SoundLevel] = (s, r, rk) => ApplySoundLevel(s, r, rk),
        [WeaponProperty.SoundLevelMult] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { SoundLevelMult = ModFloat(s.Current.Links.SoundLevelMult ?? 1f, s.Base.Links.SoundLevelMult ?? 1f, r, rk) } },
        [WeaponProperty.Enchantments] = (s, r, _) => { if (r.Form is not null && r.FunctionType is 0 or 1 or 2) s.Current = s.Current with { Links = s.Current.Links with { Enchantments = ApplyFormList(s.Current.Links.Enchantments, r) } }; },
        [WeaponProperty.Keywords] = (s, r, _) => { if (r.Form is not null && r.FunctionType is 0 or 1 or 2) s.Current = s.Current with { Links = s.Current.Links with { Keywords = ApplyFormList(s.Current.Links.Keywords, r) } }; },
        [WeaponProperty.MaterialSwaps] = (s, r, _) => { if (r.Form is not null && r.FunctionType is 0 or 1 or 2) s.Current = s.Current with { Links = s.Current.Links with { MaterialSwaps = ApplyFormList(s.Current.Links.MaterialSwaps, r) } }; },
        [WeaponProperty.ColorRemappingIndex] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { ColorRemappingIndex = ModFloat(s.Current.Links.ColorRemappingIndex, s.Base.Links.ColorRemappingIndex, r, rk) } },
        [WeaponProperty.ActorValues] = (s, r, rk) => ApplyActorValue(s, r, rk),
        [WeaponProperty.AimModelMinConeDegrees] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimConeMinDegrees = ModFloat(s.Current.AimConeMinDegrees, s.Base.AimConeMinDegrees, r, rk) } },
        [WeaponProperty.AimModelMaxConeDegrees] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimConeMaxDegrees = ModFloat(s.Current.AimConeMaxDegrees, s.Base.AimConeMaxDegrees, r, rk) } },
        [WeaponProperty.AimModelConeIncreasePerShot] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimConeIncreasePerShot = ModFloat(s.Current.Links.AimConeIncreasePerShot, s.Base.Links.AimConeIncreasePerShot, r, rk) } },
        [WeaponProperty.AimModelConeDecreasePerSec] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimConeDecreasePerSec = ModFloat(s.Current.Links.AimConeDecreasePerSec, s.Base.Links.AimConeDecreasePerSec, r, rk) } },
        [WeaponProperty.AimModelConeDecreaseDelayMs] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimConeDecreaseDelayMs = ModFloat(s.Current.Links.AimConeDecreaseDelayMs, s.Base.Links.AimConeDecreaseDelayMs, r, rk) } },
        [WeaponProperty.AimModelConeSneakMult] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimConeSneakMult = ModFloat(s.Current.Links.AimConeSneakMult, s.Base.Links.AimConeSneakMult, r, rk) } },
        [WeaponProperty.AimModelConeIronSightsMult] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimConeIronSightsMultiplier = ModFloat(s.Current.AimConeIronSightsMultiplier, s.Base.AimConeIronSightsMultiplier, r, rk) } },
        [WeaponProperty.AimModelBaseStability] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AimBaseStability = ModFloat(s.Current.AimBaseStability, s.Base.AimBaseStability, r, rk) } },
        [WeaponProperty.AimModelRecoilDiminishSpringForce] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { Curve = rc.Curve with { DiminishSpringForce = ApplyNumeric(rc.Curve.DiminishSpringForce, bc.Curve.DiminishSpringForce, row, rank) } }),
        [WeaponProperty.AimModelRecoilDiminishSightsMult] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { Curve = rc.Curve with { DiminishSightsMult = ApplyNumeric(rc.Curve.DiminishSightsMult, bc.Curve.DiminishSightsMult, row, rank) } }),
        [WeaponProperty.AimModelRecoilMaxDegPerShot] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { MaxPerShot = ApplyNumeric(rc.MaxPerShot, bc.MaxPerShot, row, rank) }),
        [WeaponProperty.AimModelRecoilMinDegPerShot] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { MinPerShot = ApplyNumeric(rc.MinPerShot, bc.MinPerShot, row, rank) }),
        [WeaponProperty.AimModelRecoilHipMult] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { HipMult = ApplyNumeric(rc.HipMult, bc.HipMult, row, rank) }),
        [WeaponProperty.AimModelRecoilShotsForRunaway] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { RunawayShots = ToInt(ApplyNumeric(rc.RunawayShots, bc.RunawayShots, row, rank)) }),
        [WeaponProperty.AimModelRecoilArcDeg] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { Curve = rc.Curve with { Arc = ApplyNumeric(rc.Arc, bc.Arc, row, rank) } }),
        [WeaponProperty.AimModelRecoilArcRotateDeg] = (s, r, rk) => s.Current = ApplyRecoil(s.Current, s.Base, r, rk, static (rc, bc, row, rank) => rc with { Curve = rc.Curve with { ArcRotate = ApplySignedNumeric(rc.ArcRotate, bc.ArcRotate, row, rank) } }),
        [WeaponProperty.FovMult] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { ZoomFovMultiplier = ModFloat(s.Current.ZoomFovMultiplier ?? 1f, s.Base.ZoomFovMultiplier ?? 1f, r, rk) } },
        [WeaponProperty.AccuracyBonus] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { AccuracyBonus = (byte)Math.Clamp(ApplyNumeric(s.Current.AccuracyBonus, s.Base.AccuracyBonus, r, rk), 0, byte.MaxValue) } },
        [WeaponProperty.StaggerValue] = (s, r, rk) => s.Current = ApplyStagger(s.Current, s.Base, r, rk),
        [WeaponProperty.SightedTransitionSeconds] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { SightedTransitionSeconds = ModFloat(s.Current.Links.SightedTransitionSeconds, s.Base.Links.SightedTransitionSeconds, r, rk) } },
        [WeaponProperty.FullPowerSeconds] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { FullPowerSeconds = ModFloat(s.Current.Links.FullPowerSeconds, s.Base.Links.FullPowerSeconds, r, rk) } },
        [WeaponProperty.MinPowerPerShot] = (s, r, rk) => s.Current = s.Current with { Links = s.Current.Links with { MinPowerPerShot = ModFloat(s.Current.Links.MinPowerPerShot, s.Base.Links.MinPowerPerShot, r, rk) } },
    };

    public static double ScaledStepValue(double rawValue, float step, int rank) =>
        rank > 1 && float.IsFinite(step) ? rawValue + step * 0.01 * (rank - 1) : rawValue;

    public static float? MulAddFloatPayload(OmodPropertyEntry row)
    {
        float raw;
        if (row.Kind == OmodValueType.Int) raw = BitConverter.UInt32BitsToSingle(row.Value1);
        else if (row.Kind == OmodValueType.Float) raw = BitConverter.UInt32BitsToSingle(row.Value1);
        else if (row.Kind == OmodValueType.FormInt) raw = BitConverter.UInt32BitsToSingle(row.Value2);
        else if (row.Kind == OmodValueType.FormFloat) raw = BitConverter.UInt32BitsToSingle(row.Value2);
        else return null;
        return float.IsFinite(raw) ? raw : null;
    }

    public static double ApplyNumeric(double current, double baseValue, OmodPropertyEntry row, int rank = 1)
    {
        if (row.FunctionType == 0 && row.Kind is OmodValueType.Float or OmodValueType.FormFloat
            && row.FloatValue is { } floatValue && !float.IsFinite(floatValue))
            return 0;
        return Clean(ApplySignedNumeric(current, baseValue, row, rank));
    }

    public static double ApplySignedNumeric(double current, double baseValue, OmodPropertyEntry row, int rank = 1)
    {
        if (row.FunctionType == 1)
        {
            if (MulAddFloatPayload(row) is not { } mult) return current;
            var scaled = ScaledStepValue(mult, row.Step, rank);
            var delta = scaled * baseValue;
            return double.IsFinite(current + delta) ? current + delta : current;
        }
        double value;
        if (row.Kind is OmodValueType.Int or OmodValueType.FormInt)
        {
            if (row.IntValue is not { } intValue) return current;
            value = ScaledStepValue(intValue, row.Step, rank);
        }
        else if (row.Kind is OmodValueType.Float or OmodValueType.FormFloat)
        {
            if (row.FloatValue is not { } floatValue || !float.IsFinite(floatValue)) return current;
            value = ScaledStepValue(floatValue, row.Step, rank);
        }
        else
        {
            return current;
        }
        if (row.FunctionType == 0) return value;
        if (row.FunctionType == 2) return double.IsFinite(current + value) ? current + value : current;
        return current;
    }

    public static double Fold(double baseValue, IEnumerable<OmodPropertyEntry> rows, ushort property) =>
        Fold(baseValue, rows, row => row.Property == property);

    public static double Fold(double baseValue, IEnumerable<OmodPropertyEntry> rows, Func<OmodPropertyEntry, bool> match, int rank = 1)
    {
        var current = baseValue;
        foreach (var row in rows)
            if (match(row)) current = ApplyNumeric(current, baseValue, row, rank);
        return current;
    }

    public static double FoldRanked(double baseValue, IEnumerable<RankedOmodRow> rows, Func<OmodPropertyEntry, bool> match)
    {
        var current = baseValue;
        foreach (var entry in rows)
            if (match(entry.Row)) current = ApplyNumeric(current, baseValue, entry.Row, entry.Rank);
        return current;
    }

    public static (ushort WeightProperty, ushort ValueProperty) ItemPropertiesFor(string? formType)
    {
        if (string.Equals(formType, WeaponFormType, StringComparison.Ordinal))
            return (WeaponProperty.Weight, WeaponProperty.Value);
        if (string.Equals(formType, ArmorFormType, StringComparison.Ordinal))
            return (ArmorProperty.Weight, ArmorProperty.Value);
        return (ItemProperty.Weight, ItemProperty.Value);
    }

    public static ItemFacts FoldItem(double weight, double value, IEnumerable<OmodPropertyEntry> rows, string? formType = null)
    {
        var (weightProp, valueProp) = ItemPropertiesFor(formType);
        return new(
            Fold(weight, rows, row => IsNumericRow(row) && row.Property == weightProp),
            Fold(value, rows, row => IsNumericRow(row) && row.Property == valueProp));
    }

    public static IReadOnlyList<string> SortByPriority(IEnumerable<string> mods, IObjectModRecords? records)
    {
        if (records is null) return mods.ToArray();
        return mods
            .Select((mod, index) => (mod, index, priority: records.Mod(mod)?.Priority ?? records.Priority(mod)))
            .OrderBy(entry => entry.priority)
            .ThenBy(entry => entry.index)
            .Select(entry => entry.mod)
            .ToArray();
    }

    public static IReadOnlyList<string> SortByPriority(IEnumerable<string> mods, Func<string, byte> priorityOf) =>
        mods
            .Select((mod, index) => (mod, index, priority: priorityOf(mod)))
            .OrderBy(entry => entry.priority)
            .ThenBy(entry => entry.index)
            .Select(entry => entry.mod)
            .ToArray();

    public static IEnumerable<OmodPropertyEntry> RowsOf(IEnumerable<string> mods, IObjectModRecords? records) =>
        RowsFor(mods, records, WeaponFormType);

    public static IEnumerable<OmodPropertyEntry> RowsFor(IEnumerable<string> mods, IObjectModRecords? records, string? formType) =>
        records is null ? [] : SortByPriority(mods, records).SelectMany(mod => RowsOf(mod, records, formType));

    private static IEnumerable<OmodPropertyEntry> RowsOf(string mod, IObjectModRecords records, string? formType) =>
        records.Mod(mod) is { } entry && Targets(entry.FormType, formType)
            ? entry.Rows
            : [];

    private static bool IsNumericRow(OmodPropertyEntry row) =>
        row.Kind is OmodValueType.Int or OmodValueType.Float;

    public static bool Targets(string? target, string? formType) =>
        formType is null || target is null or "0" or NoFormType || string.Equals(target, formType, StringComparison.Ordinal);

    public static WeaponInfo Apply(WeaponInfo info, IEnumerable<string> mods, IObjectModRecords records,
        IReadOnlyDictionary<string, int>? ranks = null)
    {
        var ordered = SortByPriority(mods, records);
        var rankedRows = new List<RankedOmodRow>();
        foreach (var mod in ordered)
        {
            var rank = ranks is not null && ranks.TryGetValue(mod, out var r) && r > 0 ? r : 1;
            foreach (var row in RowsOf(mod, records, WeaponFormType))
                rankedRows.Add(new RankedOmodRow(row, rank));
        }

        // Resolve form-swap properties in ascending priority order before folding numeric adjustments once.
        var winningZoom = info.ZoomKey;
        var winningAmmo = info.AmmoKey;
        var winningCrit = info.CritEffectKey;
        var winningProjectile = info.ProjectileKey;
        var winningAimModel = info.Links.AimModelKey;
        foreach (var entry in rankedRows)
        {
            var row = entry.Row;
            if (row.FunctionType != 0 || row.Form is not { } form) continue;
            if (row.Property == WeaponProperty.ZoomData) winningZoom = form.ToString();
            else if (row.Property == WeaponProperty.Ammo) winningAmmo = form.ToString();
            else if (row.Property == WeaponProperty.CritEffect) winningCrit = form.ToString();
            else if (row.Property == WeaponProperty.OverrideProjectile) winningProjectile = form.ToString();
            else if (row.Property == WeaponProperty.AimModel) winningAimModel = form.ToString();
        }

        var basis = info;
        if (winningZoom is not null && !string.Equals(winningZoom, info.ZoomKey, StringComparison.OrdinalIgnoreCase)
            && records.ZoomFovMultiplier(winningZoom) is { } fov)
            basis = basis with { Links = basis.Links with { ZoomKey = winningZoom, ZoomFovMultiplier = fov } };
        if (winningAimModel is not null && !string.Equals(winningAimModel, info.Links.AimModelKey, StringComparison.OrdinalIgnoreCase))
        {
            var links = basis.Links with { AimModelKey = winningAimModel };
            if (records.AimModelData(winningAimModel) is { } aimData)
            {
                links = links with
                {
                    Recoil = aimData.Recoil,
                    AimConeMinDegrees = aimData.ConeMinDegrees,
                    AimConeMaxDegrees = aimData.ConeMaxDegrees,
                    AimConeIncreasePerShot = aimData.ConeIncreasePerShot,
                    AimConeDecreasePerSec = aimData.ConeDecreasePerSec,
                    AimConeDecreaseDelayMs = aimData.ConeDecreaseDelayMs,
                    AimConeSneakMult = aimData.ConeSneakMult,
                    AimConeIronSightsMultiplier = aimData.ConeIronSightsMultiplier,
                    AimBaseStability = aimData.BaseStability,
                };
            }
            basis = basis with { Links = links };
        }
        if (winningCrit is not null)
            basis = basis with { Links = basis.Links with { CritEffectKey = winningCrit } };
        if (winningProjectile is not null)
            basis = basis with { Links = basis.Links with { ProjectileKey = winningProjectile } };
        if (winningAmmo is not null && !string.Equals(winningAmmo, info.AmmoKey, StringComparison.OrdinalIgnoreCase))
        {
            basis = basis with { Core = basis.Core with { AmmoKey = winningAmmo } };
            if (records.AmmoDamage(winningAmmo) is { } ammoDamage)
                basis = basis with { Timing = basis.Timing with { Performance = basis.Timing.Performance with { AmmoDamage = ammoDamage } } };
        }

        return ApplyRanked(basis, rankedRows);
    }

    public static WeaponInfo Apply(WeaponInfo info, IEnumerable<OmodPropertyEntry> rows, int rank = 1) =>
        ApplyRanked(info, rows.Select(row => new RankedOmodRow(row, rank)));

    private static readonly HashSet<ushort> WeaponFormProperties =
    [
        WeaponProperty.ZoomData,
        WeaponProperty.AimModel,
        WeaponProperty.Ammo,
        WeaponProperty.CritEffect,
        WeaponProperty.OverrideProjectile,
        WeaponProperty.AttackSound,
        WeaponProperty.AttackSound2D,
        WeaponProperty.AttackFailSound,
        WeaponProperty.ImpactDataSet,
        WeaponProperty.BlockBashImpactData,
        WeaponProperty.BlockBashMaterial,
        WeaponProperty.Enchantments,
        WeaponProperty.Keywords,
        WeaponProperty.MaterialSwaps,
        WeaponProperty.ActorValues,
    ];

    public static WeaponInfo ApplyRanked(WeaponInfo info, IEnumerable<RankedOmodRow> rows)
    {
        var state = new WeaponApplyState(info);
        foreach (var entry in rows)
        {
            if (entry.Row.Kind is OmodValueType.FormInt or OmodValueType.FormFloat
                && !WeaponFormProperties.Contains(entry.Row.Property))
                continue;
            if (WeaponHandlers.TryGetValue(entry.Row.Property, out var handler))
                handler(state, entry.Row, entry.Rank);
        }
        return state.Finish();
    }

    public static IReadOnlyList<string> ApplyFormList(IReadOnlyList<string> current, OmodPropertyEntry row)
    {
        if (row.Form is not { } form) return current;
        var key = form.ToString();
        if (row.FunctionType == 0)
            return [key];
        if (row.FunctionType == 1)
            return current.Where(existing => !string.Equals(existing, key, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (row.FunctionType == 2)
            return [.. current, key];
        return current;
    }

    private static void ApplyActorValue(WeaponApplyState state, OmodPropertyEntry row, int rank)
    {
        if (row.Form is not { } actorValue) return;
        var key = actorValue.ToString();
        var current = state.ActorValues.GetValueOrDefault(key);
        var basis = state.BaseActorValues.GetValueOrDefault(key);
        if (!state.ActorValues.ContainsKey(key))
            state.ActorValueOrder.Add(key);
        state.ActorValues[key] = ApplySignedNumeric(current, basis, row, rank);
    }

    private static void ApplySoundLevel(WeaponApplyState state, OmodPropertyEntry row, int rank)
    {
        if (row.Kind == OmodValueType.Enum && row.EnumValue is { } enumValue)
        {
            state.Current = state.Current with { Links = state.Current.Links with { SoundLevel = unchecked((int)enumValue) } };
            return;
        }
        var baseLevel = state.Base.Links.SoundLevel ?? 0;
        var currentLevel = state.Current.Links.SoundLevel ?? 0;
        var next = ToInt(ApplyNumeric(currentLevel, baseLevel, row, rank));
        state.Current = state.Current with { Links = state.Current.Links with { SoundLevel = next } };
    }

    private static WeaponInfo ApplyStagger(WeaponInfo info, WeaponInfo basis, OmodPropertyEntry row, int rank)
    {
        if (row.Kind == OmodValueType.Enum)
        {
            var raw = (int)row.Value1;
            var next = row.FunctionType == 0 ? raw : row.FunctionType == 2 ? info.StaggerMagnitude + raw : info.StaggerMagnitude;
            return info with { Links = info.Links with { StaggerMagnitude = Math.Max(0, next) } };
        }
        return info with { Links = info.Links with { StaggerMagnitude = ToInt(ApplyNumeric(info.StaggerMagnitude, basis.StaggerMagnitude, row, rank)) } };
    }

    private static WeaponInfo ApplyRecoil(WeaponInfo info, WeaponInfo basis, OmodPropertyEntry row, int rank,
        Func<WeaponRecoil, WeaponRecoil, OmodPropertyEntry, int, WeaponRecoil> update) =>
        info.Recoil is { } recoil && basis.Recoil is { } baseRecoil
            ? info with { Links = info.Links with { Recoil = update(recoil, baseRecoil, row, rank) } }
            : info;

    private static WeaponInfo Animation(WeaponInfo info, WeaponAnimationTiming animation) =>
        info with { Timing = info.Timing with { Animation = animation } };

    private static WeaponInfo Flags(WeaponInfo info, WeaponTimingFlags flags) =>
        info with { Timing = info.Timing with { Flags = flags } };

    private static WeaponInfo Performance(WeaponInfo info, WeaponPerformance performance) =>
        info with { Timing = info.Timing with { Performance = performance } };

    private static double? ModDouble(double? current, double? baseValue, OmodPropertyEntry row, int rank) =>
        current is null && (row.FunctionType != 0 || !HasNumber(row))
            ? null
            : ApplyNumeric(current ?? 0.0, baseValue ?? 0.0, row, rank);

    private static bool HasNumber(OmodPropertyEntry row) =>
        row.Kind is OmodValueType.Int or OmodValueType.FormInt ? row.IntValue is not null
        : row.Kind is OmodValueType.Float or OmodValueType.FormFloat && row.FloatValue is not null;

    private static float? ModFloat(float? current, float? baseValue, OmodPropertyEntry row, int rank)
    {
        if (current is null && row.FunctionType != 0)
            return null;
        var next = ApplyNumeric(current ?? 0.0, baseValue ?? 0.0, row, rank);
        return double.IsFinite(next) ? (float)next : current;
    }

    private static int ToInt(double v) => double.IsFinite(v) && v > 0 ? (int)Math.Min(int.MaxValue, Math.Round(v, MidpointRounding.AwayFromZero)) : 0;

    private static double Clean(double v) => double.IsFinite(v) ? Math.Max(0, v) : 0;

    private static bool Flag(bool current, OmodPropertyEntry row)
    {
        var on = row.BoolValue == true;
        if (row.FunctionType == 0) return on;
        if (row.FunctionType == 1) return current && on;
        if (row.FunctionType == 2) return current || on;
        return current;
    }
}
