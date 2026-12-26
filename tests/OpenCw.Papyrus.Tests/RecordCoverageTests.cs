using OpenCommonwealth.Services.Papyrus.Records;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class RecordCoverageTests
{
    private sealed record RecordUses(Dictionary<ushort, string> ConditionFunctions, Dictionary<ushort, string> SceneActionTypes, string[] KnownGaps);

    [Fact]
    public void EverythingTheListedRecordsUseIsHandledOrIsAKnownGap()
    {
        var assembly = typeof(RecordCoverageTests).Assembly;
        var lists = assembly.GetManifestResourceNames().Where(name => name.EndsWith(".coverage.json")).ToArray();
        Assert.NotEmpty(lists);
        foreach (var list in lists)
        {
            using var data = assembly.GetManifestResourceStream(list)!;
            var uses = JsonSerializer.Deserialize<RecordUses>(data, JsonSerializerOptions.Web)!;

            var unhandled = UnansweredConditions(uses.ConditionFunctions.Keys)
                .Concat(uses.SceneActionTypes.Keys.Where(SceneActionSkipped).Select(type => $"scene {(SceneActionType)type}"))
                .ToArray();
            var known = uses.KnownGaps.Where(gap => gap.StartsWith("condition ") || gap.StartsWith("scene ")).ToArray();

            var added = string.Join(", ", unhandled.Except(known));
            var closed = string.Join(", ", known.Except(unhandled));
            Assert.True(added.Length == 0, $"{list} uses these and nothing handles them: {added}");
            Assert.True(closed.Length == 0, $"These are handled now, so remove them from knownGaps in {list}: {closed}");
        }
    }

    [Fact]
    public void LevelledListsAskTheRecordsOnceForTheLevelDifference()
    {
        var records = DispatchProxy.Create<IRecordEnvironment, AskedSettings>();
        var source = new OpenCommonwealth.Services.Papyrus.Host.RadicleLeveledFormSource(records);
        for (int entry = 0; entry < 3; entry++) Assert.Null(source.MaxLevelDifference);
        Assert.Equal(["iMaxPlayerLevelDiff"], ((AskedSettings)(object)records).Names);
    }

    [RealDataFact]
    [Trait("Category", "RealData")]
    public void AGameSettingIsReadFromTheRecordsOnceAndKeepsItsValue()
    {
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        foreach (var (name, field) in new[] { ("iMaxPlayerLevelDiff", "GMST\\IntegerValue"), ("iHoursToRespawnCell", "GMST\\IntegerValue"), ("fDialogueMaxDistance", "GMST\\FloatValue"), ("iNoSettingOfThisName", "GMST\\IntegerValue") })
        {
            var written = environment.FindEditorId(name, "GMST") is { } record ? environment.GetField(record, field) : null;
            var first = OpenCommonwealth.Services.Ui.Records.RadicleEditorIdIndex.GameSetting(environment, name, field);
            Assert.Equal(written, first);
            Assert.Same(first, OpenCommonwealth.Services.Ui.Records.RadicleEditorIdIndex.GameSetting(environment, name, field));
        }
        Assert.NotNull(OpenCommonwealth.Services.Ui.Records.RadicleEditorIdIndex.GameSetting(environment, "iHoursToRespawnCell", "GMST\\IntegerValue"));
    }

    private static List<string> UnansweredConditions(IEnumerable<ushort> functions)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".esm");
        try
        {
            var name = Path.GetFileName(path);
            using (var plugin = PluginFile.Create(name))
            {
                plugin.SetNextFormId(0x800);
                plugin.CreateRawRecord("QUST", 131);
                File.WriteAllBytes(path, plugin.ToBytes());
            }
            using var env = RadicleEnvironment.Load(new[] { path });
            var quest = env.Winner(new FormKey(name, 0x800)) ?? throw new InvalidOperationException("the test quest did not load");
            var store = typeof(StoreLiveState).GetInterfaceMap(typeof(IConditionLiveState));
            var unanswered = new List<string>();
            foreach (var function in functions)
            {
                var state = DispatchProxy.Create<IConditionLiveState, AskedState>();
                env.ConditionInputs(quest, [new RadicleCondition(0, 0, function, 0, 0x800, 0, 0, 0, 0, null, null)], state);
                var at = Array.IndexOf(store.InterfaceMethods, ((AskedState)(object)state).Asked);
                var live = at >= 0 && store.TargetMethods[at].DeclaringType == typeof(StoreLiveState);
                if (!live && !SceneCompletionHandles(env, quest, new FormKey(name, 0x800), function)
                    && !PackageLocationConditionTests.EvaluationAnswers(function))
                    unanswered.Add($"condition {Radicle.Interop.ConditionFunctions.Info(function)?.Name ?? function.ToString()}");
            }
            return unanswered;
        }
        finally { File.Delete(path); }
    }

    private static bool SceneCompletionHandles(RadicleEnvironment env, Radicle.Interop.Record record, FormKey self, ushort function) =>
        new[]
        {
            new DialogueCondition(0, 0, function, 0, 0x800, 0, 0, 0, 0, null, null),
            new DialogueCondition(0x02, 0, function, 0, 0x800, 0, 2, 0x800, 0, null, null),
            new DialogueCondition(0, 0, function, 0, 0x800, 0, 5, 0, 0, null, null),
        }.Any(probe => RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), record, self, [new SceneAction(0, null, 1, 0, 0, 0, 0, Array.Empty<ScenePayload>())], [probe])?.Any(row => !row.Live) == true);

    private static bool SceneActionSkipped(ushort type)
    {
        var notes = new List<string>();
        RadicleSceneSource.ReadAction(new SceneAction(type, null, 1, 7, 0, 0, 0, Array.Empty<ScenePayload>()), new List<string>(), notes: notes);
        return notes.Any(note => note.Contains("unsupported type"));
    }
}

public class AskedState : DispatchProxy
{
    public MethodInfo? Asked { get; private set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Asked ??= targetMethod;
        return null;
    }
}

public class AskedSettings : DispatchProxy
{
    public List<string> Names { get; } = [];

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (args is [string name, ..]) Names.Add(name);
        return null;
    }
}
