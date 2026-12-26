using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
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
    public void UseGameDropsThePreviousExeValuesWhenNoExeIsFound()
    {
        var previous = EngineSettingDefaults.Source;
        var game = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            EngineSettingDefaults.UseGame(new[] { Path.Combine(game, "Data") }, _ => _ => 4L);
            Assert.False(EngineSettingDefaults.NeedsGame);
            EngineSettingDefaults.UseGame(Array.Empty<string>(), _ => _ => 4L);
            Assert.True(EngineSettingDefaults.NeedsGame);
            Assert.Null(EngineSettingDefaults.Whole("iOnlyExe:GeTest"));
        }
        finally
        {
            EngineSettingDefaults.Source = previous;
            Directory.Delete(game, true);
        }
    }

    [Fact]
    public void UseGameSkipsADataRootThatIsNotAPathAndTriesTheNext()
    {
        var previous = EngineSettingDefaults.Source;
        var game = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            EngineSettingDefaults.UseGame(new[] { "bad\0root", Path.Combine(game, "Data") }, _ => _ => null);
            Assert.NotNull(EngineSettingDefaults.Source);
        }
        finally
        {
            EngineSettingDefaults.Source = previous;
            Directory.Delete(game, true);
        }
    }

    [Fact]
    public void UseGameSkipsAnExeThatCannotBeReadAndTriesTheNext()
    {
        var previous = EngineSettingDefaults.Source;
        var broken = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        var game = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(broken, "Fallout4.exe"), string.Empty);
            File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            EngineSettingDefaults.Source = null;
            EngineSettingDefaults.UseGame(new[] { Path.Combine(broken, "Data") }, _ => null);
            Assert.True(EngineSettingDefaults.NeedsGame);
            EngineSettingDefaults.UseGame(new[] { Path.Combine(broken, "Data"), Path.Combine(game, "Data") },
                exe => exe.Contains(Path.GetFileName(broken), StringComparison.Ordinal) ? null : _ => 4L);
            EngineSettingDefaults.UseGame(new[] { Path.Combine(broken, "Data") }, _ => null);
            Assert.False(EngineSettingDefaults.NeedsGame);
            Assert.Equal(4, EngineSettingDefaults.Whole("iOnlyExe:GeTest"));
        }
        finally
        {
            EngineSettingDefaults.Source = previous;
            Directory.Delete(broken, true);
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

    [Theory]
    [InlineData("0001ABCD", 0)]
    [InlineData(null, 1)]
    public void AToolReadsTheOpeningQuestSettingFromTheGameBesideItsDataFolderOrWarns(string? value, int warnings)
    {
        var previous = EngineSettingDefaults.Source;
        var previousIniDirectory = Environment.GetEnvironmentVariable(Fo4IniPaths.DirectoryVariable);
        var game = Directory.CreateTempSubdirectory("engine-settings-").FullName;
        try
        {
            Environment.SetEnvironmentVariable(Fo4IniPaths.DirectoryVariable, game);
            File.WriteAllText(Path.Combine(game, "Fallout4.exe"), string.Empty);
            File.WriteAllText(Path.Combine(game, "Fallout4_Default.ini"), "[GeTest]\n");
            var said = new List<string>();
            NewGameStartReader.UseGameSettings(Path.Combine(game, "Data"),
                _ => name => name == NewGameStartReader.CharGenQuestSetting ? value : null, said.Add);
            Assert.Equal(value, EngineSettingDefaults.Text(NewGameStartReader.CharGenQuestSetting));
            Assert.Equal(warnings, said.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Fo4IniPaths.DirectoryVariable, previousIniDirectory);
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

    [Fact]
    public void NeedsGameRemainsTrueForFallbackSourceWithRadicleFallback()
    {
        var prevSource = EngineSettingDefaults.Source;
        var prevRadicle = EngineSettingDefaults.RadicleFallback;
        try
        {
            EngineSettingDefaults.Source = null;
            EngineSettingDefaults.RadicleFallback = null;
            Assert.True(EngineSettingDefaults.NeedsGame);

            EngineSettingDefaults.RadicleFallback = _ => 42L;
            Assert.False(EngineSettingDefaults.NeedsGame);
            Assert.Equal(42, EngineSettingDefaults.Whole("iTestSetting"));

            EngineSettingDefaults.UseGame([], _ => null);
            Assert.True(EngineSettingDefaults.NeedsGame);
        }
        finally
        {
            EngineSettingDefaults.Source = prevSource;
            EngineSettingDefaults.RadicleFallback = prevRadicle;
        }
    }
}
