using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Player;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PlayerActionPointsGmstTests
{
    private static FakeRecordReader WithGmst(string editorId, string value)
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", editorId).Scalars[GmstSettings.FloatPath] = value;
        return reader;
    }

    private static FakeRecordReader FullReader()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", PlayerActionPointsSettings.BaseSetting).Scalars[GmstSettings.FloatPath] = "50";
        reader.Add("000002:Fallout4.esm", "GMST", PlayerActionPointsSettings.PerAgilitySetting).Scalars[GmstSettings.FloatPath] = "12.5";
        reader.Add("000003:Fallout4.esm", "GMST", PlayerActionPointsSettings.SprintDrainSetting).Scalars[GmstSettings.FloatPath] = "9";
        reader.Add("000004:Fallout4.esm", "GMST", PlayerActionPointsSettings.RestoreRateSetting).Scalars[GmstSettings.FloatPath] = "15";
        reader.Add("000005:Fallout4.esm", "GMST", PlayerActionPointsSettings.RestoreDelaySetting).Scalars[GmstSettings.FloatPath] = "0.5";
        return reader;
    }

    [Fact]
    public void ReadUsesEveryGmSTAndScalesMaxByAgility()
    {
        var settings = PlayerActionPointsSettings.Read(FullReader());
        Assert.NotNull(settings);
        Assert.Equal(50f, settings.BaseActionPoints);
        Assert.Equal(12.5f, settings.ActionPointsPerAgility);
        Assert.Equal(9f, settings.SprintDrainPerSecond);
        Assert.Equal(15f, settings.RestorePerSecond);
        Assert.Equal(0.5f, settings.RestoreDelaySeconds);
        Assert.Equal(50f, settings.MaxActionPoints);
        Assert.True(settings.FromRecords);
        Assert.Equal(75f, settings.MaxFor(2f));
        Assert.Equal(187.5f, settings.MaxFor(11f));
        Assert.Equal(112.5f, settings.ForAgility(5f).MaxActionPoints);
        Assert.Equal(9f, settings.ForAgility(5f).SprintDrainPerSecond);
        Assert.True(settings.ForAgility(5f).FromRecords);
    }

    [Fact]
    public void ReadUsesSprintDrainMultWhenRunAndGunDrainIsAbsent()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", PlayerActionPointsSettings.BaseSetting).Scalars[GmstSettings.FloatPath] = "50";
        reader.Add("000002:Fallout4.esm", "GMST", PlayerActionPointsSettings.PerAgilitySetting).Scalars[GmstSettings.FloatPath] = "12.5";
        reader.Add("000003:Fallout4.esm", "GMST", PlayerActionPointsSettings.SprintDrainMultSetting).Scalars[GmstSettings.FloatPath] = "7";
        reader.Add("000004:Fallout4.esm", "GMST", PlayerActionPointsSettings.RestoreRateSetting).Scalars[GmstSettings.FloatPath] = "15";
        reader.Add("000005:Fallout4.esm", "GMST", PlayerActionPointsSettings.RestoreDelaySetting).Scalars[GmstSettings.FloatPath] = "0.5";
        var settings = PlayerActionPointsSettings.Read(reader);
        Assert.NotNull(settings);
        Assert.Equal(7f, settings.SprintDrainPerSecond);
        Assert.True(settings.FromRecords);
    }

    [Fact]
    public void ReadFallsBackPerFieldToDefaultsWhenSomeActionPointGmstsAreAbsent()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GMST", PlayerActionPointsSettings.BaseSetting).Scalars[GmstSettings.FloatPath] = "70";
        reader.Add("000002:Fallout4.esm", "GMST", PlayerActionPointsSettings.PerAgilitySetting).Scalars[GmstSettings.FloatPath] = "15";
        var log = new List<string>();
        var settings = PlayerActionPointsSettings.Read(reader, log.Add);
        Assert.NotNull(settings);
        Assert.Empty(log);
        Assert.True(settings.FromRecords);
        Assert.Equal(70f, settings.BaseActionPoints);
        Assert.Equal(15f, settings.ActionPointsPerAgility);
        Assert.Equal(PlayerActionPointsSettings.Defaults.SprintDrainPerSecond, settings.SprintDrainPerSecond);
        Assert.Equal(PlayerActionPointsSettings.Defaults.RestorePerSecond, settings.RestorePerSecond);
        Assert.Equal(PlayerActionPointsSettings.Defaults.RestoreDelaySeconds, settings.RestoreDelaySeconds);
    }

    [Fact]
    public void ReadLogsMissingRatesAndReturnsNull()
    {
        var log = new List<string>();
        var settings = PlayerActionPointsSettings.Read(new FakeRecordReader(), log.Add);
        Assert.Null(settings);
        Assert.NotEmpty(log);
        Assert.Equal(0f, PlayerActionPointsSettings.Unavailable.BaseActionPoints);
        Assert.Equal(0f, PlayerActionPointsSettings.Unavailable.MaxActionPoints);
        Assert.False(PlayerActionPointsSettings.Unavailable.FromRecords);
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-5")]
    [InlineData("0")]
    public void ReadRejectsInvalidBaseAndPerAgility(string value)
    {
        Assert.Null(PlayerActionPointsSettings.Read(WithGmst(PlayerActionPointsSettings.BaseSetting, value)));
        Assert.Null(PlayerActionPointsSettings.Read(WithGmst(PlayerActionPointsSettings.PerAgilitySetting, value)));
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("NaN")]
    [InlineData("-5")]
    public void ReadRejectsInvalidSprintDrain(string value)
    {
        var reader = FullReader();
        reader.Add("000003:Fallout4.esm", "GMST", PlayerActionPointsSettings.SprintDrainSetting).Scalars[GmstSettings.FloatPath] = value;
        Assert.Null(PlayerActionPointsSettings.Read(reader));
    }

    [Fact]
    public void ReadIgnoresNonGmstRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add("000001:Fallout4.esm", "GLOB", PlayerActionPointsSettings.BaseSetting).Scalars[GmstSettings.FloatPath] = "999";
        Assert.Null(PlayerActionPointsSettings.Read(reader));
    }

    [Fact]
    public void SprintTickDrainsBySecondsAndFlagsEmpty()
    {
        var settings = PlayerActionPointsSettings.Read(FullReader())!;
        var middle = PlayerActionPointsCalculator.Tick(100f, 0f, 2f, sprinting: true, settings, settings.MaxFor(4f));
        Assert.Equal(82f, middle.ActionPoints);
        Assert.Equal(0.5f, middle.RecoveryDelay);
        Assert.False(middle.DrainedToEmpty);
        var empty = PlayerActionPointsCalculator.Tick(10f, 0f, 2f, sprinting: true, settings, 100f);
        Assert.Equal(0f, empty.ActionPoints);
        Assert.True(empty.DrainedToEmpty);
        var zeroReader = FullReader();
        zeroReader.Add("000003:Fallout4.esm", "GMST", PlayerActionPointsSettings.SprintDrainSetting).Scalars[GmstSettings.FloatPath] = "0";
        var zeroDrain = PlayerActionPointsSettings.Read(zeroReader)!;
        var still = PlayerActionPointsCalculator.Tick(50f, 0f, 5f, sprinting: true, zeroDrain, 100f);
        Assert.Equal(50f, still.ActionPoints);
        Assert.False(still.DrainedToEmpty);
    }

    [Fact]
    public void SprintDrainFallsAsEnduranceRises()
    {
        var reader = FullReader();
        reader.Add("000006:Fallout4.esm", "GMST", PlayerActionPointsSettings.SprintEnduranceBaseSetting).Scalars[GmstSettings.FloatPath] = "1.05";
        reader.Add("000007:Fallout4.esm", "GMST", PlayerActionPointsSettings.SprintEnduranceMultSetting).Scalars[GmstSettings.FloatPath] = "-0.05";
        var settings = PlayerActionPointsSettings.Read(reader)!;
        Assert.Equal(9f, settings.ForEndurance(1f).SprintDrainPerSecond, precision: 4);
        Assert.Equal(7.2f, settings.ForEndurance(5f).SprintDrainPerSecond, precision: 4);
        Assert.Equal(7.2f, settings.ForAgility(3f).ForEndurance(5f).SprintDrainPerSecond, precision: 4);
        Assert.Equal(0f, settings.ForEndurance(100f).SprintDrainPerSecond);
        Assert.Equal(9f, settings.ForEndurance(0f).SprintDrainPerSecond);
        Assert.Equal(9f, PlayerActionPointsSettings.Read(FullReader())!.ForEndurance(5f).SprintDrainPerSecond);
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("NaN")]
    public void ReadLogsUnreadableEnduranceGmstAndKeepsDefault(string value)
    {
        var reader = FullReader();
        reader.Add("000006:Fallout4.esm", "GMST", PlayerActionPointsSettings.SprintEnduranceBaseSetting).Scalars[GmstSettings.FloatPath] = value;
        var log = new List<string>();
        var settings = PlayerActionPointsSettings.Read(reader, log.Add)!;
        Assert.Single(log);
        Assert.Equal(1f, settings.SprintEnduranceBase);
    }

    [Fact]
    public void RecoveryTicksDownDelayThenRestoresUpToMax()
    {
        var settings = PlayerActionPointsSettings.Read(FullReader())!;
        var delayed = PlayerActionPointsCalculator.Tick(40f, 0.3f, 0.2f, sprinting: false, settings, 100f);
        Assert.Equal(40f, delayed.ActionPoints);
        Assert.Equal(0.1f, delayed.RecoveryDelay, precision: 5);
        var restored = PlayerActionPointsCalculator.Tick(40f, 0f, 2f, sprinting: false, settings, 100f);
        Assert.Equal(70f, restored.ActionPoints);
        var capped = PlayerActionPointsCalculator.Tick(95f, 0f, 10f, sprinting: false, settings, 100f);
        Assert.Equal(100f, capped.ActionPoints);
        Assert.Equal(100f, PlayerActionPointsCalculator.Tick(float.NaN, 0f, 0f, sprinting: false, settings, 100f).ActionPoints);
    }

    [Fact]
    public void SpendSubtractsAndArmsRestoreDelay()
    {
        var settings = PlayerActionPointsSettings.Read(FullReader())!;
        var spent = PlayerActionPointsCalculator.Spend(80f, 0f, 30f, settings, 100f);
        Assert.Equal(50f, spent.ActionPoints);
        Assert.Equal(0.5f, spent.RecoveryDelay);
        var overspent = PlayerActionPointsCalculator.Spend(10f, 0f, 99f, settings, 100f);
        Assert.Equal(0f, overspent.ActionPoints);
        var ignored = PlayerActionPointsCalculator.Spend(80f, 0.25f, -1f, settings, 100f);
        Assert.Equal(80f, ignored.ActionPoints);
        Assert.Equal(0.25f, ignored.RecoveryDelay);
        Assert.Equal(80f, PlayerActionPointsCalculator.Spend(80f, 0f, float.NaN, settings, 100f).ActionPoints);
    }
}
