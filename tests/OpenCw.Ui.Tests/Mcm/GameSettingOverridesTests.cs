using System.Text;
using OpenCommonwealth.Services.Ui.Character;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class GameSettingOverridesTests
{
    [Fact]
    public void SetGetResetClear_HandlesFloatIntAndStringCaseInsensitively()
    {
        var store = new GameSettingOverrides();
        Assert.True(store.IsEmpty);
        Assert.Empty(store.Overrides);

        Assert.True(store.Set(" fDiffMultHPByPCVH ", 0.75f));
        Assert.True(store.Set("iHoursToRespawnCell", 168));
        Assert.True(store.Set("sYes", "Affirmative"));

        Assert.False(store.IsEmpty);
        Assert.Equal(3, store.Overrides.Count);

        Assert.Equal(0.75f, store.GetFloat("fdiffmulthpbypcvh"));
        Assert.Null(store.GetInt("fDiffMultHPByPCVH"));
        Assert.Null(store.GetString("fDiffMultHPByPCVH"));

        Assert.Equal(168, store.GetInt("IHOURSTORESPAWNCELL"));
        Assert.Null(store.GetFloat("iHoursToRespawnCell"));

        Assert.Equal("Affirmative", store.GetString("syes"));
        Assert.Equal(GameSettingValueKind.String, store.Get("sYes")?.Kind);

        // Overwrite existing key with a new type/value
        Assert.True(store.Set("iHoursToRespawnCell", 240));
        Assert.Equal(240, store.GetInt("iHoursToRespawnCell"));

        // Reset single key
        Assert.True(store.Reset("IHOURSTORESPAWNCELL"));
        Assert.False(store.Reset("iHoursToRespawnCell"));
        Assert.Null(store.Get("iHoursToRespawnCell"));
        Assert.Equal(2, store.Overrides.Count);

        // Clear all
        store.Clear();
        Assert.True(store.IsEmpty);
        Assert.Empty(store.Overrides);
    }

    [Fact]
    public void Set_RejectsInvalidNamesAndNonFiniteFloats()
    {
        var store = new GameSettingOverrides();

        Assert.False(store.Set("", 1.0f));
        Assert.False(store.Set("   ", 1));
        Assert.False(store.Set("fBadNan", float.NaN));
        Assert.False(store.Set("fBadPosInf", float.PositiveInfinity));
        Assert.False(store.Set("fBadNegInf", float.NegativeInfinity));
        Assert.False(store.Set("sNull", (string)null!));
        Assert.True(store.IsEmpty);
    }

    [Fact]
    public void SectionsParseApply_RoundTripsAllTypesDeterministically()
    {
        var source = new GameSettingOverrides();
        Assert.Empty(source.Sections());

        source.Set("sGreeting", "Welcome back");
        source.Set("fJumpHeightMin", 128.5f);
        source.Set("iMaxLevel", 99);

        var sections = source.Sections();
        Assert.True(sections.ContainsKey(GameSettingOverrides.SectionName));
        Assert.Equal("gmst.json", GameSettingOverrides.SectionName);

        var parsed = GameSettingOverrides.Parse(sections);
        Assert.Equal(3, parsed.Count);
        Assert.Equal(128.5f, parsed["fJumpHeightMin"].FloatValue);
        Assert.Equal(99, parsed["iMaxLevel"].IntValue);
        Assert.Equal("Welcome back", parsed["sGreeting"].StringValue);

        var target = new GameSettingOverrides();
        target.Set("fOldSetting", 42f);
        target.Apply(sections);

        Assert.Null(target.Get("fOldSetting"));
        Assert.Equal(128.5f, target.GetFloat("fJumpHeightMin"));
        Assert.Equal(99, target.GetInt("iMaxLevel"));
        Assert.Equal("Welcome back", target.GetString("sGreeting"));

        // Applying empty sections clears overrides
        target.Apply(new Dictionary<string, byte[]>());
        Assert.True(target.IsEmpty);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"version\":2,\"rows\":[]}")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":1,\"rows\":[{\"name\":\"\",\"type\":\"int\",\"value\":1}]}")]
    [InlineData("{\"version\":1,\"rows\":[{\"name\":\"fTest\",\"type\":\"bool\",\"value\":true}]}")]
    [InlineData("{\"version\":1,\"rows\":[{\"name\":\"iTest\",\"type\":\"int\",\"value\":\"oops\"}]}")]
    public void ParseAndApply_ThrowsFormatExceptionAndPreservesStateOnMalformedPayload(string badJson)
    {
        var store = new GameSettingOverrides();
        store.Set("iPreserved", 7);

        var sections = new Dictionary<string, byte[]>
        {
            [GameSettingOverrides.SectionName] = Encoding.UTF8.GetBytes(badJson),
        };

        Assert.Throws<FormatException>(() => GameSettingOverrides.Parse(sections));
        Assert.Throws<FormatException>(() => store.Apply(sections));
        Assert.Equal(7, store.GetInt("iPreserved"));
    }

    [Fact]
    public void Current_IsNonNullSingleton()
    {
        Assert.NotNull(GameSettingOverrides.Current);
        Assert.Same(GameSettingOverrides.Current, GameSettingOverrides.Current);
    }
}
