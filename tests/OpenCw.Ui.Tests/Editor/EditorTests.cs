namespace OpenCw.Ui.Tests;

using System.Text;
using OpenCommonwealth.Editor;
using Radicle.Interop;
using Xunit;

public sealed class EditorRadicleGatewayTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("gateway-tests-");
    private readonly FormKey _masterFloat;
    private readonly FormKey _masterShort;
    private readonly FormKey _modOwn;
    private readonly FormKey _secondFloat;
    private readonly FormKey _recipe;
    private readonly FormKey _rawDescription;
    private readonly FormKey _tableName;
    private readonly FormKey _emptyTableName;
    private readonly FormKey _tableWeapon;
    private readonly FormKey _misc;
    private readonly FormKey _otherMisc;

    public EditorRadicleGatewayTests()
    {
        using (var master = PluginFile.Create("Master.esm"))
        {
            master.SetMasterFlag(true);
            _masterFloat = Global(master, "MasterFloat", 'f', 1.5f);
            _masterShort = Global(master, "MasterShort", 's', 3f);
            _recipe = master.CreateRecord("COBJ", "MasterRecipe");
            master.SetField(_recipe, Priority, "2");
            _misc = master.CreateRecord("MISC", "MasterMisc");
            _otherMisc = master.CreateRecord("MISC", "OtherMisc");
            master.SetSubrecordBytes(_recipe, "CNAM", BitConverter.GetBytes(_misc.LocalId));
            _rawDescription = master.CreateRecord("COBJ", "RawDescription");
            master.SetSubrecordBytes(_rawDescription, "DESC", BitConverter.GetBytes(0x1234u));
            master.Write(Path.Combine(_data.FullName, "Master.esm"));
        }
        using (var second = PluginFile.Create("Second.esm"))
        {
            second.SetMasterFlag(true);
            _secondFloat = Global(second, "SecondFloat", 'f', 4f);
            second.SetLocalizedFlag(true);
            _tableName = second.CreateRecord("MISC", "TableName");
            second.SetSubrecordBytes(_tableName, "FULL", BitConverter.GetBytes(0x1234u));
            _emptyTableName = second.CreateRecord("MISC", "EmptyTableName");
            second.SetSubrecordBytes(_emptyTableName, "FULL", BitConverter.GetBytes(0u));
            _tableWeapon = second.CreateRecord("WEAP", "TableWeapon");
            second.SetSubrecordBytes(_tableWeapon, "FULL", BitConverter.GetBytes(0x5678u));
            second.Write(Path.Combine(_data.FullName, "Second.esm"));
        }
        using (var session = RadicleEnvironment.Load(new[] { Path.Combine(_data.FullName, "Second.esm") }))
        using (var mod = PluginFile.Create("Mod.esp"))
        {
            _modOwn = Global(mod, "ModLong", 'l', 7f);
            mod.CopyRecordVersion(session, session.Winner(_secondFloat)!.Value);
            mod.SetField(_secondFloat, Value, "6");
            mod.Write(Path.Combine(_data.FullName, "Mod.esp"));
        }
        File.WriteAllLines(PluginList, new[] { "*Master.esm", "*Second.esm", "*Mod.esp" });
    }

    public void Dispose() => _data.Delete(true);

    private const string Value = @"GLOB\Value";

    private const string Priority = @"COBJ\Priority";

    private string PluginList => Path.Combine(_data.FullName, "plugins.txt");

    private string ModPath => Path.Combine(_data.FullName, "Mod.esp");

    [Fact]
    public void EditsUndoRedoOverrideAndSaveRoundTripThroughRadicle()
    {
        var masterBytes = MasterBytes();
        using var gateway = Loaded();
        Assert.Throws<InvalidOperationException>(() => gateway.SelectActivePlugin("Master.esm"));
        Assert.Equal(new[] { "Mod.esp" }, gateway.EditablePlugins());
        gateway.SelectActivePlugin("Mod.esp");
        Assert.False(gateway.ActivePluginIsAppended);

        gateway.SetGlobal(_modOwn, "9");
        Assert.True(gateway.IsDirty);
        Assert.Equal("9", Row(gateway, _modOwn).Value);
        gateway.Undo();
        Assert.False(gateway.IsDirty);
        Assert.Equal("7", Row(gateway, _modOwn).Value);
        gateway.Redo();
        Assert.True(gateway.IsDirty);

        gateway.SetGlobal(_masterFloat, "2.5");
        var overridden = Row(gateway, _masterFloat);
        Assert.Equal(("2.5", "Mod.esp"), (overridden.Value, overridden.Plugin));
        gateway.Undo();
        Assert.Equal(("1.5", "Master.esm"), (Row(gateway, _masterFloat).Value, Row(gateway, _masterFloat).Plugin));
        gateway.Redo();

        Assert.DoesNotContain(gateway.Save(), f => f.Severity == "error");
        Assert.False(gateway.IsDirty);
        using (var saved = PluginFile.Read(ModPath))
        {
            Assert.Equal("9", saved.FieldText(_modOwn, Value));
            Assert.Equal("2.5", saved.FieldText(_masterFloat, Value));
            Assert.Equal(new[] { "Master.esm", "Second.esm" }, saved.Masters);
            Assert.Equal("6", saved.FieldText(_secondFloat, Value));
        }
        Assert.Equal(masterBytes, MasterBytes());
    }

    [Fact]
    public void UndoingAnOverrideRemovesTheMasterItAddedAndKeepsOtherOverrides()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        gateway.SetGlobal(_masterShort, "4");
        gateway.Undo();
        Assert.Equal(("6", "Mod.esp"), (Row(gateway, _secondFloat).Value, Row(gateway, _secondFloat).Plugin));
        gateway.Save();
        using var saved = PluginFile.Read(ModPath);
        Assert.Equal(new[] { "Second.esm" }, saved.Masters);
        Assert.Equal("6", saved.FieldText(_secondFloat, Value));
        Assert.False(saved.TryFieldText(_masterShort, Value, out _));
        Assert.Equal("7", saved.FieldText(_modOwn, Value));
    }

    [Fact]
    public void ANewLightPluginTakesTheOverrideAndRefusesExistingNames()
    {
        using var gateway = Loaded();
        Assert.Throws<InvalidOperationException>(() => gateway.CreateActivePlugin(ModPath));
        Assert.Contains("already exists", Assert.Throws<InvalidOperationException>(() => EditorRadicleGateway.CheckNewPlugin(ModPath)).Message);
        Assert.Throws<InvalidOperationException>(() => gateway.CreateActivePlugin(Path.Combine(_data.FullName, "New.esm")));
        var path = Path.Combine(_data.FullName, "New.esl");
        gateway.CreateActivePlugin(path);
        gateway.SetGlobal(_masterShort, "5");
        gateway.Save();
        using var session = RadicleEnvironment.Load(new[] { Path.Combine(_data.FullName, "Master.esm"), path });
        Assert.Equal(Radicle.Interop.Native.PluginKind.Light, session.Plugins[1].Kind);
        Assert.Equal("5", RecordFieldWinners.Read(session, Value).Single(v => v.Key == _masterShort).Text);
    }

    [Fact]
    public void RecoveryWritesOnlyUnsavedEdits()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        var folder = Path.Combine(_data.FullName, "recovery");
        Assert.Null(gateway.WriteRecovery(folder));
        gateway.SetGlobal(_modOwn, "1");
        var path = gateway.WriteRecovery(folder);
        using var recovered = PluginFile.Read(path!);
        Assert.Equal("1", recovered.FieldText(_modOwn, Value));
        using var original = PluginFile.Read(ModPath);
        Assert.Equal("7", original.FieldText(_modOwn, Value));
    }

    [Fact]
    public void APluginMissingFromPluginsTxtLoadsAfterTheLoadOrderWithItsOwnGlobals()
    {
        var workPath = Path.Combine(_data.FullName, "Work.esp");
        FormKey workOwn;
        using (var session = RadicleEnvironment.Load(new[] { Path.Combine(_data.FullName, "Master.esm") }))
        using (var work = PluginFile.Create("Work.esp"))
        {
            work.CopyRecordVersion(session, session.Winner(_masterFloat)!.Value);
            work.SetField(_masterFloat, Value, "8");
            workOwn = Global(work, "WorkOwn", 's', 2f);
            work.Write(workPath);
        }
        using (var orphan = PluginFile.Create("Orphan.esp"))
        {
            orphan.AddMaster("Gone.esm");
            orphan.Write(Path.Combine(_data.FullName, "Orphan.esp"));
        }
        using (var flagged = PluginFile.Create("Flagged.esp"))
        {
            flagged.SetMasterFlag(true);
            flagged.Write(Path.Combine(_data.FullName, "Flagged.esp"));
        }

        var order = EditorRadicleGateway.FromDataFolder(_data.FullName, PluginList, null);
        Assert.Equal(new[] { "Orphan.esp", "Work.esp" }, order.Unlisted!.Select(Path.GetFileName).Order());
        Assert.Contains("Gone.esm", Assert.Throws<InvalidOperationException>(() => EditorRadicleGateway.Appending(order, "Orphan.esp")).Message);

        using var gateway = Loaded(EditorRadicleGateway.Appending(order, "Work.esp"));
        Assert.Equal(new[] { "Orphan.esp" }, gateway.UnlistedPlugins());
        Assert.Throws<InvalidOperationException>(() => gateway.SelectActivePlugin("Mod.esp"));
        Assert.Throws<InvalidOperationException>(() => gateway.CreateActivePlugin(Path.Combine(_data.FullName, "Other.esp")));
        gateway.SelectActivePlugin("Work.esp");
        Assert.Equal((3, true), (gateway.LoadOrderCount, gateway.ActivePluginIsAppended));
        Assert.Equal(("8", "Work.esp"), (Row(gateway, _masterFloat).Value, Row(gateway, _masterFloat).Plugin));
        Assert.Equal(("2", "Work.esp"), (Row(gateway, workOwn).Value, Row(gateway, workOwn).Plugin));

        gateway.SetGlobal(workOwn, "4");
        gateway.SetGlobal(_masterShort, "5");
        Assert.DoesNotContain(gateway.Save(), f => f.Severity == "error");
        using (var saved = PluginFile.Read(workPath))
        {
            Assert.Equal("8", saved.FieldText(_masterFloat, Value));
            Assert.Equal("4", saved.FieldText(workOwn, Value));
            Assert.Equal("5", saved.FieldText(_masterShort, Value));
        }
        Assert.Contains(workPath, EditorRadicleGateway.FromDataFolder(_data.FullName, PluginList, null).Unlisted!);
    }

    [Fact]
    public void AnMo2ProfileLoadsFromDataAndModsAndOffersOverwritePluginsTheProfileDoesNotActivate()
    {
        var mo2 = Directory.CreateTempSubdirectory("gateway-mo2-");
        try
        {
            var data = Directory.CreateDirectory(Path.Combine(mo2.FullName, "Stock Folder", "Data")).FullName;
            var mod = Directory.CreateDirectory(Path.Combine(mo2.FullName, "mods", "ModA")).FullName;
            var overwrite = Directory.CreateDirectory(Path.Combine(mo2.FullName, "overwrite")).FullName;
            var profile = Directory.CreateDirectory(Path.Combine(mo2.FullName, "profiles", "Test")).FullName;
            File.WriteAllText(Path.Combine(mo2.FullName, "ModOrganizer.ini"), "selected_profile=Test\r\nbase_directory=%BASE_DIR%\r\n");
            File.WriteAllText(Path.Combine(profile, "modlist.txt"), "+ModA\r\n");
            File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*Master.esm\r\n*Mod.esp\r\n");
            File.WriteAllBytes(Path.Combine(data, "Fallout4.esm"), Array.Empty<byte>());
            File.Copy(Path.Combine(_data.FullName, "Master.esm"), Path.Combine(data, "Master.esm"));
            using (var active = PluginFile.Create("Mod.esp"))
            {
                active.AddMaster("Master.esm");
                active.Write(Path.Combine(mod, "Mod.esp"));
            }
            using (var work = PluginFile.Create("Work.esp"))
            {
                work.AddMaster("Master.esm");
                work.Write(Path.Combine(overwrite, "Work.esp"));
            }

            var order = EditorRadicleGateway.FromMo2(mo2.FullName, null);
            Assert.Equal(new[] { Path.Combine(data, "Fallout4.esm"), Path.Combine(data, "Master.esm"), Path.Combine(mod, "Mod.esp") }, order.Paths);
            Assert.Equal(new[] { Path.Combine(overwrite, "Work.esp") }, order.Unlisted);
            Assert.Equal(overwrite, order.NewPluginFolder);
        }
        finally
        {
            mo2.Delete(true);
        }
    }

    [Fact]
    public void UnownedCreationClubPluginsAreNotProblemsButMissingActivePluginsAre()
    {
        var ccc = Path.Combine(_data.FullName, "Fallout4.ccc");
        File.WriteAllLines(ccc, new[] { "ccNotOwned.esl" });
        File.AppendAllLines(PluginList, new[] { "*Gone.esp" });
        var problems = EditorRadicleGateway.FromDataFolder(_data.FullName, PluginList, ccc).Problems;
        Assert.Contains(problems, p => p.StartsWith("Gone.esp", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("ccNotOwned", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryChangeIsAnnounced()
    {
        using var gateway = new EditorRadicleGateway();
        var changes = 0;
        gateway.Changed += () => changes++;
        var loading = gateway.BeginLoad(EditorRadicleGateway.FromDataFolder(_data.FullName, PluginList, null));
        Assert.Equal(1, changes);
        loading.Wait();
        gateway.FinishLoad();
        Assert.Equal(2, changes);
        gateway.SelectActivePlugin("Mod.esp");
        gateway.SetGlobal(_modOwn, "8");
        gateway.Undo();
        gateway.Redo();
        gateway.Save();
        Assert.Equal(8, changes);
        Assert.Throws<InvalidOperationException>(() => gateway.Redo());
        Assert.Equal(8, changes);
        gateway.CreateActivePlugin(Path.Combine(_data.FullName, "New.esp"));
        Assert.Equal(9, changes);
    }

    [Fact]
    public void ABackgroundSaveRefusesEditsButNotReadsUntilItIsFinished()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        gateway.SetGlobal(_modOwn, "9");
        var changes = 0;
        gateway.Changed += () => changes++;
        var checking = gateway.BeginSave();
        Assert.True(gateway.IsSaving);
        Assert.Equal(1, changes);
        Assert.Equal("Saving Mod.esp...", gateway.Summary(0));
        Assert.Equal("9", Row(gateway, _modOwn).Value);
        Assert.Equal(new[] { "Mod.esp" }, gateway.EditablePlugins());
        Assert.Contains("still saving", Assert.Throws<InvalidOperationException>(() => gateway.SetGlobal(_modOwn, "10")).Message);
        Assert.Throws<InvalidOperationException>(() => gateway.Undo());
        Assert.Throws<InvalidOperationException>(() => gateway.SelectActivePlugin("Mod.esp"));
        void SaveAgain() => gateway.BeginSave();
        void LoadAgain() => gateway.BeginLoad(EditorRadicleGateway.FromDataFolder(_data.FullName, PluginList, null));
        Assert.Throws<InvalidOperationException>(SaveAgain);
        Assert.Throws<InvalidOperationException>(LoadAgain);
        using (var before = PluginFile.Read(ModPath)) Assert.Equal("7", before.FieldText(_modOwn, Value));

        checking.Wait();
        Assert.True(gateway.IsSaving);
        Assert.DoesNotContain(gateway.FinishSave(), f => f.Severity == "error");
        Assert.False(gateway.IsSaving);
        Assert.False(gateway.IsDirty);
        Assert.Equal(2, changes);
        using (var after = PluginFile.Read(ModPath)) Assert.Equal("9", after.FieldText(_modOwn, Value));
        Assert.Throws<InvalidOperationException>(() => gateway.FinishSave());
        gateway.SetGlobal(_modOwn, "10");
    }

    [Fact]
    public void AFailedBackgroundCheckLeavesThePluginAndTheEditsAlone()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        gateway.SetGlobal(_modOwn, "9");
        var original = File.ReadAllBytes(ModPath);
        File.Move(Path.Combine(_data.FullName, "Master.esm"), Path.Combine(_data.FullName, "Master.esm.away"));
        gateway.BeginSave().Wait();
        Assert.ThrowsAny<Exception>(() => gateway.FinishSave());
        Assert.False(gateway.IsSaving);
        Assert.True(gateway.IsDirty);
        Assert.Equal(original, File.ReadAllBytes(ModPath));
        gateway.SetGlobal(_modOwn, "10");
        Assert.Equal("10", Row(gateway, _modOwn).Value);
    }

    [Fact]
    public void TheSummaryFollowsTheLoadAndTheEdits()
    {
        using var gateway = new EditorRadicleGateway();
        Assert.Equal("No data loaded", gateway.Summary(0));
        var loading = gateway.BeginLoad(EditorRadicleGateway.FromDataFolder(_data.FullName, PluginList, null));
        Assert.Equal("Loading...", gateway.Summary(0));
        loading.Wait();
        gateway.FinishLoad();
        Assert.Equal("3 plugins, 2 problems", gateway.Summary(2));
        gateway.SelectActivePlugin("Mod.esp");
        gateway.SetGlobal(_modOwn, "8");
        Assert.Equal("3 plugins, 1 problem, unsaved edits", gateway.Summary(1));
    }

    [Fact]
    public void AFailedLoadIsAnnouncedToo()
    {
        using var gateway = new EditorRadicleGateway();
        var changes = 0;
        gateway.Changed += () => changes++;
        var loading = gateway.BeginLoad(new EditorLoadOrder(new[] { Path.Combine(_data.FullName, "Missing.esm") }, [], _data.FullName));
        loading.Wait();
        Assert.ThrowsAny<Exception>(gateway.FinishLoad);
        Assert.Equal(2, changes);
        Assert.False(gateway.IsLoading);
    }

    [Fact]
    public void AnotherThreadIsRefused()
    {
        using var gateway = Loaded();
        Exception? error = null;
        var other = new Thread(() => error = Xunit.Record.Exception(() => gateway.Globals()));
        other.Start();
        other.Join();
        Assert.IsType<InvalidOperationException>(error);
    }

    [Fact]
    public void TheModelParsesValuesPerTypeAndExplainsRefusals()
    {
        Assert.True(GlobalsEditorModel.TryParse(GlobalType.Short, " 12 ", out var s, out _));
        Assert.Equal("12", s);
        Assert.False(GlobalsEditorModel.TryParse(GlobalType.Short, "2.5", out _, out var shortError));
        Assert.Contains("-32768", shortError);
        Assert.False(GlobalsEditorModel.TryParse(GlobalType.Long, "3000000000", out _, out _));
        Assert.True(GlobalsEditorModel.TryParse(GlobalType.Float, "0.25", out var f, out _));
        Assert.Equal("0.25", f);
        Assert.False(GlobalsEditorModel.TryParse(GlobalType.Float, "NaN", out _, out _));
        Assert.True(GlobalsEditorModel.TryParse(GlobalType.Boolean, "true", out var b, out _));
        Assert.Equal("1", b);
        Assert.False(GlobalsEditorModel.TryParse(GlobalType.Unknown, "1", out _, out _));

        var model = new GlobalsEditorModel();
        model.SetRows(new[]
        {
            new GlobalRow(new FormKey("Master.esm", 0x800), "Zeta", GlobalType.Float, "1", "Master.esm"),
            new GlobalRow(new FormKey("Master.esm", 0x801), "alpha", GlobalType.Unknown, "1", "Master.esm"),
        });
        Assert.Equal(new[] { "alpha", "Zeta" }, model.Visible().Select(r => r.EditorId));
        Assert.NotNull(model.WhyNotEditable(model.Visible()[1]));
        model.ActivePlugin = "Mod.esp";
        Assert.Null(model.WhyNotEditable(model.Visible()[1]));
        Assert.NotNull(model.WhyNotEditable(model.Visible()[0]));
        model.Saving = true;
        Assert.Contains("saving", model.WhyNotEditable(model.Visible()[1]));
        model.Saving = false;
        model.Filter = "zet";
        model.LoadOrderCount = 16;
        Assert.Equal("1 of 2 globals shown from 16 plugins. Editing Mod.esp (unsaved changes).", model.Status(true));
        model.ActivePluginIsAppended = true;
        Assert.Equal("1 of 2 globals shown from 17 plugins. Editing Mod.esp, added after the 16 plugins of the load order.", model.Status(false));
    }

    [Fact]
    public void TheObjectBrowserListsWinnersWithTheirOverridesAndFilters()
    {
        using (var keywords = PluginFile.Create("Keywords.esp"))
        {
            foreach (var name in new[] { "KwBeta", "KwAlpha" })
            {
                var key = keywords.CreateRawRecord("KYWD");
                keywords.SetSubrecordBytes(key, "EDID", Encoding.ASCII.GetBytes(name + "\0"));
            }
            keywords.Write(Path.Combine(_data.FullName, "Keywords.esp"));
        }
        File.AppendAllLines(PluginList, new[] { "*Keywords.esp" });
        using var gateway = Loaded();

        var globals = gateway.Browse("GLOB", "", null, 100).Rows;
        Assert.Equal(4, globals.Count);
        var overridden = globals.Single(r => r.Key == _secondFloat);
        Assert.Equal(("SecondFloat", "Mod.esp"), (overridden.EditorId, overridden.Plugin));
        Assert.Equal(new[] { "Mod.esp" }, overridden.OverriddenBy);
        Assert.Empty(globals.Single(r => r.Key == _masterFloat).OverriddenBy);
        Assert.Equal(new[] { _modOwn, _secondFloat }.ToHashSet(), gateway.Browse("GLOB", "", "Mod.esp", 100).Rows.Select(r => r.Key).ToHashSet());
        Assert.Equal(new[] { "MasterFloat", "MasterShort" }, gateway.Browse("GLOB", "master", null, 100).Rows.Select(r => r.EditorId).Order());
        Assert.Equal(_modOwn, gateway.Browse("GLOB", _modOwn.ToString(), null, 100).Rows.Single().Key);
        Assert.Contains("KYWD", EditorRadicleGateway.RecordTypes());

        var model = new ObjectBrowserModel { Signature = "KYWD" };
        model.Load(gateway);
        Assert.Equal(new[] { "EditorID", "FormID", "Plugin", "Overridden by" }, model.Columns);
        Assert.Equal(new[] { "KwAlpha", "KwBeta" }, Enumerable.Range(0, model.Count).Select(i => model.Cell(i, 0)));
        Assert.Equal("Keywords.esp", model.Cell(0, 2));
        Assert.Null(model.GlobalAt(0));
        Assert.Equal("2 KYWD records. No active plugin.", model.Status(false));
        model.Filter = "beta";
        model.Load(gateway);
        Assert.Equal(1, model.Count);

        model.Signature = ObjectBrowserModel.GlobalSignature;
        model.Filter = "";
        model.Plugin = "Mod.esp";
        model.Load(gateway);
        Assert.Equal(new[] { "ModLong", "SecondFloat" }, Enumerable.Range(0, model.Count).Select(i => model.Cell(i, 0)));
        Assert.Equal("6", model.Cell(1, ObjectBrowserModel.ValueColumn));
        Assert.Equal(_secondFloat, model.GlobalAt(1)!.Key);
    }

    [Fact]
    public void OneGlobalReadsWithItsEditAndItsMasterValueWithoutTheActivePlugin()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        Assert.Equal("4", gateway.MasterValue(_secondFloat));
        Assert.Equal(("6", "Mod.esp"), (gateway.Global(_secondFloat)!.Value, gateway.Global(_secondFloat)!.Plugin));
        Assert.Null(gateway.MasterValue(_modOwn));
        Assert.Null(gateway.Global(new FormKey("Master.esm", 0xFFFFFF)));

        gateway.SetGlobal(_masterFloat, "2.5");
        Assert.Equal(("2.5", "Mod.esp"), (gateway.Global(_masterFloat)!.Value, gateway.Global(_masterFloat)!.Plugin));
        Assert.Equal("1.5", gateway.MasterValue(_masterFloat));
    }

    [Fact]
    public void ARecordWithStringTableTextsIsNotCopiedIntoAPluginWithoutThem()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        foreach (var key in new[] { _tableName, _emptyTableName, _tableWeapon })
        {
            var why = gateway.WhyNoCopy(key);
            Assert.Contains("string tables", why);
            Assert.Contains("Name", why);
            Assert.All(gateway.Fields(key)!, f => Assert.NotNull(f.WhyReadOnly));
            var refused = Assert.Throws<InvalidOperationException>(() => gateway.SetField(key, gateway.Fields(key)![0].Path, "5"));
            Assert.Equal(why, refused.Message);
        }
        Assert.False(gateway.IsDirty);
        Assert.Null(gateway.WhyNoCopy(_recipe));
    }

    [Fact]
    public void ReadOnlyDisplayIncludesTheValueAndReason()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        var field = gateway.Fields(_recipe)!.Single(f => f.Path == Priority);
        Assert.Equal("2 — Locked", (field with { Text = "2", WhyReadOnly = "Locked" }).ReadOnlyDisplay);
        Assert.Equal("Locked", (field with { Text = null, WhyReadOnly = "Locked" }).ReadOnlyDisplay);
    }

    [Fact]
    public void AFieldRadicleCannotReadShowsReadOnlyInsteadOfBreakingTheRecord()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        var fields = gateway.Fields(_rawDescription)!.ToDictionary(f => f.Path);
        Assert.Contains("can't read", fields[@"COBJ\Description"].WhyReadOnly);
        Assert.Null(fields[@"COBJ\Description"].Text);
        Assert.Equal(FieldShape.Integer, fields[Priority].Shape);
    }

    [Fact]
    public void AnyRecordShowsItsFieldsAndEditsTheOnesItHasThroughTheActivePlugin()
    {
        using (var gateway = Loaded())
        {
            gateway.SelectActivePlugin("Mod.esp");
            var fields = gateway.Fields(_recipe)!.ToDictionary(f => f.Path);
            Assert.Null(gateway.Fields(new FormKey("Master.esm", 0xFFFFFF)));
            Assert.Equal((FieldShape.Integer, "2", "2", null, 65535d), (fields[Priority].Shape, fields[Priority].Text, fields[Priority].MasterText, fields[Priority].WhyReadOnly, fields[Priority].Maximum));
            Assert.Equal(FieldShape.Link, fields[@"COBJ\CreatedObject"].Shape);
            Assert.Equal(FieldShape.Text, fields[@"COBJ\Description"].Shape);
            Assert.Contains("doesn't have this field", fields[@"COBJ\WorkbenchKeyword"].WhyReadOnly);
            Assert.Contains("doesn't have this field", fields[@"COBJ\Description"].WhyReadOnly);
            Assert.Equal(FieldShape.Other, fields[@"COBJ\Category"].Shape);
            Assert.NotNull(fields[@"COBJ\Category"].WhyReadOnly);
            var type = gateway.Fields(_masterShort)!.Single(f => f.Path == @"GLOB\Type");
            Assert.Equal(FieldShape.Choice, type.Shape);
            Assert.Equal((null, null), (type.Refusal("115"), fields[Priority].Refusal("65535")));
            Assert.All(new[] { type.Refusal("1"), fields[Priority].Refusal("65536"), fields[Priority].Refusal("-1"), fields[Priority].Refusal("x") }, Assert.NotNull);

            Assert.Throws<KeyNotFoundException>(() => gateway.SetField(_recipe, @"COBJ\WorkbenchKeyword", _masterFloat.ToString()));
            Assert.False(gateway.IsDirty);
            gateway.SetField(_recipe, Priority, "5");
            Assert.Equal(("5", "2"), (Field(gateway, _recipe, Priority).Text, Field(gateway, _recipe, Priority).MasterText));
            Assert.Equal("Mod.esp", gateway.Browse("COBJ", "MasterRecipe", null, 10).Rows.Single().Plugin);
            gateway.Undo();
            Assert.Equal("2", Field(gateway, _recipe, Priority).Text);
            gateway.Redo();
            gateway.SetField(_recipe, Priority, "6");
            gateway.Undo();
            Assert.Equal("5", Field(gateway, _recipe, Priority).Text);
            gateway.Save();
        }
        using var reloaded = Loaded();
        reloaded.SelectActivePlugin("Mod.esp");
        Assert.Equal(("5", "2"), (Field(reloaded, _recipe, Priority).Text, Field(reloaded, _recipe, Priority).MasterText));
    }

    [Fact]
    public void ALinkFieldIsCheckedEditedUndoneAndSaved()
    {
        const string created = @"COBJ\CreatedObject";
        using (var gateway = Loaded())
        {
            gateway.SelectActivePlugin("Mod.esp");
            var field = Field(gateway, _recipe, created);
            Assert.Equal((FieldShape.Link, _misc.ToString(), _misc.ToString(), null), (field.Shape, field.Text, field.MasterText, field.WhyReadOnly));
            Assert.Throws<ArgumentException>(() => gateway.SetField(_recipe, created, "nonsense"));
            Assert.Throws<KeyNotFoundException>(() => gateway.SetField(_recipe, created, new FormKey("Master.esm", 0xFFFFFF).ToString()));
            Assert.False(gateway.IsDirty);
            gateway.SetField(_recipe, created, _masterFloat.ToString());
            Assert.Contains("wrong_target_type", Assert.Throws<SaveRefusedException>(() => gateway.Save()).Message);
            gateway.Undo();
            Assert.Equal("Master.esm", gateway.Browse("COBJ", "MasterRecipe", null, 10).Rows.Single().Plugin);

            gateway.SetField(_recipe, created, _otherMisc.ToString());
            Assert.Equal((_otherMisc.ToString(), _misc.ToString()), (Field(gateway, _recipe, created).Text, Field(gateway, _recipe, created).MasterText));
            gateway.Undo();
            Assert.Equal(_misc.ToString(), Field(gateway, _recipe, created).Text);
            gateway.Redo();
            gateway.SetField(_recipe, created, "");
            Assert.Equal("", Field(gateway, _recipe, created).Text);
            gateway.Undo();
            gateway.Save();
        }
        using var reloaded = Loaded();
        reloaded.SelectActivePlugin("Mod.esp");
        Assert.Equal((_otherMisc.ToString(), _misc.ToString()), (Field(reloaded, _recipe, created).Text, Field(reloaded, _recipe, created).MasterText));
    }

    [Fact]
    public void ASavedOverrideKeepsItsValuesAndLinksAfterThePluginIsPickedAgain()
    {
        const string created = @"COBJ\CreatedObject";
        using (var gateway = Loaded())
        {
            gateway.SelectActivePlugin("Mod.esp");
            gateway.SetField(_recipe, Priority, "5");
            gateway.SetField(_recipe, created, _otherMisc.ToString());
            gateway.Save();
            gateway.SelectActivePlugin("Mod.esp");
            Assert.Equal(("5", _otherMisc.ToString()), (Field(gateway, _recipe, Priority).Text, Field(gateway, _recipe, created).Text));
            Assert.Equal("Mod.esp", gateway.Browse("COBJ", "MasterRecipe", null, 10).Rows.Single().Plugin);
            gateway.SetField(_recipe, Priority, "6");
            gateway.SetField(_recipe, created, "");
            gateway.Undo();
            gateway.Undo();
            Assert.False(gateway.IsDirty);
            Assert.Equal(("5", _otherMisc.ToString()), (Field(gateway, _recipe, Priority).Text, Field(gateway, _recipe, created).Text));
            gateway.Save();
        }
        using var reloaded = Loaded();
        reloaded.SelectActivePlugin("Mod.esp");
        Assert.Equal(("5", _otherMisc.ToString()), (Field(reloaded, _recipe, Priority).Text, Field(reloaded, _recipe, created).Text));
    }

    [Fact]
    public void AnOverrideKeepsItsReadableTextWhenTheMastersTextCannotBeRead()
    {
        var modPath = Path.Combine(_data.FullName, "Mod.esp");
        using (var session = RadicleEnvironment.Load(new[] { Path.Combine(_data.FullName, "Master.esm"), Path.Combine(_data.FullName, "Second.esm") }))
        using (var mod = PluginFile.Read(modPath))
        {
            mod.CopyRecordVersion(session, session.Winner(_rawDescription)!.Value);
            mod.SetSubrecordBytes(_rawDescription, "DESC", "Fine\0"u8.ToArray());
            mod.SortMasters(session);
            mod.Write(modPath);
        }
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        var field = Field(gateway, _rawDescription, @"COBJ\Description");
        Assert.Equal(("Fine", null, null), (field.Text, field.MasterText, field.WhyReadOnly));
    }
    [Fact]
    public void ARecordSavedInAnotherPluginSinceTheLoadIsNotCopiedFromItsLoadTimeVersion()
    {
        using var gateway = Loaded();
        gateway.SelectActivePlugin("Mod.esp");
        gateway.SetField(_secondFloat, Value, "8");
        gateway.Undo();
        gateway.SetField(_recipe, Priority, "5");
        gateway.Save();
        gateway.CreateActivePlugin(Path.Combine(_data.FullName, "Later.esp"));
        Assert.Null(gateway.WhyNoCopy(_secondFloat));
        Assert.Contains("Load it again", gateway.WhyNoCopy(_recipe));
        Assert.Contains("Load it again", Assert.Throws<InvalidOperationException>(() => gateway.SetField(_recipe, @"COBJ\CreatedObject", _otherMisc.ToString())).Message);
        Assert.False(gateway.IsDirty);
        Assert.Null(gateway.WhyNoCopy(_misc));
    }

    private static RecordField Field(EditorRadicleGateway gateway, FormKey key, string path) => gateway.Fields(key)!.Single(f => f.Path == path);

    private EditorRadicleGateway Loaded(EditorLoadOrder? order = null)
    {
        var gateway = new EditorRadicleGateway();
        gateway.BeginLoad(order ?? EditorRadicleGateway.FromDataFolder(_data.FullName, PluginList, null)).Wait();
        gateway.FinishLoad();
        return gateway;
    }

    private byte[] MasterBytes()
    {
        using var master = PluginFile.Read(Path.Combine(_data.FullName, "Master.esm"));
        return master.ToBytes();
    }

    private static GlobalRow Row(EditorRadicleGateway gateway, FormKey key) => gateway.Globals().Single(r => r.Key == key);

    private static FormKey Global(PluginFile plugin, string editorId, char type, float value)
    {
        var key = plugin.CreateRawRecord("GLOB");
        plugin.SetSubrecordBytes(key, "EDID", Encoding.ASCII.GetBytes(editorId + "\0"));
        plugin.SetSubrecordBytes(key, "FNAM", new[] { (byte)type });
        plugin.SetSubrecordBytes(key, "FLTV", BitConverter.GetBytes(value));
        return key;
    }
}
