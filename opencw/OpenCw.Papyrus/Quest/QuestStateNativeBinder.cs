namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

internal static class QuestStateNativeBinder
{
    private delegate PapyrusValue QuestCommand(IQuestStateTarget machine, string quest, IReadOnlyList<PapyrusValue> arguments);

    private static readonly IReadOnlyDictionary<string, QuestCommand> QueryCommands =
        new Dictionary<string, QuestCommand>(StringComparer.Ordinal)
        {
            ["GetCurrentStageID"] = (machine, quest, _) => PapyrusValue.FromInt(machine.StageOf(quest)),
            ["IsActive"] = (machine, quest, _) => PapyrusValue.FromBool(machine.IsActive(quest)),
            ["IsCompleted"] = (machine, quest, _) => PapyrusValue.FromBool(machine.StateOf(quest) == QuestState.Completed),
            ["IsRunning"] = (machine, quest, _) => PapyrusValue.FromBool(machine.StateOf(quest) == QuestState.Running),
            ["IsStageDone"] = (machine, quest, args) => PapyrusValue.FromBool(machine.StageDone(quest, (int)args[0].Integer)),
            ["IsStarting"] = (_, _, _) => PapyrusValue.FromBool(false),
            ["IsStopped"] = (machine, quest, _) => PapyrusValue.FromBool(machine.StateOf(quest) is QuestState.NotStarted or QuestState.Stopped),
            ["IsStopping"] = (_, _, _) => PapyrusValue.FromBool(false),
        };

    private static readonly IReadOnlyDictionary<string, QuestCommand> ObjectiveCommands =
        new Dictionary<string, QuestCommand>(StringComparer.Ordinal)
        {
            ["CompleteAllObjectives"] = (machine, quest, args) =>
            {
                if (args.Count != 0) throw new InvalidOperationException("Quest.CompleteAllObjectives takes no arguments");
                machine.CompleteAllObjectives(quest);
                return PapyrusValue.None;
            },
            ["FailAllObjectives"] = (machine, quest, args) =>
            {
                if (args.Count != 0) throw new InvalidOperationException("Quest.FailAllObjectives takes no arguments");
                machine.FailAllObjectives(quest);
                return PapyrusValue.None;
            },
            ["IsObjectiveDisplayed"] = (machine, quest, args) => PapyrusValue.FromBool(machine.IsObjectiveDisplayed(quest, ObjectiveIndex("IsObjectiveDisplayed", args))),
            ["IsObjectiveCompleted"] = (machine, quest, args) => PapyrusValue.FromBool(machine.IsObjectiveCompleted(quest, ObjectiveIndex("IsObjectiveCompleted", args))),
            ["IsObjectiveFailed"] = (machine, quest, args) => PapyrusValue.FromBool(machine.IsObjectiveFailed(quest, ObjectiveIndex("IsObjectiveFailed", args))),
            ["SetObjectiveDisplayed"] = (machine, quest, args) =>
            {
                if (args.Count is < 1 or > 3 || args[0].Kind != PapyrusValueKind.Int
                    || (args.Count > 1 && args[1].Kind != PapyrusValueKind.Bool)
                    || (args.Count > 2 && args[2].Kind != PapyrusValueKind.Bool))
                    throw new InvalidOperationException("Quest.SetObjectiveDisplayed takes an objective index and up to two bools");
                machine.SetObjectiveDisplayed(quest, (int)args[0].Integer, args.Count < 2 || args[1].Flag, args.Count > 2 && args[2].Flag);
                return PapyrusValue.None;
            },
            ["SetObjectiveCompleted"] = (machine, quest, args) =>
            {
                var (id, flag) = ObjectiveFlag("SetObjectiveCompleted", args);
                machine.SetObjectiveCompleted(quest, id, flag);
                return PapyrusValue.None;
            },
            ["SetObjectiveFailed"] = (machine, quest, args) =>
            {
                var (id, flag) = ObjectiveFlag("SetObjectiveFailed", args);
                machine.SetObjectiveFailed(quest, id, flag);
                return PapyrusValue.None;
            },
        };

    internal static NativeReport Bind(IQuestStateTarget target, EvidenceGate gate, IScriptHost host, IReadOnlySet<string> owners)
    {
        var bindings = new List<NativeBinding>();
        var bound = 0;
        var blocked = 0;

        foreach (var native in Enum.GetValues<QuestNative>().OrderBy(native => native.ToString(), StringComparer.Ordinal))
        {
            var key = native switch
            {
                QuestNative.SetActive => QuestStateKeys.SetActive,
                QuestNative.SetStage => QuestStateKeys.FragmentTiming,
                _ => QuestStateKeys.Lifecycle,
            };
            var allowed = gate.Gate(key).Allowed;
            if (allowed && !gate.Gate("owner.engine_identity").Allowed)
            {
                key = "owner.engine_identity";
                allowed = false;
            }
            if (!allowed || owners.Count == 0)
            {
                blocked++;
                bindings.Add(new NativeBinding(native, false, key,
                    allowed ? "no known quest owners were supplied"
                        : "the key does not allow it, so the native is not bound"));
                continue;
            }

            var name = new NativeId("Quest", native.ToString());
            if (!host.TryRegisterNative(name, (receiver, arguments) => ApplyNative(target, native, receiver, arguments, owners),
                    NativeTargetKind.EngineObject, "Quest"))
            {
                blocked++;
                bindings.Add(new NativeBinding(native, false, key,
                    "the native already has an owner, so its registration was preserved"));
                continue;
            }
            if (native == QuestNative.SetStage)
                host.TryRegisterNative(new NativeId("Quest", "SetCurrentStageID"),
                    (receiver, arguments) => ApplyNative(target, native, receiver, arguments, owners),
                    NativeTargetKind.EngineObject, "Quest");
            bound++;
            bindings.Add(new NativeBinding(native, true, key, "the key allows it"));
        }

        BindQueries(target, gate, host, owners);
        BindObjectives(target, gate, host, owners);
        return new NativeReport(bindings, bound, blocked);
    }

    private static void BindQueries(IQuestStateTarget target, EvidenceGate gate, IScriptHost host, IReadOnlySet<string> owners)
    {
        if (owners.Count == 0 || !gate.Gate(QuestStateKeys.Lifecycle).Allowed || !gate.Gate("owner.engine_identity").Allowed) return;
        foreach (var (name, command) in QueryCommands)
            host.TryRegisterNative(new NativeId("Quest", name), (receiver, arguments) =>
            {
                var quest = QuestOf(receiver, owners);
                var wantsStage = name == "IsStageDone";
                if (arguments.Count != (wantsStage ? 1 : 0) || (wantsStage && arguments[0].Kind != PapyrusValueKind.Int))
                    throw new InvalidOperationException($"Quest.{name} has the wrong arguments");
                return command(target, quest, arguments);
            }, NativeTargetKind.EngineObject, "Quest");
    }

    private static void BindObjectives(IQuestStateTarget target, EvidenceGate gate, IScriptHost host, IReadOnlySet<string> owners)
    {
        if (owners.Count == 0 || !gate.Gate(QuestStateKeys.Lifecycle).Allowed || !gate.Gate("owner.engine_identity").Allowed) return;
        foreach (var (name, command) in ObjectiveCommands)
            host.TryRegisterNative(new NativeId("Quest", name), (receiver, arguments) => command(target, QuestOf(receiver, owners), arguments),
                NativeTargetKind.EngineObject, "Quest");
    }

    private static int ObjectiveIndex(string name, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException($"Quest.{name} needs one integer objective index");
        return (int)arguments[0].Integer;
    }

    private static (int Id, bool Flag) ObjectiveFlag(string name, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2 || arguments[0].Kind != PapyrusValueKind.Int
            || (arguments.Count > 1 && arguments[1].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException($"Quest.{name} takes an objective index and an optional bool");
        return ((int)arguments[0].Integer, arguments.Count < 2 || arguments[1].Flag);
    }

    private static string QuestOf(PapyrusValue receiver, IReadOnlySet<string> owners)
    {
        if (receiver.Kind == PapyrusValueKind.Object && receiver.Reference is EngineObjectReference { Owner: null } bare && owners.Contains(bare.Identity)) return bare.Identity;
        if (receiver.Kind != PapyrusValueKind.Object || receiver.Reference is not EngineObjectReference reference
            || reference.Owner is not { Kind: PapyrusOwnerKind.Form } owner
            || string.IsNullOrWhiteSpace(owner.BaseFormKey) || reference.Identity != owner.Key
            || !owners.Contains(owner.BaseFormKey))
        {
            throw new InvalidOperationException("the native needs a resolved, known Quest form owner");
        }
        return owner.BaseFormKey;
    }

    private static PapyrusValue ApplyNative(IQuestStateTarget target, QuestNative native, PapyrusValue receiver,
        IReadOnlyList<PapyrusValue> arguments, IReadOnlySet<string> owners)
    {
        var quest = QuestOf(receiver, owners);
        if (native is not (QuestNative.SetActive or QuestNative.SetStage) && arguments.Count != 0)
            throw new InvalidOperationException($"Quest.{native} needs no arguments");
        if (native == QuestNative.SetStage && (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int
            || arguments[0].Integer is < int.MinValue or > int.MaxValue))
            throw new InvalidOperationException("Quest.SetStage needs one integer representable by the Garden stage model");
        if (native == QuestNative.SetActive && (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Quest.SetActive needs one bool");
        var stage = native == QuestNative.SetStage ? (int)arguments[0].Integer : 0;
        var applied = target.Apply(quest, native, stage, native != QuestNative.SetActive || arguments[0].Flag);
        return native is QuestNative.Stop or QuestNative.Reset or QuestNative.CompleteQuest or QuestNative.SetActive
            ? PapyrusValue.None : PapyrusValue.FromBool(applied);
    }
}
}
