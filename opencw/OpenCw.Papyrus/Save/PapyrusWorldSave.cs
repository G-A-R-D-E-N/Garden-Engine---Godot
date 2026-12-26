using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class QuestStateSave
{
    public const string SectionName = "quest.state.json";
    public const int CurrentVersion = 3;

    public static IReadOnlyDictionary<string, byte[]> Sections(QuestStateMachine? machine)
    {
        var snapshot = machine?.Capture() ?? QuestStateSnapshot.Empty;
        return snapshot.IsEmpty
            ? new Dictionary<string, byte[]>()
            : new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(snapshot)) };
    }

    public static QuestStateSnapshot Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : QuestStateSnapshot.Empty;

    public static string Serialize(QuestStateSnapshot snapshot)
    {
        var quests = new JsonArray();
        foreach (var entry in snapshot.Quests.OrderBy(entry => entry.Quest, StringComparer.Ordinal))
        {
            var node = new JsonObject { ["quest"] = entry.Quest };
            if (entry.State is { } state) node["state"] = state.ToString();
            if (entry.Stage is { } stage) node["stage"] = stage;
            node["done"] = new JsonArray(entry.Done.Order().Select(done => (JsonNode)done).ToArray());
            if (entry.Active) node["active"] = true;
            if (entry.Completed) node["completed"] = true;
            if (entry.Started) node["started"] = true;
            if (entry.Announced is { } announced) node["announced"] = announced;
            if (entry.Failed) node["failed"] = true;
            if (entry.Shutdown != QuestShutdown.None) node["shutdown"] = (int)entry.Shutdown;
            if (entry.KeepInstance) node["keepInstance"] = true;
            if (entry.Journal is { Count: > 0 } journal)
                node["journal"] = new JsonArray(journal.OrderBy(item => item.Stage).Select(item => (JsonNode)new JsonObject { ["stage"] = item.Stage, ["entry"] = item.Entry }).ToArray());
            if (entry.Objectives is { Count: > 0 } objectives)
                node["objectives"] = new JsonArray(objectives.OrderBy(item => item.Id).Select(item => (JsonNode)new JsonObject
                {
                    ["id"] = item.Id, ["displayed"] = item.Displayed, ["completed"] = item.Completed, ["failed"] = item.Failed,
                }).ToArray());
            quests.Add(node);
        }
        var root = new JsonObject { ["version"] = CurrentVersion, ["quests"] = quests };
        if (snapshot.QueuedOrEmpty.Count != 0)
            root["queued"] = new JsonArray(snapshot.QueuedOrEmpty.Select(queued => (JsonNode)new JsonObject
            {
                ["quest"] = queued.Quest, ["stage"] = queued.Stage, ["log"] = queued.LogEntry, ["script"] = queued.Script, ["function"] = queued.Function,
            }).ToArray());
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
    }

    public static QuestStateSnapshot Deserialize(string json)
    {
        JsonObject root;
        var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
        try
        {
            root = JsonNode.Parse(json, documentOptions: options) as JsonObject ?? throw new FormatException("the quest state must be a JSON object");
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("the quest state is not valid JSON", error); }

        var version = root["version"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : throw new FormatException("the quest state needs an integer version");
        if (version is not (1 or 2 or CurrentVersion)) throw new FormatException($"unsupported quest state version {version}");
        if (root["quests"] is not JsonArray entries) throw new FormatException("the quest state needs a quests array");

        var quests = new List<QuestStateEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in entries)
        {
            if (node is not JsonObject entry) throw new FormatException("a quest state must be an object");
            var quest = entry["quest"] is JsonValue q && q.TryGetValue<string>(out var key) && key.Length > 0 ? key : throw new FormatException("a quest state needs a non-empty text 'quest'");
            if (!seen.Add(quest)) throw new FormatException($"quest {quest} appears twice");
            quests.Add(new QuestStateEntry(quest, State(entry, quest), Stage(entry, quest), Done(entry, quest), Flag(entry, quest, "active"), Objectives(entry, quest), Flag(entry, quest, "completed"), Flag(entry, quest, "started"), Flag(entry, quest, "failed"), Journal(entry, quest), entry.ContainsKey("announced") ? Flag(entry, quest, "announced") : null, Shutdown(entry, quest), Flag(entry, quest, "keepInstance")));
        }
        var snapshot = new QuestStateSnapshot(quests, Queued(root));
        snapshot.Validate();
        return snapshot;
    }

    private static QuestShutdown Shutdown(JsonObject entry, string quest)
    {
        if (!entry.ContainsKey("shutdown")) return QuestShutdown.None;
        const QuestShutdown All = QuestShutdown.StagesDue | QuestShutdown.Reset | QuestShutdown.Start;
        return entry["shutdown"] is JsonValue value && value.TryGetValue<int>(out var bits) && (bits & ~(int)All) == 0
            ? (QuestShutdown)bits : throw new FormatException($"quest {quest} has an unknown shutdown mark");
    }

    private static IReadOnlyList<QuestJournalEntry>? Journal(JsonObject entry, string quest)
    {
        if (!entry.ContainsKey("journal")) return null;
        if (entry["journal"] is not JsonArray array) throw new FormatException($"quest {quest} needs a journal array");
        var result = new List<QuestJournalEntry>();
        foreach (var node in array)
        {
            if (node is not JsonObject item || item["stage"] is not JsonValue stage || !stage.TryGetValue<int>(out var number)
                || item["entry"] is not JsonValue log || !log.TryGetValue<int>(out var index) || result.Any(seen => seen.Stage == number))
                throw new FormatException($"quest {quest} journal needs one integer entry per integer stage");
            result.Add(new QuestJournalEntry(number, index));
        }
        return result;
    }

    private static IReadOnlyList<QuestObjectiveEntry>? Objectives(JsonObject entry, string quest)
    {
        if (!entry.ContainsKey("objectives")) return null;
        if (entry["objectives"] is not JsonArray array) throw new FormatException($"quest {quest} needs an objectives array");
        var result = new List<QuestObjectiveEntry>();
        foreach (var node in array)
        {
            if (node is not JsonObject objective || objective["id"] is not JsonValue id || !id.TryGetValue<int>(out var number))
                throw new FormatException($"quest {quest} objective needs an integer id");
            result.Add(new QuestObjectiveEntry(number, ObjectiveFlag(objective, quest, "displayed"), ObjectiveFlag(objective, quest, "completed"), ObjectiveFlag(objective, quest, "failed")));
        }
        return result;
    }

    private static bool ObjectiveFlag(JsonObject objective, string quest, string name) =>
        objective[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : throw new FormatException($"quest {quest} objective needs a boolean {name}");

    private static List<QueuedFragment> Queued(JsonObject root)
    {
        var queued = new List<QueuedFragment>();
        if (!root.ContainsKey("queued")) return queued;
        if (root["queued"] is not JsonArray array) throw new FormatException("the quest state needs a queued array");
        foreach (var node in array)
        {
            if (node is not JsonObject entry) throw new FormatException("a queued fragment must be an object");
            queued.Add(new QueuedFragment(QueuedText(entry, "quest"), QueuedInt(entry, "stage"), QueuedInt(entry, "log"), QueuedText(entry, "script"), QueuedText(entry, "function")));
        }
        return queued;
    }

    private static string QueuedText(JsonObject entry, string key) =>
        entry[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : throw new FormatException($"a queued fragment needs a non-empty text '{key}'");

    private static int QueuedInt(JsonObject entry, string key) =>
        entry[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : throw new FormatException($"a queued fragment needs an integer '{key}'");

    private static QuestState? State(JsonObject entry, string quest)
    {
        if (!entry.ContainsKey("state")) return null;
        return entry["state"] is JsonValue value && value.TryGetValue<string>(out var text)
            && Enum.TryParse<QuestState>(text, ignoreCase: false, out var state) && Enum.IsDefined(state) && state.ToString() == text
            ? state : throw new FormatException($"quest {quest} has an unknown state");
    }

    private static int? Stage(JsonObject entry, string quest)
    {
        if (!entry.ContainsKey("stage")) return null;
        return entry["stage"] is JsonValue value && value.TryGetValue<int>(out var stage)
            ? stage : throw new FormatException($"quest {quest} needs an integer stage");
    }

    private static bool Flag(JsonObject entry, string quest, string name)
    {
        if (!entry.ContainsKey(name)) return false;
        return entry[name] is JsonValue value && value.TryGetValue<bool>(out var flag)
            ? flag : throw new FormatException($"quest {quest} needs a boolean {name}");
    }

    private static int[] Done(JsonObject entry, string quest)
    {
        if (entry["done"] is not JsonArray array) throw new FormatException($"quest {quest} needs a done array");
        var done = array.Select(node => node is JsonValue value && value.TryGetValue<int>(out var stage)
            ? stage : throw new FormatException($"quest {quest} done holds a non-integer")).ToArray();
        if (done.Distinct().Count() != done.Length) throw new FormatException($"quest {quest} lists a done stage twice");
        return done;
    }
}

public sealed record SceneStateSnapshot(IReadOnlyList<SceneRunState> Runs, IReadOnlyList<ForcedAlias> Aliases, IReadOnlyList<AliasCollection>? Collections = null, IReadOnlyList<AliasGrant>? Grants = null, IReadOnlyList<RefText>? TextData = null)
{
    public static SceneStateSnapshot Empty { get; } = new(Array.Empty<SceneRunState>(), Array.Empty<ForcedAlias>());

    public IReadOnlyList<AliasCollection> CollectionList => Collections ?? Array.Empty<AliasCollection>();

    public IReadOnlyList<AliasGrant> GrantList => Grants ?? Array.Empty<AliasGrant>();

    public IReadOnlyList<RefText> TextList => TextData ?? Array.Empty<RefText>();

    public bool IsEmpty => Runs.Count == 0 && Aliases.Count == 0 && CollectionList.Count == 0 && GrantList.Count == 0 && TextList.Count == 0;
}

public static class SceneStateSave
{
    public const string SectionName = "scene.state.json";
    public const int CurrentVersion = 1;

    public static IReadOnlyDictionary<string, byte[]> Sections(IEnumerable<SceneRunState> runs, QuestAliasResolver? aliases)
    {
        var snapshot = new SceneStateSnapshot(runs.DistinctBy(run => run.Scene).ToArray(), aliases?.Capture() ?? Array.Empty<ForcedAlias>(), aliases?.CaptureCollections(), aliases?.Grants.Capture(), aliases?.Grants.TextData.Capture());
        return snapshot.IsEmpty
            ? new Dictionary<string, byte[]>()
            : new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(Serialize(snapshot)) };
    }

    public static SceneStateSnapshot Read(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? Deserialize(Encoding.UTF8.GetString(payload)) : SceneStateSnapshot.Empty;

    public static void Restore(SceneStateSnapshot snapshot, SceneRuntime? scenes, QuestAliasResolver? aliases, SceneResumeQueue? resumes)
    {
        scenes?.StopAll();
        scenes?.ForgetReports();
        resumes?.Clear();
        aliases?.ClearAll();
        aliases?.Restore(snapshot.Aliases, snapshot.CollectionList);
        aliases?.Grants.Restore(snapshot.GrantList);
        aliases?.Grants.TextData.Restore(snapshot.TextList);
        if (scenes is not null) resumes?.Follow(scenes);
        resumes?.Enqueue(snapshot.Runs);
    }

    public static string Serialize(SceneStateSnapshot snapshot)
    {
        var runs = new JsonArray(snapshot.Runs.OrderBy(run => run.Scene, StringComparer.Ordinal).Select(run =>
        {
            var node = new JsonObject { ["scene"] = run.Scene, ["phase"] = run.Phase };
            if (run.WalkAway) node["walkAway"] = true;
            return (JsonNode)node;
        }).ToArray());
        var aliases = new JsonArray(snapshot.Aliases.Select(alias =>
        {
            var node = new JsonObject { ["quest"] = alias.Quest, ["alias"] = alias.Alias };
            if (alias.RefKey is not null) node["ref"] = alias.RefKey;
            return (JsonNode)node;
        }).ToArray());
        var result = new JsonObject { ["version"] = CurrentVersion, ["runs"] = runs, ["aliases"] = aliases };
        if (snapshot.CollectionList.Count > 0)
            result["collections"] = new JsonArray(snapshot.CollectionList.Select(collection => (JsonNode)new JsonObject
            {
                ["quest"] = collection.Quest, ["alias"] = collection.Alias, ["refs"] = new JsonArray(collection.Refs.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray()),
            }).ToArray());
        if (snapshot.GrantList.Count > 0)
            result["grants"] = new JsonArray(snapshot.GrantList.Select(grant =>
            {
                var node = new JsonObject
                {
                    ["quest"] = grant.Quest, ["alias"] = grant.Alias, ["ref"] = grant.RefKey,
                    ["kind"] = grant.Kind.ToString(), ["form"] = grant.Form, ["count"] = grant.Count,
                };
                if (grant.Applied) node["applied"] = true;
                return (JsonNode)node;
            }).ToArray());
        if (snapshot.TextList.Count > 0)
            result["text"] = new JsonArray(snapshot.TextList.Select(entry => (JsonNode)new JsonObject
            {
                ["ref"] = entry.RefKey, ["token"] = entry.Token, ["form"] = entry.Form,
            }).ToArray());
        return result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" });
    }

    public static SceneStateSnapshot Deserialize(string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ?? throw new FormatException("the scene state must be a JSON object"); }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new FormatException("the scene state is not valid JSON", error); }
        var version = root["version"] is JsonValue v && v.TryGetValue<int>(out var number) ? number : throw new FormatException("the scene state needs an integer version");
        if (version != CurrentVersion) throw new FormatException($"unsupported scene state version {version}");
        return new SceneStateSnapshot(ReadRuns(root), ReadAliases(root), ReadCollections(root), ReadGrants(root), ReadTextData(root));
    }

    private static List<SceneRunState> ReadRuns(JsonObject root)
    {
        var runs = new List<SceneRunState>();
        foreach (var node in Items(root, "runs"))
        {
            var scene = Text(node, "scene");
            var phase = Int(node, "phase");
            if (phase < -1) throw new FormatException($"scene {scene} has phase {phase}");
            if (runs.Any(run => run.Scene == scene)) throw new FormatException($"scene {scene} appears twice");
            runs.Add(new SceneRunState(scene, phase, node["walkAway"] is JsonValue flag && flag.TryGetValue<bool>(out var walkAway) && walkAway));
        }
        return runs;
    }

    private static List<ForcedAlias> ReadAliases(JsonObject root)
    {
        var aliases = new List<ForcedAlias>();
        foreach (var node in Items(root, "aliases"))
        {
            var quest = Text(node, "quest");
            var alias = Int(node, "alias");
            if (aliases.Any(entry => entry.Quest == quest && entry.Alias == alias)) throw new FormatException($"alias {alias} of quest {quest} appears twice");
            aliases.Add(new ForcedAlias(quest, alias, node.ContainsKey("ref") ? Text(node, "ref") : null));
        }
        return aliases;
    }

    private static List<AliasCollection> ReadCollections(JsonObject root)
    {
        var collections = new List<AliasCollection>();
        if (root.ContainsKey("collections"))
            foreach (var node in Items(root, "collections"))
            {
                var quest = Text(node, "quest");
                var alias = Int(node, "alias");
                if (collections.Any(entry => entry.Quest == quest && entry.Alias == alias)) throw new FormatException($"collection {alias} of quest {quest} appears twice");
                var refs = (node["refs"] as JsonArray ?? throw new FormatException("a collection needs a refs array"))
                    .Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : throw new FormatException("a collection ref must be non-empty text")).ToArray();
                if (refs.Distinct(StringComparer.OrdinalIgnoreCase).Count() != refs.Length) throw new FormatException($"collection {alias} of quest {quest} lists a reference twice");
                collections.Add(new AliasCollection(quest, alias, refs));
            }
        return collections;
    }

    private static List<AliasGrant> ReadGrants(JsonObject root)
    {
        var grants = new List<AliasGrant>();
        if (root.ContainsKey("grants"))
            foreach (var node in Items(root, "grants"))
                grants.Add(new AliasGrant(Text(node, "quest"), Int(node, "alias"), Text(node, "ref"),
                    Enum.TryParse<Radicle.Interop.Native.QuestAliasLinkKind>(Text(node, "kind"), out var kind) ? kind : throw new FormatException("a grant has an unknown kind"),
                    Text(node, "form"), Int(node, "count"), node["applied"] is JsonValue flag && flag.TryGetValue<bool>(out var applied) && applied));
        return grants;
    }

    private static RefText[] ReadTextData(JsonObject root) => root.ContainsKey("text")
        ? Items(root, "text").Select(node => new RefText(Text(node, "ref"), Text(node, "token"), Text(node, "form"))).ToArray()
        : [];

    internal static IEnumerable<JsonObject> Items(JsonObject root, string key)
    {
        if (root[key] is not JsonArray array) throw new FormatException($"the scene state needs a {key} array");
        return array.Select(node => node as JsonObject ?? throw new FormatException($"a {key} entry must be an object")).ToArray();
    }

    internal static string Text(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : throw new FormatException($"a scene state entry needs a non-empty text '{key}'");

    internal static int Int(JsonObject node, string key) =>
        node[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : throw new FormatException($"a scene state entry needs an integer '{key}'");
}
