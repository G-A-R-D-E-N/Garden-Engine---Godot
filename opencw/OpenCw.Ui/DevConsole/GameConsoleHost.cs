using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Mods;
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
    (bool Applied, string Message) EnablePlayerControls() => (false, "Control locks unavailable.");
    IRecordReader? Records { get; }
    double? ClockGlobal(string editorId);
    bool? SetClockGlobal(string editorId, double value);
    IReadOnlyList<string> HostileActors();
    IReadOnlyList<(string Label, string Key)> QuestTargets();
    bool SetPosition(string key, int axis, double value);
    double? Heading(string key);
    bool SetHeading(string key, double degrees);
    (bool Applied, string Message) SetWeather(string key, bool instant);
    (bool Applied, string Message) ToggleImmortal();
    (bool Applied, string Message) ToggleFreeCamera();
    (bool Applied, string Message) ToggleFreeCamera(bool freezeWorld) => ToggleFreeCamera();
    (bool Applied, string Message) ToggleHud();
    (bool Applied, string Message) SetFieldOfView(double degrees);
    (bool Applied, string Message) SetGlobalTimeMultiplier(double multiplier) => (false, "sgtm is not supported in this host.");
    (bool Applied, string Message) ToggleAi() => (false, "tai is not supported in this host.");
    (bool Applied, string Message) ToggleCombatAi() => (false, "tcai is not supported in this host.");
    (bool Applied, string Message) ToggleDetection() => (false, "tdetect is not supported in this host.");
    (bool Applied, string Message) ToggleMapMarkers(bool show, bool fastTravel) => (false, "tmm is not supported in this host.");
    (bool Applied, string Message) ShowLooksMenu(string reference) => (false, "showlooksmenu is not supported in this host.");
    (bool Applied, string Message) SetScale(string reference, double scale) => (false, "setscale is not supported in this host.");
    (bool Applied, string Message) ScrapAll() => (false, "scrapall is not supported in this host.");
}

public sealed class GameConsoleHost(IConsoleHost inner, IConsoleWorld world) : IConsoleHost
{
    private delegate ConsoleResult? Handler(GameConsoleHost host, string reference, string[] args);

    private sealed record Command(string Usage, int MinArgs, int MaxArgs, Handler Run, bool OnReference = false);

    private static readonly Dictionary<string, Command> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["additem"] = new("[ref.]additem <item> [count]", 1, 2, (host, reference, args) => host.AddItem(reference, args), true),
        ["addperk"] = new("[ref.]addperk <perk>", 1, 1, (host, reference, args) => host.ChangePerk(reference, args[0], true), true),
        ["advlevel"] = new("advlevel", 0, 0, (host, _, _) => host.AdvanceLevel()),
        ["caqs"] = new("caqs <quest>", 1, 1, (host, _, args) => host.CompleteQuest(args[0])),
        ["clearname"] = new("[ref.]clearname", 0, 0, (host, reference, _) => host.ClearCustomName(reference), true),
        ["coc"] = new("coc <cell>", 1, 1, (host, _, args) => Report(host.World.CenterOnCell(args[0]))),
        ["completeallobjectives"] = new("completeallobjectives <quest>", 1, 1, (host, _, args) => host.CompleteObjectives(args[0])),
        ["completequest"] = new("completequest <quest>", 1, 1, (host, _, args) => host.CompleteQuest(args[0])),
        ["cow"] = new("cow <worldspace> <x> <y>", 3, 3, (host, _, args) =>
            Number(args[1], out var x) && Number(args[2], out var y) ? Report(host.World.CenterOnExterior(args[0], x, y)) : null),
        ["damageav"] = new("[ref.]damageav <value name> <number>", 2, 2, (host, reference, args) => host.DamageValue(reference, args[0], args[1]), true),
        ["disable"] = new("[ref.]disable", 0, 0, (host, reference, _) => host.SetEnabled(reference, false), true),
        ["enable"] = new("[ref.]enable", 0, 0, (host, reference, _) => host.SetEnabled(reference, true), true),
        ["enableplayercontrols"] = new("enableplayercontrols", 0, 0, (host, _, _) => Report(host.World.EnablePlayerControls())),
        ["equipitem"] = new("[ref.]equipitem <item>", 1, 1, (host, reference, args) => host.SetEquipped(reference, args[0], true), true),
        ["forceav"] = new("[ref.]forceav <value name> <number>", 2, 2, (host, reference, args) => host.SetValue(reference, args[0], args[1]), true),
        ["fov"] = new("fov <degrees>", 1, 1, (host, _, args) =>
            Real(args[0], out var degrees) && degrees is > 0 and < 180 ? Report(host.World.SetFieldOfView(degrees)) : null),
        ["fw"] = new("fw <weather>", 1, 1, (host, _, args) => host.ChangeWeather(args[0], true)),
        ["getangle"] = new("[ref.]getangle z", 1, 1, (host, reference, args) => host.GetAngle(reference, args[0]), true),
        ["getav"] = new("[ref.]getav <value name>", 1, 1, (host, reference, args) => host.GetValue(reference, args[0]), true),
        ["getlevel"] = new("[ref.]getlevel", 0, 0, (host, reference, _) => host.GetLevel(reference), true),
        ["getpos"] = new("[ref.]getpos <x|y|z>", 1, 1, (host, reference, args) => host.GetPosition(reference, args[0]), true),
        ["getgs"] = new("getgs <setting>", 1, 1, (host, _, args) => host.GetSetting(args[0])),
        ["getstage"] = new("getstage <quest>", 1, 1, (host, _, args) => host.GetStage(args[0])),
        ["help"] = new("help <text>", 1, int.MaxValue, (host, _, args) => host.Search(string.Join(' ', args))),
        ["killall"] = new("killall", 0, 0, (host, _, _) => host.KillAll()),
        ["kill"] = new("[ref.]kill", 0, 0, (host, reference, _) => host.Kill(reference), true),
        ["lock"] = new("[ref.]lock", 0, 0, (host, reference, _) => host.SetLocked(reference, true), true),
        ["modav"] = new("[ref.]modav <value name> <number>", 2, 2, (host, reference, args) => host.ModifyValue(reference, args[0], args[1]), true),
        ["modpos"] = new("[ref.]modpos <x|y|z> <delta>", 2, 2, (host, reference, args) => host.ModifyPosition(reference, args[0], args[1]), true),
        ["markfordelete"] = new("[ref.]markfordelete", 0, 0, (host, reference, _) => host.MarkForDelete(reference), true),
        ["movetoqt"] = new("movetoqt", 0, 0, (host, _, _) => host.MoveToQuestTarget()),
        ["moveto"] = new("[ref.]moveto <ref>", 1, 1, (host, reference, args) => host.MoveTo(reference, args[0]), true),
        ["placeatme"] = new("[ref.]placeatme <base> [count]", 1, 2, (host, reference, args) => host.PlaceAtMe(reference, args), true),
        ["prid"] = new("prid <ref>", 1, 1, (host, _, args) => host.Select(args[0])),
        ["rename"] = new("[ref.]rename <new name>", 1, int.MaxValue, (host, reference, args) => host.SetCustomName(reference, args), true),
        ["setname"] = new("[ref.]setname <new name>", 1, int.MaxValue, (host, reference, args) => host.SetCustomName(reference, args), true),
        ["removeitem"] = new("[ref.]removeitem <item> [count]", 1, 2, (host, reference, args) => host.RemoveItem(reference, args), true),
        ["removeperk"] = new("[ref.]removeperk <perk>", 1, 1, (host, reference, args) => host.ChangePerk(reference, args[0], false), true),
        ["restoreav"] = new("[ref.]restoreav <value name> <number>", 2, 2, (host, reference, args) => host.RestoreValue(reference, args[0], args[1]), true),
        ["resurrect"] = new("[ref.]resurrect", 0, 0, (host, reference, _) => host.Resurrect(reference), true),
        ["resetquest"] = new("resetquest <quest>", 1, 1, (host, _, args) => host.ResetQuest(args[0])),
        ["scrapall"] = new("scrapall", 0, 0, (host, _, _) => Report(host.World.ScrapAll())),
        ["set"] = new("set <global> to <number>", 3, 3, (host, _, args) => host.SetGlobal(args[0], args[2])),
        ["setav"] = new("[ref.]setav <value name> <number>", 2, 2, (host, reference, args) => host.SetValue(reference, args[0], args[1]), true),
        ["setangle"] = new("[ref.]setangle z <degrees>", 2, 2, (host, reference, args) => host.SetAngle(reference, args[0], args[1]), true),
        ["setlevel"] = new("setlevel <level>", 1, 1, (host, _, args) => host.SetPlayerLevel(args[0])),
        ["setobjectivecompleted"] = new("setobjectivecompleted <quest> <objective> <0|1>", 3, 3, (host, _, args) => host.SetObjective(args, true)),
        ["setobjectivedisplayed"] = new("setobjectivedisplayed <quest> <objective> <0|1>", 3, 3, (host, _, args) => host.SetObjective(args, false)),
        ["setpos"] = new("[ref.]setpos <x|y|z> <number>", 2, 2, (host, reference, args) => host.SetPosition(reference, args[0], args[1]), true),
        ["setscale"] = new("[ref.]setscale <scale>", 1, 1, (host, reference, args) =>
            Real(args[0], out var scale) && scale > 0 ? Report(host.World.SetScale(reference, scale)) : null, true),
        ["setstage"] = new("setstage <quest> <stage>", 2, 2, (host, _, args) => host.SetStage(args[0], args[1])),
        ["sgtm"] = new("sgtm <multiplier>", 1, 1, (host, _, args) =>
            Real(args[0], out var mult) && mult > 0 ? Report(host.World.SetGlobalTimeMultiplier(mult)) : null),
        ["show"] = new("show <global>", 1, 1, (host, _, args) => host.ShowGlobal(args[0])),
        ["showlooksmenu"] = new("[ref.]showlooksmenu", 0, 1, (host, reference, args) => Report(host.World.ShowLooksMenu(args.Length > 0 ? host.Key(args[0]) ?? args[0] : (!string.IsNullOrEmpty(reference) ? reference : host.World.PlayerKey)))),
        ["slm"] = new("[ref.]slm", 0, 1, (host, reference, args) => Report(host.World.ShowLooksMenu(args.Length > 0 ? host.Key(args[0]) ?? args[0] : (!string.IsNullOrEmpty(reference) ? reference : host.World.PlayerKey)))),
        ["sqs"] = new("sqs <quest>", 1, 1, (host, _, args) => host.ShowQuestStages(args[0])),
        ["sqt"] = new("sqt", 0, 0, (host, _, _) => host.ShowQuestTargets()),
        ["sqv"] = new("sqv <quest> [variable]", 1, 2, (host, _, args) => host.ShowQuestVariables(args)),
        ["startquest"] = new("startquest <quest>", 1, 1, (host, _, args) => host.StartQuest(args[0])),
        ["sw"] = new("sw <weather>", 1, 1, (host, _, args) => host.ChangeWeather(args[0], false)),
        ["tai"] = new("tai", 0, 0, (host, _, _) => Report(host.World.ToggleAi())),
        ["tcai"] = new("tcai", 0, 0, (host, _, _) => Report(host.World.ToggleCombatAi())),
        ["tcl"] = new("tcl", 0, 0, (host, _, _) => Report(host.World.ToggleNoClip())),
        ["tdetect"] = new("tdetect", 0, 0, (host, _, _) => Report(host.World.ToggleDetection())),
        ["tgm"] = new("tgm", 0, 0, (host, _, _) => Report(host.World.ToggleGodMode())),
        ["tfc"] = new("tfc [0|1]", 0, 1, (host, _, args) =>
            args.Length == 0
                ? Report(host.World.ToggleFreeCamera(false))
                : Number(args[0], out var flag) && flag is 0 or 1
                    ? Report(host.World.ToggleFreeCamera(flag == 1))
                    : null),
        ["tim"] = new("tim", 0, 0, (host, _, _) => Report(host.World.ToggleImmortal())),
        ["tm"] = new("tm", 0, 0, (host, _, _) => Report(host.World.ToggleHud())),
        ["tmm"] = new("tmm <0|1> [0|1]", 1, 2, (host, _, args) =>
            Number(args[0], out var show) && show is 0 or 1
                ? Report(host.World.ToggleMapMarkers(show == 1, args.Length > 1 && Number(args[1], out var ft) && ft == 1))
                : null),
        ["unequipitem"] = new("[ref.]unequipitem <item>", 1, 1, (host, reference, args) => host.SetEquipped(reference, args[0], false), true),
        ["unlock"] = new("[ref.]unlock", 0, 0, (host, reference, _) => host.SetLocked(reference, false), true),
    };

    private const string NoSession = "No active Papyrus session.";

    private const string NoRecords = "No game records are loaded.";

    private const int MaxSearchLines = 100;

    private static readonly string[] SearchedRecords =
        ["GLOB", "GMST", "QUST", "PERK", "WEAP", "ARMO", "AMMO", "ALCH", "MISC", "NOTE", "BOOK", "KEYM", "NPC_", "CELL", "WTHR"];

    private IConsoleWorld World => world;

    public ConsoleResult Execute(string line, ConsoleTarget? target)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return inner.Execute(line, target);
        var name = parts[0];
        string? subject = null;
        var dot = name.LastIndexOf('.');
        if (dot > 0 && Commands.ContainsKey(name[(dot + 1)..])) (subject, name) = (name[..dot], name[(dot + 1)..]);
        var innerSet = name.Equals("set", StringComparison.OrdinalIgnoreCase) && !(parts.Length > 2 && parts[2].Equals("to", StringComparison.OrdinalIgnoreCase));
        if (innerSet || !Commands.TryGetValue(name, out var command)) return inner.Execute(line, target);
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

    private ConsoleResult? ChangePerk(string reference, string name, bool add) => OnSession(services => OnRecord(name, "PERK", "perk", perk =>
        Done(add ? services.ActorState.TryAddActorPerk(reference, perk) : services.ActorState.TryRemoveActorPerk(reference, perk),
            $"{(add ? "Added" : "Removed")} {name} {(add ? "to" : "from")} {reference}.", "Perks can only be changed on the player.")));

    private ConsoleResult? SetEquipped(string reference, string name, bool equip) => OnSession(services => OnForm(name, item =>
        Done(equip ? services.Inventory.EquipItem(reference, item) : services.Inventory.UnequipItem(reference, item),
            $"{(equip ? "Equipped" : "Unequipped")} {name} on {reference}.", $"Could not {(equip ? "equip" : "unequip")} {name} on {reference}.")));

    private ConsoleResult? PlaceAtMe(string reference, string[] args) => OnSession(services => OnForm(args[0], form =>
    {
        var count = 1;
        if (args.Length == 2 && (!Number(args[1], out count) || count <= 0)) return null;
        return Done(services.WorldMutation.PlaceAtReference(reference, form, count, false, false) is not null,
            $"Placed {count} x {args[0]} at {reference}.", $"Could not place {args[0]} at {reference}.");
    }));

    private ConsoleResult? SetGlobal(string name, string text) => OnRecord(name, "GLOB", "global", global =>
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) return null;
        return world.Records!.EditorId(global) is { } editorId && world.SetClockGlobal(editorId, value) is { } clock
            ? Done(clock, $"Set {name} to {text}.", $"The game clock does not take {text} for {name}.")
            : OnSession(services => Done(services.WorldMutation.SetGlobalValue(global, value), $"Set {name} to {text}.", $"Could not set {name}."));
    });

    private ConsoleResult? ShowGlobal(string name) => OnRecord(name, "GLOB", "global", global =>
    {
        if (world.Records!.EditorId(global) is { } editorId && world.ClockGlobal(editorId) is { } clock) return Shown(name, clock);
        return OnSession(services => Shown(name, services.WorldQuery.GetGlobalValue(global)));
    });

    private static ConsoleResult Shown(string name, double value) =>
        ConsoleResult.Info(string.Create(CultureInfo.InvariantCulture, $"{name} = {value}"));

    private ConsoleResult? GetSetting(string name)
    {
        if (world.Records is not { } records) return ConsoleResult.Error(NoRecords);
        var value = char.ToLowerInvariant(name[0]) switch
        {
            's' => GmstSettings.Text(records, name),
            'f' => GmstSettings.FloatValue(records, name)?.ToString(CultureInfo.InvariantCulture),
            _ => GmstSettings.IntValue(records, name)?.ToString(CultureInfo.InvariantCulture),
        };
        return value is null ? ConsoleResult.Error($"Unknown game setting: {name}") : ConsoleResult.Info($"{name} = {value}");
    }

    private ConsoleResult Search(string text)
    {
        var lines = Commands.Where(pair => pair.Key.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value.Usage).Order(StringComparer.Ordinal).ToList();
        if (world.Records is { } records)
        {
            foreach (var signature in SearchedRecords)
            {
                foreach (var id in records.Winners(signature))
                {
                    if (lines.Count > MaxSearchLines) break;
                    var editorId = records.EditorId(id) ?? string.Empty;
                    var display = records.Name(id) ?? string.Empty;
                    if (editorId.Contains(text, StringComparison.OrdinalIgnoreCase) || display.Contains(text, StringComparison.OrdinalIgnoreCase))
                        lines.Add($"{signature} {editorId} \"{display}\" ({id})");
                }
            }
        }
        if (lines.Count == 0) return ConsoleResult.Info($"Nothing matches {text}.");
        if (lines.Count > MaxSearchLines) lines[MaxSearchLines] = "More matches not shown.";
        return new ConsoleResult(lines.Take(MaxSearchLines + 1).Select(line => new ConsoleLine(ConsoleSeverity.Info, line)).ToList());
    }

    private ConsoleResult? GetPosition(string reference, string axis) => Axis(axis) is not { } index ? null : OnSession(services =>
        services.WorldQuery.TryGetReferencePosition(reference, out var at)
            ? Shown($"{reference} {axis}", index == 0 ? at.X : index == 1 ? at.Y : at.Z)
            : ConsoleResult.Error($"{reference} has no position."));

    private ConsoleResult? SetPosition(string reference, string axis, string text) =>
        Axis(axis) is { } index && Real(text, out var value)
            ? Done(world.SetPosition(reference, index, value), $"Set {axis} to {text} on {reference}.", $"Could not move {reference}.")
            : null;

    private ConsoleResult? GetAngle(string reference, string axis) =>
        Axis(axis) != 2 ? null
        : world.Heading(reference) is { } heading ? Shown($"{reference} {axis}", heading) : ConsoleResult.Error($"{reference} is not loaded.");

    private ConsoleResult? SetAngle(string reference, string axis, string text) =>
        Axis(axis) == 2 && Real(text, out var degrees)
            ? Done(world.SetHeading(reference, degrees), $"Set {axis} to {text} on {reference}.", $"{reference} is not loaded.")
            : null;

    private ConsoleResult? MarkForDelete(string reference) =>
        reference == world.PlayerKey ? ConsoleResult.Error("The player cannot be deleted.") : OnSession(services => Done(
            services.WorldMutation.DeleteReference(reference), $"Deleted {reference}.", $"Could not delete {reference}."));

    private ConsoleResult? KillAll() => OnSession(_ => ConsoleResult.Info(
        $"Killed {world.HostileActors().Count(actor => Kill(actor)?.Lines[0].Severity == ConsoleSeverity.Info)} hostile actors."));

    private ConsoleResult ShowQuestTargets()
    {
        var targets = world.QuestTargets();
        return targets.Count == 0
            ? ConsoleResult.Info("No tracked quest has a target.")
            : new ConsoleResult(targets.Select(target => new ConsoleLine(ConsoleSeverity.Info, target.Label)).ToList());
    }

    private ConsoleResult? MoveToQuestTarget() => world.QuestTargets() is [var first, ..]
        ? MoveTo(world.PlayerKey, first.Key)
        : ConsoleResult.Error("No tracked quest has a target.");

    private ConsoleResult? SetObjective(string[] args, bool completion) => OnQuest(args[0], (quests, quest) =>
    {
        if (!Number(args[1], out var objective) || !Number(args[2], out var on) || on is not (0 or 1)) return null;
        return Done(completion ? quests.SetObjectiveCompleted(quest, objective, on == 1) : quests.SetObjectiveDisplayed(quest, objective, on == 1),
            $"Set objective {objective} of {args[0]}.", $"Could not set objective {objective} of {args[0]}.");
    });

    private ConsoleResult? CompleteObjectives(string label) => OnQuest(label, (quests, quest) =>
        Done(quests.CompleteAllObjectives(quest), $"Completed the objectives of {label}.", $"Could not complete the objectives of {label}."));

    private ConsoleResult? ChangeWeather(string name, bool instant) =>
        OnRecord(name, "WTHR", "weather", weather => Report(world.SetWeather(weather, instant)));

    private static int? Axis(string text) => text.ToLowerInvariant() switch { "x" => 0, "y" => 1, "z" => 2, _ => null };

    private static bool Real(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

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

    private ConsoleResult? OnRecord(string name, string signature, string kind, Func<string, ConsoleResult?> then)
    {
        if (world.Records is not { } records) return ConsoleResult.Error(NoRecords);
        return OnForm(name, key => records.Signature(key) == signature ? then(key) : ConsoleResult.Error($"{name} is not a {kind}."));
    }

    private ConsoleResult? OnSession(Func<IEngineServices, ConsoleResult?> then) =>
        world.Services is { } services ? then(services) : ConsoleResult.Error(NoSession);

    private ConsoleResult? OnQuest(string label, Func<IQuestSceneService, string, ConsoleResult?> then) =>
        OnSession(services => OnForm(label, quest => then(services.QuestScenes, quest)));

    private static void EnsureRunning(IQuestSceneService quests, string quest)
    {
        if (quests.IsQuestStopped(quest)) quests.StartQuest(quest);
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

    private ConsoleResult? DamageValue(string reference, string valueName, string text) => OnSession(services =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && double.IsFinite(amount)
            ? Done(services.ActorState.ModifyActorValue(reference, valueName, ActorValueModifierKind.Damage, -Math.Abs(amount)),
                $"Damaged {valueName} by {Math.Abs(amount).ToString(CultureInfo.InvariantCulture)} on {reference}.", $"Could not damage {valueName} on {reference}.")
            : null);

    private ConsoleResult? RestoreValue(string reference, string valueName, string text) => OnSession(services =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && double.IsFinite(amount)
            ? Done(services.ActorState.ModifyActorValue(reference, valueName, ActorValueModifierKind.Damage, Math.Abs(amount)),
                $"Restored {valueName} by {Math.Abs(amount).ToString(CultureInfo.InvariantCulture)} on {reference}.", $"Could not restore {valueName} on {reference}.")
            : null);

    private ConsoleResult? GetLevel(string reference) => OnSession(services =>
        services.ActorState.TryGetActorValue(reference, "Level", out var entry)
            ? ConsoleResult.Info(string.Create(CultureInfo.InvariantCulture, $"Level on {reference}: {entry.CurrentValue}"))
            : ConsoleResult.Error($"Could not read level on {reference}."));

    private ConsoleResult? SetPlayerLevel(string text) => OnSession(services =>
        Number(text, out var level) && level > 0
            ? Done(services.ActorState.SetActorValue(world.PlayerKey, "Level", level),
                $"Player level set to {level}.", "Could not set player level.")
            : null);

    private ConsoleResult? AdvanceLevel() => OnSession(services =>
        Done(services.ActorState.ModifyActorValue(world.PlayerKey, "Level", ActorValueModifierKind.Permanent, 1),
            "Advanced player level by 1.", "Could not advance player level."));

    private ConsoleResult? ShowQuestStages(string questName) => GetStage(questName);

    private ConsoleResult? ModifyPosition(string reference, string axisName, string text) =>
        Axis(axisName) is { } axis && Real(text, out var delta)
            ? OnSession(services =>
                services.WorldQuery.TryGetReferencePosition(reference, out var current)
                    ? Done(world.SetPosition(reference, axis, (axis == 0 ? current.X : axis == 1 ? current.Y : current.Z) + delta),
                        string.Create(CultureInfo.InvariantCulture, $"Moved {reference} {axisName.ToUpperInvariant()} by {delta}."),
                        $"Could not move {reference}.")
                    : ConsoleResult.Error($"{reference} has no position."))
            : null;

    private ConsoleResult? SetCustomName(string reference, string[] args)
    {
        var raw = string.Join(' ', args).Trim().Trim('"');
        if (!CustomNameRegistry.Current.SetName(reference, raw))
            return ConsoleResult.Error($"Could not rename {reference}: name cannot be empty.");
        return ConsoleResult.Info($"Renamed {reference} to \"{CustomNameRegistry.Current.GetName(reference)}\".");
    }

    private ConsoleResult? ClearCustomName(string reference) =>
        CustomNameRegistry.Current.ClearName(reference)
            ? ConsoleResult.Info($"Restored original name for {reference}.")
            : ConsoleResult.Info($"{reference} has no custom name.");

    public static string TravelRefusalMessage(string label, bool playerDead, bool isTraveling)
    {
        if (playerDead) return $"Cannot travel to {label}: player is dead.";
        if (isTraveling) return $"Cannot travel to {label}: travel is already in progress.";
        return $"Cannot travel to {label}: no compiled cell for it.";
    }
}
