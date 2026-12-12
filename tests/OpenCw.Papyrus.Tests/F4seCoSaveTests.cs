namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class F4seCoSaveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("opencw-f4se-").FullName;

    void IDisposable.Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string WriteSave(string slot, byte[]? coSaveBytes)
    {
        var savePath = Path.Combine(_root, slot + ".fos");
        File.WriteAllBytes(savePath, Array.Empty<byte>());
        if (coSaveBytes is not null)
            File.WriteAllBytes(Path.Combine(_root, slot + ".f4se"), coSaveBytes);
        return savePath;
    }

    private static F4seCoSaveSnapshot Loaded(string plugin) => new("Save.fos", "Save.f4se",
        F4seCoSaveStatus.Loaded, "", 7, 3, new[] { new F4sePluginChunk(plugin, "Plugin", 2, 128) });

    private sealed class CoSaveStubHost(EvidenceGate gate) : IScriptHost
    {
        public EvidenceGate Gate => gate;
        public ScriptOverrideRegistry? Overrides { get; set; }
        public IReadOnlyList<ScriptInstance> Instances { get; } = [];
        public int WaitingCount => 0;
        public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => false;
        public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => false;
        public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) { }
        public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) { }
        public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null, PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null) => throw new NotSupportedException();
        public void Discard(ScriptInstance instance) { }
        public VmResult Initialize(ScriptInstance instance) => throw new NotSupportedException();
        public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments) => throw new NotSupportedException();
        public bool HasScript(string name) => false;
        public bool HasInvalidParentChain(string name) => false;
        public int RunStep(int budget) => 0;
        public bool CompleteLatent(long token, PapyrusValue value) => false;
    }

    [Fact]
    public void CompanionPathReplacesTheSaveExtension()
    {
        Assert.Equal(Path.Combine(_root, "Save1.f4se"), F4seCoSaveGateway.CompanionPath(Path.Combine(_root, "Save1.fos")));
        Assert.Equal(Path.Combine(_root, "Save2.f4se"), F4seCoSaveGateway.CompanionPath(Path.Combine(_root, "Save2.sav")));
    }

    [Fact]
    public void MissingCoSaveIsReportedAndNeverThrows()
    {
        var savePath = WriteSave("Save1", null);

        var snapshot = F4seCoSaveGateway.LoadForSave(savePath);

        Assert.Equal(F4seCoSaveStatus.Missing, snapshot.Status);
        Assert.False(snapshot.IsLoaded);
        Assert.Empty(snapshot.Plugins);
        Assert.Contains("Save1.fos", snapshot.ToLine(), StringComparison.Ordinal);
    }

    [Fact]
    public void CorruptCoSaveIsReportedAndNeverThrows()
    {
        var savePath = WriteSave("Save2", Encoding.UTF8.GetBytes("not a co-save"));

        var snapshot = F4seCoSaveGateway.LoadForSave(savePath);

        Assert.True(snapshot.Status is F4seCoSaveStatus.Corrupt or F4seCoSaveStatus.Unavailable);
        Assert.False(snapshot.IsLoaded);
        Assert.Empty(snapshot.Plugins);
    }

    [Fact]
    public void MissingFileDecodesAsMissing()
    {
        var snapshot = F4seCoSaveGateway.LoadCoSaveFile(Path.Combine(_root, "Ghost.f4se"));

        Assert.Equal(F4seCoSaveStatus.Missing, snapshot.Status);
    }

    [Fact]
    public void ALoadedSnapshotRoundTripsThroughTheSection()
    {
        var snapshot = new F4seCoSaveSnapshot(
            Path.Combine(_root, "Save3.fos"),
            Path.Combine(_root, "Save3.f4se"),
            F4seCoSaveStatus.Loaded,
            "",
            7,
            3,
            new[]
            {
                new F4sePluginChunk("Example.dll", "Plugin", 2, 128),
                new F4sePluginChunk("Other.dll", null, null, null),
            });

        var sections = F4seCoSaveSave.Sections(snapshot);
        var restored = F4seCoSaveSave.Read(sections);

        Assert.NotNull(restored);
        Assert.Equal(F4seCoSaveStatus.Loaded, restored!.Status);
        Assert.Equal(7u, restored.F4seVersion);
        Assert.Equal(3ul, restored.FormatVersion);
        Assert.Equal(2, restored.Plugins.Count);
        Assert.Equal("Example.dll", restored.Plugins[0].Name);
        Assert.Equal("Plugin", restored.Plugins[0].Type);
        Assert.Equal(2ul, restored.Plugins[0].Version);
        Assert.Equal(128L, restored.Plugins[0].Length);
        Assert.Equal("Other.dll", restored.Plugins[1].Name);
        Assert.Equal(snapshot.ToLine(), restored.ToLine());
        Assert.Contains(F4seCoSaveSave.SectionName, SaveCarry.QuestSections(sections).Keys);
    }

    [Fact]
    public void ANonLoadedSnapshotWritesNoSection()
    {
        var snapshot = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", F4seCoSaveStatus.Missing, "", null, null, Array.Empty<F4sePluginChunk>());

        Assert.Empty(F4seCoSaveSave.Sections(snapshot));
        Assert.Empty(F4seCoSaveSave.Sections(null));
    }

    [Fact]
    public void ATamperedSectionIsRejected()
    {
        var snapshot = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", F4seCoSaveStatus.Loaded, "", 1, 1,
            new[] { new F4sePluginChunk("Example.dll", "Plugin", 1, 4) });
        var sections = F4seCoSaveSave.Sections(snapshot);
        var text = Encoding.UTF8.GetString(sections[F4seCoSaveSave.SectionName]).Replace("Example.dll", "Forged.dll");

        Assert.Throws<FormatException>(() => F4seCoSaveSave.Deserialize(text));
    }

    [Fact]
    public void AVersionMismatchIsRejected()
    {
        Assert.Throws<FormatException>(() => F4seCoSaveSave.Deserialize("{\"version\":99,\"status\":\"Loaded\",\"save\":\"Save.fos\",\"cosave\":\"Save.f4se\",\"plugins\":[],\"digest\":\"x\"}"));
    }

    [Fact]
    public void SessionCarriesTheCoSaveThroughItsSectionsAndRollsBack()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(new CoSaveStubHost(gate), gate);
        var snapshot = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", F4seCoSaveStatus.Loaded, "", 7, 3,
            new[] { new F4sePluginChunk("Example.dll", "Plugin", 2, 128) });
        session.F4seCoSave = snapshot;

        var saved = SessionSave.Sections(session);
        Assert.True(saved.ContainsKey(F4seCoSaveSave.SectionName));
        Assert.NotNull(SessionSave.LoadRefusal(saved, hasSession: false));

        session.F4seCoSave = null;
        var failed = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(failed, session, saved);
        failed.Add(LoadStage.Actors, "failure", () => throw new InvalidOperationException("test"));
        Assert.False(failed.Run().Succeeded);
        Assert.Null(session.F4seCoSave);

        var successful = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(successful, session, saved);
        Assert.True(successful.Run().Succeeded);
        Assert.NotNull(session.F4seCoSave);
        Assert.Equal("Example.dll", session.F4seCoSave!.Plugins.Single().Name);
    }

    [Fact]
    public void AnAbsentCoSaveSectionClearsTheSessionSlot()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(new CoSaveStubHost(gate), gate)
        {
            F4seCoSave = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", F4seCoSaveStatus.Loaded, "", 1, 1, Array.Empty<F4sePluginChunk>()),
        };

        var transaction = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(transaction, session, new Dictionary<string, byte[]>());
        Assert.True(transaction.Run().Succeeded);
        Assert.Null(session.F4seCoSave);
    }

    [Fact]
    public void ACorruptCoSaveSectionIsRejectedBeforeChangingState()
    {
        var gate = TestHosts.Gate();
        var keep = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", F4seCoSaveStatus.Loaded, "", 1, 1, Array.Empty<F4sePluginChunk>());
        using var session = new GameSession(new CoSaveStubHost(gate), gate) { F4seCoSave = keep };
        var bad = new Dictionary<string, byte[]> { [F4seCoSaveSave.SectionName] = Encoding.UTF8.GetBytes("{}") };

        Assert.Throws<FormatException>(() => SessionSave.RegisterF4seCoSave(new LoadTransaction(), session, bad));
        Assert.Same(keep, session.F4seCoSave);
        Assert.Throws<FormatException>(() => SaveCarry.QuestSections(bad));
    }

    [Fact]
    public void ALargeVersionValueRoundTripsThroughTheSection()
    {
        var snapshot = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", F4seCoSaveStatus.Loaded, "", 7,
            ulong.MaxValue, new[] { new F4sePluginChunk("Example.dll", "Plugin", ulong.MaxValue, long.MaxValue) });

        var restored = F4seCoSaveSave.Read(F4seCoSaveSave.Sections(snapshot));

        Assert.NotNull(restored);
        Assert.Equal(ulong.MaxValue, restored!.FormatVersion);
        Assert.Equal(ulong.MaxValue, restored.Plugins.Single().Version);
        Assert.Equal(long.MaxValue, restored.Plugins.Single().Length);
        Assert.Equal(snapshot.ToLine(), restored.ToLine());
    }

    [Fact]
    public void AnInspectedLoadedCoSaveWinsOverTheSavedSectionAndRollsBackOnFailure()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(new CoSaveStubHost(gate), gate) { F4seCoSave = Loaded("Keep.dll") };
        session.InspectedF4seCoSave = Loaded("Live.dll");
        var saved = new Dictionary<string, byte[]> { [F4seCoSaveSave.SectionName] = F4seCoSaveSave.Sections(Loaded("Stored.dll"))[F4seCoSaveSave.SectionName] };

        var failed = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(failed, session, saved);
        failed.Add(LoadStage.Actors, "failure", () => throw new InvalidOperationException("test"));
        Assert.False(failed.Run().Succeeded);
        Assert.Equal("Keep.dll", session.F4seCoSave!.Plugins.Single().Name);
        Assert.Equal("Live.dll", session.InspectedF4seCoSave!.Plugins.Single().Name);

        var successful = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(successful, session, saved);
        Assert.True(successful.Run().Succeeded);
        Assert.Equal("Live.dll", session.F4seCoSave!.Plugins.Single().Name);
        Assert.Null(session.InspectedF4seCoSave);
    }

    [Theory]
    [InlineData(F4seCoSaveStatus.Missing)]
    [InlineData(F4seCoSaveStatus.Corrupt)]
    [InlineData(F4seCoSaveStatus.Unavailable)]
    public void ANonLoadedInspectionDoesNotDropOrOverrideTheSavedSection(F4seCoSaveStatus status)
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(new CoSaveStubHost(gate), gate) { F4seCoSave = Loaded("Keep.dll") };
        session.InspectedF4seCoSave = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", status, "inspection", null, null, Array.Empty<F4sePluginChunk>());
        var saved = new Dictionary<string, byte[]> { [F4seCoSaveSave.SectionName] = F4seCoSaveSave.Sections(Loaded("Stored.dll"))[F4seCoSaveSave.SectionName] };

        var transaction = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(transaction, session, saved);
        Assert.True(transaction.Run().Succeeded);
        Assert.Equal("Stored.dll", session.F4seCoSave!.Plugins.Single().Name);
        Assert.Null(session.InspectedF4seCoSave);
    }

    [Fact]
    public void ANonLoadedInspectionPreservesCurrentStateWhenNoSectionIsSaved()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(new CoSaveStubHost(gate), gate) { F4seCoSave = Loaded("Keep.dll") };
        session.InspectedF4seCoSave = new F4seCoSaveSnapshot("Save.fos", "Save.f4se", F4seCoSaveStatus.Corrupt, "bad", null, null, Array.Empty<F4sePluginChunk>());

        var transaction = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(transaction, session, new Dictionary<string, byte[]>());
        Assert.True(transaction.Run().Succeeded);
        Assert.Equal("Keep.dll", session.F4seCoSave!.Plugins.Single().Name);
        Assert.Null(session.InspectedF4seCoSave);
    }

    [Fact]
    public void AFreshSessionWithoutInspectionUsesTheSavedSection()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(new CoSaveStubHost(gate), gate);
        var saved = new Dictionary<string, byte[]> { [F4seCoSaveSave.SectionName] = F4seCoSaveSave.Sections(Loaded("Stored.dll"))[F4seCoSaveSave.SectionName] };

        var transaction = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(transaction, session, saved);
        Assert.True(transaction.Run().Succeeded);
        Assert.Equal("Stored.dll", session.F4seCoSave!.Plugins.Single().Name);
    }

    private enum FakeStatus
    {
        Loaded,
        Missing,
        Corrupt,
        Unavailable,
    }

    private sealed class FakeDecoded
    {
        public FakeStatus Status { get; init; }
        public uint F4seVersion { get; init; }
        public ulong FormatVersion { get; init; }
        public List<FakeChunk> Plugins { get; init; } = [];
    }

    private sealed class FakeChunk
    {
        public string Name { get; init; } = "";
        public string? Type { get; init; }
        public ulong Version { get; init; }
        public long Length { get; init; }
    }

    [Fact]
    public void OnlyALoadedRadicleResultIsAcceptedAsLoaded()
    {
        Assert.True(F4seCoSaveGateway.IsLoadedResultForTest(new FakeDecoded { Status = FakeStatus.Loaded, F4seVersion = 7, FormatVersion = 3, Plugins = [new FakeChunk { Name = "Example.dll" }] }));
        Assert.False(F4seCoSaveGateway.IsLoadedResultForTest(new FakeDecoded { Status = FakeStatus.Missing }));
        Assert.False(F4seCoSaveGateway.IsLoadedResultForTest(new FakeDecoded { Status = FakeStatus.Corrupt }));
        Assert.False(F4seCoSaveGateway.IsLoadedResultForTest(new FakeDecoded { Status = FakeStatus.Unavailable }));
        Assert.False(F4seCoSaveGateway.IsLoadedResultForTest("Example.dll"));
        Assert.False(F4seCoSaveGateway.IsLoadedResultForTest(new object()));
        Assert.False(F4seCoSaveGateway.IsLoadedResultForTest(null));
    }

    [Fact]
    public void ALoadedRadicleResultProjectsAndRoundTripsThroughTheSection()
    {
        var decoded = LoadedDecoded();

        var projected = F4seCoSaveGateway.ProjectForTest(Path.Combine(_root, "Save9.fos"), Path.Combine(_root, "Save9.f4se"), decoded);
        var restored = F4seCoSaveSave.Read(F4seCoSaveSave.Sections(projected));

        Assert.True(projected.IsLoaded);
        Assert.Equal(7u, projected.F4seVersion);
        Assert.Equal(3ul, projected.FormatVersion);
        Assert.Equal(2, projected.Plugins.Count);
        Assert.Equal("Example.dll", projected.Plugins[0].Name);
        Assert.Equal("Plugin", projected.Plugins[0].Type);
        Assert.Equal(2ul, projected.Plugins[0].Version);
        Assert.Equal(128L, projected.Plugins[0].Length);
        Assert.Equal("Other.dll", projected.Plugins[1].Name);
        Assert.NotNull(restored);
        Assert.Equal(projected.ToLine(), restored!.ToLine());
        Assert.Equal("Example.dll", restored.Plugins.Single(chunk => chunk.Name == "Example.dll").Name);
    }

    private static FakeDecoded LoadedDecoded() => new()
    {
        Status = FakeStatus.Loaded,
        F4seVersion = 7,
        FormatVersion = 3,
        Plugins =
        [
            new FakeChunk { Name = "Example.dll", Type = "Plugin", Version = 2, Length = 128 },
            new FakeChunk { Name = "Other.dll" },
        ],
    };

    [Fact]
    public void DecodeAndSaveLoadRoundTripPreservesInspectedLoadedState()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(new CoSaveStubHost(gate), gate);
        var decoded = new FakeDecoded
        {
            Status = FakeStatus.Loaded,
            F4seVersion = 9,
            FormatVersion = 5,
            Plugins = [new FakeChunk { Name = "RoundTrip.dll", Type = "Plugin", Version = 4, Length = 64 }],
        };
        session.InspectedF4seCoSave = F4seCoSaveGateway.ProjectForTest(Path.Combine(_root, "Save10.fos"), Path.Combine(_root, "Save10.f4se"), decoded);
        var savedSections = F4seCoSaveSave.Sections(Loaded("Stored.dll"));

        var transaction = new LoadTransaction();
        SessionSave.RegisterF4seCoSave(transaction, session, savedSections);
        Assert.True(transaction.Run().Succeeded);
        Assert.Equal("RoundTrip.dll", session.F4seCoSave!.Plugins.Single().Name);
        Assert.Equal(9u, session.F4seCoSave.F4seVersion);
        Assert.Equal(5ul, session.F4seCoSave.FormatVersion);

        var written = SessionSave.Sections(session);
        var restored = F4seCoSaveSave.Read(written);
        Assert.NotNull(restored);
        Assert.Equal("RoundTrip.dll", restored!.Plugins.Single().Name);
        Assert.Equal(64L, restored.Plugins.Single().Length);
    }
}
}
