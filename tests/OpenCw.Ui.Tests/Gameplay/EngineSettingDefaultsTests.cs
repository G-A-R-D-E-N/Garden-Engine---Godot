using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Player;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

[CollectionDefinition("EngineSettingSource", DisableParallelization = true)]
public sealed class EngineSettingSourceCollection;

[Collection("EngineSettingSource")]
public class EngineSettingDefaultsTests
{
    [Fact]
    public void APluginSprintDrainMultiplierBeatsTheExeDefaultOfThePrimarySetting()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = name => name == PlayerActionPointsSettings.SprintDrainSetting
            ? 9d
            : previous?.Invoke(name);
        try
        {
            var reader = new FakeRecordReader();
            reader.Add("000001:a.esm", "GMST", PlayerActionPointsSettings.SprintDrainMultSetting).Scalars[GmstSettings.FloatPath] = "7";
            Assert.Equal(7f, PlayerActionPointsSettings.Read(reader)!.SprintDrainPerSecond);
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Fact]
    public void AFailedTextLookupDoesNotBecomeTheExeDefault()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = name => name == "sThing"
            ? "Stash"
            : previous?.Invoke(name);
        try
        {
            var reader = new FakeRecordReader();
            Assert.Equal("Stash", GmstSettings.Text(reader, "sThing"));

            reader.Failing.Add("sThing");

            Assert.Null(GmstSettings.Text(reader, "sThing"));
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Fact]
    public void UseGameFindsTheExeFromARelativeDataRoot()
    {
        var previous = EngineSettingDefaults.Source;
        var previousDirectory = Directory.GetCurrentDirectory();
        var game = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            Directory.SetCurrentDirectory(game);
            EngineSettingDefaults.Source = null;
            EngineSettingDefaults.UseGame(new[] { "Data" }, _ => _ => null);
            Assert.NotNull(EngineSettingDefaults.Source);
        }
        finally
        {
            Directory.SetCurrentDirectory(previousDirectory);
            EngineSettingDefaults.Source = previous;
            Directory.Delete(game, true);
        }
    }

    [Fact]
    public void UseGameClearsThePreviousProviderWhenNoExeIsFound()
    {
        var previous = EngineSettingDefaults.Source;
        var game = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            EngineSettingDefaults.UseGame(new[] { Path.Combine(game, "Data") }, _ => _ => null);
            Assert.NotNull(EngineSettingDefaults.Source);
            EngineSettingDefaults.UseGame(Array.Empty<string>(), _ => _ => null);
            Assert.Null(EngineSettingDefaults.Source);
        }
        finally
        {
            EngineSettingDefaults.Source = previous;
            Directory.Delete(game, true);
        }
    }

    [Fact]
    public void ShippedIniSettingsBeatTheHostExeValuesAndKeepTheTypeInTheirName()
    {
        var previous = EngineSettingDefaults.Source;
        var game = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            File.WriteAllText(Path.Combine(game, "Fallout4_Default.ini"), "[GeTest]\niCount=7\nfSize=2.5\nsName= Stash \nfBad=NaN\n");
            EngineSettingDefaults.UseGame(new[] { Path.Combine(game, "Data") },
                _ => name => name is "iCount:GeTest" or "fOnlyExe:GeTest" ? 4d : null);
            Assert.Equal(4d, EngineSettingDefaults.Number("fOnlyExe:GeTest"));
            Assert.Equal(7, EngineSettingDefaults.Whole("iCount:GeTest"));
            Assert.Equal(2.5, EngineSettingDefaults.Number("fSize:GeTest"));
            Assert.Null(EngineSettingDefaults.Whole("fSize:GeTest"));
            Assert.Equal("Stash", EngineSettingDefaults.Text("sName:GeTest"));
            Assert.Null(EngineSettingDefaults.Number("fBad:GeTest"));
        }
        finally
        {
            EngineSettingDefaults.Source = previous;
            Directory.Delete(game, true);
        }
    }

    [Fact]
    public void A_record_wins_and_the_exe_default_only_fills_a_missing_setting()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Test.esm", "GMST", "fTestOnlyRecord").Scalars[GmstSettings.FloatPath] = "3";
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = name => name is "fTestOnlyRecord" or "fTestOnlyExe"
            ? 7d
            : previous?.Invoke(name);
        try
        {
            Assert.Equal(3f, GmstSettings.Float(reader, "fTestOnlyRecord", 1f));
            Assert.Equal(7f, GmstSettings.Float(reader, "fTestOnlyExe", 1f));
            Assert.Equal(1f, GmstSettings.Float(reader, "fTestOnlyNowhere", 1f));
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Fact]
    public void AFailedSwimLookupDoesNotBecomeTheExeDefault()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = _ => 3d;
        try
        {
            var reader = new FakeRecordReader();
            reader.Failing.Add(SwimSettings.BreathBaseSetting);
            var settings = SwimRecordSettings.ReadSwim(reader);
            Assert.Null(settings.BreathBase);
            Assert.Equal(3d, settings.BreathMult);
        }
        finally { EngineSettingDefaults.Source = previous; }
    }

    [Fact]
    public void AThrownDiscoveryXpReadReachesTheCallerThatRetries()
    {
        var previous = EngineSettingDefaults.Source;
        EngineSettingDefaults.Source = name => name == LocationDiscovery.XpRewardSettingId
            ? throw new InvalidOperationException("read failed")
            : previous?.Invoke(name);
        try
        {
            Assert.Throws<InvalidOperationException>(() => LocationDiscovery.XpReward(new FakeRecordReader()));
        }
        finally { EngineSettingDefaults.Source = previous; }
    }
}
