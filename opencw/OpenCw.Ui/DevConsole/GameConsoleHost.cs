using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.DevConsole;

public interface IConsoleWorld
{
    IEngineServices? Services { get; }
    string PlayerKey { get; }
    string? Resolve(string name);
    string Describe(string key);
    bool MoveTo(string mover, string target);
    (bool Applied, string Message) CenterOnCell(string cell);
    (bool Applied, string Message) CenterOnExterior(string worldspace, int x, int y);
    (bool Applied, string Message) ToggleGodMode();
    (bool Applied, string Message) ToggleNoClip();
    bool IsLockable(string key);
    ConsoleTarget? Pick(double x, double y);
}

public sealed class GameConsoleHost(IConsoleHost inner, IConsoleWorld world) : IConsoleHost
{
    private delegate ConsoleResult? Handler(GameConsoleHost host, string reference, string[] args);

    private sealed record Command(string Usage, int MinArgs, int MaxArgs, Handler Run, bool OnReference = false);

    private static readonly Dictionary<string, Command> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["additem"] = new("[ref.]additem <item> [count]", 1, 2, (host, reference, args) => host.AddItem(reference, args), true),
        ["coc"] = new("coc <cell>", 1, 1, (host, _, args) => Report(host.World.CenterOnCell(args[0]))),
        ["completequest"] = new("completequest <quest>", 1, 1, (host, _, args) => host.CompleteQuest(args[0])),
        ["cow"] = new("cow <worldspace> <x> <y>", 3, 3, (host, _, args) =>
            Number(args[1], out var x) && Number(args[2], out var y) ? Report(host.World.CenterOnExterior(args[0], x, y)) : null),
        ["disable"] = new("[ref.]disable", 0, 0, (host, reference, _) => host.SetEnabled(reference, false), true),
        ["enable"] = new("[ref.]enable", 0, 0, (host, reference, _) => host.SetEnabled(reference, true), true),
        ["getav"] = new("[ref.]getav <value name>", 1, 1, (host, reference, args) => host.GetValue(reference, args[0]), true),
        ["getstage"] = new("getstage <quest>", 1, 1, (host, _, args) => host.GetStage(args[0])),
        ["kill"] = new("[ref.]kill", 0, 0, (host, reference, _) => host.Kill(reference), true),
        ["lock"] = new("[ref.]lock", 0, 0, (host, reference, _) => host.SetLocked(reference, true), true),
        ["modav"] = new("[ref.]modav <value name> <number>", 2, 2, (host, reference, args) => host.ModifyValue(reference, args[0], args[1]), true),
        ["moveto"] = new("[ref.]moveto <ref>", 1, 1, (host, reference, args) => host.MoveTo(reference, args[0]), true),
        ["prid"] = new("prid <ref>", 1, 1, (host, _, args) => host.Select(args[0])),
        ["removeitem"] = new("[ref.]removeitem <item> [count]", 1, 2, (host, reference, args) => host.RemoveItem(reference, args), true),
        ["resurrect"] = new("[ref.]resurrect", 0, 0, (host, reference, _) => host.Resurrect(reference), true),
        ["resetquest"] = new("resetquest <quest>", 1, 1, (host, _, args) => host.ResetQuest(args[0])),
        ["setav"] = new("[ref.]setav <value name> <number>", 2, 2, (host, reference, args) => host.SetValue(reference, args[0], args[1]), true),
        ["setstage"] = new("setstage <quest> <stage>", 2, 2, (host, _, args) => host.SetStage(args[0], args[1])),
        ["sqv"] = new("sqv <quest> [variable]", 1, 2, (host, _, args) => host.ShowQuestVariables(args)),
        ["startquest"] = new("startquest <quest>", 1, 1, (host, _, args) => host.StartQuest(args[0])),
        ["tcl"] = new("tcl", 0, 0, (host, _, _) => Report(host.World.ToggleNoClip())),
        ["tgm"] = new("tgm", 0, 0, (host, _, _) => Report(host.World.ToggleGodMode())),
        ["unlock"] = new("[ref.]unlock", 0, 0, (host, reference, _) => host.SetLocked(reference, false), true),
    };

    private const string NoSession = "No active Papyrus session.";

    private IConsoleWorld World => world;

    public ConsoleResult Execute(string line, ConsoleTarget? target)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return inner.Execute(line, target);
        var name = parts[0];
        string? subject = null;
        var dot = name.LastIndexOf('.');
        if (dot > 0 && Commands.ContainsKey(name[(dot + 1)..])) (subject, name) = (name[..dot], name[(dot + 1)..]);
        if (!Commands.TryGetValue(name, out var command)) return inner.Execute(line, target);
        var args = parts[1..];
        if (args.Length < command.MinArgs || args.Length > command.MaxArgs) return ConsoleResult.Error("Usage: " + command.Usage);

        var reference = string.Empty;
        if (command.OnReference)
        {
            if (subject is not null)
            {
                if (Key(subject) is not { } key) return Unknown(subject);
                reference = key;
            }
            else if (target is not null) reference = target.Id;
            else return ConsoleResult.Error("No reference selected. Use prid <ref>, click one, or type player.<command>.");
        }
        return command.Run(this, reference, args) ?? ConsoleResult.Error("Usage: " + command.Usage);
    }

    public IReadOnlyList<string> Complete(string prefix)
    {
        var filter = prefix ?? string.Empty;
        return Commands.Keys.Append("bat")
            .Where(name => name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
            .Concat(inner.Complete(filter))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    public ConsoleTarget? Pick(double x, double y) => world.Pick(x, y) ?? inner.Pick(x, y);

    private ConsoleResult? Select(string name) => OnForm(name, key =>
    {
        var described = world.Describe(key);
        return ConsoleResult.Info($"Selected {described}.", new ConsoleTarget(key, described));
    });

    private ConsoleResult? MoveTo(string reference, string destination) => OnForm(destination, key =>
        Done(world.MoveTo(reference, key), $"Moved {reference} to {destination}.", $"Could not move {reference} to {destination}."));

    private ConsoleResult? SetEnabled(string reference, bool enabled) => OnSession(services => Done(
        services.WorldMutation.SetReferenceEnabled(reference, enabled, false),
        $"{(enabled ? "Enabled" : "Disabled")} {reference}.", $"Could not {(enabled ? "enable" : "disable")} {reference}."));

    private ConsoleResult? AddItem(string reference, string[] args) => OnSession(services => OnForm(args[0], item =>
    {
        var count = 1;
        if (args.Length == 2 && (!Number(args[1], out count) || count <= 0)) return null;
        return Done(services.Inventory.AddItem(reference, item, count), $"Added {count} x {args[0]} to {reference}.", $"Could not add {args[0]} to {reference}.");
    }));

    private ConsoleResult? SetValue(string reference, string valueName, string text) => OnSession(services =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? Done(services.ActorState.SetActorValue(reference, valueName, value), $"Set {valueName} to {text} on {reference}.", $"Could not set {valueName} on {reference}.")
            : null);

    private ConsoleResult? GetStage(string label) => OnQuest(label, (quests, quest) =>
    {
        var state = quests.IsQuestCompleted(quest) ? "completed" : quests.IsQuestRunning(quest) ? "running" : "not running";
        return ConsoleResult.Info($"{label}: stage {quests.GetQuestStage(quest)}, {state}.");
    });

    private ConsoleResult? StartQuest(string label) => OnQuest(label, (quests, quest) =>
        Done(quests.StartQuest(quest), $"Started {label}.", $"Could not start {label}."));

    private ConsoleResult? ResetQuest(string label) => OnQuest(label, (quests, quest) =>
        Done(quests.ResetQuest(quest), $"Reset {label}.", $"Could not reset {label}."));

    private ConsoleResult? CompleteQuest(string label) => OnQuest(label, (quests, quest) =>
    {
        EnsureRunning(quests, quest);
        return Done(quests.CompleteQuest(quest), $"Completed {label}.", $"Could not complete {label}.");
    });

    private ConsoleResult? SetStage(string label, string text) => OnQuest(label, (quests, quest) =>
    {
        if (!Number(text, out var stage) || stage < 0) return null;
        EnsureRunning(quests, quest);
        return Done(quests.SetQuestStage(quest, stage), $"Set stage {stage} for {label}.", $"Stage {stage} for {label} was refused.");
    });

    private ConsoleResult? ShowQuestVariables(string[] args) => OnQuest(args[0], (quests, quest) =>
    {
        if (args.Length == 2)
            return quests.GetQuestVariable(quest, args[1]) is { } value
                ? ConsoleResult.Info($"{args[0]}.{args[1]} = {value.ToString(System.Globalization.CultureInfo.InvariantCulture)}")
                : ConsoleResult.Error($"Unknown quest variable: {args[1]}");
        var names = quests.GetQuestVariableNames(quest);
        if (names.Count == 0) return ConsoleResult.Info($"{args[0]}: no script variables.");
        return new ConsoleResult(names.Select(name => new ConsoleLine(ConsoleSeverity.Info,
            $"{name} = {(quests.GetQuestVariable(quest, name) is { } v ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?")}")).ToList());
    });
    private ConsoleResult? OnForm(string name, Func<string, ConsoleResult?> then) => Key(name) is { } key ? then(key) : Unknown(name);

    private ConsoleResult? OnSession(Func<IEngineServices, ConsoleResult?> then) =>
        world.Services is { } services ? then(services) : ConsoleResult.Error(NoSession);

    private ConsoleResult? OnQuest(string label, Func<IQuestSceneService, string, ConsoleResult?> then) =>
        OnSession(services => OnForm(label, quest => then(services.QuestScenes, quest)));

    private static void EnsureRunning(IQuestSceneService quests, string quest)
    {
        if (!quests.IsQuestRunning(quest) && !quests.IsQuestCompleted(quest)) quests.StartQuest(quest);
    }

    private string? Key(string name) =>
        name.Equals("player", StringComparison.OrdinalIgnoreCase) ? world.PlayerKey : world.Resolve(name) ?? BaseGameKey(name);

    private const uint LocalFormIdLimit = (1u << 24) - 1u;

    private string? BaseGameKey(string text) =>
        uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            && id > 0 && id <= LocalFormIdLimit
            && RecordKey.TryParse(world.PlayerKey, out var masterPlugin, out _)
            ? RecordKey.Format(masterPlugin, id)
            : null;

    private static bool Number(string text, out int value) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static ConsoleResult Unknown(string name) => ConsoleResult.Error($"Unknown form: {name}");

    private static ConsoleResult Report((bool Applied, string Message) outcome) =>
        outcome.Applied ? ConsoleResult.Info(outcome.Message) : ConsoleResult.Error(outcome.Message);

    private static ConsoleResult Done(bool applied, string success, string failure) => Report((applied, applied ? success : failure));

    private ConsoleResult? Kill(string reference) => OnSession(services =>
    {
        var actors = services.ActorState;
        if (!actors.TryKillActor(reference, null)) return ConsoleResult.Error($"Could not kill {reference}: no loaded actor with combat state.");
        return Done(actors.TryGetActorDead(reference, out var dead) && dead, $"Killed {reference}.", $"{reference} did not die (essential or protected).");
    });

    private ConsoleResult? Resurrect(string reference) => OnSession(services =>
    {
        var actors = services.ActorState;
        if (!actors.TryGetActorDead(reference, out var dead)) return ConsoleResult.Error($"Could not resurrect {reference}: no loaded actor with combat state.");
        if (!dead) return ConsoleResult.Error($"{reference} is not dead.");
        return Done(actors.TryResurrectActor(reference), $"Resurrected {reference}.", $"Could not resurrect {reference}.");
    });

    private ConsoleResult? SetLocked(string reference, bool locked) => OnSession(services =>
    {
        if (!World.IsLockable(reference)) return ConsoleResult.Error($"{reference} is not a door, container or terminal.");
        var state = services.ScriptHostState;
        state.WorldSetLocked(reference, locked, false);
        return Done(state.WorldIsLocked(reference) == locked,
            $"{(locked ? "Locked" : "Unlocked")} {reference}.", $"Could not {(locked ? "lock" : "unlock")} {reference}.");
    });

    private ConsoleResult? RemoveItem(string reference, string[] args) => OnSession(services => OnForm(args[0], item =>
    {
        var count = 1;
        if (args.Length == 2 && (!Number(args[1], out count) || count <= 0)) return null;
        var inventory = services.Inventory;
        var removed = Math.Min(count, inventory.GetItemCount(reference, item));
        return inventory.RemoveItem(reference, item, count)
            ? ConsoleResult.Info($"Removed {removed} {args[0]} from {reference}; {inventory.GetItemCount(reference, item)} left.")
            : ConsoleResult.Error($"Could not remove {args[0]} from {reference}.");
    }));

    private ConsoleResult? GetValue(string reference, string valueName) => OnSession(services =>
        services.ActorState.TryGetActorValue(reference, valueName, out var entry)
            ? ConsoleResult.Info(string.Create(CultureInfo.InvariantCulture,
                $"{valueName} on {reference}: {entry.CurrentValue} (base {entry.BaseValue}, permanent {entry.PermDelta}, temporary {entry.TempDelta}, damage {entry.DamageDelta})."))
            : ConsoleResult.Error($"Could not read {valueName} on {reference}."));

    private ConsoleResult? ModifyValue(string reference, string valueName, string text) => OnSession(services =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var delta) && double.IsFinite(delta)
            ? Done(services.ActorState.ModifyActorValue(reference, valueName, ActorValueModifierKind.Permanent, delta),
                $"Modified {valueName} by {text} on {reference}.", $"Could not modify {valueName} on {reference}.")
            : null);
}
