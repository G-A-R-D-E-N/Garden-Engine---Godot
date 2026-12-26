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

[Collection("EngineSettingSource")]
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
    public void Projection_uses_real_fo4_power_armor_settings_and_gmsts()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:fo4.esm", "GMST", PowerArmorHudSettings.NoPowerExitPromptSetting).Scalars[GmstSettings.StringPath] = "Hold E to exit.";
        reader.Add("000002:fo4.esm", "GMST", PowerArmorHudSettings.NoBatteryMessageSetting).Scalars[GmstSettings.StringPath] = "Need fusion core.";
        var ini = OpenCommonwealth.Core.Fo4IniDocument.Parse("[Interface]\nfPAEmergencyLightBlinkPercent=0.3\nuPAEmergencyLIghtBlinkTimer=1500\nfPowerArmorCriticalDamagePercent=40\nfPowerArmorEnvironmentalRadsMultiplier=6.5\n");
        var settings = PowerArmorHudSettings.Read(reader, ini);
        Assert.Equal(0.3, settings.LowCoreThreshold, 5);
        Assert.Equal(1500, settings.EmergencyLightBlinkTimerMs);
        Assert.Equal(0.4, settings.LowPartThreshold, 5);
        Assert.Equal(6.5, settings.EnvironmentalRadsMultiplier, 5);
        Assert.Equal("Hold E to exit.", settings.NoPowerExitPrompt);
        Assert.Equal("Need fusion core.", settings.NoBatteryMessage);
        var (session, frame, _) = Entered(0.25);
        var vitals = new PlayerVitals(100, 60, 100, 40);
        vitals.AddRads(250);
        frame.SetCondition(PowerArmorPartId.Torso, 0.35);
        var projection = new PowerArmorHudProjection(settings).Project(session, vitals);
        Assert.True(projection.Active);
        Assert.True(projection.WarningActive);
        Assert.Equal(25, projection.CorePercent);
        Assert.Equal(0.6, projection.Health.Fraction, 6);
        Assert.Equal(0.4, projection.ActionPoints.Fraction, 6);
        Assert.Equal(0.25, projection.Radiation.Fraction, 6);
        Assert.True(projection.Parts[(int)PowerArmorPartId.Torso].Warn);
        Assert.Equal(PowerArmorHudSettings.LowBatteryLightFlashSound, PowerArmorHudModel.WarnCue);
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

    [Fact]
    public void Subtitle_distance_culls_posted_speech_at_the_game_setting()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = name => name == "fMaxSubtitleDistance:Interface" ? 500.0 : null;
        try
        {
            var queue = new SubtitleQueue(s => s.Length * 10, 500);
            queue.Add("Too far", "Guard", distance: 501);
            Assert.Empty(queue.Visible);
            queue.Add("Near", "Guard", distance: 499);
            Assert.Single(queue.Visible);
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Fact]
    public void Open_reply_wheels_drop_barks_until_the_last_one_closes()
    {
        var queue = new SubtitleQueue(s => s.Length * 10, 500) { GeneralEnabled = false };
        queue.OpenDialogue();
        queue.OpenDialogue();
        queue.CloseDialogue();
        Assert.True(queue.InDialogue);
        queue.Add("Bark", "Guard");
        Assert.Empty(queue.Visible);
        queue.Add("Scene line", "Preston", conversation: true);
        Assert.Equal("Preston", Assert.Single(queue.Visible).Speaker);
        queue.CloseDialogue();
        Assert.False(queue.InDialogue);
    }

    [Fact]
    public void Subtitles_enforce_priority_distance_dialogue_filter_speaker_resolution_and_hide()
    {
        var queue = new SubtitleQueue(s => s.Length * 10, 500, maxActive: 1) { FadeSeconds = 0, MaxSubtitleDistance = 1500 };
        queue.ShowSubtitle(new SubtitleRequest { Text = "Low chatter", Speaker = "Guard", Priority = SubtitlePriority.Low, Distance = 100 });
        Assert.Equal("Guard", Assert.Single(queue.Visible).Speaker);
        queue.ShowSubtitle(new SubtitleRequest { Text = "Too far", Speaker = "Distant", Priority = SubtitlePriority.Ambient, Distance = 2000 });
        Assert.Equal("Guard", Assert.Single(queue.Visible).Speaker);
        queue.ShowSubtitle(new SubtitleRequest { Text = "Forced far", Speaker = "Radio", Priority = SubtitlePriority.Force, Distance = 9999 });
        Assert.Equal("Radio", Assert.Single(queue.Visible).Speaker);
        Assert.Equal(0, queue.PendingCount);
        queue.HideSubtitle("Radio");
        Assert.Empty(queue.Visible);

        queue.SetDialogueContext(true, currentSpeaker: "Codsworth", sceneActors: ["Codsworth", "Preston"], playerSpeaker: "Nate");
        queue.ShowSubtitle(new SubtitleRequest { Text = "Bypassed", Speaker = "Random", Distance = 50 });
        Assert.Empty(queue.Visible);
        queue.DialogueEnabled = false;
        queue.ShowSubtitle(new SubtitleRequest { Text = "Muted dialogue", Speaker = "Codsworth", Distance = 50 });
        Assert.Empty(queue.Visible);
        queue.DialogueEnabled = true;
        queue.ShowSubtitle(new SubtitleRequest { Text = "Sir!", Speaker = "Codsworth", Distance = 50 });
        Assert.Equal("Codsworth", Assert.Single(queue.Visible).Speaker);

        var reader = new FakeRecordReader();
        reader.Add("000010:fo4.esm", "NPC_", "Codsworth", "Mr. Handy Codsworth").Scalars[SubtitleSpeakerResolver.NpcShortNamePath] = "Codsworth";
        reader.Add("000011:fo4.esm", "NPC_", "Piper", "Piper Wright");
        reader.Add("000020:fo4.esm", "INFO", "Info1").Links[SubtitleSpeakerResolver.InfoSpeakerSubrecord] = ["000010:fo4.esm"];
        Assert.Equal("Codsworth", SubtitleSpeakerResolver.Resolve(reader, "000020:fo4.esm", "000011:fo4.esm"));
        Assert.Equal("Piper Wright", SubtitleSpeakerResolver.Resolve(reader, null, "000011:fo4.esm"));
    }

    [Fact]
    public void HudArt_drives_hp_regen_enemy_optional_dynamic_icons_and_non_hostile_color()
    {
        var state = new HudState();
        state.SetHealth(50, 100);
        state.Instruments.SetHealthRegenPreview(0.3);
        state.Instruments.SetEnemy("Raider", 0.8);
        state.Instruments.SetEnemy("Raider", 0.5);
        state.Instruments.SetEnemyDetails(20, legendary: true, skull: true, hostile: false);
        state.Tick(0.2);

        var b = HudArt.Build(state);
        Assert.Contains(HudArt.Health + "/Optional_mc", b.Show);
        Assert.Equal(0.8, b.FillX[HudArt.Health + "/Optional_mc/MeterBarInternal_mc"], 5);
        Assert.Contains(HudArt.Enemy + "/Optional_mc", b.Show);
        Assert.True(b.FillX[HudArt.Enemy + "/Optional_mc/MeterBarInternal_mc"] > 0.5);
        Assert.True(b.SpeechTint.ContainsKey(HudArt.Enemy + "/DisplayText_tf"));
        var legX = b.Place[HudArt.Enemy + "/LegendaryIcon_mc"].Tx;
        var skullX = b.Place[HudArt.Enemy + "/SkullIcon_mc"].Tx;
        Assert.True(legX > 0 && skullX > legX);

        state.Instruments.SetEnemyHealthBackground(0.2);
        var b2 = HudArt.Build(state);
        Assert.Contains(HudArt.Enemy + "/Optional_mc", b2.Hide);
    }

    [Fact]
    public void PowerArmor_visor_mode_keeps_compass_headlamp_parts_warning_rads_rate_and_ap_preview()
    {
        var (session, frame, _) = Entered(core: 0.05);
        session.HeadlampOn = () => true;
        frame.SetCondition(PowerArmorPartId.Head, 0.9);
        frame.SetCondition(PowerArmorPartId.Torso, 0.2);
        var hud = new HudState();
        hud.PowerArmor.Sync(session);
        hud.PowerArmor.Tick(1.0);
        hud.SetHealth(80, 100);
        hud.SetActionPoints(60, 100);
        hud.Instruments.SetRadiation(0.2);
        hud.Instruments.SetRadiationRate(2.4);
        hud.Instruments.SetActionPointPreview(35, null);
        hud.SetHeading(45);
        hud.SetMarkers([new CompassMarker("obj1", 60, CompassMarkerKind.Objective, Distance: 25)]);
        hud.UpdatePowerArmorDash(firstPerson: true, pipBoyLightOn: true, coreCount: 1);
        hud.PowerArmorDashReady = true;

        var b = HudArt.Build(hud);
        Assert.DoesNotContain(HudCompassArt.Parent, b.Hide);
        Assert.Contains(b.Sprites, s => s.Parent == HudCompassArt.Parent && s.Template == HudCompassArt.MarkerTemplate(CompassMarkerKind.Objective));
        Assert.Contains(PowerArmorHudArt.HeadlampWidget, b.Show);
        Assert.DoesNotContain(PowerArmorHudArt.HeadlampWidget, b.Hide);
        Assert.Contains(PowerArmorHudArt.PartPath(PowerArmorPartId.Torso), b.Show);
        Assert.DoesNotContain(PowerArmorHudArt.PartPath(PowerArmorPartId.Torso), b.Hide);
        Assert.Contains(HudArt.PowerArmorWarning, b.Show);
        Assert.DoesNotContain(HudArt.PowerArmorWarning, b.Hide);
        Assert.Contains(HudArt.RadsMeter, b.Show);
        Assert.Equal("+2", b.Text[HudArt.RadsMeter + "/RadsNumber_tf"]);
        Assert.Contains(HudArt.ActionPoints + "/Optional_mc", b.Show);
        Assert.Contains(HudArt.ActionPoints + "/MeterBar_mc", b.Hide);
        Assert.DoesNotContain(HudArt.ActionPoints, b.Hide);

        hud.Instruments.SetRadiation(0.2);
        hud.Instruments.SetRadiationRate(0);
        hud.Instruments.SetActionPointPreview(null, null);
        var b2 = HudArt.Build(hud);
        Assert.Contains(HudArt.RadsMeter, b2.Hide);
        Assert.Contains(HudArt.ActionPoints, b2.Hide);
    }
}
