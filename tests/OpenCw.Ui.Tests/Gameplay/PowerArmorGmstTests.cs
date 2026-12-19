using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PowerArmorGmstTests
{
    private static (PowerArmorSession Session, PowerArmorFrame Frame) Armored(PowerArmorDrain? drain)
    {
        var items = new PlayerItems();
        var session = new PowerArmorSession(t => t.BaseKey == "base1", k => k == "core", items, drain);
        items.Add("core", 1);
        var frame = session.Frame("ref1");
        session.InsertCore(frame, "core", 1, items);
        session.Enter(frame);
        return (session, frame);
    }

    [Fact]
    public void Jetpack_needs_a_fitted_mod_that_adds_the_jetpack_keyword()
    {
        const string Torso = "000001:Test.esm";
        const string Mod = "000002:Test.esm";
        var keyword = new FormKey("Test.esm", 0x30);
        var reader = new FakeRecordReader();
        reader.Add(keyword.ToString(), "KYWD", "dn_HasMisc_JetPack");
        var torso = reader.Add(Torso, "ARMO");
        torso.Lists["ARMO\\ObjectTemplateDefault"] = ["1"];
        torso.Lists["ARMO\\ObjectTemplateIncludeCount"] = ["1"];
        torso.Lists["ARMO\\ObjectTemplateIncludeMod"] = ["2"];
        torso.RawForms[2] = Mod;
        var mod = reader.Add(Mod, "OMOD");
        Assert.False(PowerArmorJetpackFit.Fitted(reader, Torso));
        var add = new OmodPropertyEntry((byte)OmodValueType.FormInt, FunctionType: 2, Property: 3, Value1: 0u, Value2: 1u, Step: 0f, Value1Form: keyword);
        var remove = new OmodPropertyEntry((byte)OmodValueType.FormInt, FunctionType: 1, Property: 3, Value1: 0u, Value2: 1u, Step: 0f, Value1Form: keyword);
        mod.OmodRows = [add];
        Assert.True(PowerArmorJetpackFit.Fitted(reader, Torso));
        mod.OmodRows = [remove];
        Assert.False(PowerArmorJetpackFit.Fitted(reader, Torso));
        mod.OmodRows = [add, remove];
        Assert.False(PowerArmorJetpackFit.Fitted(reader, Torso));
        mod.OmodRows = [remove, add];
        Assert.True(PowerArmorJetpackFit.Fitted(reader, Torso));
    }

    [Fact]
    public void Jetpack_without_an_action_point_drain_gives_no_thrust()
    {
        var jet = new PowerArmorJetpack(new PowerArmorJetpackSettings { Enabled = true, ThrustInitial = 1 });
        Assert.Null(jet.Tick(0.1, held: true, pressed: true, onFloor: true, actionPoints: 50, out var spent));
        Assert.Equal(0, spent);
        Assert.False(jet.Thrusting);
    }

    [Fact]
    public void Settings_read_the_game_settings_and_default_the_missing_ones_to_zero()
    {
        var reader = new FakeRecordReader();
        var d = PowerArmorSettings.Read(reader);
        Assert.Equal(1, d.PartDamageMultiplier);
        Assert.False(PowerArmorSettings.Default.Jetpack.Enabled);
        Assert.Equal(0, PowerArmorSettings.Default.Jetpack.ThrustInitial);
        Assert.Equal(0, PowerArmorSettings.Default.Jetpack.DrainInitial);
        Assert.Equal(new PowerArmorJetpackSettings(), d.Jetpack);
        Assert.Equal(0, PowerArmorStomp.Damage(d.Stomp, 10, 0));
        reader.Add("000001:test", "GMST", "fJetpackThrustInitial").Scalars[GmstSettings.FloatPath] = "400";
        reader.Add("000002:test", "GMST", "fPowerArmorPCArmorDamageMultiplier").Scalars[GmstSettings.FloatPath] = "2";
        reader.Add("000003:test", "GMST", "bJetpackInitialThrustOnlyOnTakeoff").Scalars[GmstSettings.FloatPath] = "0";
        reader.Add("000006:test", "GMST", "fJumpFallVelocityMin").Scalars[GmstSettings.FloatPath] = "700";
        reader.Add("000007:test", "GMST", "fJumpFallHeightMin").Scalars[GmstSettings.FloatPath] = "600";
        reader.Add("000008:test", "GMST", "fJumpFallHeightMult").Scalars[GmstSettings.FloatPath] = "0.1";
        reader.Add("000009:test", "GMST", "fJumpFallHeightExponent").Scalars[GmstSettings.FloatPath] = "1.45";
        reader.Add("000010:test", "GMST", "fJetpackThrustSustained").Scalars[GmstSettings.FloatPath] = "not a number";
        reader.Add("000011:test", "GMST", "fJetpackDrainInital").Scalars[GmstSettings.FloatPath] = "42.5";
        reader.Add("000012:test", "GMST", "fJetpackDrainInitial").Scalars[GmstSettings.FloatPath] = "999";
        var read = PowerArmorSettings.Read(reader);
        Assert.Equal(400, read.Jetpack.ThrustInitial);
        Assert.True(read.Jetpack.Enabled);
        Assert.Equal(0, read.Jetpack.ThrustSustained);
        Assert.Equal(42.5, read.Jetpack.DrainInitial);
        Assert.Equal(2, read.PartDamageMultiplier);
        Assert.False(read.Jetpack.InitialOnlyOnTakeoff);
        Assert.Equal(700d / WorldScale.UnitsPerMeter, read.Stomp.MinFallSpeed, 6);
        Assert.Equal(3, read.Stomp.Radius);
        Assert.Equal(0.1, read.Stomp.DamagePerSpeed, 6);
    }

    [Fact]
    public void Session_tick_only_drains_running_through_the_model()
    {
        var (s, frame) = Armored(new PowerArmorDrain(new PowerArmorDrainRates(PerSecondRunning: 10), 100, DamageRate: 1));
        s.Tick(5, running: false);
        Assert.Equal(1, frame.CoreCharge);
        s.Tick(5, running: true);
        Assert.Equal(0.5, frame.CoreCharge, 6);
        Assert.Equal(1, s.Current!.CoreMinutesRemaining);
    }

    [Fact]
    public void No_model_means_no_session_tick_drain_or_minutes()
    {
        var (s, frame) = Armored(null);
        s.Tick(500, running: true);
        Assert.Equal(1, frame.CoreCharge);
        Assert.Equal(-1, s.Current!.CoreMinutesRemaining);
    }

    [Fact]
    public void Gmst_model_drives_the_session_drain_without_the_legacy_rate()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:test", "GMST", "fPowerArmorPowerDrainPerSecondRunning").Scalars[GmstSettings.FloatPath] = "0.05";
        reader.Add("000002:test", "DFOB", PowerArmorDrain.BatteryDamageRateDefaultObject).Scalars["DFOB\\Object"] = "000003:test";
        reader.Add("000003:test", "AVIF", "PowerArmorBatteryDamageRate").Scalars[PowerArmorDrain.BatteryDamageRatePath] = "1";
        var (s, frame) = Armored(PowerArmorDrain.Read(reader, capacity: 100));
        s.Tick(100, running: true);
        Assert.Equal(0.95, frame.CoreCharge, 6);
    }
}
