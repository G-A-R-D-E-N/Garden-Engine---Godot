using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class MovedReferenceTests
{
    private static readonly ReferenceRecordPose Record = new(100, 200, 30, 0, 0, 1.5, 1);
    private const string Base = "000100:Test.esm";

    [Fact]
    public void Change_KeepsOnlyWhatDiffersFromTheRecord()
    {
        const string key = "000201:Test.esm";
        MovedReferences.Change(key, Base, Record, row => row with { Position = [100, 200, 30], Angle = [0, 0, 1.5], Scale = 1 });
        Assert.Null(MovedReferences.Find(key));

        MovedReferences.Change(key, Base, Record, row => row with { Position = [150, 200, 30] });
        var moved = MovedReferences.Find(key)!;
        Assert.Equal(new double[] { 150, 200, 30 }, moved.Position!);
        Assert.Null(moved.Angle);
        Assert.Null(moved.Scale);

        MovedReferences.Change(key, Base, Record, row => row with { Position = [100, 200, 30] });
        Assert.Null(MovedReferences.Find(key));
    }

    [Fact]
    public void Sections_RoundTripMoveTurnScaleAndCell()
    {
        const string key = "000202:Test.esm";
        const string cell = "000300:Test.esm";
        MovedReferences.Change(key, Base, Record,
            row => row with { Position = [1, 2, 3], Angle = [0, 0, 0.5], Scale = 2, Cell = cell });

        var loaded = MovedReferences.NewRows();
        var sections = MovedReferences.Current.Sections();
        loaded.Validate(sections);
        loaded.Apply(sections);
        MovedReferences.Forget(key);

        var row = Assert.Single(loaded.All, entry => entry.Ref == key);
        Assert.Equal(cell, row.Cell);
        Assert.Equal(new double[] { 1, 2, 3 }, row.Position!);
        Assert.Equal(new double[] { 0, 0, 0.5 }, row.Angle!);
        Assert.Equal(2d, row.Scale);
        Assert.Equal(new double[] { 100, 200, 30, 0, 0, 1.5, 1 }, row.Record);
    }

    [Fact]
    public void Validate_RefusesARowThatCannotBeRestored()
    {
        var sections = new Dictionary<string, byte[]>
        {
            [MovedReferences.SectionName] = "[{\"Ref\":\"000203:Test.esm\",\"Base\":\"000100:Test.esm\"}]"u8.ToArray(),
        };
        Assert.Throws<FormatException>(() => MovedReferences.NewRows().Validate(sections));
    }

    [Theory]
    [InlineData(0, 0.01)]
    [InlineData(1.234, 1.23)]
    [InlineData(50, 10)]
    public void StoredScale_IsClampedHundredths(double asked, double stored) =>
        Assert.Equal(stored, MovedReferences.StoredScale(asked));
}
