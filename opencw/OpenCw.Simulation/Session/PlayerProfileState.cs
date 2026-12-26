using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Session;

public sealed class CoOpQuestProgressLedger
{
    public const string SectionName = "player.coop_quests.json";
    public const int SectionVersion = 1;

    private readonly object _sync = new();
    private readonly Dictionary<string, int> _highestStages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<int>> _completedObjectives = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEmpty
    {
        get
        {
            lock (_sync)
            {
                return _highestStages.Count == 0 && _completedObjectives.Count == 0;
            }
        }
    }

    public IReadOnlyDictionary<string, int> HighestStageByQuest
    {
        get
        {
            lock (_sync)
            {
                return new Dictionary<string, int>(_highestStages, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public IReadOnlyDictionary<string, IReadOnlyCollection<int>> CompletedObjectives
    {
        get
        {
            lock (_sync)
            {
                var snapshot = new Dictionary<string, IReadOnlyCollection<int>>(_completedObjectives.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var (questKey, indices) in _completedObjectives)
                {
                    var sorted = new int[indices.Count];
                    indices.CopyTo(sorted);
                    Array.Sort(sorted);
                    snapshot[questKey] = sorted;
                }

                return snapshot;
            }
        }
    }

    public bool RecordStage(string questKey, int stage)
    {
        if (string.IsNullOrWhiteSpace(questKey) || stage < 0)
        {
            return false;
        }

        var trimmed = questKey.Trim();
        lock (_sync)
        {
            if (_highestStages.TryGetValue(trimmed, out var existing) && stage <= existing)
            {
                return false;
            }

            _highestStages[trimmed] = stage;
            return true;
        }
    }

    public bool RecordObjective(string questKey, int objectiveIndex, bool completed = true)
    {
        if (string.IsNullOrWhiteSpace(questKey) || objectiveIndex < 0)
        {
            return false;
        }

        var trimmed = questKey.Trim();
        lock (_sync)
        {
            if (completed)
            {
                if (!_completedObjectives.TryGetValue(trimmed, out var set))
                {
                    set = new HashSet<int>();
                    _completedObjectives[trimmed] = set;
                }

                return set.Add(objectiveIndex);
            }

            if (_completedObjectives.TryGetValue(trimmed, out var existing) && existing.Remove(objectiveIndex))
            {
                if (existing.Count == 0)
                {
                    _completedObjectives.Remove(trimmed);
                }

                return true;
            }

            return false;
        }
    }

    public int ApplyCatchUpTo(IQuestSceneService questService)
    {
        ArgumentNullException.ThrowIfNull(questService);
        var stages = HighestStageByQuest;
        var objectives = CompletedObjectives;
        var advanced = 0;

        foreach (var (questKey, targetStage) in stages)
        {
            var currentStage = questService.GetQuestStage(questKey);
            if (targetStage > currentStage)
            {
                if (!questService.IsQuestRunning(questKey) && !questService.IsQuestCompleted(questKey))
                {
                    questService.StartQuest(questKey);
                }

                if (questService.SetQuestStage(questKey, targetStage))
                {
                    advanced++;
                }
            }
        }

        foreach (var (questKey, indices) in objectives)
        {
            foreach (var objectiveIndex in indices)
            {
                if (questService.SetObjectiveCompleted(questKey, objectiveIndex, true))
                {
                    advanced++;
                }
            }
        }

        return advanced;
    }

    public void Clear()
    {
        lock (_sync)
        {
            _highestStages.Clear();
            _completedObjectives.Clear();
        }
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        lock (_sync)
        {
            if (_highestStages.Count == 0 && _completedObjectives.Count == 0)
            {
                return new Dictionary<string, byte[]>();
            }

            var stageKeys = new string[_highestStages.Count];
            _highestStages.Keys.CopyTo(stageKeys, 0);
            Array.Sort(stageKeys, StringComparer.OrdinalIgnoreCase);

            var stagesNode = new JsonObject();
            for (var i = 0; i < stageKeys.Length; i++)
            {
                var key = stageKeys[i];
                stagesNode[key] = _highestStages[key];
            }

            var objectiveKeys = new string[_completedObjectives.Count];
            _completedObjectives.Keys.CopyTo(objectiveKeys, 0);
            Array.Sort(objectiveKeys, StringComparer.OrdinalIgnoreCase);

            var objectivesNode = new JsonObject();
            for (var i = 0; i < objectiveKeys.Length; i++)
            {
                var key = objectiveKeys[i];
                var set = _completedObjectives[key];
                var sorted = new int[set.Count];
                set.CopyTo(sorted);
                Array.Sort(sorted);
                var array = new JsonArray();
                for (var j = 0; j < sorted.Length; j++)
                {
                    array.Add(sorted[j]);
                }

                objectivesNode[key] = array;
            }

            var root = new JsonObject
            {
                ["version"] = SectionVersion,
                ["stages"] = stagesNode,
                ["objectives"] = objectivesNode,
            };

            return new Dictionary<string, byte[]>
            {
                [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()),
            };
        }
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var loadedStages = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var loadedObjectives = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);

        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("coop quest progress is not an object");
                if ((int?)root["version"] != SectionVersion)
                {
                    throw new FormatException("unsupported coop quest progress version");
                }

                if (root["stages"] is JsonObject stagesNode)
                {
                    foreach (var pair in stagesNode)
                    {
                        var stage = pair.Value?.GetValue<int>()
                            ?? throw new FormatException("coop quest stage is malformed");
                        if (string.IsNullOrWhiteSpace(pair.Key) || stage < 0)
                        {
                            throw new FormatException("coop quest stage entry is invalid");
                        }

                        loadedStages[pair.Key.Trim()] = stage;
                    }
                }

                if (root["objectives"] is JsonObject objectivesNode)
                {
                    foreach (var pair in objectivesNode)
                    {
                        if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is not JsonArray list)
                        {
                            throw new FormatException("coop quest objectives entry is malformed");
                        }

                        var set = new HashSet<int>();
                        foreach (var item in list)
                        {
                            var index = item?.GetValue<int>()
                                ?? throw new FormatException("coop quest objective index is malformed");
                            if (index < 0)
                            {
                                throw new FormatException("coop quest objective index is negative");
                            }

                            set.Add(index);
                        }

                        if (set.Count > 0)
                        {
                            loadedObjectives[pair.Key.Trim()] = set;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("coop quest progress is malformed", ex);
            }
        }

        lock (_sync)
        {
            _highestStages.Clear();
            foreach (var (key, stage) in loadedStages)
            {
                _highestStages[key] = stage;
            }

            _completedObjectives.Clear();
            foreach (var (key, indices) in loadedObjectives)
            {
                _completedObjectives[key] = indices;
            }
        }
    }
}

public sealed class PlayerProfileState
{
    public const double DefaultEndurance = 1.0;
    public const double DefaultAgility = 1.0;
    public const int DefaultLevel = 1;

    public static double DefaultMaxHealth => PlayerHealth.VitalsCurve.MaxHealthFor(DefaultEndurance, DefaultLevel);

    public static double DefaultMaxActionPoints => PlayerHealth.VitalsCurve.MaxActionPointsFor(DefaultAgility);

    public PlayerProfileState(
        PlayerId playerId,
        string? accountId = null,
        string? displayName = null,
        PlayerExperience? experience = null,
        PlayerPerks? perks = null,
        PlayerItems? items = null,
        PlayerFactions? factions = null,
        PlayerStats? stats = null,
        PlayerSettlements? settlements = null,
        PlayerVitals? vitals = null,
        PlayerLimbs? limbs = null,
        double? endurance = null,
        double? agility = null,
        int level = DefaultLevel,
        PlayerVitalsCurve? vitalsCurve = null)
    {
        if (!playerId.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(playerId), "PlayerId must be valid.");
        }

        PlayerId = playerId;
        RefKey = PlayerIdentity.RefKeyFor(playerId);
        AccountId = accountId ?? string.Empty;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? RefKey : displayName;
        Experience = experience ?? new PlayerExperience();
        Perks = perks ?? new PlayerPerks();
        Items = items ?? new PlayerItems();
        Factions = factions ?? new PlayerFactions();
        Stats = stats ?? new PlayerStats();
        Settlements = settlements ?? new PlayerSettlements();
        Vitals = vitals ?? CreateVitalsForStats(endurance ?? DefaultEndurance, agility ?? DefaultAgility, level, vitalsCurve);
        Limbs = limbs ?? new PlayerLimbs();
        LastCellKey = string.Empty;
        LastTransform = EngineTransform.Identity;
    }

    public PlayerId PlayerId { get; }

    public string RefKey { get; }

    public string DisplayName { get; set; }

    public string AccountId { get; set; }

    public string LastCellKey { get; set; }

    public EngineTransform LastTransform { get; set; }

    public PlayerExperience Experience { get; }

    public PlayerPerks Perks { get; }

    public PlayerItems Items { get; }

    public PlayerFactions Factions { get; }

    public PlayerStats Stats { get; }

    public PlayerSettlements Settlements { get; }

    public PlayerVitals Vitals { get; private set; }

    public PlayerLimbs Limbs { get; }

    public CoOpQuestProgressLedger CoOpQuestProgress { get; } = new();

    public void AttachVitals(PlayerVitals vitals)
    {
        ArgumentNullException.ThrowIfNull(vitals);
        Vitals = vitals;
    }

    public void ApplyStatsToVitals(
        double endurance,
        double agility,
        int level = DefaultLevel,
        PlayerVitalsCurve? curve = null)
    {
        Vitals = CreateVitalsForStats(endurance, agility, level, curve);
    }

    public static PlayerVitals CreateVitalsForStats(
        double endurance,
        double agility,
        int level = DefaultLevel,
        PlayerVitalsCurve? curve = null)
    {
        var safeEndurance = double.IsFinite(endurance) && endurance >= 0.0 ? endurance : DefaultEndurance;
        var safeAgility = double.IsFinite(agility) && agility >= 0.0 ? agility : DefaultAgility;
        var safeLevel = Math.Max(1, level);
        var activeCurve = curve ?? PlayerHealth.VitalsCurve;
        var rawMaxHealth = activeCurve.MaxHealthFor(safeEndurance, safeLevel);
        var rawMaxActionPoints = activeCurve.MaxActionPointsFor(safeAgility);
        var maxHealth = double.IsFinite(rawMaxHealth) && rawMaxHealth > 0.0 ? rawMaxHealth : 1.0;
        var maxActionPoints = double.IsFinite(rawMaxActionPoints) && rawMaxActionPoints > 0.0 ? rawMaxActionPoints : 1.0;
        return new PlayerVitals(maxHealth, maxHealth, maxActionPoints, maxActionPoints);
    }

    public static PlayerVitals CreateDefaultVitals() =>
        CreateVitalsForStats(DefaultEndurance, DefaultAgility, DefaultLevel);

    public static PlayerProfileState CreatePrimarySinglePlayer(string accountId = "local", string displayName = "Player") =>
        new(
            PlayerId.Primary,
            accountId,
            displayName,
            PlayerExperience.Current,
            PlayerPerks.Current,
            PlayerItems.Current,
            PlayerFactions.Current,
            PlayerStats.Current,
            PlayerSettlements.Current,
            PlayerHealth.Current ?? CreateDefaultVitals(),
            PlayerLimbs.Current);
}
