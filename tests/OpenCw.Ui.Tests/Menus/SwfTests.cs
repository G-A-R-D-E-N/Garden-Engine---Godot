using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests
{
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Services.Ui.Layout;
using Radicle.Interop;
using Xunit;


public sealed class RadicleMenuLayoutSourceTests
{
    private static readonly SwfTransformRecord Identity = new(1, 0, 0, 1, 0, 0);
    private static readonly IReadOnlyDictionary<string, string> NoAliases = new Dictionary<string, string>();

    private static MenuSwfRef Ref(string menu = "list_menu", IReadOnlyDictionary<string, string>? rows = null) =>
        new(menu, "archive.ba2", "Interface/Menu.swf", rows ?? NoAliases);

    private static SwfLayoutRowRecord Row(
        string path,
        SwfCharacterKind kind = SwfCharacterKind.Shape,
        double x = 0,
        double y = 0,
        double width = 10,
        double height = 10,
        bool hasRect = true,
        bool visible = true,
        ushort depth = 3,
        string parent = "",
        SwfLayoutTextRecord? text = null) =>
        new(path, parent, depth, 7, kind, visible, hasRect, new SwfBoundsRecord(x, y, width, height), Identity, null, 0, 0, 0, false, false, false, false, text);

    private static SwfLayoutTextRecord Text(
        ushort? font = 4,
        double? height = 18,
        uint? color = 0x11223344,
        byte? align = 2,
        bool html = false,
        string text = "hello",
        string variable = "var",
        string? fontClass = null) =>
        new(font, height, color, align, null, null, null, null, true, true, false, html, false, variable, text, fontClass);

    private static SwfLayoutRecord Movie(double stageX, double stageY, double width, double height, params SwfLayoutStateRecord[] states) =>
        MovieWithFonts([], stageX, stageY, width, height, states);

    private static SwfLayoutRecord MovieWithFonts(IReadOnlyList<SwfLayoutFontRecord> fonts, double stageX, double stageY, double width, double height, params SwfLayoutStateRecord[] states) =>
        new(new SwfBoundsRecord(stageX, stageY, width, height), 30, true, false, false, fonts, states);

    private static SwfLayoutStateRecord State(string label, uint frame, params SwfLayoutRowRecord[] rows) =>
        new(label, 0, frame, rows);

    private static SwfLayoutStateRecord SpriteState(ushort timeline, string label, uint frame, params SwfLayoutRowRecord[] rows) =>
        new(label, timeline, frame, rows);

    [Fact]
    public void StatesOfSpriteTimelinesAreIgnored()
    {
        var record = Movie(0, 0, 100, 100,
            State("", 0, Row("root_row")),
            SpriteState(5, "_up", 0, Row("sprite_row", x: 3)),
            SpriteState(5, "_over", 1, Row("sprite_row", x: 4)));
        var layouts = SwfLayoutConversion.ToMenuLayouts(Ref(), record);
        var layout = Assert.Single(layouts);
        Assert.Equal(DefaultLayouts.State, layout.State);
        Assert.Equal(new[] { "root_row" }, layout.Rows.Select(row => row.Path));
    }

    [Fact]
    public void AMovieWhoseOnlyDrawableStatesAreSpritesProducesNoLayouts()
    {
        var record = Movie(0, 0, 100, 100, State("", 0), SpriteState(5, "idle", 0, Row("b")));
        Assert.Empty(SwfLayoutConversion.ToMenuLayouts(Ref(), record));
    }

    [Fact]
    public void RowsKeepTheirPathAndVisibility()
    {
        var record = Movie(0, 0, 1280, 720, State("", 0, Row("Menu/Title", visible: false)));
        var row = SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single();
        Assert.Equal("Menu/Title", row.Path);
        Assert.False(row.Visible);
    }

    [Fact]
    public void RowDepthIsTheDrawOrderWithinTheStateNotThePlacementDepth()
    {
        var record = Movie(0, 0, 100, 100, State("", 0,
            Row("front", depth: 9), Row("gone", hasRect: false), Row("front", depth: 4), Row("back", depth: 2)));
        var rows = SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows;
        Assert.Equal(new[] { "front", "back" }, rows.Select(row => row.Path));
        Assert.Equal(new[] { 0, 1 }, rows.Select(row => row.Depth));
    }

    [Fact]
    public void TheLayoutTakesItsStageSizeAndMenuNameFromTheMovieAndTheMapping()
    {
        var record = Movie(0, 0, 1920, 1080, State("", 0, Row("a")));
        var layout = SwfLayoutConversion.ToMenuLayouts(Ref("detail_pane"), record).Single();
        Assert.Equal("detail_pane", layout.Menu);
        Assert.Equal(1920.0, layout.StageWidth);
        Assert.Equal(1080.0, layout.StageHeight);
    }

    [Fact]
    public void RectanglesAreRelativeToTheStageOrigin()
    {
        var record = Movie(-100, -50, 800, 600, State("", 0, Row("a", x: -90, y: -40, width: 30, height: 20)));
        var row = SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single();
        Assert.Equal(new LayoutRect(10, 10, 30, 20), row.Rect);
    }

    [Theory]
    [InlineData(SwfCharacterKind.Shape, LayoutRowKind.Shape)]
    [InlineData(SwfCharacterKind.Morph, LayoutRowKind.Shape)]
    [InlineData(SwfCharacterKind.Bitmap, LayoutRowKind.Bitmap)]
    [InlineData(SwfCharacterKind.Text, LayoutRowKind.Text)]
    [InlineData(SwfCharacterKind.EditText, LayoutRowKind.Text)]
    [InlineData(SwfCharacterKind.Sprite, LayoutRowKind.Clip)]
    [InlineData(SwfCharacterKind.Button, LayoutRowKind.Clip)]
    public void CharacterKindsMapToRowKinds(SwfCharacterKind kind, LayoutRowKind expected)
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("a", kind)));
        Assert.Equal(expected, SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Kind);
    }

    [Theory]
    [InlineData(SwfCharacterKind.Font)]
    [InlineData(SwfCharacterKind.Sound)]
    [InlineData(SwfCharacterKind.Video)]
    [InlineData(SwfCharacterKind.Imported)]
    public void CharacterKindsWithNothingToDrawAreDropped(SwfCharacterKind kind)
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("keep"), Row("drop", kind)));
        Assert.Equal(new[] { "keep" }, SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Select(row => row.Path));
    }

    [Fact]
    public void RowsWithoutARectangleAreDropped()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("keep"), Row("nowhere", hasRect: false)));
        Assert.Equal(new[] { "keep" }, SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Select(row => row.Path));
    }

    [Fact]
    public void ADuplicatedPathKeepsOnlyTheFirstRow()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("dup", x: 1), Row("dup", x: 2)));
        var rows = SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows;
        Assert.Single(rows);
        Assert.Equal(1.0, rows[0].Rect.X);
    }

    [Fact]
    public void HtmlLineBreaksAndParagraphEndsBecomeNewlines()
    {
        var html = Text(html: true, text: "<p>one<br/>two<BR>three<br />four</p><p>five</p>");
        var record = Movie(0, 0, 100, 100, State("", 0, Row("t", SwfCharacterKind.EditText, text: html)));
        Assert.Equal("one\ntwo\nthree\nfour\nfive", SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text!.InitialText);
    }

    [Fact]
    public void ATextFieldCarriesItsStyle()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("t", SwfCharacterKind.EditText, text: Text(fontClass: "$MainFont"))));
        var style = SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text;
        Assert.NotNull(style);
        Assert.Equal(4, style.FontId);
        Assert.Equal("$MainFont", style.FontClass);
        Assert.Equal(18.0, style.FontSize);
        Assert.Equal(LayoutTextAlign.Center, style.Align);
        Assert.True(style.Multiline);
        Assert.True(style.WordWrap);
        Assert.False(style.AutoSize);
        Assert.Equal("hello", style.InitialText);
    }

    [Fact]
    public void ColourIsRepackedFromArgbToRgba()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("t", SwfCharacterKind.EditText, text: Text(color: 0x80112233))));
        var style = SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text;
        Assert.Equal(0x11223380u, style!.Rgba);
    }

    [Fact]
    public void AMissingColourFontAndHeightFallBackToWhiteNoFontAndTheDefaultSize()
    {
        var bare = Text(font: null, height: null, color: null, align: null);
        var record = Movie(0, 0, 100, 100, State("", 0, Row("t", SwfCharacterKind.EditText, text: bare)));
        var style = SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text;
        Assert.Null(style!.FontId);
        Assert.Null(style.FontClass);
        Assert.Equal(SwfLayoutConversion.FallbackFontSize, style.FontSize);
        Assert.Equal(0xFFFFFFFFu, style.Rgba);
        Assert.Equal(LayoutTextAlign.Left, style.Align);
    }

    [Theory]
    [InlineData(0, LayoutTextAlign.Left)]
    [InlineData(1, LayoutTextAlign.Right)]
    [InlineData(2, LayoutTextAlign.Center)]
    [InlineData(3, LayoutTextAlign.Justify)]
    public void SwfAlignCodesMapToLayoutAlignment(int code, LayoutTextAlign expected)
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("t", SwfCharacterKind.EditText, text: Text(align: (byte)code))));
        Assert.Equal(expected, SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text!.Align);
    }

    [Fact]
    public void HtmlInitialTextLosesItsMarkupAndEntities()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("t", SwfCharacterKind.EditText, text: Text(html: true, text: "<p>Fish &amp; <b>Chips</b></p>"))));
        Assert.Equal("Fish & Chips", SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text!.InitialText);
    }

    [Fact]
    public void PlainInitialTextIsKeptVerbatim()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("t", SwfCharacterKind.EditText, text: Text(text: "a <b> & c"))));
        Assert.Equal("a <b> & c", SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text!.InitialText);
    }

    [Fact]
    public void ARowWithoutTextDataHasNoStyle()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("static", SwfCharacterKind.Text)));
        Assert.Null(SwfLayoutConversion.ToMenuLayouts(Ref(), record).Single().Rows.Single().Text);
    }

    [Fact]
    public void EachLabelledStateBecomesALayoutNamedByItsLabelAndAnUnlabelledOneIsDefault()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("a")), State("open", 5, Row("b")));
        var layouts = SwfLayoutConversion.ToMenuLayouts(Ref(), record);
        Assert.Equal(new[] { DefaultLayouts.State, "open" }, layouts.Select(layout => layout.State));
        Assert.Equal(new[] { "a" }, layouts[0].Rows.Select(row => row.Path));
        Assert.Equal(new[] { "b" }, layouts[1].Rows.Select(row => row.Path));
    }

    [Fact]
    public void AStateWithNoDrawableRowsProducesNoLayout()
    {
        var record = Movie(0, 0, 100, 100, State("", 0, Row("a")), State("past_end", 99));
        Assert.Equal(new[] { DefaultLayouts.State }, SwfLayoutConversion.ToMenuLayouts(Ref(), record).Select(layout => layout.State));
    }

    [Fact]
    public void AMovieWithNothingToDrawProducesNoLayouts()
    {
        Assert.Empty(SwfLayoutConversion.ToMenuLayouts(Ref(), Movie(0, 0, 100, 100)));
    }

    [Fact]
    public void AnAliasExposesASwfRowUnderTheLogicalName()
    {
        var aliases = new Dictionary<string, string> { ["title"] = "Menu/Header" };
        var record = Movie(0, 0, 100, 100, State("", 0, Row("Menu/Header", x: 5, parent: "Menu")));
        var layout = SwfLayoutConversion.ToMenuLayouts(Ref(rows: aliases), record).Single();
        var alias = layout.Row("title");
        Assert.NotNull(alias);
        Assert.Equal(5.0, alias.Rect.X);
        Assert.Equal(5.0, layout.Row("Menu/Header")!.Rect.X);
    }

    [Fact]
    public void AnAliasForAMissingRowIsIgnored()
    {
        var aliases = new Dictionary<string, string> { ["title"] = "Nowhere" };
        var record = Movie(0, 0, 100, 100, State("", 0, Row("a")));
        Assert.Null(SwfLayoutConversion.ToMenuLayouts(Ref(rows: aliases), record).Single().Row("title"));
    }

    [Fact]
    public void AnAliasNeverReplacesARowThatAlreadyHasThatPath()
    {
        var aliases = new Dictionary<string, string> { ["a"] = "b" };
        var record = Movie(0, 0, 100, 100, State("", 0, Row("a", x: 1), Row("b", x: 2)));
        var rows = SwfLayoutConversion.ToMenuLayouts(Ref(rows: aliases), record).Single().Rows;
        Assert.Equal(1.0, Assert.Single(rows, row => row.Path == "a").Rect.X);
    }

    [Fact]
    public void ReadAllConvertsEveryMappedMenu()
    {
        var refs = new[] { Ref("list_menu"), Ref("detail_pane") };
        var source = new RadicleMenuLayoutSource(refs, _ => Movie(0, 0, 100, 100, State("", 0, Row("a"))), null);
        Assert.Equal(new[] { "list_menu", "detail_pane" }, source.ReadAll().Select(layout => layout.Menu));
        Assert.Empty(source.Failures);
    }

    [Fact]
    public void ReadAllCarriesTheMoviesFontTableOntoEveryLayoutItProduces()
    {
        var font = new SwfLayoutFontRecord(9, 3, "Futura", true, false, 1, 2, true, 800, 200, 0, 1024, [65, 66], "Futura Display", null, "$MainFont");
        var record = MovieWithFonts([font], 0, 0, 100, 100, State("", 0, Row("a")), State("open", 5, Row("b")));
        var source = new RadicleMenuLayoutSource([Ref()], _ => record, null);
        var layouts = source.ReadAll();
        Assert.Equal(2, layouts.Count);
        Assert.All(layouts, layout =>
        {
            var carried = Assert.Single(layout.Fonts);
            Assert.Equal(9, carried.FontId);
            Assert.Equal("$MainFont", carried.FontClass);
        });
    }

    [Fact]
    public void ARefusedMovieIsRecordedAndTheOtherMenusStillLoad()
    {
        var refs = new[] { Ref("bad"), Ref("good") };
        var source = new RadicleMenuLayoutSource(refs, ref_ =>
            ref_.Menu == "bad" ? throw new RadicleException(default, "no display list") : Movie(0, 0, 100, 100, State("", 0, Row("a"))), null);
        Assert.Equal(new[] { "good" }, source.ReadAll().Select(layout => layout.Menu));
        var failure = Assert.Single(source.Failures);
        Assert.StartsWith("bad: ", failure);
        Assert.Contains("no display list", failure);
    }

    [Fact]
    public void AMissingFileIsRecordedNotThrown()
    {
        var source = new RadicleMenuLayoutSource([Ref()], _ => throw new FileNotFoundException("gone"), null);
        Assert.Empty(source.ReadAll());
        Assert.Single(source.Failures);
    }

    [Fact]
    public void ReadAllStartsEachPassWithAnEmptyFailureList()
    {
        var fail = true;
        var source = new RadicleMenuLayoutSource([Ref()], _ => fail ? throw new IOException("busy") : Movie(0, 0, 100, 100, State("", 0, Row("a"))), null);
        source.ReadAll();
        Assert.Single(source.Failures);
        fail = false;
        Assert.Single(source.ReadAll());
        Assert.Empty(source.Failures);
    }

    [Fact]
    public void AnUnexpectedExceptionIsRecordedAndTheOtherMenusStillLoad()
    {
        var refs = new[] { Ref("bad"), Ref("good") };
        var source = new RadicleMenuLayoutSource(refs, ref_ =>
            ref_.Menu == "bad" ? throw new ArgumentException("path has a NUL") : Movie(0, 0, 100, 100, State("", 0, Row("a"))), null);
        Assert.Equal(new[] { "good" }, source.ReadAll().Select(layout => layout.Menu));
        var failure = Assert.Single(source.Failures);
        Assert.StartsWith("bad: ", failure);
        Assert.Contains("path has a NUL", failure);
    }

    [Fact]
    public void AMovieWithNoDrawableRowsIsRecordedAsAFailure()
    {
        var source = new RadicleMenuLayoutSource([Ref()], _ => Movie(0, 0, 100, 100, State("", 0)), null);
        Assert.Empty(source.ReadAll());
        Assert.Equal(new[] { "list_menu: no drawable rows" }, source.Failures);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-1, 100)]
    [InlineData(100, -1)]
    [InlineData(double.NaN, 100)]
    public void AMovieWithAnEmptyStageIsSkippedAndRecordedAsAFailure(double width, double height)
    {
        var refs = new[] { Ref("flat"), Ref("good") };
        var source = new RadicleMenuLayoutSource(refs, ref_ =>
            ref_.Menu == "flat" ? Movie(0, 0, width, height, State("", 0, Row("a"))) : Movie(0, 0, 100, 100, State("", 0, Row("a"))), null);
        Assert.Equal(new[] { "good" }, source.ReadAll().Select(layout => layout.Menu));
        Assert.Equal(new[] { "flat: the movie has an empty stage" }, source.Failures);
    }

    [Fact]
    public void TheSourceReportsTheBindingAbiAndTheGivenFingerprint()
    {
        var source = new RadicleMenuLayoutSource([], _ => throw new InvalidOperationException(), "abc");
        Assert.True(source.AbiVersion >= 448, "the layout export needs the ABI 448 binding");
        Assert.Equal("abc", source.InstallFingerprint);
    }

    [Fact]
    public void TheFingerprintChangesWithTheMappingAndWithTheArchiveFile()
    {
        var directory = Directory.CreateTempSubdirectory("layout-fingerprint").FullName;
        try
        {
            var archive = Path.Combine(directory, "a.ba2");
            File.WriteAllText(archive, "one");
            File.SetLastWriteTimeUtc(archive, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var refs = new[] { new MenuSwfRef("m", archive, "x.swf", NoAliases) };
            var first = RadicleMenuLayoutSource.Fingerprint("{}", refs);
            Assert.Equal(first, RadicleMenuLayoutSource.Fingerprint("{}", refs));
            Assert.NotEqual(first, RadicleMenuLayoutSource.Fingerprint("{ }", refs));
            File.WriteAllText(archive, "three");
            Assert.NotEqual(first, RadicleMenuLayoutSource.Fingerprint("{}", refs));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void RelativeArchiveAndLooseEntryPathsResolveAgainstTheMappingDirectory()
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "layout-resolve"));
        var absolute = Path.Combine(directory, "abs.ba2");
        var refs = new[]
        {
            new MenuSwfRef("a", "ui.ba2", "Interface/A.swf", NoAliases),
            new MenuSwfRef("b", null, "loose/B.swf", NoAliases),
            new MenuSwfRef("c", absolute, "Interface/C.swf", NoAliases),
        };
        var resolved = RadicleMenuLayoutSource.Resolve(refs, directory);
        Assert.Equal(Path.Combine(directory, "ui.ba2"), resolved[0].Archive);
        Assert.Equal("Interface/A.swf", resolved[0].Entry);
        Assert.Null(resolved[1].Archive);
        Assert.Equal(Path.Combine(directory, "loose", "B.swf"), resolved[1].Entry);
        Assert.Equal(absolute, resolved[2].Archive);
    }

    [Fact]
    public void APathWithANulIsLeftForTheReadToRefuse()
    {
        var refs = new[] { new MenuSwfRef("a", null, "bad\0.swf", NoAliases) };
        Assert.Equal("bad\0.swf", RadicleMenuLayoutSource.Resolve(refs, Path.GetTempPath()).Single().Entry);
    }

    [Fact]
    public void OpenFingerprintsTheArchiveNextToTheMappingNotInTheWorkingDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("layout-open").FullName;
        try
        {
            var mapping = Path.Combine(directory, "menu_layouts.json");
            File.WriteAllText(mapping, """{ "menus": [ { "menu": "m", "archive": "a.ba2", "entry": "x.swf" } ] }""");
            var archive = Path.Combine(directory, "a.ba2");
            File.WriteAllText(archive, "one");
            var first = RadicleMenuLayoutSource.Open(mapping).InstallFingerprint;
            File.WriteAllText(archive, "three");
            Assert.NotEqual(first, RadicleMenuLayoutSource.Open(mapping).InstallFingerprint);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ArchiveLookupReportsMissingEntryAndMalformedMovieSeparately()
    {
        var directory = Directory.CreateTempSubdirectory("layout-archive").FullName;
        try
        {
            var mapping = Path.Combine(directory, "menu_layouts.json");
            File.WriteAllText(mapping, """{ "menus": [ { "menu": "missing", "archive": "a.ba2", "entry": "interface/missing.swf" }, { "menu": "invalid", "archive": "a.ba2", "entry": "INTERFACE/INVALID.SWF" } ] }""");
            File.WriteAllBytes(Path.Combine(directory, "a.ba2"), Ba2Writer.General((@"interface\invalid.swf", new byte[] { 1, 2, 3 })));
            var source = RadicleMenuLayoutSource.Open(mapping);
            Assert.Empty(source.ReadAll());
            Assert.Equal(2, source.Failures.Count);
            Assert.Contains("SWF not found", source.Failures[0]);
            Assert.DoesNotContain("SWF not found", source.Failures[1]);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void AMissingArchiveStillFingerprints()
    {
        var archive = Path.Combine(Path.GetTempPath(), "layout-missing-archive-" + Guid.NewGuid().ToString("N") + ".ba2");
        var refs = new[] { new MenuSwfRef("m", archive, "x.swf", NoAliases) };
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("{}\n" + archive + "|")));
        Assert.Equal(expected, RadicleMenuLayoutSource.Fingerprint("{}", refs));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using Xunit;


public class SwfBindingsPureTests
{
    private static List<SwfListRow> Rows(int count, int selected) =>
        Enumerable.Range(0, count).Select(i => new SwfListRow("r" + i, i == selected)).ToList();

    private static string[] Texts(SwfListWindow w) => w.Rows.Select(r => r.Text).ToArray();

    [Theory]
    [InlineData(19, 90, 221, 119)]
    [InlineData(19, 0, 221, 29)]
    [InlineData(19, 221, 221, 250)]
    [InlineData(19, 500, 221, 250)]
    [InlineData(19, -5, 221, 29)]
    [InlineData(19, 50, 0, 29)]
    [InlineData(19, 50, -3, 29)]
    [InlineData(0, 12.5, 100, 22.5)]
    public void HeaderArrowXIsTheTextEdgeClampedToTheFieldPlusTheGap(double textX, double textWidth, double fieldWidth, double expected) =>
        Assert.Equal(expected, SwfBindings.HeaderArrowX(textX, textWidth, fieldWidth));

    [Theory]
    [InlineData(7, 0, "7")]
    [InlineData(7, 1, "7")]
    [InlineData(7, 3, "007")]
    [InlineData(0, 2, "00")]
    [InlineData(1234, 3, "1234")]
    [InlineData(-5, 3, "-005")]
    [InlineData(5, -1, "5")]
    public void NumberPadsToTheRequestedDigits(int n, int digits, string expected) =>
        Assert.Equal(expected, SwfBindings.Number(n, digits));

    [Fact]
    public void NumberWithoutDigitsIsUnpadded() =>
        Assert.Equal("42", SwfBindings.Number(42));

    [Theory]
    [InlineData("$", "")]
    [InlineData("$___", "")]
    [InlineData("$A__B \t C ", "A B C")]
    [InlineData("A_B", "A_B")]
    [InlineData(" $X", " $X")]
    [InlineData("", "")]
    [InlineData("$$X", "$X")]
    public void CleanOnlyTouchesDollarPrefixedStrings(string input, string expected) =>
        Assert.Equal(expected, SwfBindings.Clean(input));

    [Fact]
    public void WindowWithNoSelectionStartsAtTheTop()
    {
        var w = SwfBindings.Window(Rows(20, -1));

        Assert.Equal(new[] { "r0", "r1", "r2", "r3", "r4", "r5", "r6", "r7", "r8" }, Texts(w));
        Assert.False(w.MoreAbove);
        Assert.True(w.MoreBelow);
    }

    [Fact]
    public void WindowKeepsTheSelectionOnTheLastVisibleRowOnceItScrolls()
    {
        var atEdge = SwfBindings.Window(Rows(20, 8));
        Assert.Equal("r0", atEdge.Rows[0].Text);
        Assert.False(atEdge.MoreAbove);

        var pastEdge = SwfBindings.Window(Rows(20, 9));
        Assert.Equal(new[] { "r1", "r2", "r3", "r4", "r5", "r6", "r7", "r8", "r9" }, Texts(pastEdge));
        Assert.True(pastEdge.MoreAbove);
        Assert.True(pastEdge.MoreBelow);

        var middle = SwfBindings.Window(Rows(20, 12));
        Assert.Equal("r4", middle.Rows[0].Text);
        Assert.Equal("r12", middle.Rows[^1].Text);
        Assert.True(middle.Rows[^1].Selected);
    }

    [Fact]
    public void WindowOfFewerRowsThanVisibleShowsAllOfThem()
    {
        var w = SwfBindings.Window(Rows(3, 2));

        Assert.Equal(new[] { "r0", "r1", "r2" }, Texts(w));
        Assert.False(w.MoreAbove);
        Assert.False(w.MoreBelow);
    }

    [Fact]
    public void WindowOfNoRowsIsEmpty()
    {
        var w = SwfBindings.Window(new List<SwfListRow>());

        Assert.Empty(w.Rows);
        Assert.False(w.MoreAbove);
        Assert.False(w.MoreBelow);
    }

    [Fact]
    public void WindowHonoursACustomVisibleCount()
    {
        var mid = SwfBindings.Window(Rows(10, 5), 3);
        Assert.Equal(new[] { "r3", "r4", "r5" }, Texts(mid));
        Assert.True(mid.MoreAbove);
        Assert.True(mid.MoreBelow);

        var last = SwfBindings.Window(Rows(10, 9), 3);
        Assert.Equal(new[] { "r7", "r8", "r9" }, Texts(last));
        Assert.True(last.MoreAbove);
        Assert.False(last.MoreBelow);
    }

    [Fact]
    public void WindowFollowsTheFirstSelectedRowWhenSeveralAreMarked()
    {
        var rows = Rows(10, 1);
        rows[8] = rows[8] with { Selected = true };

        var w = SwfBindings.Window(rows, 3);

        Assert.Equal(new[] { "r0", "r1", "r2" }, Texts(w));
        Assert.False(w.MoreAbove);
        Assert.True(w.MoreBelow);
    }

    [Fact]
    public void WindowDoesNotChangeTheSourceRows()
    {
        var rows = Rows(20, 15);

        SwfBindings.Window(rows);

        Assert.Equal(20, rows.Count);
        Assert.Equal("r0", rows[0].Text);
    }

    [Fact]
    public void BindingsStartEmptyWithTheDocumentedConstants()
    {
        var b = new SwfBindings();

        Assert.Empty(b.Hide);
        Assert.Empty(b.Headers);
        Assert.Empty(b.Text);
        Assert.Empty(b.FillX);
        Assert.Empty(b.Lists);
        Assert.Equal(9, SwfBindings.ListRows);
        Assert.Equal(10, SwfBindings.HeaderArrowGap);
        Assert.Equal("/textField", SwfBindings.HeaderText);
        Assert.Equal("/RightArrow", SwfBindings.HeaderRightArrow);
    }

    [Fact]
    public void NodeKeepsItsConstructorValuesAndStartsVisibleWithNoEffects()
    {
        var local = new SwfMatrix(1, 0, 0, 1, 5, 6);
        var node = new SwfNode("a/b", "b", 3, 42, true, null, local);

        Assert.Equal("a/b", node.Path);
        Assert.Equal("b", node.Name);
        Assert.Equal(3, node.Depth);
        Assert.Equal(42, node.CharacterId);
        Assert.True(node.IsSprite);
        Assert.False(node.IsMask);
        Assert.Null(node.ClipDepth);
        Assert.Equal(local, node.Local);
        Assert.True(node.Visible);
        Assert.Null(node.Bounds);
        Assert.Null(node.Text);
        Assert.Empty(node.Children);
        Assert.Same(SwfEffects.None, node.Effects);
    }

    private static SwfNode At(int depth, ushort? clipDepth = null) =>
        new("p" + depth, "", depth, 1, false, clipDepth, new SwfMatrix(1, 0, 0, 1, 0, 0));

    [Fact]
    public void AMaskClipsOnlyTheSiblingsAboveItUpToAndIncludingItsClipDepth()
    {
        var mask = At(2, 4);
        var siblings = new[] { At(1), mask, At(3), At(4), At(5) };

        Assert.Equal(new[] { 3, 4 }, SwfNode.MaskedBy(mask, siblings).Select(n => n.Depth));
        Assert.True(mask.IsMask);
        Assert.Empty(SwfNode.MaskedBy(At(3), siblings));
    }

    private static SwfLayoutTextRecord TextOf(string text, bool html) =>
        new(null, 20, null, null, null, null, null, null, false, false, false, html, false, "", text, null);

    [Fact]
    public void PlainTextOfNonHtmlKeepsTagsAndDecodesEntities() =>
        Assert.Equal("<b>x</b> &lt;", SwfStage.PlainText(TextOf("<b>x</b> &amp;lt;", false)));

    [Fact]
    public void PlainTextOfHtmlStripsTagsBeforeDecodingEntities()
    {
        Assert.Equal("<b> \"q\" a&b", SwfStage.PlainText(TextOf("<i>&lt;b&gt;</i> &quot;q&quot; a&amp;b", true)));
        Assert.Equal("", SwfStage.PlainText(TextOf("", true)));
    }

    [Fact]
    public void A_cache_write_that_throws_is_reported_as_failed_not_raised()
    {
        Assert.True(SwfCacheWrite.Try(() => true));
        Assert.False(SwfCacheWrite.Try(() => false));
        System.Exception? seen = null;
        Assert.False(SwfCacheWrite.Try(() => throw new System.IO.IOException("user:// is read only"), e => seen = e));
        Assert.IsType<System.IO.IOException>(seen);
        Assert.Contains("read only", seen!.Message);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public sealed class SwfBracketLinesTests
{
    [Fact]
    public void The_three_polylines_follow_the_script_drawn_lines()
    {
        var lines = SwfBracketLines.Polylines(new SwfBracket("p", "p/h", 320, 350), 13, 100);

        Assert.Equal(new[] { (0.0, 31.5), (0.0, 27.5), (13.0, 27.5) }, lines[0]);
        Assert.Equal(new[] { (13 + 100 + SwfBracketLines.ArrowWidth, 27.5), (320.0, 27.5), (320.0, 31.5) }, lines[1]);
        Assert.Equal(new[] { (0.0, 346.0), (0.0, 350.0), (320.0, 350.0), (320.0, 346.0) }, lines[2]);
    }

    [Fact]
    public void The_header_gap_widens_with_the_arrow_position()
    {
        var narrow = SwfBracketLines.Polylines(new SwfBracket("p", "p/h", 320, 350), 13, 60)[1][0].X;
        var wide = SwfBracketLines.Polylines(new SwfBracket("p", "p/h", 320, 350), 13, 120)[1][0].X;

        Assert.Equal(60, wide - narrow, 6);
    }

    [Fact]
    public void Brackets_are_part_of_the_apply_signature()
    {
        var a = new SwfBindings();
        var b = new SwfBindings();
        b.Brackets.Add(new SwfBracket("p", "p/h", 320, 350));

        Assert.NotEqual(a.Signature(), b.Signature());
    }

    [Fact]
    public void Bar_colour_is_part_of_the_apply_signature()
    {
        var white = new SwfBindings();
        white.Sprites.Add(new SwfSprite("", "p", 0, 0, 1, null, new SwfSpriteBar(0, 0, 10, 2, 1, 0)));
        var black = new SwfBindings();
        black.Sprites.Add(new SwfSprite("", "p", 0, 0, 1, null, new SwfSpriteBar(0, 0, 10, 2, 1, 0, 0)));

        Assert.NotEqual(white.Signature(), black.Signature());
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public sealed class SwfCloneFitTests
{
    [Fact]
    public void Art_starting_at_the_origin_scales_without_moving_the_origin()
    {
        var fit = SwfCloneFit.Axis(0, 100, 1, 450);

        Assert.Equal((4.5, 0.0), fit!.Value);
    }

    [Fact]
    public void Art_starting_at_an_offset_keeps_its_left_edge_fixed()
    {
        const double offset = 10;
        var fit = SwfCloneFit.Axis(offset, 100, 2, 450)!.Value;

        Assert.Equal(4.5, fit.Scale);
        Assert.Equal(offset * 2, offset * fit.Scale + fit.Shift);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void An_empty_extent_has_no_fit(double size)
    {
        Assert.Null(SwfCloneFit.Axis(3, size, 1, 450));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using Xunit;


public sealed class SwfEditTextMapTests
{
    private static SwfEditTextRecord Edit(byte flags1 = 0, byte flags2 = 0, ushort? fontId = null, string fontClass = "", ushort? height = null, uint? color = null, SwfEditTextLayoutRecord? layout = null) =>
        new(7, 3, new SwfRectRecord(0, 8920, 84, 516), flags1, flags2, fontId, fontClass, height, color, null, layout, "var", "TEXT");

    [Fact]
    public void Height_margins_indent_and_leading_are_twips_over_twenty_and_a_negative_leading_stays_negative()
    {
        var text = SwfEditTextMap.Text(Edit(height: 360, layout: new SwfEditTextLayoutRecord(2, 40, 60, 100, -20)));

        Assert.Equal(18.0, text.FontHeight);
        Assert.Equal((byte?)2, text.Align);
        Assert.Equal(2.0, text.LeftMargin);
        Assert.Equal(3.0, text.RightMargin);
        Assert.Equal(5.0, text.Indent);
        Assert.Equal(-1.0, text.Leading);
    }

    [Fact]
    public void A_field_without_height_or_layout_leaves_those_facts_unset_like_the_root_rows()
    {
        var text = SwfEditTextMap.Text(Edit());

        Assert.Null(text.FontHeight);
        Assert.Null(text.Align);
        Assert.Null(text.LeftMargin);
        Assert.Null(text.RightMargin);
        Assert.Null(text.Indent);
        Assert.Null(text.Leading);
        Assert.Null(text.Color);
        Assert.Null(text.FontId);
        Assert.Null(text.FontClass);
    }

    [Theory]
    [InlineData(0x20, 0, true, false, false, false, false)]
    [InlineData(0x40, 0, false, true, false, false, false)]
    [InlineData(0x00, 0x40, false, false, true, false, false)]
    [InlineData(0x00, 0x02, false, false, false, true, false)]
    [InlineData(0x00, 0x08, false, false, false, false, true)]
    [InlineData(0x00, 0x00, false, false, false, false, false)]
    [InlineData(0x7F & ~0x60, 0xFF & ~0x4A, false, false, false, false, false)]
    public void Each_flag_bit_sets_only_its_own_field(int flags1, int flags2, bool multiline, bool wrap, bool autoSize, bool html, bool border)
    {
        var text = SwfEditTextMap.Text(Edit((byte)flags1, (byte)flags2));

        Assert.Equal(multiline, text.Multiline);
        Assert.Equal(wrap, text.WordWrap);
        Assert.Equal(autoSize, text.AutoSize);
        Assert.Equal(html, text.Html);
        Assert.Equal(border, text.Border);
    }

    [Fact]
    public void The_font_class_is_only_named_when_the_has_font_class_flag_is_set()
    {
        Assert.Equal("$ConsoleFont", SwfEditTextMap.Text(Edit(flags2: 0x80, fontClass: "$ConsoleFont")).FontClass);
        Assert.Null(SwfEditTextMap.Text(Edit(flags2: 0x00, fontClass: "$ConsoleFont")).FontClass);
    }

    [Fact]
    public void Colour_font_id_variable_and_initial_text_carry_over_unchanged()
    {
        var text = SwfEditTextMap.Text(Edit(fontId: 12, color: 0xFFFF8000));

        Assert.Equal((ushort)12, text.FontId);
        Assert.Equal(0xFFFF8000u, text.Color);
        Assert.Equal("var", text.Variable);
        Assert.Equal("TEXT", text.Text);
    }

    [Fact]
    public void The_bounds_box_is_the_twip_rectangle_in_pixels_from_its_minimum_corner()
    {
        var box = SwfEditTextMap.Box(new SwfRectRecord(40, 8960, 84, 516));

        Assert.Equal((2.0, 4.2, 446.0, 21.6), (box.X, box.Y, box.W, box.H));
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public class SwfEffectsTests
{
    [Fact]
    public void NoneHasNoTintOffsetOrBlend()
    {
        Assert.False(SwfEffects.None.HasTint);
        Assert.False(SwfEffects.None.HasOffset);
        Assert.Equal(SwfBlend.Mix, SwfEffects.None.Blend);
    }

    [Fact]
    public void TintAndOffsetComeFromTheColourTransform()
    {
        var fx = new SwfEffects(true, new[] { 128, 256, 256, 256 }, new[] { 0, 51, 0, 0 }, null, Array.Empty<SwfFilter>());
        Assert.True(fx.HasTint);
        Assert.Equal(0.5f, fx.Tint.R);
        Assert.True(fx.HasOffset);
        Assert.Equal(0.2f, fx.Offset.G, 3);
    }

    [Theory]
    [InlineData((byte)3, SwfBlend.Mul)]
    [InlineData((byte)8, SwfBlend.Add)]
    [InlineData((byte)4, SwfBlend.Add)]
    [InlineData((byte)9, SwfBlend.Sub)]
    [InlineData((byte)1, SwfBlend.Mix)]
    [InlineData((byte)14, SwfBlend.Mix)]
    public void BlendModesMapToGodotBlends(byte mode, SwfBlend expected) =>
        Assert.Equal(expected, new SwfEffects(false, new[] { 256, 256, 256, 256 }, new[] { 0, 0, 0, 0 }, mode, Array.Empty<SwfFilter>()).Blend);

    [Fact]
    public void LeafInheritsBlendAndFiltersButKeepsItsOwnColour()
    {
        var shadow = new SwfFilter(SwfFilter.DropShadow, false, false, 1, 0xFF000000, 2, 2, 0, 3, 1);
        var above = new SwfEffects(true, new[] { 10, 10, 10, 10 }, new[] { 0, 0, 0, 0 }, 8, new[] { shadow });
        var leaf = SwfEffects.None.Inherit(above);
        Assert.Equal(SwfBlend.Add, leaf.Blend);
        Assert.Single(leaf.Filters);
        Assert.False(leaf.HasTint);
        var own = new SwfEffects(false, new[] { 256, 256, 256, 256 }, new[] { 0, 0, 0, 0 }, 3, Array.Empty<SwfFilter>()).Inherit(above);
        Assert.Equal(SwfBlend.Mul, own.Blend);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;


public sealed class SwfHintBarTests
{
    private const string Bar = "Menu_mc/ButtonHintBar_mc";

    private static readonly MenuHint[] Sample =
    [
        new(MenuInputAction.Back, "Close"),
        new(MenuInputAction.Accept, "Select"),
        new(MenuInputAction.TabNext, "Next: DATA"),
    ];

    [Theory]
    [InlineData(true, 3, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, 2, true)]
    [InlineData(false, 0, false)]
    public void The_GE_bar_is_hidden_whenever_the_art_carries_the_hints(bool inArt, int count, bool shown) =>
        Assert.Equal(shown, SwfHintBars.GeBarVisible(inArt, count));

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void The_art_only_takes_over_the_prompts_when_the_view_is_alive_and_has_the_bar_clip(bool viewAlive, bool barPresent, bool drawn) =>
        Assert.Equal(drawn, SwfHintBars.ArtDrawsBar(viewAlive, barPresent));

    [Fact]
    public void A_Pip_Boy_shell_without_the_bar_clip_is_rejected_so_the_GE_bar_stays()
    {
        Assert.Contains(PipboyShell.HintBar, PipboyShell.Required);
    }

    [Fact]
    public void Entries_follow_the_fixed_action_order_not_the_order_the_menu_listed_them()
    {
        var entries = SwfHintBars.Build(Sample, false);
        Assert.Equal(["Select", "Close", "Next: DATA"], entries.Select(e => e.Text));
    }

    [Fact]
    public void A_repeated_action_keeps_the_last_label()
    {
        var entries = SwfHintBars.Build([new(MenuInputAction.Accept, "Choose"), new(MenuInputAction.Accept, "Jump")], false);
        Assert.Equal("Jump", Assert.Single(entries).Text);
    }

    [Fact]
    public void Actions_outside_the_bar_order_are_left_out()
    {
        Assert.Empty(SwfHintBars.Build([new(MenuInputAction.Up, "Up"), new(MenuInputAction.PageDown, "Page")], false));
    }

    [Fact]
    public void Keyboard_entries_carry_key_text_and_no_glyph()
    {
        var entries = SwfHintBars.Build(Sample, false);
        Assert.Equal(["Enter", "Esc", "Tab"], entries.Select(e => e.Key));
        Assert.All(entries, e => Assert.Equal(SwfHintBars.NoGlyph, e.Glyph));
    }

    [Fact]
    public void Controller_entries_carry_the_button_glyph_and_label()
    {
        var entries = SwfHintBars.Build(Sample, true);
        Assert.Equal(['A', 'B', 'L'], entries.Select(e => e.Glyph));
        Assert.Equal(["A", "B", "RB"], entries.Select(e => e.Key));
    }

    [Theory]
    [InlineData(MenuInputAction.Accept, 'A')]
    [InlineData(MenuInputAction.Back, 'B')]
    [InlineData(MenuInputAction.Favourite, 'C')]
    [InlineData(MenuInputAction.Compare, 'D')]
    [InlineData(MenuInputAction.Search, 'E')]
    [InlineData(MenuInputAction.TabPrev, 'G')]
    [InlineData(MenuInputAction.TabNext, 'L')]
    [InlineData(MenuInputAction.Sort, 'O')]
    [InlineData(MenuInputAction.SwitchView, 'H')]
    public void Every_barred_action_maps_its_pad_button_to_the_xenon_glyph_letter(MenuInputAction action, char glyph) =>
        Assert.Equal(glyph, SwfHintBars.PadGlyph(MenuInputBindings.PadButtonFor(action)));

    [Fact]
    public void Every_glyph_a_barred_action_can_need_is_in_the_warm_set()
    {
        foreach (var action in SwfHintBars.Order)
            Assert.Contains(SwfHintBars.PadGlyph(MenuInputBindings.PadButtonFor(action)), SwfHintBars.PadGlyphs);
    }

    [Fact]
    public void Adding_hints_reveals_the_bar_and_its_brackets_and_overrides_an_earlier_hide()
    {
        var b = new SwfBindings();
        b.Hide.Add(Bar);
        SwfHintBars.Add(b, Bar, Sample, false);
        Assert.DoesNotContain(Bar, b.Hide);
        Assert.Contains(Bar, b.Show);
        Assert.Contains(Bar + "/" + SwfHintBars.LeftBracket, b.Show);
        Assert.Contains(Bar + "/" + SwfHintBars.RightBracket, b.Show);
        var bar = Assert.Single(b.HintBars);
        Assert.Equal(Bar, bar.Path);
        Assert.Equal(3, bar.Hints.Count);
    }

    [Fact]
    public void Adding_no_hints_hides_the_bar_so_nothing_is_drawn_for_it()
    {
        var b = new SwfBindings();
        SwfHintBars.Add(b, Bar, [], false);
        Assert.Contains(Bar, b.Hide);
        Assert.Empty(b.HintBars);
        Assert.DoesNotContain(Bar, b.Show);
    }

    [Fact]
    public void The_binding_signature_changes_with_the_input_device_and_with_the_labels()
    {
        string Sign(IReadOnlyList<MenuHint> hints, bool controller)
        {
            var b = new SwfBindings();
            SwfHintBars.Add(b, Bar, hints, controller);
            return b.Signature();
        }

        var keyboard = Sign(Sample, false);
        Assert.NotEqual(keyboard, Sign(Sample, true));
        Assert.NotEqual(keyboard, Sign([new(MenuInputAction.Accept, "Choose")], false));
        Assert.Equal(keyboard, Sign(Sample, false));
    }

    [Fact]
    public void The_Pip_Boy_shell_hides_its_bar_without_hints_and_routes_to_it_with_hints()
    {
        var hidden = PipboyShell.Bind(PipBoyTab.Stats, [PipBoyTab.Stats], null, null, null);
        Assert.Contains(PipboyShell.HintBar, hidden.Hide);
        Assert.Empty(hidden.HintBars);

        var routed = PipboyShell.Bind(PipBoyTab.Stats, [PipBoyTab.Stats], null, null, null, Sample, true);
        Assert.DoesNotContain(PipboyShell.HintBar, routed.Hide);
        Assert.Equal(PipboyShell.HintBar, Assert.Single(routed.HintBars).Path);
    }

    [Fact]
    public void The_main_menu_art_hides_its_bar_until_the_pause_menu_routes_hints_to_it()
    {
        var rows = new[] { new MainMenuRow("Resume", true, true) };
        var b = MainMenuArt.Build(rows, true);
        Assert.Contains(MainMenuArt.HintBar, b.Hide);
        SwfHintBars.Add(b, MainMenuArt.HintBar, [new(MenuInputAction.Accept, "Select"), new(MenuInputAction.Back, "Resume")], false);
        Assert.DoesNotContain(MainMenuArt.HintBar, b.Hide);
        Assert.Equal(MainMenuArt.HintBar, Assert.Single(b.HintBars).Path);
    }

    [Fact]
    public void Each_routed_menu_names_the_bar_clip_the_movie_tests_measure()
    {
        Assert.Equal("FilterHolder_mc/Menu_mc/ButtonHintBar_mc", BarterArt.HintBar);
        Assert.Equal("FilterHolder_mc/Menu_mc/ButtonHintBar_mc", ContainerArt.HintBar);
        Assert.Equal("Menu_mc/ButtonHintBar_mc", PipboyShell.HintBar);
        Assert.Equal("Menu_mc/ButtonHintBar_mc", MainMenuArt.HintBar);
        Assert.EndsWith("ButtonHintBar_mc", LooksMenuArt.ButtonHintBar);
        Assert.EndsWith("ButtonHintBar_mc", SpecialMenuArt.ButtonHintBar);
    }
}
}

namespace OpenCw.Ui.Tests
{
using OpenCommonwealth.Services.Ui.Layout;
using Radicle.Interop;
using Xunit;


public sealed class SwfLayoutConversionTests
{
    private static readonly SwfTransformRecord Identity = new(1, 0, 0, 1, 0, 0);

    private static readonly MenuSwfRef Source = new("list_menu", "archive.ba2", "Interface/Menu.swf", new Dictionary<string, string>());

    private static SwfLayoutRecord Movie(IReadOnlyList<SwfLayoutFontRecord> fonts, SwfLayoutTextRecord? text) =>
        new(new SwfBoundsRecord(0, 0, 100, 100), 30, true, false, false, fonts,
        [
            new SwfLayoutStateRecord("", 0, 0,
            [
                new SwfLayoutRowRecord("field", "", 1, 7, SwfCharacterKind.EditText, true, true, new SwfBoundsRecord(0, 0, 10, 10),
                    Identity, null, 0, 0, 0, false, false, false, false, text),
            ]),
        ]);

    private static SwfLayoutTextRecord TextWithClass(string? fontClass) =>
        new(4, 18, 0xFF112233, 0, null, null, null, null, false, false, false, false, false, "var", "hello", fontClass);

    [Fact]
    public void TheFontClassOfAnEditTextFlowsIntoItsTextStyle()
    {
        var record = Movie([], TextWithClass("$MainFont"));
        var style = SwfLayoutConversion.ToMenuLayouts(Source, record).Single().Rows.Single().Text;
        Assert.Equal("$MainFont", style!.FontClass);
        Assert.Equal(4, style.FontId);
    }

    [Fact]
    public void AnEditTextWithNoFontClassHasANullOne()
    {
        var record = Movie([], TextWithClass(null));
        Assert.Null(SwfLayoutConversion.ToMenuLayouts(Source, record).Single().Rows.Single().Text!.FontClass);
    }

    [Fact]
    public void EveryFieldOfTheMoviesFontTableFlowsIntoTheLayout()
    {
        var full = new SwfLayoutFontRecord(9, 3, "Futura", true, false, 1, 2, true, 800, 200, 0, 1024, [65, 66], "Futura Display", "(c)", "$MainFont");
        var bare = new SwfLayoutFontRecord(12, 1, "Plain", null, null, null, null, false, null, null, null, null, null, null, null, null);
        var layout = SwfLayoutConversion.ToMenuLayouts(Source, Movie([full, bare], TextWithClass(null))).Single();
        Assert.Equal(2, layout.Fonts.Count);
        var first = layout.Fonts[0];
        Assert.Equal(9, first.FontId);
        Assert.Equal("Futura", first.Name);
        Assert.True(first.Bold);
        Assert.False(first.Italic);
        Assert.Equal("Futura Display", first.FontName);
        Assert.Equal("$MainFont", first.FontClass);
        Assert.Equal(2u, first.GlyphCount);
        Assert.Equal(new ushort[] { 65, 66 }, first.Codes);
        var second = layout.Fonts[1];
        Assert.Equal(12, second.FontId);
        Assert.Equal("Plain", second.Name);
        Assert.Null(second.Bold);
        Assert.Null(second.Italic);
        Assert.Null(second.FontName);
        Assert.Null(second.FontClass);
        Assert.Null(second.GlyphCount);
        Assert.Null(second.Codes);
    }

    [Fact]
    public void AMovieWithoutFontsGivesAnEmptyFontTable()
    {
        Assert.Empty(SwfLayoutConversion.ToMenuLayouts(Source, Movie([], TextWithClass(null))).Single().Fonts);
    }
}
}

namespace OpenCw.Ui.Tests
{

public class SwfBindingsTests
{
    [Fact]
    public void PlainTextStripsTagsAndEntities()
    {
        var t = new SwfLayoutTextRecord(null, 20, null, null, null, null, null, null, false, false, false, true, false, "",
            "<p align=\"left\"><font size=\"20\"><b>I&apos;m &amp; ok</b></font></p>", null);
        Assert.Equal("I'm & ok", SwfStage.PlainText(t));
        Assert.Equal("", SwfStage.PlainText(null));
    }

    [Fact]
    public void HudBindsMetersAndAmmo()
    {
        var s = new HudState();
        s.SetHealth(25, 100);
        s.SetActionPoints(40, 80);
        s.SetAmmo(7, 216);
        var b = HudArt.Build(s);
        Assert.Equal(0.25, b.FillX["LeftMeters_mc/HPMeter_mc/MeterBar_mc/MeterBarInternal_mc"], 3);
        Assert.Equal(0.5, b.FillRight["RightMeters_mc/ActionPointMeter_mc/MeterBar_mc/MeterBarInternal_mc"].Fraction, 3);
        Assert.Equal("007", b.Text["RightMeters_mc/AmmoCount_mc/ClipCount_tf"]);
        Assert.Equal("216", b.Text["RightMeters_mc/AmmoCount_mc/ReserveCount_tf"]);
        Assert.DoesNotContain("RightMeters_mc/AmmoCount_mc", b.Hide);
    }

    [Fact]
    public void HudHidesAmmoWithoutWeapon()
    {
        var s = new HudState();
        s.ClearAmmo();
        Assert.Contains("RightMeters_mc/AmmoCount_mc", HudArt.Build(s).Hide);
    }

    private sealed class NoLimbs : IPlayerStatusSource
    {
        public List<SpecialEntry> SpecialList { get; } = new();

        public List<OwnedPerk> PerkList { get; } = new();

        public string? PlayerName => "Name A";

        public double? Health => null;

        public double? MaxHealth => null;

        public double? PendingHealthGain => null;

        public double? Radiation => null;

        public IReadOnlyList<DamageTotal>? DamageTotals => null;

        public IReadOnlyList<DamageTotal>? ResistTotals => null;

        public AidSupply? Stimpak => null;

        public AidSupply? RadAway => null;

        public IReadOnlyList<EffectSource> Effects => Array.Empty<EffectSource>();

        public IReadOnlyList<SpecialEntry> Special => SpecialList;

        public IReadOnlyList<OwnedPerk> Perks => PerkList;

        public bool ReadOnly => false;

        public LimbCondition? Limb(LimbKind limb) => null;
    }

    private static StatusListView ViewOf(IPlayerStatusSource source) => new(new PlayerStatusModel(source));

    [Fact]
    public void PipboyShellBindsTheStatusStripFromTheFooterAndTheSubTabFromTheModel()
    {
        var sample = new SamplePlayerStatus();
        var view = ViewOf(sample);
        var b = PipboyArt.Shell(view, sample);
        var strip = "Menu_mc/BottomBar_mc/Info_mc/";
        Assert.Equal(PipBoyFooter.Segments(PipBoyTab.Stats, sample)[0], b.Text[strip + "HP_tf"]);
        Assert.Equal("HP  62/100", b.Text[strip + "HP_tf"]);
        Assert.Equal("LEVEL 7", b.Text[strip + "LVL_tf"]);
        Assert.Equal("AP  70/90", b.Text[strip + "AP_tf"]);
        Assert.Equal(0.5, b.FillX[strip + "XPMeter_mc/Fill_mc"], 3);
        Assert.Equal("STATUS", b.Text["Menu_mc/Header_mc/TabHeader_mc/AlphaHolder/Selected/textField_tf"]);
        view.SelectTab(1);
        Assert.Equal("SPECIAL", PipboyArt.Shell(view, sample).Text["Menu_mc/Header_mc/TabHeader_mc/AlphaHolder/Selected/textField_tf"]);
    }

    [Fact]
    public void PipboyShellHidesTheCarouselSlotsTheInventoryShellFills()
    {
        var sample = new SamplePlayerStatus();
        var b = PipboyArt.Shell(ViewOf(sample), sample);
        foreach (var slot in new[] { "RightOne", "LeftOne", "RightTwo", "LeftTwo" })
            Assert.Contains("Menu_mc/Header_mc/TabHeader_mc/AlphaHolder/" + slot, b.Hide);
        Assert.DoesNotContain("Menu_mc/Header_mc/TabHeader_mc/AlphaHolder/Selected", b.Hide);
    }

    [Fact]
    public void PipboyShellHidesTheExperienceMeterAndShowsDashesWithoutASource()
    {
        var b = PipboyArt.Shell(ViewOf(new NoLimbs()), null);
        Assert.Contains("Menu_mc/BottomBar_mc/Info_mc/XPMeter_mc", b.Hide);
        Assert.Empty(b.FillX);
        Assert.Equal(PipBoyFooter.Unknown, b.Text["Menu_mc/BottomBar_mc/Info_mc/HP_tf"]);
        Assert.Equal(PipBoyFooter.Unknown, b.Text["Menu_mc/BottomBar_mc/Info_mc/AP_tf"]);
    }

    sealed class NoLevel : IPipBoyStatusSource
    {
        public double? Health => 50;
        public double? MaxHealth => 100;
        public int? Level => null;
        public double? LevelProgress => 0.5;
        public double? ActionPoints => 10;
        public double? MaxActionPoints => 20;
        public double? CarryWeight => null;
        public double? CarryCapacity => null;
        public long? Caps => null;
        public System.DateTime? WorldTime => null;
        public string? Location => null;
    }

    [Fact]
    public void PipboyShellHidesTheExperienceMeterWhenTheLevelIsUnknown()
    {
        var b = PipboyArt.Shell(ViewOf(new SamplePlayerStatus()), new NoLevel());
        Assert.Contains("Menu_mc/BottomBar_mc/Info_mc/XPMeter_mc", b.Hide);
        Assert.Empty(b.FillX);
    }

    [Fact]
    public void StatusRowsAreDrawnOnlyForLimbsTorsoAndEffects()
    {
        Assert.True(PipboyArt.IsDrawnRow(StatusSubTab.Status, PlayerStatusModel.TorsoKey));
        Assert.True(PipboyArt.IsDrawnRow(StatusSubTab.Status, PlayerStatusModel.LimbKey(LimbKind.Head)));
        Assert.True(PipboyArt.IsDrawnRow(StatusSubTab.Status, "effects"));
        foreach (var key in new[] { "radiation", "damage", "resist", "aid:stimpak", "aid:radaway", null })
            Assert.False(PipboyArt.IsDrawnRow(StatusSubTab.Status, key));
        Assert.True(PipboyArt.IsDrawnRow(StatusSubTab.Special, "special:strength"));
    }

    [Fact]
    public void EveryStatusRowOfTheSampleIsEitherDrawnOrUndrawnAsExpected()
    {
        var status = new PlayerStatusModel(new SamplePlayerStatus());
        var keys = status.View.Visible.Select(row => row.Key).ToList();
        Assert.Contains(keys, key => !PipboyArt.IsDrawnRow(StatusSubTab.Status, key));
        Assert.Contains(keys, key => PipboyArt.IsDrawnRow(StatusSubTab.Status, key));
    }

    [Fact]
    public void PipboyShellHidesThePlaceholderTriggerHints()
    {
        var b = PipboyArt.Shell(ViewOf(new SamplePlayerStatus()), null);
        Assert.Contains("Menu_mc/Header_mc/LeftTriggerButton_mc", b.Hide);
        Assert.Contains("Menu_mc/Header_mc/RightTriggerButton_mc", b.Hide);
    }

    [Fact]
    public void PipboyStatusPageFillsEachLimbMeterFromItsOwnCondition()
    {
        var b = PipboyArt.StatsPage(ViewOf(new SamplePlayerStatus()));
        Assert.Equal("Character A", b.Text["StatusTab_mc/Name_tf"]);
        Assert.Equal(1.0, b.FillX["StatusTab_mc/Head_Meter/Fill_mc"], 3);
        Assert.Equal(1.0, b.FillX["StatusTab_mc/LArm_Meter/Fill_mc"], 3);
        Assert.Equal(0.55, b.FillX["StatusTab_mc/RArm_Meter/Fill_mc"], 3);
        Assert.Equal(0.0, b.FillX["StatusTab_mc/LLeg_Meter/Fill_mc"], 3);
        Assert.Equal(1.0, b.FillX["StatusTab_mc/RLeg_Meter/Fill_mc"], 3);
        Assert.Equal(0.62, b.FillX["StatusTab_mc/Torso_Meter/Fill_mc"], 3);
        Assert.Equal(0.82, b.FillX["StatusTab_mc/Torso_Meter/GhostFill_mc"], 3);
        Assert.Contains("SPECIALTab_mc", b.Hide);
        Assert.Contains("PerksTab_mc", b.Hide);
        Assert.DoesNotContain("StatusTab_mc", b.Hide);
        Assert.Empty(b.Lists);
    }

    [Fact]
    public void PipboyStatusPageHidesMetersWithoutLimbData()
    {
        var b = PipboyArt.StatsPage(ViewOf(new NoLimbs()));
        foreach (var meter in new[] { "Head", "LArm", "RArm", "LLeg", "RLeg", "Torso" })
            Assert.Contains("StatusTab_mc/" + meter + "_Meter", b.Hide);
        Assert.Contains("StatusTab_mc/DMGWidget_mc", b.Hide);
        Assert.Contains("StatusTab_mc/DRWidget_mc", b.Hide);
        Assert.Empty(b.FillX);
    }

    [Fact]
    public void PipboyStatusPageBindsDamageResistAndSideRowsToSwfSprites()
    {
        var sample = new SamplePlayerStatus();
        var view = ViewOf(sample);
        var b = PipboyArt.StatsPage(view);
        Assert.Contains("StatusTab_mc/DMGWidget_mc", b.Show);
        Assert.Contains("StatusTab_mc/DRWidget_mc", b.Show);
        Assert.Contains(b.Sprites, s => s.Parent == "StatusTab_mc/DMGWidget_mc" && s.Label is { Text.Length: > 0 });
        Assert.Contains(b.Sprites, s => s.Parent == "StatusTab_mc/DRWidget_mc" && s.Label is { Text.Length: > 0 });
        Assert.Contains(b.Sprites, s => s.Parent == "StatusTab_mc" && s.Label is { Text: var t } && t.Contains("Radiation", StringComparison.Ordinal));
        Assert.Contains(b.Sprites, s => s.Parent == "StatusTab_mc" && s.Label is { Text: var t } && t.Contains("USE ITEM A (3)", StringComparison.Ordinal));
        Assert.Contains(b.Sprites, s => s.Parent == "StatusTab_mc" && s.Label is { Text: "Show effects" });
    }

    [Fact]
    public void PipboyStatusPageListsActiveEffectsOnlyWhileTheyAreShown()
    {
        var view = ViewOf(new SamplePlayerStatus());
        Assert.Empty(PipboyArt.StatsPage(view).Lists);
        Assert.True(view.Status.ToggleEffects());
        var rows = PipboyArt.StatsPage(view).Lists["StatusTab_mc/ActiveEffects_mc"];
        Assert.Equal(view.Status.EffectLines, rows.Select(r => r.Text));
    }

    [Fact]
    public void PipboySpecialPageListsRowsMarksTheCursorAndDescribesTheSelection()
    {
        var source = new NoLimbs();
        source.SpecialList.Add(new SpecialEntry("a", "Name A", 6, 1, "Text A"));
        source.SpecialList.Add(new SpecialEntry("b", "Name B", 4, 0, "Text B"));
        var view = ViewOf(source);
        view.SelectTab(1);
        view.Select(1);
        var b = PipboyArt.StatsPage(view);
        var rows = b.Lists["SPECIALTab_mc/List_mc"];
        Assert.Equal(new[] { "Name A  +6", "Name B  4" }, rows.Select(r => r.Text));
        Assert.Equal(new[] { false, true }, rows.Select(r => r.Selected));
        Assert.Equal("Text B", b.Text["SPECIALTab_mc/Description_tf"]);
        Assert.Contains("StatusTab_mc", b.Hide);
        Assert.Contains("PerksTab_mc", b.Hide);
        Assert.DoesNotContain("SPECIALTab_mc", b.Hide);
    }

    [Fact]
    public void PipboyPerksPageShowsTheRankLineAndTheEmptyMessage()
    {
        var source = new NoLimbs();
        var view = ViewOf(source);
        view.SelectTab(2);
        Assert.Equal("NO PERKS", PipboyArt.StatsPage(view).Text["PerksTab_mc/Description_tf"]);
        Assert.Empty(PipboyArt.StatsPage(view).Lists["PerksTab_mc/List_mc"]);

        var owned = new NoLimbs();
        owned.PerkList.Add(new OwnedPerk("p", "Perk A", 2, new[] { "Text one", "Text two", "Text three" }));
        var perks = ViewOf(owned);
        perks.SelectTab(2);
        var b = PipboyArt.StatsPage(perks);
        Assert.Equal("RANK 2 / 3\nText two", b.Text["PerksTab_mc/Description_tf"]);
        Assert.Equal("Perk A (2)", b.Lists["PerksTab_mc/List_mc"][0].Text);
        Assert.Contains("SPECIALTab_mc", b.Hide);
        Assert.Contains("StatusTab_mc", b.Hide);
        Assert.DoesNotContain("PerksTab_mc", b.Hide);
        Assert.Contains("PerksTab_mc", b.Show);
        Assert.Contains("PerksTab_mc/Description_tf", b.Show);
        Assert.False(b.Text.ContainsKey("SPECIALTab_mc/Description_tf"));
    }

    [Theory]
    [InlineData(StatusSubTab.Special, "special:Strength", "Strength")]
    [InlineData(StatusSubTab.Special, "special:luck", "Luck")]
    [InlineData(StatusSubTab.Special, "special:Unknown", null)]
    [InlineData(StatusSubTab.Special, null, null)]
    [InlineData(StatusSubTab.Perks, "special:Strength", null)]
    [InlineData(StatusSubTab.Special, "perk:Strength", null)]
    public void PipboySpecialFigureFollowsTheSelectedSpecialRowOnly(StatusSubTab sub, string? key, string? expected)
    {
        Assert.Equal(expected, PipboyArt.SpecialFigureFor(sub, key));
    }

    [Theory]
    [InlineData(false, (ushort)1, false)]
    [InlineData(false, (ushort)0, false)]
    [InlineData(false, null, false)]
    [InlineData(true, null, false)]
    [InlineData(true, (ushort)0, true)]
    [InlineData(true, (ushort)1, true)]
    public void ShouldFlagMorphFailureOnlyFlagsMorphCharactersWithRatio(bool isMorph, ushort? ratio, bool expected)
    {
        Assert.Equal(expected, SwfStage.ShouldFlagMorphFailure(isMorph, ratio));
    }

    [Fact]
    public void PipboySpecialFigureEntriesPointAtTheVaultBoyFolder()
    {
        Assert.Equal(7, PipboyArt.SpecialFigures.Length);
        Assert.Equal("Interface/Components/VaultBoys/SPECIAL/Luck.swf", PipboyArt.SpecialFigure("Luck"));
    }

    sealed class StepSource : IPlayerStatusSource
    {
        public bool Torso { get; init; } = true;

        public bool Effect { get; init; }

        public string? PlayerName => "Name A";

        public double? Health => Torso ? 50 : null;

        public double? MaxHealth => Torso ? 100 : null;

        public double? PendingHealthGain => null;

        public double? Radiation => Torso ? null : 0.5;

        public IReadOnlyList<DamageTotal>? DamageTotals => null;

        public IReadOnlyList<DamageTotal>? ResistTotals => null;

        public AidSupply? Stimpak => Torso ? new AidSupply("Item A", 1) : null;

        public AidSupply? RadAway => null;

        public IReadOnlyList<EffectSource> Effects => Effect
            ? new[] { new EffectSource(1, "Source A", new[] { new EffectLine("Effect 1", 2) }) }
            : Array.Empty<EffectSource>();

        public IReadOnlyList<SpecialEntry> Special => Array.Empty<SpecialEntry>();

        public IReadOnlyList<OwnedPerk> Perks => Array.Empty<OwnedPerk>();

        public bool ReadOnly => false;

        public LimbCondition? Limb(LimbKind limb) => null;
    }

    [Fact]
    public void StepDownAtTheEndWithTrailingUndrawnRowsStaysOnTheLastDrawnRow()
    {
        var view = ViewOf(new StepSource());
        Assert.Equal(PlayerStatusModel.TorsoKey, view.Status.CurrentKey);
        Assert.False(PipboyArt.Step(view, MenuInputAction.Down));
        Assert.Equal(PlayerStatusModel.TorsoKey, view.Status.CurrentKey);
    }

    [Fact]
    public void StepUpAtTheTopStaysPut()
    {
        var view = ViewOf(new StepSource());
        PipboyArt.Step(view, MenuInputAction.Up);
        Assert.Equal(PlayerStatusModel.TorsoKey, view.Status.CurrentKey);
    }

    [Fact]
    public void StepSkipsUndrawnRowsToReachTheEffectsRow()
    {
        var view = ViewOf(new StepSource { Effect = true });
        Assert.True(PipboyArt.Step(view, MenuInputAction.Down));
        Assert.Equal("effects", view.Status.CurrentKey);
        PipboyArt.Step(view, MenuInputAction.Down);
        Assert.Equal("effects", view.Status.CurrentKey);
        Assert.True(PipboyArt.Step(view, MenuInputAction.Up));
        Assert.Equal(PlayerStatusModel.TorsoKey, view.Status.CurrentKey);
    }

    [Fact]
    public void SelectFirstDrawnMovesOffAnUndrawnFirstRow()
    {
        var view = ViewOf(new StepSource { Torso = false, Effect = true });
        Assert.Equal("radiation", view.Status.CurrentKey);
        PipboyArt.SelectFirstDrawn(view);
        Assert.Equal("effects", view.Status.CurrentKey);
    }

    [Fact]
    public void SelectFirstDrawnLeavesTheCursorWhenNoRowIsDrawn()
    {
        var view = ViewOf(new StepSource { Torso = false });
        PipboyArt.SelectFirstDrawn(view);
        Assert.Equal("radiation", view.Status.CurrentKey);
    }

    [Fact]
    public void BarterTakesItsPlayerListHeaderFromTheRules()
    {
        var rules = new BarterControllerTests.FakeRules();
        var b = BarterArt.Build(new BarterController(rules), rules);
        Assert.Equal("Your stuff", b.Text["FilterHolder_mc/Menu_mc/PlayerInventory_mc/PlayerListHeader/textField"]);
    }

    private const string Menu = "FilterHolder_mc/Menu_mc/";

    private static List<SwfListRow> Rows(int count, int selected) =>
        Enumerable.Range(0, count).Select(i => new SwfListRow("r" + i, i == selected)).ToList();

    [Fact]
    public void WindowShowsEveryRowWhenTheyFit()
    {
        var w = SwfBindings.Window(Rows(SwfBindings.ListRows, 0));
        Assert.Equal(SwfBindings.ListRows, w.Rows.Count);
        Assert.False(w.MoreAbove);
        Assert.False(w.MoreBelow);
    }

    [Fact]
    public void WindowScrollsToKeepTheSelectionVisible()
    {
        var top = SwfBindings.Window(Rows(20, 0));
        Assert.Equal("r0", top.Rows[0].Text);
        Assert.True(top.MoreBelow);
        Assert.False(top.MoreAbove);

        var end = SwfBindings.Window(Rows(20, 19));
        Assert.Equal("r19", end.Rows[^1].Text);
        Assert.Equal(SwfBindings.ListRows, end.Rows.Count);
        Assert.True(end.MoreAbove);
        Assert.False(end.MoreBelow);
        Assert.Single(end.Rows, r => r.Selected);
    }

    [Fact]
    public void BarterBindsEveryStackAndMarksOneSelectedRow()
    {
        var rules = new SampleBarter();
        var b = BarterArt.Build(new BarterController(rules), rules);
        var player = b.Lists[Menu + "PlayerInventory_mc/PlayerListHeader"];
        var vendor = b.Lists[Menu + "ContainerInventory_mc/ContainerListHeader"];
        Assert.True(rules.PlayerStacks.Count > SwfBindings.ListRows);
        Assert.Equal(SwfBindings.ListRows, player.Count);
        Assert.Equal(rules.VendorStacks.Count, vendor.Count);
        Assert.Equal(1, player.Concat(vendor).Count(r => r.Selected));
    }

    [Fact]
    public void BarterShowsScrollChevronsOnlyWhereRowsOverflow()
    {
        var rules = new SampleBarter();
        var b = BarterArt.Build(new BarterController(rules), rules);
        Assert.DoesNotContain(Menu + "PlayerInventory_mc/PlayerList_mc/ScrollDown", b.Hide);
        Assert.Contains(Menu + "PlayerInventory_mc/PlayerList_mc/ScrollUp", b.Hide);
        Assert.Contains(Menu + "ContainerList_mc/ScrollDown", b.Hide);
        Assert.Contains(Menu + "ContainerList_mc/ScrollUp", b.Hide);
    }

    [Theory]
    [InlineData("PlayerInventory_mc/PlayerSwitchButton_tf")]
    [InlineData("ContainerInventory_mc/ContainerSwitchButton_tf")]
    [InlineData("PlayerInventory_mc/LeftHitBox_tf")]
    [InlineData("ContainerInventory_mc/RightHitBox_tf")]
    public void BarterHidesTemplateButtonPromptFields(string path)
    {
        var rules = new SampleBarter();
        Assert.Contains(Menu + path, BarterArt.Build(new BarterController(rules), rules).Hide);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    [InlineData(110)]
    [InlineData(221)]
    [InlineData(500)]
    public void HeaderArrowClearsTheTextByTheGap(double textWidth)
    {
        const double textX = 19, field = 221;
        var arrow = SwfBindings.HeaderArrowX(textX, textWidth, field);
        Assert.True(arrow >= textX + Math.Min(textWidth, field) + SwfBindings.HeaderArrowGap);
        Assert.True(arrow <= textX + field + SwfBindings.HeaderArrowGap);
    }

    [Fact]
    public void HeaderArrowFollowsTheTextWidth()
    {
        Assert.True(SwfBindings.HeaderArrowX(19, 140, 221) > SwfBindings.HeaderArrowX(19, 90, 221));
    }

    [Fact]
    public void BarterPlacesArrowsOnBothListHeaders()
    {
        var rules = new SampleBarter();
        var b = BarterArt.Build(new BarterController(rules), rules);
        Assert.Contains(Menu + "PlayerInventory_mc/PlayerListHeader", b.Headers);
        Assert.Contains(Menu + "ContainerInventory_mc/ContainerListHeader", b.Headers);
        foreach (var h in b.Headers)
            Assert.True(b.Text.ContainsKey(h + SwfBindings.HeaderText));
    }
}

public sealed class SwfConversionCacheTests
{
    [Theory]
    [InlineData("v7", "v8")]
    [InlineData("v7", "v7b")]
    public void BumpingTheConverterVersionMovesTheCachePathSoStaleScenesAreReconverted(string stale, string current)
    {
        const string commit = "0123456789abcdef0123";
        var before = SwfConversionCache.Path("Interface/SPECIALMenu.swf", stale, commit, "1f2", "");
        Assert.Equal(before, SwfConversionCache.Path("Interface/SPECIALMenu.swf", stale, commit, "1f2", ""));
        Assert.NotEqual(before, SwfConversionCache.Path("Interface/SPECIALMenu.swf", current, commit, "1f2", ""));
        Assert.Contains("-" + SwfConversionCache.ConverterVersion + "-", SwfConversionCache.Path("Interface/SPECIALMenu.swf", SwfConversionCache.ConverterVersion, commit, "1f2", ""));
    }

    [Fact]
    public void TheLooseModKeyIsEmptyWithoutModsAndChangesWithAnyModFileIdentity()
    {
        var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var mod = ("C:/Data/Interface/HUDMenu.swf", 100UL, stamp);
        Assert.Equal("", SwfConversionCache.LooseKey([]));
        var key = SwfConversionCache.LooseKey([mod]);
        Assert.Matches("^-m[0-9A-F]{8}$", key);
        Assert.Equal(key, SwfConversionCache.LooseKey([mod]));
        Assert.NotEqual(key, SwfConversionCache.LooseKey([mod with { Item2 = 101UL }]));
        Assert.NotEqual(key, SwfConversionCache.LooseKey([mod with { Item3 = stamp.AddSeconds(1) }]));
    }

    [Theory]
    [InlineData("M10-10L20 0")]
    [InlineData("M100 100L120 110")]
    public void StrokedPathsRescaleEveryCoordinate(string data)
    {
        var svg = $"<svg viewBox=\"0 0 10 10\" width=\"10\" height=\"10\"><path fill=\"none\" stroke-width=\"1\" d=\"{data}\"/></svg>";
        var (scaled, rescaled) = SwfSvgPadding.RescaleStroked(svg, 3f, 1f);
        Assert.True(rescaled);
        Assert.Contains(data == "M10-10L20 0" ? "d=\"M30 -10L60 0\"" : "d=\"M300 100L360 110\"", scaled);
    }

    [Theory]
    [InlineData("M100 100l10 10")]
    [InlineData("M0 0H20")]
    [InlineData("M0 0L1e 10")]
    [InlineData("M0 0L1e999 10")]
    public void StrokedPathsTheBoundsCannotFollowStayUnscaled(string data)
    {
        var svg = $"<svg viewBox=\"0 0 10 10\" width=\"10\" height=\"10\"><path fill=\"none\" stroke-width=\"1\" d=\"{data}\"/></svg>";
        Assert.Equal((svg, false), SwfSvgPadding.RescaleStroked(svg, 3f, 1f));
    }

    [Fact]
    public void SvgPaddingExpandsFractionalViewBoxToIntegerDimensionsWithoutShiftingGeometry()
    {
        const string spinner = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"-197.8 -77.85 395.6 155.7\" width=\"395.6\" height=\"155.7\"><path d=\"M0 0\"/></svg>";
        var padded = SwfSvgPadding.Pad(spinner);
        Assert.True(padded.Padded);
        Assert.Equal(-199.8f, padded.OriginX, 3);
        Assert.Equal(-79.85f, padded.OriginY, 3);
        Assert.Equal(395.6f, padded.OriginalWidth, 3);
        Assert.Equal(155.7f, padded.OriginalHeight, 3);
        Assert.Equal(2f, padded.Pad);
        Assert.Contains("viewBox=\"-199.8 -79.85 400 160\"", padded.Svg);
        Assert.Contains("width=\"400\"", padded.Svg);
        Assert.Contains("height=\"160\"", padded.Svg);

        const string meter = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"-1.3 -1.3 202.6 27.6\" width=\"202.6\" height=\"27.6\"><path d=\"M0 0\"/></svg>";
        var paddedMeter = SwfSvgPadding.Pad(meter);
        Assert.True(paddedMeter.Padded);
        Assert.Equal(-3.3f, paddedMeter.OriginX, 3);
        Assert.Equal(-3.3f, paddedMeter.OriginY, 3);
        Assert.Contains("viewBox=\"-3.3 -3.3 207 32\"", paddedMeter.Svg);
        Assert.Contains("width=\"207\"", paddedMeter.Svg);
        Assert.Contains("height=\"32\"", paddedMeter.Svg);
    }

    [Fact]
    public void SvgPaddingLeavesInputUnchangedWhenViewBoxIsMissing()
    {
        const string raw = "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"10\" height=\"10\"/></svg>";
        var result = SwfSvgPadding.Pad(raw);
        Assert.False(result.Padded);
        Assert.Equal(raw, result.Svg);
    }

    [Fact]
    public void TheIntegrityCheckFailsPlainlyWhenFontsAreMissingOrUndecodable()
    {
        Assert.StartsWith("failed to decode (InvalidDataException: no glyph fonts", SwfIntegrity.DecodeFailed(new InvalidDataException("no glyph fonts")));
        Assert.Null(SwfIntegrity.Failure("Interface/SPECIALMenu.swf", null));
        var failure = SwfIntegrity.Failure("Interface/SPECIALMenu.swf", "is missing")!;
        Assert.Contains("Interface/SPECIALMenu.swf", failure);
        Assert.Contains("fonts_en.swf is missing", failure);
    }
}

public sealed class SwfFontSourceTests
{
    public sealed record FakeMetrics(IReadOnlyList<double> Advances);

    public sealed class FakeFile
    {
        public List<int> TtfCalls { get; } = new();

        public byte[] FontTtf(int tagIndex)
        {
            TtfCalls.Add(tagIndex);
            return new byte[16].Select((_, i) => (byte)(tagIndex + i)).ToArray();
        }

        public FakeMetrics FontMetrics(int tagIndex) => new([0.5, 0.25, 0.75]);
    }

    public sealed class FailingFile
    {
        public int Calls { get; private set; }

        public byte[] FontTtf(int tagIndex)
        {
            Calls++;
            throw new RadicleException(default, "no such font");
        }

        public FakeMetrics FontMetrics(int tagIndex)
        {
            Calls++;
            throw new RadicleException(default, "no such font");
        }
    }

    public sealed class DeadFile
    {
        public int Calls { get; private set; }

        public byte[] FontTtf(int tagIndex)
        {
            Calls++;
            throw new EntryPointNotFoundException();
        }
    }

    private sealed class Source(string known, byte[]? bytes) : ISwfFontSource
    {
        public List<string> Asked { get; } = new();

        public byte[]? Ttf(string fontClass)
        {
            Asked.Add(fontClass);
            return fontClass == known ? bytes : null;
        }

        public SwfFontMetrics? Metrics(string fontClass) => null;
    }

    private static readonly byte[] Sfnt = new byte[16];

    private static SwfFontLocation? Locate(string cls) => cls == "$MAIN_Font" ? new SwfFontLocation(7, 20480, 16384, ['A', 'B', 'V']) : null;

    [Fact]
    public void Without_a_source_the_resolver_returns_nothing_so_the_stand_in_stays()
    {
        Assert.Null(SwfFontResolver.Ttf(null, "$MAIN_Font", false));
    }

    [Fact]
    public void The_resolver_prefers_the_label_class_then_the_weight_default()
    {
        var own = new Source("$Other", Sfnt);
        Assert.Same(Sfnt, SwfFontResolver.Ttf(own, "$Other", false));
        Assert.Equal(["$Other"], own.Asked);

        var weight = new Source(SwfFontResolver.Bold, Sfnt);
        Assert.Same(Sfnt, SwfFontResolver.Ttf(weight, "", true));
        Assert.Same(Sfnt, SwfFontResolver.Ttf(weight, "$Unknown", true));
        Assert.Null(SwfFontResolver.Ttf(weight, "", false));
        Assert.Equal([SwfFontResolver.Bold, "$Unknown", SwfFontResolver.Bold, SwfFontResolver.Regular], weight.Asked);
    }

    [Fact]
    public void A_throwing_source_means_no_exported_font()
    {
        Assert.Null(SwfFontResolver.Ttf(new ReflectedFontSource(new DeadFile(), Locate), "$MAIN_Font", false));
        Assert.Null(SwfFontResolver.Ttf(new Throwing(), "$MAIN_Font", false));
    }

    private sealed class Throwing : ISwfFontSource
    {
        public byte[]? Ttf(string fontClass) => throw new InvalidOperationException();

        public SwfFontMetrics? Metrics(string fontClass) => throw new InvalidOperationException();
    }

    [Fact]
    public void The_reflected_source_reads_the_sfnt_of_the_located_tag_once()
    {
        var file = new FakeFile();
        var source = new ReflectedFontSource(file, Locate);
        var first = source.Ttf("$MAIN_Font");
        Assert.NotNull(first);
        Assert.Equal(7, first![0]);
        Assert.Same(first, source.Ttf("$MAIN_Font"));
        Assert.Equal([7], file.TtfCalls);
        Assert.Null(source.Ttf("$Missing"));
        Assert.Equal([7], file.TtfCalls);
    }

    [Fact]
    public void The_reflected_source_maps_advances_by_code()
    {
        var source = new ReflectedFontSource(new FakeFile(), Locate);
        var metrics = source.Metrics("$MAIN_Font")!;
        Assert.Equal(20480, metrics.UnitsPerEm);
        Assert.Equal(0.5, metrics.Advances['A']);
        Assert.Equal(0.75, metrics.Advances['V']);
        Assert.Null(source.Metrics("$Missing"));
    }

    [Fact]
    public void A_radicle_error_means_unavailable_is_cached_and_keeps_the_source_alive()
    {
        var file = new FailingFile();
        var source = new ReflectedFontSource(file, Locate);
        Assert.Null(source.Ttf("$MAIN_Font"));
        Assert.Null(source.Ttf("$MAIN_Font"));
        Assert.Null(source.Metrics("$MAIN_Font"));
        Assert.Null(source.Metrics("$MAIN_Font"));
        Assert.Equal(2, file.Calls);
        Assert.True(source.HasTtf);
    }

    [Fact]
    public void A_failing_locate_is_unavailable_not_an_exception()
    {
        var source = new ReflectedFontSource(new FakeFile(), _ => throw new InvalidOperationException());
        Assert.Null(source.Ttf("$MAIN_Font"));
        Assert.Null(source.Metrics("$MAIN_Font"));
    }

    [Fact]
    public void The_reflection_names_match_the_radicle_request()
    {
        Assert.Equal("FontTtf", ReflectedFontSource.TtfMethod);
        Assert.Equal("FontMetrics", ReflectedFontSource.MetricsMethod);
        Assert.Equal("Advances", ReflectedFontSource.AdvancesProperty);
    }

    [Fact]
    public void The_pinned_binding_has_the_font_export_the_source_reflects_on()
    {
        Assert.True(ReflectedFontSource.BindingHasTtf);
        Assert.Equal(typeof(byte[]), typeof(SwfFile).GetMethod(ReflectedFontSource.TtfMethod, [typeof(int)])!.ReturnType);
        var metrics = typeof(SwfFile).GetMethod(ReflectedFontSource.MetricsMethod, [typeof(int)]);
        Assert.NotNull(metrics);
        Assert.NotNull(metrics!.ReturnType.GetProperty(ReflectedFontSource.AdvancesProperty));
    }

    [Fact]
    public void A_file_without_the_methods_is_unavailable_and_never_throws()
    {
        var source = new ReflectedFontSource(new object(), Locate);
        Assert.False(source.HasTtf);
        Assert.False(source.HasMetrics);
        Assert.Null(source.Ttf("$MAIN_Font"));
        Assert.Null(source.Metrics("$MAIN_Font"));
    }

    [Fact]
    public void A_missing_native_entry_point_disables_the_source_after_the_first_call()
    {
        var file = new DeadFile();
        var source = new ReflectedFontSource(file, Locate);
        Assert.True(source.HasTtf);
        Assert.Null(source.Ttf("$MAIN_Font"));
        Assert.False(source.HasTtf);
        Assert.Null(source.Ttf("$MAIN_Font"));
        Assert.Equal(1, file.Calls);
    }

    [Fact]
    public void The_glyph_advance_is_the_font_advance_when_known_and_the_outline_estimate_otherwise()
    {
        var commands = new List<SwfShapeCommandRecord>
        {
            new(SwfShapeCommandKind.Move, 0, 0, 0, 0, 0, 0, 0),
            new(SwfShapeCommandKind.StraightEdge, 2048, 0, 0, 0, 0, 0, 0),
            new(SwfShapeCommandKind.StraightEdge, 0, 2048, 0, 0, 0, 0, 0),
        };
        Assert.Equal(2, SwfFontOutlines.Outline(commands, 20480, 0, 20)!.Advance);
        Assert.Equal(13, SwfFontOutlines.Outline(commands, 20480, 0, 20, 0.65)!.Advance, 9);
    }

    [Fact]
    public void The_compass_marker_frames_follow_the_movie_frame_labels()
    {
        Assert.Equal(0, HudCompassArt.MarkerFrame(CompassMarkerKind.Objective));
        Assert.Equal(1, HudCompassArt.MarkerFrame(CompassMarkerKind.QuestDoor));
        Assert.Equal(1, HudCompassArt.MarkerFrame(CompassMarkerKind.LocationUndiscovered));
        Assert.Equal(2, HudCompassArt.MarkerFrame(CompassMarkerKind.Custom));
        Assert.Equal(3, HudCompassArt.MarkerFrame(CompassMarkerKind.Friendly));
        Assert.Equal(5, HudCompassArt.MarkerFrame(CompassMarkerKind.Hostile));
        var markerTemplates = HudCompassArt.Templates().Where(t => t.Name != HudCompassArt.DirectionTemplate).ToList();
        var keys = markerTemplates.Select(t => (t.Symbol, t.Frame)).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(markerTemplates.Where(t => t.Symbol == HudCompassArt.LocationSymbol), t => Assert.InRange(t.Frame, 0, 1));
        Assert.All(markerTemplates.Where(t => t.Symbol == HudCompassArt.MarkerSymbol), t => Assert.InRange(t.Frame, 0, 6));
        Assert.Equal(HudCompassArt.LocationSymbol, HudCompassArt.Templates().Single(t => t.Name == HudCompassArt.MarkerTemplate(CompassMarkerKind.Location)).Symbol);
    }

    [Fact]
    public void The_default_hud_colour_is_the_exe_initial_value()
    {
        Assert.Equal(HudColor.FromBytes(18, 255, 21), HudColor.Default);
    }

    [Theory]
    [InlineData("$REGISTRATION FORM", "Registration Form")]
    [InlineData("$points available", "points available")]
    [InlineData("$NO_SUCH_KEY", "NO SUCH KEY")]
    [InlineData("Nate", "Nate")]
    [InlineData("$Back", "Back")]
    [InlineData("$BACK", "BACK")]
    public void Dollar_keys_resolve_from_the_translate_table_and_fall_back_to_the_cleaned_key(string text, string expected)
    {
        var table = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("$REGISTRATION FORM\tRegistration Form\r\n$POINTS AVAILABLE\tpoints available\r\n$BACK\tBACK\r\n$Back\tBack\r\nnote without key\r\n")).ToArray();
        Assert.Equal(expected, SwfTranslations.Parse(table).Resolve(text));
        Assert.Equal(SwfBindings.Clean(text), SwfTranslations.Empty.Resolve(text));
    }
}
}
