using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Generated;

namespace OpenCommonwealth.Services.Conditions;

public enum CtdaVerdict { False, True, Unevaluable }

public enum CtdaRunOn : uint
{
    Subject = 0,
    Target = 1,
    Reference = 2,
    CombatTarget = 3,
    LinkedReference = 4,
    QuestAlias = 5,
    PackageData = 6,
    EventData = 7,
    CommandTarget = 8,
    EventCameraRef = 9,
    MyKiller = 10,
}

public readonly record struct CtdaRule(byte FlagsByte, uint ComparisonRaw, ushort Function, uint RunOn, uint Reference);
public readonly record struct CtdaInput(bool Known, double Value, bool GlobalKnown, double GlobalValue, uint ResolvedRunOn, uint ResolvedReference);
public readonly record struct CtdaOutcome(CtdaVerdict Verdict, ulong FirstUnevaluableRow, ushort FirstUnevaluableFunction, ulong RowsEvaluated);

public readonly record struct CtdaParamMeta(
    bool Param0IsReference = false,
    bool Param0IsForm = false,
    bool Param1IsReference = false,
    bool Param1IsForm = false,
    bool RequiresSubject = true);

public readonly record struct CtdaPackageValue(CtdaPackageValueKind Kind, int IntValue = 0, float FloatValue = 0f, bool BoolValue = false)
{
    public static CtdaPackageValue FromInt(int value) => new(CtdaPackageValueKind.Int, IntValue: value);
    public static CtdaPackageValue FromFloat(float value) => new(CtdaPackageValueKind.Float, FloatValue: value);
    public static CtdaPackageValue FromBool(bool value) => new(CtdaPackageValueKind.Bool, BoolValue: value);

    public EngineValue ToEngineValue() => Kind switch
    {
        CtdaPackageValueKind.Int => EngineValue.FromInt(IntValue),
        CtdaPackageValueKind.Float => EngineValue.FromInt((int)FloatValue),
        CtdaPackageValueKind.Bool => EngineValue.FromInt(BoolValue ? 1 : 0),
        _ => EngineValue.None,
    };

    public double? ToDouble() => Kind switch
    {
        CtdaPackageValueKind.Int => IntValue,
        CtdaPackageValueKind.Float => FloatValue,
        CtdaPackageValueKind.Bool => BoolValue ? 1.0 : 0.0,
        _ => null,
    };
}

public enum CtdaPackageValueKind { None, Int, Float, Bool }

public sealed record CtdaContext(
    string? SubjectRef = null,
    string? TargetRef = null,
    string? ScopeQuest = null,
    string? ScopeActor = null,
    string? PlayerRef = null,
    string? CommandTargetRef = null,
    string? EventCameraRef = null,
    Func<uint, string?>? ResolveReference = null,
    Func<string, string?>? ResolveCombatTarget = null,
    Func<string, uint, string?>? ResolveLinkedRef = null,
    Func<string, int, string?>? ResolveAlias = null,
    Func<string, string?, byte, string?>? ResolvePackageDataRef = null,
    Func<byte, CtdaPackageValue?>? ResolvePackageDataValue = null,
    Func<int, string?>? ResolveEventRef = null,
    Func<string, string?>? ResolveKiller = null,
    Func<string, bool>? IsActor = null,
    bool HasPackageData = false)
{
    internal bool CanReadPackageData => HasPackageData || ResolvePackageDataRef is not null || ResolvePackageDataValue is not null;
}

public readonly record struct CtdaResolvedCheck(
    string? SubjectRef,
    string? TargetRef,
    EngineValue Param0,
    EngineValue Param1,
    bool SubjectMissing);

public static class CtdaEvaluator
{
    public const byte FlagOr = 0x01;
    public const byte FlagUseAliases = 0x02;
    public const byte FlagUseGlobal = 0x04;
    public const byte FlagUsePackageData = 0x08;
    public const byte FlagSwapSubjectAndTarget = 0x10;
    public const byte FlagsRequiringContext = FlagUseAliases | FlagUsePackageData | FlagSwapSubjectAndTarget;

    public static readonly CtdaInput Unknown = new(false, 0, false, 0, 0, 0);

    private delegate (string? Subject, string? Target) RunOnResolver(CtdaRule rule, int dataId, CtdaContext context, string? subject, string? target);

    private static readonly Dictionary<CtdaRunOn, RunOnResolver> RunOnDispatch = new()
    {
        [CtdaRunOn.Subject] = (_, _, _, subject, target) => (subject, target),
        [CtdaRunOn.Target] = (_, _, context, _, _) => (context.TargetRef, context.SubjectRef),
        [CtdaRunOn.Reference] = (rule, _, context, _, target) => (context.ResolveReference?.Invoke(rule.Reference), target),
        [CtdaRunOn.EventCameraRef] = (_, _, context, _, target) => (context.EventCameraRef, target),
        [CtdaRunOn.CombatTarget] = (_, _, context, subject, _) => (
            subject is not null && context.IsActor?.Invoke(subject) != false ? context.ResolveCombatTarget?.Invoke(subject) : null,
            subject),
        [CtdaRunOn.LinkedReference] = (_, dataId, context, subject, _) => (
            subject is not null ? context.ResolveLinkedRef?.Invoke(subject, unchecked((uint)dataId)) : null,
            null),
        [CtdaRunOn.QuestAlias] = (_, dataId, context, _, _) => (
            context.ScopeQuest is { Length: > 0 } quest ? context.ResolveAlias?.Invoke(quest, dataId) : null,
            null),
        [CtdaRunOn.PackageData] = (_, dataId, context, subject, _) => (
            context.CanReadPackageData && subject is not null
                ? context.ResolvePackageDataRef?.Invoke(context.ScopeActor ?? subject, context.ScopeQuest, unchecked((byte)dataId))
                : null,
            null),
        [CtdaRunOn.EventData] = (_, dataId, context, _, _) => (context.ResolveEventRef?.Invoke(dataId), null),
        [CtdaRunOn.CommandTarget] = (_, _, context, _, target) => (context.CommandTargetRef, target),
        [CtdaRunOn.MyKiller] = (_, _, context, subject, target) => (
            subject is not null && context.IsActor?.Invoke(subject) != false ? context.ResolveKiller?.Invoke(subject) : subject,
            target),
    };

    public static (string? SubjectRef, string? TargetRef) ResolveSubjectAndTarget(CtdaRule rule, int dataId, CtdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var subject = context.SubjectRef;
        var target = context.TargetRef;

        if (RunOnDispatch.TryGetValue((CtdaRunOn)rule.RunOn, out var resolve))
            (subject, target) = resolve(rule, dataId, context, subject, target);

        if ((rule.FlagsByte & FlagSwapSubjectAndTarget) != 0 && subject is not null && target is not null)
            (subject, target) = (target, subject);

        return (subject, target);
    }

    public static CtdaResolvedCheck Resolve(
        CtdaRule rule,
        int dataId,
        EngineValue param0,
        EngineValue param1,
        CtdaParamMeta meta,
        CtdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (subject, target) = ResolveSubjectAndTarget(rule, dataId, context);
        var resolved0 = param0;
        var resolved1 = param1;

        if ((rule.FlagsByte & FlagUseAliases) != 0)
        {
            if (context.ScopeQuest is { Length: > 0 } quest && context.ResolveAlias is { } resolveAlias)
            {
                if (meta.Param0IsReference && TryAsIndex(param0, out var alias0))
                    resolved0 = ReferenceValue(resolveAlias(quest, alias0));
                if (meta.Param1IsReference && TryAsIndex(param1, out var alias1))
                    resolved1 = ReferenceValue(resolveAlias(quest, alias1));
            }
            else
            {
                if (meta.Param0IsReference) resolved0 = EngineValue.None;
                if (meta.Param1IsReference) resolved1 = EngineValue.None;
            }
        }
        else if ((rule.FlagsByte & FlagUsePackageData) != 0)
        {
            var hasUid0 = TryAsIndex(param0, out var raw0);
            var hasUid1 = TryAsIndex(param1, out var raw1);
            resolved0 = EngineValue.None;
            resolved1 = EngineValue.None;
            if (context.CanReadPackageData)
            {
                if (hasUid0)
                    resolved0 = ResolvePackageParam(unchecked((byte)raw0), meta.Param0IsReference, meta.Param0IsForm, context);
                if (hasUid1)
                    resolved1 = ResolvePackageParam(unchecked((byte)raw1), meta.Param1IsReference, meta.Param1IsForm, context);
            }
        }
        else
        {
            if (IsEmptyParam(resolved0) && meta.Param0IsReference)
                resolved0 = ReferenceValue(target);
        }

        return new CtdaResolvedCheck(subject, target, resolved0, resolved1, meta.RequiresSubject && subject is null);
    }

    private static EngineValue ResolvePackageParam(byte uid, bool isReference, bool isForm, CtdaContext context)
    {
        if (isReference)
        {
            var refKey = context.SubjectRef is not null
                ? context.ResolvePackageDataRef?.Invoke(context.SubjectRef, context.ScopeQuest, uid)
                : null;
            return ReferenceValue(refKey);
        }
        if (!isForm)
            return context.ResolvePackageDataValue?.Invoke(uid)?.ToEngineValue() ?? EngineValue.None;
        return EngineValue.None;
    }

    private static EngineValue ReferenceValue(string? refKey) =>
        string.IsNullOrEmpty(refKey) ? EngineValue.None : EngineValue.FromString(refKey);

    private static bool TryAsIndex(EngineValue value, out int index)
    {
        if (value.Kind == EngineValueKind.Int)
        {
            index = unchecked((int)value.Integer);
            return true;
        }
        if (value.Kind == EngineValueKind.Float && double.IsFinite(value.Real))
        {
            index = unchecked((int)value.Real);
            return true;
        }
        if (value.Kind == EngineValueKind.String
            && int.TryParse(value.Text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            index = parsed;
            return true;
        }
        index = 0;
        return false;
    }

    private static bool IsEmptyParam(EngineValue value) =>
        value.Kind == EngineValueKind.None
        || (value.Kind == EngineValueKind.Int && value.Integer == 0)
        || (value.Kind == EngineValueKind.String && string.IsNullOrEmpty(value.Text));

    public static CtdaInput Input(CtdaRule rule, double? value, Func<double?> comparisonGlobal)
    {
        if (value is not { } known || (rule.FlagsByte & FlagsRequiringContext) != 0) return Unknown;
        return InputResolved(rule, known, comparisonGlobal);
    }

    public static CtdaInput InputResolved(CtdaRule rule, double? value, Func<double?> comparisonGlobal)
    {
        if (value is not { } known) return Unknown;
        if ((rule.FlagsByte & FlagUseGlobal) != 0)
        {
            if (comparisonGlobal() is not { } comparison) return Unknown;
            return new CtdaInput(true, (float)known, true, (float)comparison, rule.RunOn, rule.Reference);
        }
        return new CtdaInput(true, (float)known, false, 0, rule.RunOn, rule.Reference);
    }

    public static CtdaInput Input(
        CtdaRule rule,
        int dataId,
        EngineValue param0,
        EngineValue param1,
        CtdaParamMeta meta,
        CtdaContext context,
        Func<CtdaResolvedCheck, double?> evaluate,
        Func<double?> comparisonGlobal)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(evaluate);
        var resolved = Resolve(rule, dataId, param0, param1, meta, context);
        if (resolved.SubjectMissing) return Unknown;
        return InputResolved(rule, evaluate(resolved), comparisonGlobal);
    }

    public static CtdaInput Input(
        CtdaRule rule,
        int dataId,
        Func<ushort, string?> nameOf,
        IEngineServices services,
        EngineValue param0,
        EngineValue param1,
        CtdaParamMeta meta,
        CtdaContext context,
        Func<double?> comparisonGlobal)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        if (nameOf is null || nameOf(rule.Function) is not { Length: > 0 } name) return Unknown;
        var resolved = Resolve(rule, dataId, param0, param1, meta, context);
        if (resolved.SubjectMissing) return Unknown;
        var args = BuildDispatchArguments(name, resolved);
        return TryEvaluateFunction(name, services, args, out var value)
            ? InputResolved(rule, value, comparisonGlobal)
            : Unknown;
    }

    private static IReadOnlyList<EngineValue> BuildDispatchArguments(string functionName, CtdaResolvedCheck resolved)
    {
        if (SubjectArgumentCount(functionName) is { } expectedParamCount)
        {
            if (resolved.SubjectRef is null) return Array.Empty<EngineValue>();
            return expectedParamCount switch
            {
                0 => [EngineValue.FromString(resolved.SubjectRef)],
                1 => [EngineValue.FromString(resolved.SubjectRef), resolved.Param0],
                _ => [EngineValue.FromString(resolved.SubjectRef), resolved.Param0, resolved.Param1],
            };
        }
        if (resolved.Param1.Kind != EngineValueKind.None)
            return [resolved.Param0, resolved.Param1];
        if (resolved.Param0.Kind != EngineValueKind.None)
            return [resolved.Param0];
        return Array.Empty<EngineValue>();
    }

    private static int? SubjectArgumentCount(string functionName) => functionName switch
    {
        "GetDead" => 0,
        "GetInFaction" or "GetFactionRank" or "GetItemCount" => 1,
        _ => null,
    };

    public static CtdaInput Input(CtdaRule rule, Func<ushort, string?> nameOf, IEngineServices services, IReadOnlyList<EngineValue> arguments, Func<double?> comparisonGlobal) =>
        Input(rule, TryEvaluateFunction(rule.Function, nameOf, services, arguments, out var value) ? value : null, comparisonGlobal);

    public static bool TryEvaluateFunction(string functionName, IEngineServices services, IReadOnlyList<EngineValue> arguments, out double value)
    {
        ArgumentNullException.ThrowIfNull(services);
        value = 0;
        if (string.IsNullOrWhiteSpace(functionName) || arguments is null) return false;
        try
        {
            if (!OpenCwCoreGeneratedRegistry.TryDispatchCtdaCondition(functionName, services, arguments, out var answer)) return false;
            if (answer.Kind == EngineValueKind.None) return false;
            value = answer.AsDouble();
            return true;
        }
        catch (Exception)
        {
            value = 0;
            return false;
        }
    }

    public static bool TryEvaluateFunction(ushort function, Func<ushort, string?> nameOf, IEngineServices services, IReadOnlyList<EngineValue> arguments, out double value)
    {
        ArgumentNullException.ThrowIfNull(services);
        value = 0;
        if (nameOf is null) return false;
        return nameOf(function) is { Length: > 0 } name && TryEvaluateFunction(name, services, arguments, out value);
    }

    public static CtdaOutcome Evaluate(IReadOnlyList<CtdaRule> rules, IReadOnlyList<CtdaInput> values)
    {
        if (rules.Count != values.Count) throw new ArgumentException("Each condition row needs exactly one value.");
        bool falseGroup = false, unknownGroup = false, groupTrue = false, groupUnknown = false;
        ulong firstUnknown = 0, groupFirst = 0;
        ushort firstFunction = 0, groupFunction = 0;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var value = values[i];
            var verdict = Compare(rule, value);
            if (verdict == CtdaVerdict.True) groupTrue = true;
            else if (verdict == CtdaVerdict.Unevaluable && !groupUnknown)
            {
                groupUnknown = true;
                groupFirst = (ulong)i;
                groupFunction = rule.Function;
            }
            if ((rule.FlagsByte & 1) != 0 && i + 1 < rules.Count) continue;
            if (!groupTrue)
            {
                if (!groupUnknown) falseGroup = true;
                else if (!unknownGroup)
                {
                    unknownGroup = true;
                    firstUnknown = groupFirst;
                    firstFunction = groupFunction;
                }
            }
            groupTrue = false;
            groupUnknown = false;
        }
        var result = falseGroup ? CtdaVerdict.False : unknownGroup ? CtdaVerdict.Unevaluable : CtdaVerdict.True;
        return new CtdaOutcome(result, result == CtdaVerdict.Unevaluable ? firstUnknown : 0,
            result == CtdaVerdict.Unevaluable ? firstFunction : (ushort)0, (ulong)rules.Count);
    }

    private static CtdaVerdict Compare(CtdaRule rule, CtdaInput value)
    {
        if (!value.Known || value.ResolvedRunOn != rule.RunOn || value.ResolvedReference != rule.Reference)
            return CtdaVerdict.Unevaluable;
        if ((rule.FlagsByte & 4) != 0 && !value.GlobalKnown) return CtdaVerdict.Unevaluable;
        double rhs = (rule.FlagsByte & 4) != 0 ? value.GlobalValue : BitConverter.Int32BitsToSingle(unchecked((int)rule.ComparisonRaw));
        if (!double.IsFinite(value.Value) || !double.IsFinite(rhs)) return CtdaVerdict.Unevaluable;
        bool? matches = ((rule.FlagsByte >> 5) & 7) switch
        {
            0 => value.Value == rhs,
            1 => value.Value != rhs,
            2 => value.Value > rhs,
            3 => value.Value >= rhs,
            4 => value.Value < rhs,
            5 => value.Value <= rhs,
            _ => null
        };
        return matches is null ? CtdaVerdict.Unevaluable : matches.Value ? CtdaVerdict.True : CtdaVerdict.False;
    }

    public static class CtdaFunctions
    {
        [CtdaCondition("GetStage", FirstParamIsQuest = true)]
        public static int GetStage(IQuestSceneService questScenes, string questKey) => questScenes.GetQuestStage(questKey);

        [CtdaCondition("GetStageDone", FirstParamIsQuest = true)]
        public static bool GetStageDone(IQuestSceneService questScenes, string questKey, int stage) => questScenes.IsQuestStageDone(questKey, stage);

        [CtdaCondition("GetQuestRunning", FirstParamIsQuest = true)]
        public static bool GetQuestRunning(IQuestSceneService questScenes, string questKey) => questScenes.IsQuestRunning(questKey);

        [CtdaCondition("GetQuestCompleted", FirstParamIsQuest = true)]
        public static bool GetQuestCompleted(IQuestSceneService questScenes, string questKey) => questScenes.IsQuestCompleted(questKey);

        [CtdaCondition("GetGlobalValue")]
        public static double GetGlobalValue(IWorldQueryService world, string globalKey) => world.GetGlobalValue(globalKey);

        [CtdaCondition("GetInFaction")]
        public static bool GetInFaction(IFactionService factions, string actorRefKey, string factionKey) => factions.IsInFaction(actorRefKey, factionKey);

        [CtdaCondition("GetFactionRank")]
        public static int GetFactionRank(IFactionService factions, string actorRefKey, string factionKey) => factions.GetFactionRank(actorRefKey, factionKey);

        [CtdaCondition("GetItemCount")]
        public static int GetItemCount(IInventoryService inventory, string containerRefKey, string itemKey) => inventory.GetItemCount(containerRefKey, itemKey);

        [CtdaCondition("GetDead")]
        public static bool GetDead(IActorStateService actorState, string actorRefKey) => actorState.IsActorDead(actorRefKey);
    }

}
