namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Conditions;
using global::OpenCommonwealth.Services.Ui.Records;
using global::Radicle.Interop;

public sealed record PairActorFacts(
    string RefKey,
    string BaseKey,
    double? Level,
    double? HealthFraction,
    IReadOnlyList<string> Keywords,
    Func<string, double?> GlobalValueOf)
{
    public bool? HasKeyword(string? keywordKey) =>
        string.IsNullOrWhiteSpace(keywordKey) ? null : Keywords is not null && Keywords.Contains(keywordKey, StringComparer.OrdinalIgnoreCase);

    public bool? IsBase(string? baseKey) =>
        string.IsNullOrWhiteSpace(baseKey) ? null : string.Equals(BaseKey, baseKey, StringComparison.OrdinalIgnoreCase);
}

public static class PairedIdleRecordPaths
{
    public const string Signature = "IDLE";

    public static string? For(string wanted)
    {
        try
        {
            foreach (var entry in RecordFieldSchemaEx.For(Signature))
            {
                if (string.Equals(entry.Path, wanted, StringComparison.OrdinalIgnoreCase)) return entry.Path;
                var leaf = entry.Path[(entry.Path.LastIndexOf('\\') + 1)..];
                if (string.Equals(leaf, wanted, StringComparison.OrdinalIgnoreCase)) return entry.Path;
            }
        }
        catch (RadicleException)
        {
            return null;
        }
        return null;
    }

    public static IReadOnlyList<string> AllPaths()
    {
        var paths = new List<string>();
        try
        {
            foreach (var entry in RecordFieldSchemaEx.For(Signature)) paths.Add(entry.Path);
        }
        catch (RadicleException)
        {
            paths.Clear();
        }
        return paths;
    }

    public static string Known(string wanted) => For(wanted) ?? wanted;
}

public sealed class PairedIdleFactsSource
{
    private readonly IRecordReader _reader;
    private readonly Action<string> _log;
    private readonly Dictionary<string, string?> _paths = new(StringComparer.OrdinalIgnoreCase);

    public PairedIdleFactsSource(IRecordReader reader, Action<string>? log = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _log = log ?? (_ => { });
        Discover();
    }

    public string AnimationFilePath => SchemaPath("IDLE\\AnimationFile");
    public string AnimationEventPath => SchemaPath("IDLE\\AnimationEvent");
    public string PairedPath => SchemaPath("IDLE\\Paired");
    public string RelatedIdlePath => SchemaPath("IDLE\\RelatedIdle");
    public string ReplayDelayPath => SchemaPath("IDLE\\ReplayDelay");

    public KillMoveSettings ReadSettings()
    {
        var percent = GmstSettings.Int(_reader, KillMoveSettings.MaxHealthPercentSetting) is { } whole ? (double?)whole
            : GmstFloat(KillMoveSettings.MaxHealthPercentFloatSetting);
        if (percent is null) percent = GmstFloat(KillMoveSettings.MaxHealthPercentSetting) ?? GmstIntFloat(KillMoveSettings.MaxHealthPercentSetting);
        var chance = GmstSettings.Int(_reader, KillMoveSettings.RandomSetting) is { } rolledInt ? (int?)rolledInt
            : GmstIntFloat(KillMoveSettings.RandomSetting) is { } rolled ? (int)Math.Round(rolled) : null;
        return new KillMoveSettings(percent, chance);
    }

    public PairedIdleFacts? Read(string? idleKey, PairActorFacts? subject, PairActorFacts? other)
    {
        if (string.IsNullOrWhiteSpace(idleKey) || _reader.Signature(idleKey) != "IDLE") return null;
        var file = Text(idleKey, AnimationFilePath);
        var ev = Text(idleKey, AnimationEventPath);
        var paired = Flag(idleKey, PairedPath);
        var related = RecordRows.Link(_reader, idleKey, RelatedIdlePath);
        if (related is null)
        {
            var raw = _reader.Scalar(idleKey, RelatedIdlePath);
            related = string.IsNullOrWhiteSpace(raw) ? null : RecordRows.Format(raw) ?? raw.Trim();
        }
        var delay = Number(_reader.Scalar(idleKey, ReplayDelayPath));
        return new PairedIdleFacts(
            idleKey, file, ev, paired, related, delay,
            ConditionsPass(idleKey, subject, other));
    }

    public IReadOnlyList<string> PairedIdleWinners()
    {
        var winners = new List<string>();
        foreach (var id in _reader.Winners("IDLE"))
            if (Flag(id, PairedPath)) winners.Add(id);
        return winners;
    }

    public bool ConditionsPass(string idleKey, PairActorFacts? subject, PairActorFacts? other)
    {
        var rows = _reader.Conditions(idleKey);
        if (rows is null) return false;
        if (rows.Count == 0) return true;
        var rules = new List<CtdaRule>();
        var inputs = new List<CtdaInput>();
        foreach (var row in rows)
        {
            var actor = ActorFor(row, subject, other);
            rules.Add(new CtdaRule(row.Row.FlagsByte, row.Row.ComparisonRaw, row.Row.Function, row.Row.RunOn, row.Row.Reference));
            inputs.Add(InputFor(row, actor));
        }
        try
        {
            return CtdaEvaluator.Evaluate(rules, inputs).Verdict == CtdaVerdict.True;
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException or ArgumentException)
        {
            _log($"[KillMove] IDLE {idleKey} conditions unevaluable: {ex.Message}");
            return false;
        }
    }

    private void Discover()
    {
        foreach (var wanted in new[] { "AnimationFile", "AnimationEvent", "Paired", "RelatedIdle", "ReplayDelay" })
            _paths[wanted] = PairedIdleRecordPaths.For(wanted);
    }

    private string SchemaPath(string fallback)
    {
        var leaf = fallback[(fallback.LastIndexOf('\\') + 1)..];
        return _paths.GetValueOrDefault(leaf) ?? fallback;
    }

    private static PairActorFacts? ActorFor(RecordCondition row, PairActorFacts? subject, PairActorFacts? other) =>
        row.Row.RunOn == 1 ? other ?? subject : subject;

    private CtdaInput InputFor(RecordCondition condition, PairActorFacts? actor)
    {
        var row = condition.Row;
        var rule = new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference);
        return CtdaEvaluator.Input(rule, ValueFor(condition, actor), () => GlobalOf(condition, actor));
    }

    private static double? ValueFor(RecordCondition condition, PairActorFacts? actor)
    {
        if (actor is null) return null;
        var id = condition.Row.Function;
        if (id == ConditionIdOf("GetLevel")) return actor.Level;
        if (id == ConditionIdOf("HasKeyword")) return Bool(actor.HasKeyword(KeyOf(condition.Param1)));
        if (id == ConditionIdOf("GetIsID")) return Bool(actor.IsBase(KeyOf(condition.Param1)));
        if (id == ConditionIdOf("GetGlobalValue")) return GlobalOf(condition, actor);
        if (id == ConditionIdOf("GetHealthPercent") && actor.HealthFraction is { } fraction) return fraction * 100.0;
        return null;
    }

    private static double? GlobalOf(RecordCondition condition, PairActorFacts? actor) =>
        actor?.GlobalValueOf is { } read && condition.Global is { } global ? read(RecordKey.Format(global)) : null;

    private static string? KeyOf(FormKey? key) => key is { } form ? RecordKey.Format(form) : null;

    private static ushort? ConditionIdOf(string name)
    {
        try { return global::Radicle.Interop.ConditionFunctions.Id(name); } catch (RadicleException) { return null; }
    }

    private static double? Bool(bool? value) => value is { } flag ? flag ? 1.0 : 0.0 : null;

    private bool Flag(string id, string path)
    {
        var text = _reader.Scalar(id, path);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (bool.TryParse(trimmed, out var flag)) return flag;
        if (Number(trimmed) is { } number) return number != 0;
        return string.Equals(trimmed, "True", StringComparison.OrdinalIgnoreCase);
    }

    private string? Text(string id, string path)
    {
        var text = _reader.Text(id, path) ?? _reader.Scalar(id, path);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private double? GmstFloat(string editorId)
    {
        if (_reader.FindEditorId(editorId, "GMST") is not { } id) return null;
        return Number(_reader.Scalar(id, GmstSettings.FloatPath));
    }

    private double? GmstIntFloat(string editorId)
    {
        if (_reader.FindEditorId(editorId, "GMST") is not { } id) return null;
        return Number(_reader.Scalar(id, GmstSettings.IntegerPath));
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}

public sealed record PairedKillMoveRequest(
    PairActorFacts Attacker,
    PairActorFacts Victim,
    string? AttackerIdleKey,
    string? VictimIdleKey,
    bool Melee,
    double Damage,
    int RollPermille);

public static class PairedKillMovePlanner
{
    public static KillMoveDecision Plan(PairedIdleFactsSource source, PairedKillMoveRequest request, out KillMovePlan? plan)
    {
        plan = null;
        if (source is null || request.Attacker is null || request.Victim is null) return KillMoveDecision.SettingsMissing;
        if (!request.Melee) return KillMoveDecision.WeaponNotMelee;
        var settings = source.ReadSettings();
        if (!settings.Live) return KillMoveDecision.SettingsMissing;
        if (request.Victim.HealthFraction is not { } fraction || !double.IsFinite(fraction)) return KillMoveDecision.VictimHealthUnknown;
        if (fraction > settings.HealthFractionCap) return KillMoveDecision.HealthAboveCap;
        if (settings.ChancePerThousandValue <= 0 || request.RollPermille < 0 || request.RollPermille >= settings.ChancePerThousandValue)
            return KillMoveDecision.RollMissed;
        var attackerIdle = source.Read(request.AttackerIdleKey, request.Attacker, request.Victim);
        var victimIdle = source.Read(request.VictimIdleKey, request.Victim, request.Attacker);
        var decision = KillMoveGate.Decide(
            settings, request.Melee, request.Victim.HealthFraction, request.RollPermille, attackerIdle, victimIdle);
        if (decision == KillMoveDecision.Ready && attackerIdle is not null && victimIdle is not null)
            plan = KillMovePlan.Create(request.Attacker.RefKey, request.Victim.RefKey, attackerIdle, victimIdle, request.Damage);
        return decision;
    }
}
}
