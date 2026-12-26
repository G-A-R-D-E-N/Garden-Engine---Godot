using GameDataGuard;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace GuardTools.Tests;

public class GameDataGuardTests
{
    [Fact]
    public void SelfTestPasses() => Checks.Run();

    [Theory]
    [InlineData("Data/Fallout4 - Interface.ba2")]
    [InlineData("opencw/ui/Menu.swf")]
    [InlineData("opencw/meshes/Door.NIF")]
    [InlineData("opencw/textures/Wall.dds")]
    public void TrackedGameFileIsReported(string path)
    {
        Assert.Equal("game data file type: " + path, Assert.Single(Scan((path, "placeholder"))));
    }

    [Fact]
    public void TrackedGameHeaderIsReported()
    {
        Assert.Equal("game data header BTDX: data.bin", Assert.Single(Scan(("data.bin", "BTDX0000"))));
    }

    [Theory]
    [InlineData("opencw/.garden-cache/layout.json")]
    [InlineData("opencw/ui-layout-cache/layouts.json")]
    [InlineData("opencw/Converted/UI/Animations/Fixture/animation.json")]
    public void TrackedRuntimeCacheIsReported(string path)
    {
        Assert.Equal("local runtime cache path: " + path, Assert.Single(Scan((path, "{}"))));
    }

    [Theory]
    [InlineData("tools/SwfTools/SwfTools.csproj")]
    [InlineData("opencw/scenes/UiArtTab.tscn")]
    [InlineData("opencw/scripts/UI/ui_art_tab.cs")]
    public void TrackedUiArtworkConverterIsReported(string path)
    {
        Assert.Equal("UI artwork converter path: " + path, Assert.Single(Scan((path, "placeholder"))));
    }

    [Fact]
    public void TrackedLayoutTableIsReported()
    {
        Assert.Equal("layout table: opencw/layout.json", Assert.Single(Scan(("opencw/layout.json", Rows(25, i => $"  \"x\": {i}, \"y\": {i},\n")))));
    }

    [Fact]
    public void TrackedStringsDumpIsReported()
    {
        Assert.Equal("strings dump: opencw/strings.txt", Assert.Single(Scan(("opencw/strings.txt", Rows(25, i => $"$KEY_{i}\tText {i}\n")))));
    }

    [Fact]
    public void SmallTablesAndCodeAreNotReported()
    {
        Assert.Empty(Scan(
            ("opencw/small.json", Rows(3, i => $"  \"x\": {i}, \"y\": {i},\n")),
            ("opencw/scripts/UI/Layout.cs", Rows(25, i => $"    new({i}, {i}),\n")),
            ("src/Main.cs", "class Main {}")));
    }

    [Theory]
    [InlineData("opencw/.garden-cache/a.svg", "local runtime cache path")]
    [InlineData("opencw\\ui-layout-cache\\a.json", "local runtime cache path")]
    [InlineData("opencw/Converted/UI/a.json", "local runtime cache path")]
    [InlineData("a/.GARDEN-CACHE", "local runtime cache path")]
    [InlineData("tools/SwfTools/Program.cs", "UI artwork converter path")]
    [InlineData("bin/SwfTools.dll", "UI artwork converter path")]
    [InlineData("opencw/scenes/UiArtTab.tscn", "UI artwork converter path")]
    [InlineData("opencw/scripts/ui_art_converter.cs", "UI artwork converter path")]
    [InlineData("Interface/Translate_en.txt", "installed interface translation table")]
    [InlineData("data/TRANSLATE_fr.TXT", "installed interface translation table")]
    [InlineData("x/Interface.SWF", "game data file type")]
    [InlineData("sounds/a.WAV", "game data file type")]
    [InlineData("video/movie.webm", "game data file type")]
    [InlineData("a/b.strings", "game data file type")]
    public void PathProblemNamesTheRule(string path, string reason)
    {
        Assert.Equal(reason, Guard.PathProblem(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("///")]
    [InlineData("docs/Translate.txt")]
    [InlineData("opencw/scripts/UI/LocalArt.cs")]
    [InlineData("opencw/assets/UI/Fonts/RobotoCondensed-Bold.ttf")]
    [InlineData("notes/readme")]
    public void PathProblemAllowsOrdinaryFiles(string path)
    {
        Assert.Null(Guard.PathProblem(path));
    }

    [Theory]
    [InlineData("BTDX....", "game data header BTDX")]
    [InlineData("TES4....", "game data header TES4")]
    [InlineData("FWS\u000f..", "game data header FWS")]
    [InlineData("GFX.....", "game data header GFX")]
    [InlineData("DDS |...", "game data header DDS")]
    [InlineData("Gamebryo File Format, Version 20.2.0.7", "game data header Gamebryo File Format")]
    [InlineData("NetImmerse File Format", "game data header NetImmerse File Format")]
    [InlineData("OggS", "local sound data header")]
    [InlineData("RIFF0000WAVE", "local sound data header")]
    [InlineData("RIFF0000XWMA", "local sound data header")]
    public void HeadProblemNamesTheRule(string head, string reason)
    {
        Assert.Equal(reason, Guard.HeadProblem(System.Text.Encoding.Latin1.GetBytes(head)));
    }

    [Theory]
    [InlineData("RIFF0000WEBP")]
    [InlineData("RIFF0000WAV")]
    [InlineData("RIFF")]
    [InlineData("TES")]
    [InlineData("using System;")]
    [InlineData("")]
    public void HeadProblemAllowsOrdinaryAndShortHeads(string head)
    {
        Assert.Null(Guard.HeadProblem(System.Text.Encoding.Latin1.GetBytes(head)));
    }

    [Fact]
    public void TableProblemNeedsTwentyRowsOfOneKind()
    {
        Assert.Null(Guard.TableProblem(Rows(19, i => $"$KEY_{i}\tText\n")));
        Assert.Equal("strings dump", Guard.TableProblem(Rows(20, i => $"$KEY_{i}\tText\n")));
        Assert.Equal("strings dump", Guard.TableProblem(Rows(20, i => $"{i:X8}\tText\n")));
        Assert.Equal("strings dump", Guard.TableProblem(Rows(20, i => $"\"$KEY_{i}\":\"Text\",\n")));
        Assert.Null(Guard.TableProblem(Rows(19, i => $"  \"x\": {i}\n")));
        Assert.Equal("layout table", Guard.TableProblem(Rows(20, i => $"  \"x\": {i}\n")));
        Assert.Equal("layout table", Guard.TableProblem(Rows(20, i => $"scaley = {i}.5\n")));
    }

    [Fact]
    public void TableProblemRowKindsAreCountedSeparately()
    {
        string mixed = Rows(10, i => $"$KEY_{i}\tText\n") + Rows(10, i => $"  \"x\": {i}\n");
        Assert.Null(Guard.TableProblem(mixed));
    }

    [Fact]
    public void TableProblemIgnoresRowsThatAreNotTables()
    {
        Assert.Null(Guard.TableProblem(Rows(25, i => $"width: {i}px\n")));
        Assert.Null(Guard.TableProblem(Rows(25, i => $"$KEY_{i}\t\n")));
        Assert.Null(Guard.TableProblem(Rows(25, i => $"widthy: {i}\n")));
        Assert.Null(Guard.TableProblem(""));
    }

    private static string Rows(int count, Func<int, string> row) => string.Concat(Enumerable.Range(0, count).Select(row));

    private static List<string> Scan(params (string Name, string Text)[] files)
    {
        string root = Path.Combine(Path.GetTempPath(), "guard-tools-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            Git(root, "init", "-q");
            foreach ((string path, string text) in files)
            {
                string file = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
            }
            Git(root, "add", "-A", "-f");
            return Guard.Repo(root);
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    private static void Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C"); start.ArgumentList.Add(root);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd(); process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}

public sealed class GameDataGuardContainerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "guard-containers-" + Guid.NewGuid().ToString("N"));

    public GameDataGuardContainerTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    [Fact]
    public void PackedEntryContentIsInspected()
    {
        string pack = Save("export.pck", Pck(("res://data/a.bin", "BTDX0000"u8.ToArray(), 0), ("res://data/ok.bin", "plain bytes"u8.ToArray(), 0)));
        Assert.Equal("game data header BTDX: export.pck!res://data/a.bin", Assert.Single(Guard.Export(pack)));
    }

    [Fact]
    public void PackedTextTableIsInspected()
    {
        byte[] table = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 25).Select(i => $"$KEY_{i}\tText {i}\n")));
        string pack = Save("export.pck", Pck(("res://strings/en.txt", table, 0)));
        Assert.Equal("strings dump: export.pck!res://strings/en.txt", Assert.Single(Guard.Export(pack)));
    }

    [Theory]
    [InlineData("Game.exe")]
    [InlineData("libgame.dll")]
    [InlineData("libgame.so")]
    [InlineData("libgame.dylib")]
    [InlineData("Game.x86_64")]
    [InlineData("Game.arm64")]
    [InlineData("Game")]
    public void PackEmbeddedInEveryHostFormatIsInspected(string host)
    {
        byte[] pack = Pck((".garden-cache/UI/a.svg", [], 0));
        string path = Save(host, Embed(pack));
        Assert.Equal("local runtime cache path: " + host + "!.garden-cache/UI/a.svg", Assert.Single(Guard.Export(path)));
        Assert.Single(Guard.Export(Directory.GetParent(path)!.FullName));
    }

    [Theory]
    [InlineData(2u, 0u)]
    [InlineData(2u, 2u)]
    [InlineData(3u, 0u)]
    [InlineData(4u, 0u)]
    public void EmbeddedPackPayloadUsesTheFormatFileBase(uint version, uint flags)
    {
        ulong fileBase = version == 2 && (flags & 2) == 0 ? 4UL : 0UL;
        byte[] pack = Pck(version, flags, fileBase, ("res://data/a.bin", "BTDX0000safe"u8.ToArray(), 0));
        string path = Save("Game.exe", Embed(pack.Concat(new byte[4]).ToArray()));
        Assert.Equal("game data header BTDX: Game.exe!res://data/a.bin", Assert.Single(Guard.Export(path)));
    }

    [Fact]
    public void PackInsideZipIsInspected()
    {
        byte[] pack = Pck(("res://meshes/a.nif", [], 0));
        string zip = Save("release.zip", Zip(("game.pck", pack)));
        Assert.Equal("game data file type: release.zip!game.pck!res://meshes/a.nif", Assert.Single(Guard.Export(zip)));
    }

    [Fact]
    public void EmbeddedPackAndNestedZipInsideZipAreInspected()
    {
        byte[] inner = Zip(("deep/blob.dat", "TES4...."u8.ToArray()));
        string zip = Save("release.zip", Zip(("bin/Game.exe", Embed(Pck((".garden-cache/a", [], 0)))), ("more/extra.zip", inner)));
        var found = Guard.Export(zip);
        Assert.Equal(2, found.Count);
        Assert.Contains("local runtime cache path: release.zip!bin/Game.exe!.garden-cache/a", found);
        Assert.Contains("game data header TES4: release.zip!more/extra.zip!deep/blob.dat", found);
    }

    [Fact]
    public void ZipInsidePackIsInspected()
    {
        string pack = Save("export.pck", Pck(("res://bundle.zip", Zip(("a.ogg", [])), 0)));
        Assert.Equal("game data file type: export.pck!res://bundle.zip!a.ogg", Assert.Single(Guard.Export(pack)));
    }

    [Fact]
    public void CleanNestedContainersPass()
    {
        string zip = Save("release.zip", Zip(("game.pck", Pck(("res://scenes/main.tscn", "[gd_scene]"u8.ToArray(), 0))), ("notes.txt", "hello"u8.ToArray())));
        Assert.Empty(Guard.Export(zip));
    }

    [Fact]
    public void NestingBeyondTheLimitIsRefused()
    {
        byte[] data = "ok"u8.ToArray();
        for (int level = 0; level < 8; level++) data = Zip(("inner.zip", data));
        Assert.Throws<InvalidDataException>(() => Guard.Export(Save("deep.zip", data)));
    }

    [Theory]
    [InlineData(8L << 30, true, false)]
    [InlineData((8L << 30) + 1, true, true)]
    [InlineData((8L << 30) + 1, false, false)]
    public void SeekableNestedArchivesEnforceTheSizeLimitAndCloseRejectedStreams(long length, bool nested, bool rejected)
    {
        using var source = new ReportedLengthStream(length);
        if (rejected)
        {
            Assert.Contains("too large", Assert.Throws<InvalidDataException>(() => Guard.Seekable(source, "outer.pck!inner.zip", nested)).Message);
            Assert.True(source.Closed);
        }
        else
        {
            Assert.Same(source, Guard.Seekable(source, "archive.zip", nested));
            Assert.False(source.Closed);
        }
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(4u)]
    public void EncryptedOrDeltaEntryIsRefused(uint flags)
    {
        string pack = Save("export.pck", Pck(("res://a.bin", "BTDX0000"u8.ToArray(), flags)));
        Assert.Contains("cannot be inspected", Assert.Throws<InvalidDataException>(() => Guard.Export(pack)).Message);
    }

    [Fact]
    public void RemovalEntryIsSkipped()
    {
        string pack = Save("export.pck", Pck(("res://gone.bin", [], 2)));
        Assert.Empty(Guard.Export(pack));
    }

    [Fact]
    public void RemovalEntryWithForbiddenPathIsReported()
    {
        string pack = Save("export.pck", Pck(("res://gone.nif", [], 2)));
        Assert.Contains(Guard.Export(pack), problem => problem.Contains("game data file type") && problem.Contains("gone.nif"));
    }

    [Fact]
    public void EntryOutsideThePackIsRefused()
    {
        byte[] bytes = Pck(("res://a.bin", "BTDX0000"u8.ToArray(), 0));
        string pack = Save("export.pck", bytes[..^4]);
        Assert.Throws<InvalidDataException>(() => Guard.Export(pack));
    }

    [Fact]
    public void SparseBundleIsRefused()
    {
        byte[] bytes = Pck(("res://a.bin", [], 0));
        BitConverter.GetBytes(4u).CopyTo(bytes, 20);
        Assert.Contains("Sparse", Assert.Throws<InvalidDataException>(() => Guard.Export(Save("export.pck", bytes))).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepositoryScanReadsTheStagedBlobNotTheWorkingTree(bool deleteWorkingCopy)
    {
        string repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        string file = Path.Combine(repo, "data.bin");
        File.WriteAllBytes(file, "BTDX0000"u8.ToArray());
        Git(repo, "add", "-A");
        if (deleteWorkingCopy) File.Delete(file);
        else File.WriteAllBytes(file, "clean"u8.ToArray());
        Assert.Equal("game data header BTDX: data.bin", Assert.Single(Guard.Repo(repo)));
    }

    [Fact]
    public void RepositoryScanIgnoresUnstagedWorkingChanges()
    {
        string repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        string file = Path.Combine(repo, "data.bin");
        File.WriteAllBytes(file, "clean"u8.ToArray());
        Git(repo, "add", "-A");
        File.WriteAllBytes(file, "BTDX0000"u8.ToArray());
        Assert.Empty(Guard.Repo(repo));
    }

    private sealed class ReportedLengthStream(long length) : MemoryStream
    {
        public bool Closed { get; private set; }
        public override long Length => length;
        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    private string Save(string name, byte[] bytes)
    {
        string path = Path.Combine(root, "out", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Embed(byte[] pack) =>
        new byte[] { 77, 90, 0, 0 }.Concat(pack).Concat(BitConverter.GetBytes((ulong)pack.Length)).Concat("GDPC"u8.ToArray()).ToArray();

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach ((string name, byte[] data) in entries)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        return stream.ToArray();
    }

    private static byte[] Pck(params (string Path, byte[] Data, uint Flags)[] entries) => Pck(4, 0, 0, entries);

    private static byte[] Pck(uint version, uint flags, ulong fileBase, params (string Path, byte[] Data, uint Flags)[] entries)
    {
        int header = version == 2 ? 96 : 104;
        var names = entries.Select(entry => Encoding.UTF8.GetBytes(entry.Path)).ToArray();
        int directory = 4 + names.Sum(name => 4 + ((name.Length + 3) & ~3) + 36);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("GDPC"u8.ToArray()); writer.Write(version); writer.Write(4u); writer.Write(4u); writer.Write(0u);
        writer.Write(flags); writer.Write(fileBase);
        if (version > 2) writer.Write((ulong)header);
        writer.Write(new byte[64]);
        writer.Write((uint)entries.Length);
        long offset = header + directory;
        for (int index = 0; index < entries.Length; index++)
        {
            int padded = (names[index].Length + 3) & ~3;
            writer.Write((uint)padded); writer.Write(names[index]); writer.Write(new byte[padded - names[index].Length]);
            writer.Write((ulong)offset); writer.Write((ulong)entries[index].Data.Length); writer.Write(new byte[16]); writer.Write(entries[index].Flags);
            offset += entries[index].Data.Length;
        }
        foreach (var entry in entries) writer.Write(entry.Data);
        return stream.ToArray();
    }

    private static void Git(string repo, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C"); start.ArgumentList.Add(repo);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd(); process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}

public sealed class GameDataGuardExportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "guard-export-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> links = new();

    public GameDataGuardExportTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        foreach (string link in links)
        {
            try
            {
                if (OperatingSystem.IsWindows() && Directory.Exists(link)) Directory.Delete(link);
                else File.Delete(link);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(root, true);
    }

    [Fact]
    public void ADirectlySuppliedGameDataFileIsReported()
    {
        string file = Save("Fallout4 - Main.ba2", "placeholder");
        Assert.Equal("game data file type: Fallout4 - Main.ba2", Assert.Single(Guard.Export(file)));
    }

    [Fact]
    public void ADirectlySuppliedFileWithAGameDataHeaderIsReported()
    {
        string file = Save("Game.exe", "BTDX0000");
        Assert.Equal("game data header BTDX: Game.exe", Assert.Single(Guard.Export(file)));
    }

    [Fact]
    public void ADirectlySuppliedTextTableIsReported()
    {
        string file = Save("strings.txt", string.Concat(Enumerable.Range(0, 25).Select(i => $"$KEY_{i}\tText {i}\n")));
        Assert.Equal("strings dump: strings.txt", Assert.Single(Guard.Export(file)));
    }

    [Fact]
    public void ADirectlySuppliedCleanFilePasses()
    {
        Assert.Empty(Guard.Export(Save("Plain.exe", "MZ plain executable bytes")));
    }

    [Fact]
    public void ADirectFileIsJudgedByItsNameNotByTheFolderItSitsIn()
    {
        Assert.Empty(Guard.Export(Save(".garden-cache/notes.txt", "plain")));
    }

    [Fact]
    public void TheDirectoryFormAndTheFileFormAgree()
    {
        Save("release/Fallout4 - Main.ba2", "placeholder");
        Assert.Equal(Guard.Export(Path.Combine(root, "release", "Fallout4 - Main.ba2")), Guard.Export(Path.Combine(root, "release")));
    }

    [Fact]
    public void ADirectoryWithoutLinksStillPasses()
    {
        Save("release/readme.txt", "plain");
        Save("release/bin/Game.exe", "MZ plain executable bytes");
        Assert.Empty(Guard.Export(Path.Combine(root, "release")));
    }

    [LinkFact]
    public void ALinkedFileInAnExportDirectoryIsReported()
    {
        string target = Save("outside/real.txt", "plain");
        Directory.CreateDirectory(Path.Combine(root, "release"));
        Link(Path.Combine(root, "release", "alias.txt"), target, directory: false);
        Assert.Equal("link not inspected: alias.txt", Assert.Single(Guard.Export(Path.Combine(root, "release"))));
    }

    [LinkFact]
    public void ALinkNamedAsGameDataReportsTheNameAndTheLink()
    {
        string target = Save("outside/real.txt", "plain");
        Directory.CreateDirectory(Path.Combine(root, "release"));
        Link(Path.Combine(root, "release", "evil.ba2"), target, directory: false);
        var found = Guard.Export(Path.Combine(root, "release"));
        Assert.Equal(new[] { "game data file type: evil.ba2", "link not inspected: evil.ba2" }, found.OrderBy(row => row, StringComparer.Ordinal));
    }

    [LinkFact]
    public void ALinkedDirectoryIsReportedAndNotFollowed()
    {
        Save("outside/data/x.ba2", "placeholder");
        Directory.CreateDirectory(Path.Combine(root, "release"));
        Link(Path.Combine(root, "release", "linked"), Path.Combine(root, "outside", "data"), directory: true);
        Assert.Equal("link not inspected: linked", Assert.Single(Guard.Export(Path.Combine(root, "release"))));
    }

    [LinkFact(nonWindowsOnly: true)]
    public void ATrackedLinkIsReported()
    {
        string repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        File.WriteAllText(Path.Combine(repo, "real.txt"), "plain");
        Link(Path.Combine(repo, "alias.txt"), "real.txt", directory: false);
        Git(repo, "add", "-A");
        Assert.Equal("link not inspected: alias.txt", Assert.Single(Guard.Repo(repo)));
    }

    private string Save(string name, string text)
    {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private void Link(string link, string target, bool directory)
    {
        if (directory) Directory.CreateSymbolicLink(link, target);
        else File.CreateSymbolicLink(link, target);
        links.Add(link);
    }

    private static void Git(string repo, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C"); start.ArgumentList.Add(repo);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd(); process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private sealed class LinkFactAttribute : FactAttribute
    {
        private static readonly string? CannotLink = Probe();

        public LinkFactAttribute(bool nonWindowsOnly = false) =>
            Skip = nonWindowsOnly && OperatingSystem.IsWindows() ? "needs a non-Windows host" : CannotLink;

        private static string? Probe()
        {
            string dir = Directory.CreateTempSubdirectory("guard-link-probe-").FullName;
            try
            {
                File.CreateSymbolicLink(Path.Combine(dir, "probe"), "target");
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return "this host cannot create symbolic links";
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

public class ArchitectureDagTests
{
    private static readonly string[] Layers = ["OpenCw.Core", "OpenCw.World", "OpenCw.Combat", "OpenCw.Simulation", "OpenCw.Dialogue", "OpenCw.Ui", "OpenCw.Papyrus", "OpenCw.Pipeline", "OpenCw.Editor"];

    private static readonly Dictionary<string, string[]> Forbidden = new()
    {
        ["OpenCw.Core"] = ["GodotSharp", "OpenCw.World", "OpenCw.Combat", "OpenCw.Ui", "OpenCw.Simulation", "OpenCw.Papyrus", "OpenCw.Pipeline"],
        ["OpenCw.World"] = ["GodotSharp", "Radicle.Interop", "OpenCw.Combat", "OpenCw.Simulation", "OpenCw.Dialogue", "OpenCw.Ui", "OpenCw.Papyrus", "OpenCw.Pipeline"],
        ["OpenCw.Combat"] = ["GodotSharp", "Radicle.Interop", "OpenCw.World", "OpenCw.Simulation", "OpenCw.Ui", "OpenCw.Papyrus", "OpenCw.Pipeline"],
        ["OpenCw.Simulation"] = ["GodotSharp", "OpenCw.Ui"],
        ["OpenCw.Dialogue"] = ["GodotSharp", "OpenCw.World", "OpenCw.Ui", "OpenCw.Simulation", "OpenCw.Pipeline"],
        ["OpenCw.Ui"] = ["GodotSharp"],
        ["OpenCw.Papyrus"] = ["GodotSharp", "OpenCw.Ui"],
        ["OpenCw.Pipeline"] = ["OpenCw.Papyrus"],
        ["OpenCw.Editor"] = ["GodotSharp", "OpenCw.World", "OpenCw.Papyrus", "OpenCw.Ui", "OpenCw.Simulation", "OpenCw.Pipeline", "OpenCw.Combat", "OpenCw.Dialogue"],
    };

    private static readonly Dictionary<string, int> InternalsVisibleToCeiling = new()
    {
        ["OpenCw.Core"] = 6, ["OpenCw.World"] = 3, ["OpenCw.Combat"] = 6, ["OpenCw.Simulation"] = 4, ["OpenCw.Dialogue"] = 3, ["OpenCw.Ui"] = 3, ["OpenCw.Papyrus"] = 2,
        ["OpenCw.Pipeline"] = 0, ["OpenCw.Editor"] = 0,
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Directory.Build.props not found above " + AppContext.BaseDirectory);
    }

    private static string[] PresentLayers(string root)
    {
        string[] present = Layers.Where(layer => File.Exists(Path.Combine(root, "opencw", layer, layer + ".csproj"))).ToArray();
        Assert.NotEmpty(present);
        return present;
    }

    private static Dictionary<string, HashSet<string>> DirectEdges()
    {
        string root = RepoRoot();
        var edges = new Dictionary<string, HashSet<string>>();
        foreach (string layer in PresentLayers(root))
        {
            using var stream = File.OpenRead(Path.Combine(root, "opencw", layer, layer + ".csproj"));
            var project = XDocument.Load(stream).Root!;
            var targets = new HashSet<string>();
            foreach (var item in project.Descendants("ProjectReference"))
                targets.Add(Path.GetFileNameWithoutExtension(item.Attribute("Include")!.Value.Replace('\\', '/')));
            foreach (var item in project.Descendants("PackageReference"))
                targets.Add(item.Attribute("Include")!.Value);
            if (project.Attribute("Sdk")?.Value.StartsWith("Godot", StringComparison.Ordinal) == true) targets.Add("GodotSharp");
            edges[layer] = targets;
        }
        return edges;
    }

    private static HashSet<string> Closure(Dictionary<string, HashSet<string>> edges, string start)
    {
        var seen = new HashSet<string>();
        var pending = new Stack<string>(edges[start]);
        while (pending.Count > 0)
        {
            string next = pending.Pop();
            if (!seen.Add(next)) continue;
            if (edges.TryGetValue(next, out var onward))
                foreach (string item in onward) pending.Push(item);
        }
        return seen;
    }

    [Fact]
    public void LayersNeverReachForbiddenAssemblies()
    {
        var edges = DirectEdges();
        foreach (var (layer, banned) in Forbidden)
        {
            if (!edges.ContainsKey(layer)) continue;
            var reached = Closure(edges, layer);
            foreach (string name in banned)
                Assert.DoesNotContain(reached, item => item == name || name == "GodotSharp" && item.StartsWith(name, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void LayersHaveNoCircularReferences()
    {
        var edges = DirectEdges();
        foreach (string layer in edges.Keys)
            Assert.DoesNotContain(layer, Closure(edges, layer));
    }

    [Fact]
    public void LibrariesLinkNoSourceFromOtherProjects()
    {
        string root = RepoRoot();
        foreach (string layer in PresentLayers(root))
        {
            var project = XDocument.Load(Path.Combine(root, "opencw", layer, layer + ".csproj")).Root!;
            Assert.Empty(project.Descendants("Compile").Where(item => item.Attribute("Include") is not null));
        }
    }

    [Fact]
    public void InternalsVisibleToGrantsOnlyShrink()
    {
        string root = RepoRoot();
        var present = new HashSet<string>(PresentLayers(root));
        foreach (var (layer, ceiling) in InternalsVisibleToCeiling)
        {
            if (!present.Contains(layer)) continue;
            var project = XDocument.Load(Path.Combine(root, "opencw", layer, layer + ".csproj")).Root!;
            int grants = project.Descendants("InternalsVisibleTo").Count();
            Assert.True(grants <= ceiling, layer + " has " + grants + " InternalsVisibleTo grants, ceiling " + ceiling);
        }
    }

    [Fact]
    public void TestProjectsLinkOnlyExistingSources()
    {
        string root = RepoRoot();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "tests"), "*.csproj", SearchOption.AllDirectories))
        {
            string dir = Path.GetDirectoryName(file)!;
            foreach (var item in XDocument.Load(file).Root!.Descendants("Compile"))
            {
                string? include = item.Attribute("Include")?.Value;
                if (include is null || include.Contains('$') || include.Contains('*')) continue;
                string? condition = item.Attribute("Condition")?.Value;
                if (condition is not null && condition.Contains("Exists(", StringComparison.Ordinal) && !condition.Contains("!Exists(", StringComparison.Ordinal)) continue;
                Assert.True(File.Exists(Path.GetFullPath(Path.Combine(dir, include.Replace('\\', '/')))), file + " links missing " + include);
            }
        }
    }
}
