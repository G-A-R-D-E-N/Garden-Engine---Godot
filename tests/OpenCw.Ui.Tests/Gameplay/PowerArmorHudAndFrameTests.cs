using System;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PowerArmorHudAndFrameTests
{
    private static (PowerArmorSession Session, PowerArmorFrame Frame, PlayerItems Items) Entered(double core = 0.8)
    {
        var items = new PlayerItems();
        items.Add("core", 1);
        items.Add("000700:fo4.esm", 5);
        var session = new PowerArmorSession(_ => true, key => key == "core", items);
        var frame = session.Frame("ref1", "T-45");
        frame.BaseKey = "000100:fo4.esm";
        session.InsertCore(frame, "core", 1, items);
        frame.CoreCharge = core;
        Assert.Equal(PowerArmorRefusal.None, session.Enter(frame));
        return (session, frame, items);
    }

    private static FakeRecordReader StationRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:fo4.esm", "FURN", "PowerArmorFrame").Lists["FURN\\Items"] = ["000200:fo4.esm"];
        reader.Add("000200:fo4.esm", "ARMO", "TorsoPiece");
        reader.Records["000200:fo4.esm"].Links["KWDA"] = ["000300:fo4.esm"];
        reader.Add("000300:fo4.esm", "KYWD", "dn_PowerArmor_Torso");
        reader.Records["000200:fo4.esm"].Scalars["ARMO\\Health"] = "450";
        reader.Records["000200:fo4.esm"].Scalars["ARMO\\DamageResist"] = "18";
        reader.Records["000200:fo4.esm"].Scalars["ARMO\\EnergyResist"] = "12";
        reader.Add("000400:fo4.esm", "KYWD", "WorkbenchPowerArmor_DO");
        reader.Add("000500:fo4.esm", "FURN", "PowerArmorStation").BenchType = BenchKinds.PowerArmor;
        reader.AddRecipe("000600:fo4.esm", "000200:fo4.esm", "000400:fo4.esm", ["repair"], ("000700:fo4.esm", 2));
        reader.Records["000400:fo4.esm"].BenchType = BenchKinds.PowerArmor;
        return reader;
    }

    [Fact]
    public void Enter_exits_to_dial_mode_and_exit_restores_normal_hud()
    {
        var (session, frame, _) = Entered();
        session.HudSettings = PowerArmorHudSettings.Read(StationRecords());
        session.HealthFraction = _ => 0.75;
        session.ActionPointsFraction = _ => 0.5;
        var hud = new HudState();
        hud.PowerArmor.Sync(session);
        Assert.True(hud.PowerArmorDialMode);
        Assert.True(hud.PowerArmor.Visible);
        Assert.Equal(0.75, hud.PowerArmorHealthFill);
        Assert.Equal(0.5, hud.PowerArmorActionPointsFill);
        Assert.Equal(80, hud.PowerArmor.CorePercent);
        Assert.Equal(PowerArmorHudModel.DialAngle(0.75), hud.PowerArmor.HealthDialAngle, 6);
        var bindings = HudArt.Build(hud);
        Assert.Contains(HudArt.PowerArmorCoreDial, bindings.Show);
        Assert.Contains(HudArt.PowerArmorPartPrefix + PowerArmorPartId.Torso, bindings.Show);
        Assert.Equal(PowerArmorRefusal.None, session.Exit());
        Assert.Null(session.Current);
        hud.PowerArmor.Sync(session);
        Assert.False(hud.PowerArmorDialMode);
        Assert.False(hud.PowerArmor.Visible);
        Assert.False(frame.RepairedAtStation);
    }

    [Fact]
    public void Projection_uses_gmst_thresholds_rad_max_and_compass_color()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:fo4.esm", "GMST", "fPowerArmorBatteryLowThreshold").Scalars[PickpocketSettings.FloatPath] = "0.3";
        reader.Add("000002:fo4.esm", "GMST", "fPowerArmorPartLowCondition").Scalars[PickpocketSettings.FloatPath] = "0.4";
        reader.Add("000003:fo4.esm", "GMST", "fPowerArmorRadMeterMax").Scalars[PickpocketSettings.FloatPath] = "500";
        reader.Add("000004:fo4.esm", "GMST", "iPowerArmorCompassColor").Scalars[PickpocketSettings.FloatPath] = "7";
        var settings = PowerArmorHudSettings.Read(reader);
        Assert.Equal(0.3, settings.LowCoreThreshold, 5);
        Assert.Equal(0.4, settings.LowPartThreshold, 5);
        Assert.Equal(500, settings.RadMax);
        Assert.Equal(7, settings.CompassColor);
        var (session, frame, _) = Entered(0.25);
        var vitals = new PlayerVitals(100, 60, 100, 40);
        vitals.AddRads(250);
        frame.SetCondition(PowerArmorPartId.Torso, 0.35);
        var projection = new PowerArmorHudProjection(settings).Project(session, vitals);
        Assert.True(projection.Active);
        Assert.True(projection.WarningActive);
        Assert.Equal(25, projection.CorePercent);
        Assert.Equal(7, projection.CompassColor);
        Assert.Equal(0.6, projection.Health.Fraction, 6);
        Assert.Equal(0.4, projection.ActionPoints.Fraction, 6);
        Assert.Equal(0.5, projection.Radiation.Fraction, 6);
        Assert.True(projection.Parts[(int)PowerArmorPartId.Torso].Warn);
        Assert.True(projection.Parts[(int)PowerArmorPartId.Head].Present == false || projection.Parts[(int)PowerArmorPartId.Head].Fill > 0.4);
    }

    [Fact]
    public void Enter_refuses_second_frame_exit_refuses_when_out_and_reentry_keeps_frame()
    {
        var (session, frame, _) = Entered();
        var other = session.Frame("ref2");
        Assert.Equal(PowerArmorRefusal.AlreadyInArmor, session.Enter(other));
        session.DamagePart(PowerArmorPartId.Torso, 0.4);
        Assert.Equal(PowerArmorRefusal.None, session.Exit());
        Assert.Equal(PowerArmorRefusal.NotInArmor, session.Exit());
        Assert.Equal(PowerArmorRefusal.None, session.Enter(frame));
        Assert.Equal(0.6, frame.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
    }

    [Fact]
    public void Station_repair_consumes_cobj_components_and_install_persists_piece()
    {
        var reader = StationRecords();
        var (session, frame, items) = Entered();
        frame.SetCondition(PowerArmorPartId.Torso, 0.2);
        frame.StationKey = "000500:fo4.esm";
        var station = new PowerArmorStationService(reader, items);
        var info = station.PieceOf("000200:fo4.esm");
        Assert.NotNull(info);
        Assert.Equal(450, info!.Health);
        Assert.Equal(18, info.DamageResist);
        Assert.Equal(PowerArmorPartId.Torso, info.Part);
        Assert.Equal(PowerArmorStationRefusal.None, station.Repair(frame, PowerArmorPartId.Torso));
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.Torso));
        Assert.True(frame.RepairedAtStation);
        Assert.Equal(3, items.CountOf("000700:fo4.esm"));
        Assert.Equal(new[] { info }, station.PiecesOf(frame));
        items.Add("000200:fo4.esm", 1);
        frame.SetCondition(PowerArmorPartId.Torso, null);
        Assert.Equal(PowerArmorStationRefusal.None, station.InstallPiece(frame, "000200:fo4.esm"));
        Assert.Equal("000200:fo4.esm", frame.PieceOf(PowerArmorPartId.Torso));
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.Torso));
    }

    [Fact]
    public void Station_repair_refuses_off_station_missing_recipe_and_no_materials()
    {
        var reader = StationRecords();
        var (session, frame, _) = Entered();
        frame.SetCondition(PowerArmorPartId.Head, 0.1);
        frame.SetCondition(PowerArmorPartId.Torso, 0.2);
        var station = new PowerArmorStationService(reader, new PlayerItems());
        Assert.Equal(PowerArmorStationRefusal.NotAtStation, station.Repair(frame, PowerArmorPartId.Torso));
        frame.StationKey = "000500:fo4.esm";
        frame.SetCondition(PowerArmorPartId.LeftLeg, null);
        Assert.Equal(PowerArmorStationRefusal.NoSuchPiece, station.Repair(frame, PowerArmorPartId.LeftLeg));
        Assert.Equal(PowerArmorStationRefusal.NoSuchRecipe, station.Repair(frame, PowerArmorPartId.Head));
        Assert.Equal(PowerArmorStationRefusal.MissingComponents, station.Repair(frame, PowerArmorPartId.Torso));
        Assert.Equal(0.2, frame.ConditionOf(PowerArmorPartId.Torso));
    }

    [Fact]
    public void A_station_with_nothing_to_craft_still_opens_for_a_damaged_frame()
    {
        var reader = StationRecords();
        var (_, frame, items) = Entered();
        frame.SetPiece(PowerArmorPartId.Torso, "000200:fo4.esm");
        var service = new WorkbenchService(reader, items);
        Assert.Null(service.Open("000500:fo4.esm"));
        frame.SetCondition(PowerArmorPartId.Torso, 0.2);
        Assert.NotNull(service.Open("000500:fo4.esm", worn: frame)?.Bench);
    }

    [Fact]
    public void Bench_repair_charges_the_installed_piece_recipe_only_on_craft()
    {
        var reader = StationRecords();
        reader.Add("000210:fo4.esm", "ARMO", "OtherTorsoPiece").Links["KWDA"] = ["000300:fo4.esm"];
        reader.AddRecipe("000610:fo4.esm", "000210:fo4.esm", "000400:fo4.esm", ["repair"], ("000700:fo4.esm", 4));
        var (_, frame, items) = Entered();
        frame.SetPiece(PowerArmorPartId.Torso, "000210:fo4.esm");
        frame.SetCondition(PowerArmorPartId.Torso, 0.2);
        frame.StationKey = "000500:fo4.esm";
        var bench = new RecordBenchRecipes(reader, items, [], "Power Armor Station", null, BenchKinds.PowerArmor);
        bench.OfferRepair(frame);
        var option = Assert.Single(bench.OptionsOf(RecordBenchRecipes.TargetId, RecordBenchRecipes.RepairSlot));
        Assert.Equal(4, Assert.Single(bench.Requirements(RecordBenchRecipes.TargetId, RecordBenchRecipes.RepairSlot, option.Id)).Needed);
        Assert.Equal(5, items.CountOf("000700:fo4.esm"));
        Assert.True(bench.Craft(RecordBenchRecipes.TargetId, RecordBenchRecipes.RepairSlot, option.Id).Ok);
        Assert.Equal(1, items.CountOf("000700:fo4.esm"));
        Assert.Equal(1, frame.ConditionOf(PowerArmorPartId.Torso));
        Assert.DoesNotContain(bench.SlotsOf(RecordBenchRecipes.TargetId), slot => slot.Id == RecordBenchRecipes.RepairSlot);
    }

    [Fact]
    public void Save_round_trip_preserves_occupied_frame_pieces_core_and_condition()
    {
        var (session, frame, items) = Entered(0.55);
        frame.SetPiece(PowerArmorPartId.Torso, "000200:fo4.esm");
        frame.SetCondition(PowerArmorPartId.Torso, 0.42);
        var sections = ContainerStateSave.Sections(new ContainerLedger { PowerArmor = session.Capture() }, new PlayerItems());
        var loaded = new ContainerLedger();
        ContainerStateSave.Apply(sections, loaded, new PlayerItems());
        var restored = new PowerArmorSession(_ => true, _ => false, new PlayerItems());
        restored.Restore(loaded.PowerArmor);
        Assert.True(restored.InArmor);
        var back = restored.Occupied!;
        Assert.Equal("000200:fo4.esm", back.PieceOf(PowerArmorPartId.Torso));
        Assert.Equal(0.42, back.ConditionOf(PowerArmorPartId.Torso)!.Value, 6);
        Assert.Equal(0.55, back.CoreCharge, 6);
        var hud = new PowerArmorHudModel();
        hud.Sync(restored);
        Assert.True(hud.Visible);
        Assert.Equal(0.42, hud.Parts[(int)PowerArmorPartId.Torso].Fill, 6);
        Assert.Equal(55, hud.CorePercent);
    }
}
