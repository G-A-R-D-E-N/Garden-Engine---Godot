namespace OpenCommonwealth.Core.Mods.Patchers;

public sealed record DataPatchTargetRecord(
    PatchFormRef FormRef,
    string RecordType,
    string? EditorId = null,
    string? DisplayName = null,
    IReadOnlyCollection<string>? Keywords = null);

public interface IDataPatchTarget
{
    IReadOnlyList<DataPatchTargetRecord> EnumerateRecords(string? recordTypeFilter);

    bool ApplyRule(DataPatchTargetRecord target, DataPatchRule rule);
}

public sealed record DataPatchApplyResult(
    int RulesEvaluated,
    int ApplicationsSucceeded,
    int ApplicationsSkipped);

public static class DataPatcherScanner
{
    public static DataPatchPlan ScanDataRoots(
        IReadOnlyList<string> dataRoots,
        IReadOnlySet<string>? suppressedDirs = null)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);

        var suppressedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (suppressedDirs is not null)
        {
            foreach (var dir in suppressedDirs)
            {
                if (!string.IsNullOrWhiteSpace(dir))
                    suppressedSet.Add(Path.GetFullPath(dir));
            }
        }

        var discovered = new List<(string RelativeKey, string FullPath, PatcherFormat Format)>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in dataRoots)
        {
            if (string.IsNullOrWhiteSpace(rawRoot))
                continue;

            var fullRoot = Path.GetFullPath(rawRoot);
            if (!Directory.Exists(fullRoot) || suppressedSet.Contains(fullRoot))
                continue;

            AddMatches(fullRoot, fullRoot, "*_DISTR.ini", SearchOption.TopDirectoryOnly, PatcherFormat.Spid, discovered, seenFiles);
            AddMatches(fullRoot, fullRoot, "*_KID.ini", SearchOption.TopDirectoryOnly, PatcherFormat.Kid, discovered, seenFiles);
            AddMatches(fullRoot, fullRoot, "*_SWAP.ini", SearchOption.TopDirectoryOnly, PatcherFormat.BaseObjectSwapper, discovered, seenFiles);

            var robCoDir = Path.Combine(fullRoot, "F4SE", "Plugins", "RobCo_Patcher");
            if (Directory.Exists(robCoDir))
                AddMatches(fullRoot, robCoDir, "*.ini", SearchOption.AllDirectories, PatcherFormat.RobCoPatcher, discovered, seenFiles);
        }

        discovered.Sort((a, b) =>
        {
            var relCmp = StringComparer.OrdinalIgnoreCase.Compare(a.RelativeKey, b.RelativeKey);
            if (relCmp != 0) return relCmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath);
        });

        var rules = new List<DataPatchRule>();
        var diagnostics = new List<DataPatchDiagnostic>();
        var sourceFiles = new List<string>(discovered.Count);

        foreach (var (_, fullPath, format) in discovered)
        {
            sourceFiles.Add(fullPath);
            var parsed = DataPatcherParser.ParseFile(fullPath, format);
            rules.AddRange(parsed.Rules);
            diagnostics.AddRange(parsed.Diagnostics);
        }

        return new DataPatchPlan(rules, diagnostics, sourceFiles);
    }

    private static void AddMatches(
        string rootDir,
        string searchDir,
        string pattern,
        SearchOption option,
        PatcherFormat format,
        List<(string RelativeKey, string FullPath, PatcherFormat Format)> discovered,
        HashSet<string> seenFiles)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(searchDir, pattern, option))
            {
                var fullPath = Path.GetFullPath(file);
                if (!seenFiles.Add(fullPath))
                    continue;

                var rel = Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/');
                discovered.Add((rel, fullPath, format));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public static class DataPatchApplicator
{
    public static DataPatchApplyResult Apply(
        DataPatchPlan plan,
        IDataPatchTarget target,
        double? chanceRollOverride = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(target);

        var rulesEvaluated = 0;
        var applied = 0;
        var skipped = 0;

        foreach (var rule in plan.Rules)
        {
            rulesEvaluated++;
            var candidates = target.EnumerateRecords(rule.RecordTypeFilter);
            foreach (var record in candidates)
            {
                if (!MatchesFilters(record, rule))
                {
                    skipped++;
                    continue;
                }

                if (!PassesChance(record, rule, chanceRollOverride))
                {
                    skipped++;
                    continue;
                }

                if (target.ApplyRule(record, rule))
                    applied++;
                else
                    skipped++;
            }
        }

        return new DataPatchApplyResult(rulesEvaluated, applied, skipped);
    }

    private static bool MatchesFilters(DataPatchTargetRecord record, DataPatchRule rule)
    {
        if (rule.ModNameFilters is { Count: > 0 })
        {
            var plugin = record.FormRef.PluginName;
            if (string.IsNullOrEmpty(plugin) ||
                !rule.ModNameFilters.Any(m => m.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        if (rule.FormFilters.Count > 0)
        {
            var matchedForm = false;
            foreach (var filter in rule.FormFilters)
            {
                if (filter.Matches(record.FormRef))
                {
                    matchedForm = true;
                    break;
                }

                if (record.Keywords is not null &&
                    !string.IsNullOrEmpty(filter.EditorId) &&
                    record.Keywords.Any(k => k.Equals(filter.EditorId, StringComparison.OrdinalIgnoreCase)))
                {
                    matchedForm = true;
                    break;
                }
            }

            if (!matchedForm)
                return false;
        }

        if (rule.StringFilters.Count > 0)
        {
            var hasPositive = false;
            var matchedPositive = false;
            foreach (var rawFilter in rule.StringFilters)
            {
                if (string.IsNullOrWhiteSpace(rawFilter))
                    continue;

                var negated = rawFilter.StartsWith('-');
                var term = negated ? rawFilter[1..].Trim() : rawFilter.Trim();
                if (term.Length == 0)
                    continue;

                var hit = (!string.IsNullOrEmpty(record.EditorId) &&
                           record.EditorId.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                          (!string.IsNullOrEmpty(record.DisplayName) &&
                           record.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase));

                if (negated)
                {
                    if (hit)
                        return false;
                }
                else
                {
                    hasPositive = true;
                    if (hit)
                        matchedPositive = true;
                }
            }

            if (hasPositive && !matchedPositive)
                return false;
        }

        return true;
    }

    private static bool PassesChance(DataPatchTargetRecord record, DataPatchRule rule, double? chanceRollOverride)
    {
        if (rule.ChancePercent >= 100)
            return true;
        if (rule.ChancePercent <= 0)
            return false;

        var roll = chanceRollOverride ?? DeterministicRoll(record.FormRef.Raw, rule.SourceFile, rule.LineNumber);
        return roll < rule.ChancePercent;
    }

    private static double DeterministicRoll(string recordRaw, string sourceFile, int lineNumber)
    {
        unchecked
        {
            uint hash = 2166136261u;
            foreach (var ch in recordRaw)
                hash = (hash ^ char.ToUpperInvariant(ch)) * 16777619u;
            foreach (var ch in sourceFile)
                hash = (hash ^ char.ToUpperInvariant(ch)) * 16777619u;
            hash = (hash ^ (uint)lineNumber) * 16777619u;
            return hash % 100u;
        }
    }
}

/// <summary>
/// In-memory patch overlay implementing <see cref="IDataPatchTarget"/> for applying
/// SPID, KID, and RobCo Patcher rules on top of loaded records without mutating masters.
/// </summary>
public sealed class DataPatchOverlay : IDataPatchTarget
{
    private readonly List<DataPatchTargetRecord> _records;
    private readonly Dictionary<string, List<DataPatchRule>> _appliedByKey = new(StringComparer.OrdinalIgnoreCase);

    public DataPatchOverlay(IEnumerable<DataPatchTargetRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = records.ToList();
    }

    public int AppliedRuleCount { get; private set; }

    public IReadOnlyList<DataPatchTargetRecord> EnumerateRecords(string? recordTypeFilter) =>
        string.IsNullOrWhiteSpace(recordTypeFilter)
            ? _records
            : _records.Where(r => r.RecordType.Equals(recordTypeFilter, StringComparison.OrdinalIgnoreCase)).ToList();

    public bool ApplyRule(DataPatchTargetRecord target, DataPatchRule rule)
    {
        var key = CanonicalKey(target.FormRef);
        if (!_appliedByKey.TryGetValue(key, out var list))
        {
            list = new List<DataPatchRule>();
            _appliedByKey[key] = list;
        }

        list.Add(rule);
        AppliedRuleCount++;
        return true;
    }

    public IReadOnlyList<DataPatchRule> GetAppliedRules(PatchFormRef target) =>
        _appliedByKey.TryGetValue(CanonicalKey(target), out var list) ? list : Array.Empty<DataPatchRule>();

    public IReadOnlyList<PatchFormRef> GetAddedForms(PatchFormRef target, PatchAction action) =>
        GetAppliedRules(target)
            .Where(r => r.Action == action)
            .Select(r => r.FormRef)
            .ToList();

    public string? GetFullNameOverride(PatchFormRef target) =>
        GetAppliedRules(target)
            .LastOrDefault(r => r.Action == PatchAction.SetFullName)
            ?.PropertyValue;

    public string? GetPropertyOverride(PatchFormRef target, string propertyName) =>
        GetAppliedRules(target)
            .LastOrDefault(r =>
                (r.Action is PatchAction.SetProperty or PatchAction.SetFormProperty or PatchAction.ChangeOmodProperty) &&
                string.Equals(r.PropertyName, propertyName, StringComparison.OrdinalIgnoreCase))
            ?.PropertyValue;

    public bool TryGetBaseObjectSwap(PatchFormRef original, out PatchFormRef replacement)
    {
        var rule = GetAppliedRules(original).LastOrDefault(r => r.Action == PatchAction.SwapBaseObject);
        if (rule is not null)
        {
            replacement = rule.FormRef;
            return true;
        }

        replacement = new PatchFormRef(string.Empty, null, null, null);
        return false;
    }

    public bool TryGetReferenceSwap(PatchFormRef reference, out PatchFormRef replacement)
    {
        var rule = GetAppliedRules(reference).LastOrDefault(r => r.Action == PatchAction.SwapReference);
        if (rule is not null)
        {
            replacement = rule.FormRef;
            return true;
        }

        replacement = new PatchFormRef(string.Empty, null, null, null);
        return false;
    }

    public string? GetTransformOverride(PatchFormRef target) =>
        GetAppliedRules(target)
            .LastOrDefault(r =>
                (r.Action is PatchAction.SetObjectTransform or PatchAction.SwapBaseObject or PatchAction.SwapReference) &&
                string.Equals(r.PropertyName, "Transform", StringComparison.OrdinalIgnoreCase))
            ?.PropertyValue;

    private static string CanonicalKey(PatchFormRef formRef) =>
        formRef.IsPluginFormId
            ? $"0x{formRef.FormId!.Value:X}~{formRef.PluginName}"
            : formRef.EditorId ?? formRef.Raw;
}
