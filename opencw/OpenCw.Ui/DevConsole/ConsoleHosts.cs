using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.DevConsole;

public sealed class CompanionConsoleHost(IConsoleHost inner, CompanionRoster roster, Func<(string RefKey, string BaseKey)?>? nearest = null) : IConsoleHost
{
    public const string Command = "companion";
    public const string Usage = "Usage: companion status | recruit [<refKey> <baseKey>] | dismiss";

    public ConsoleResult Execute(string line, ConsoleTarget? target)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !string.Equals(parts[0], Command, StringComparison.OrdinalIgnoreCase)) return inner.Execute(line, target);
        var verb = parts.Length > 1 ? parts[1] : string.Empty;
        return Commands.TryGetValue(verb, out var handler) ? handler(this, parts) : ConsoleResult.Error(Usage);
    }

    private static readonly IReadOnlyDictionary<string, Func<CompanionConsoleHost, string[], ConsoleResult>> Commands =
        new Dictionary<string, Func<CompanionConsoleHost, string[], ConsoleResult>>(StringComparer.OrdinalIgnoreCase)
        {
            ["status"] = static (host, parts) => parts.Length == 2 ? ConsoleResult.Info(host.Status()) : ConsoleResult.Error(Usage),
            ["recruit"] = static (host, parts) => host.RecruitCommand(parts),
            ["dismiss"] = static (host, parts) => parts.Length == 2 ? host.DismissCommand() : ConsoleResult.Error(Usage),
        };

    private ConsoleResult RecruitCommand(string[] parts)
    {
        if (parts.Length == 2) return nearest?.Invoke() is { } near ? Recruit(near.RefKey, near.BaseKey) : ConsoleResult.Error("No nearby NPC. " + Usage);
        return parts.Length == 4 ? Recruit(parts[2], parts[3]) : ConsoleResult.Error(Usage);
    }

    private ConsoleResult DismissCommand() => roster.Current is { } held && roster.Dismiss(held.RefKey)
        ? ConsoleResult.Info("Dismissed " + held.RefKey + ". " + Status())
        : ConsoleResult.Error("No companion to dismiss.");

    public IReadOnlyList<string> Complete(string prefix) =>
        Command.StartsWith(prefix ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            ? inner.Complete(prefix ?? string.Empty).Append(Command).Order(StringComparer.Ordinal).ToList()
            : inner.Complete(prefix ?? string.Empty);

    public ConsoleTarget? Pick(double x, double y) => inner.Pick(x, y);

    private ConsoleResult Recruit(string refKey, string baseKey) => roster.Recruit(refKey, baseKey)
        ? ConsoleResult.Info("Recruited without the script gate. " + Status())
        : ConsoleResult.Error("Not recruited: disallowed or already the companion. " + Status());

    private string Status() => roster.Current is { } entry
        ? $"Companion {entry.RefKey} (base {entry.BaseKey}): {entry.State}, {entry.Distance}, {entry.Stance}."
        : "No companion.";
}

public sealed class InMemoryConsoleHost : IConsoleHost
{
    private static readonly string[] CommandNames = { "echo", "get", "listrefs", "prid", "set" };

    private readonly List<(ConsoleTarget Target, double X, double Y, double Radius)> _targets = new();
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Line, ConsoleTarget? Target)> Executed { get; } = new();

    public IReadOnlyDictionary<string, double> Values => _values;

    public InMemoryConsoleHost AddTarget(ConsoleTarget target, double x, double y, double radius)
    {
        _targets.Add((target, x, y, radius));
        return this;
    }

    public ConsoleResult Execute(string line, ConsoleTarget? target)
    {
        Executed.Add((line, target));
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ConsoleResult.Error("Empty command.");
        var args = parts[1..];
        return Commands.TryGetValue(parts[0], out var handler) ? handler(this, args) : ConsoleResult.Error("Unknown command: " + parts[0]);
    }

    private static readonly IReadOnlyDictionary<string, Func<InMemoryConsoleHost, string[], ConsoleResult>> Commands =
        new Dictionary<string, Func<InMemoryConsoleHost, string[], ConsoleResult>>(StringComparer.OrdinalIgnoreCase)
        {
            ["echo"] = static (_, args) => ConsoleResult.Info(string.Join(' ', args)),
            ["get"] = static (host, args) => host.Get(args),
            ["set"] = static (host, args) => host.Set(args),
            ["prid"] = static (host, args) => host.Select(args),
            ["listrefs"] = static (host, _) => new ConsoleResult(host._targets.Select(t => new ConsoleLine(ConsoleSeverity.Info, t.Target.Id + " " + t.Target.Name)).ToList()),
        };

    public IReadOnlyList<string> Complete(string prefix) =>
        CommandNames.Where(name => name.StartsWith(prefix ?? string.Empty, StringComparison.OrdinalIgnoreCase)).ToList();

    public ConsoleTarget? Pick(double x, double y)
    {
        foreach (var (target, cx, cy, radius) in _targets)
            if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius)
                return target;
        return null;
    }

    private ConsoleResult Get(string[] args)
    {
        if (args.Length != 1) return ConsoleResult.Error("Usage: get <name>");
        return _values.TryGetValue(args[0], out var value)
            ? ConsoleResult.Info(args[0] + " = " + value.ToString(CultureInfo.InvariantCulture))
            : ConsoleResult.Error("No value named " + args[0]);
    }

    private ConsoleResult Set(string[] args)
    {
        if (args.Length != 2 || !double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            return ConsoleResult.Error("Usage: set <name> <number>");
        _values[args[0]] = value;
        return ConsoleResult.Info(args[0] + " set to " + value.ToString(CultureInfo.InvariantCulture));
    }

    private ConsoleResult Select(string[] args)
    {
        if (args.Length != 1) return ConsoleResult.Error("Usage: prid <id>");
        var found = _targets.Select(t => t.Target).FirstOrDefault(t => string.Equals(t.Id, args[0], StringComparison.OrdinalIgnoreCase));
        return found is null ? ConsoleResult.Error("No reference " + args[0]) : ConsoleResult.Info("Selected " + found.Name, found);
    }
}

public sealed class VitalsConsoleHost(PlayerVitals vitals, PlayerItems items, Func<string, InventoryActionResult> use, IRecordReader reader, IConsoleHost? inner = null) : IConsoleHost
{
    private readonly PlayerVitals _vitals = vitals;

    private static readonly string[] CommandNames = { "give", "hurt", "rads", "tick", "use", "vitals" };

    public ConsoleResult Execute(string line, ConsoleTarget? target)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ConsoleResult.Error("Empty command.");
        var args = parts[1..];
        return Commands.TryGetValue(parts[0], out var handler)
            ? handler(this, args)
            : inner?.Execute(line, target) ?? ConsoleResult.Error("Unknown command: " + parts[0]);
    }

    private static readonly IReadOnlyDictionary<string, Func<VitalsConsoleHost, string[], ConsoleResult>> Commands =
        new Dictionary<string, Func<VitalsConsoleHost, string[], ConsoleResult>>(StringComparer.OrdinalIgnoreCase)
        {
            ["vitals"] = static (host, _) => ConsoleResult.Info(host.Describe()),
            ["give"] = static (host, args) => host.Give(args),
            ["use"] = static (host, args) => host.Use(args),
            ["hurt"] = static (host, args) => host.Hurt(args),
            ["rads"] = static (host, args) => host.Rads(args),
            ["tick"] = static (host, args) => host.TickVitals(args),
        };

    private ConsoleResult Hurt(string[] args)
    {
        if (Amount(args, true) is not { } amount) return ConsoleResult.Error("Usage: hurt <amount>");
        _vitals.AddHealth(-amount);
        return ConsoleResult.Info(Describe());
    }

    private ConsoleResult Rads(string[] args)
    {
        if (Amount(args, false) is not { } amount) return ConsoleResult.Error("Usage: rads <amount>");
        if (!double.IsFinite(_vitals.Rads + amount)) return ConsoleResult.Error("Radiation total is too large.");
        _vitals.AddRads(amount);
        return ConsoleResult.Info(Describe());
    }

    private ConsoleResult TickVitals(string[] args)
    {
        if (Amount(args, true) is not { } amount) return ConsoleResult.Error("Usage: tick <seconds>");
        _vitals.Tick(amount);
        return ConsoleResult.Info(Describe());
    }

    public IReadOnlyList<string> Complete(string prefix) =>
        CommandNames.Where(name => name.StartsWith(prefix ?? string.Empty, StringComparison.OrdinalIgnoreCase)).Concat(inner?.Complete(prefix ?? string.Empty) ?? []).Distinct().Order(StringComparer.Ordinal).ToList();

    public ConsoleTarget? Pick(double x, double y) => inner?.Pick(x, y);

    private ConsoleResult Give(string[] args)
    {
        if (args.Length is < 1 or > 2 || Resolve(args[0]) is not { } item) return ConsoleResult.Error("Usage: give <item> [count]; the item must be a record key or editor id.");
        var count = 1;
        if (args.Length == 2 && (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 1)) return ConsoleResult.Error("Usage: give <item> [count]");
        var state = items.NewState(item);
        if (!items.CanAdd(item, state, count) || items.Entries.Where(entry => string.Equals(entry.Id, item, StringComparison.OrdinalIgnoreCase)).Sum(entry => (long)entry.Count) + count > int.MaxValue)
            return ConsoleResult.Error("Item count is too large.");
        items.Add(item, state, count);
        return ConsoleResult.Info(string.Create(CultureInfo.InvariantCulture, $"Gave {count} {Label(item)}; carrying {items.CountOf(item)}."));
    }

    private ConsoleResult Use(string[] args)
    {
        if (args.Length != 1 || Resolve(args[0]) is not { } item) return ConsoleResult.Error("Usage: use <item>; the item must be a record key or editor id.");
        var result = use(item);
        var lines = new List<ConsoleLine> { new(result.Done ? ConsoleSeverity.Info : ConsoleSeverity.Warning, string.Create(CultureInfo.InvariantCulture, $"{Label(item)}: {result.Message}; carrying {items.CountOf(item)}.")) };
        lines.AddRange(result.Skipped.Select(skipped => new ConsoleLine(ConsoleSeverity.Warning, "not applied: " + skipped)));
        lines.Add(new ConsoleLine(ConsoleSeverity.Info, Describe()));
        return new ConsoleResult(lines);
    }

    private string? Resolve(string name) =>
        (RecordKey.TryParse(name, out _, out _) ? name : reader.FindEditorId(name)) is { } key && reader.Signature(key) is not null ? key : null;

    private string Label(string key) => reader.Name(key) ?? reader.EditorId(key) ?? key;

    private static double? Amount(string[] args, bool positive) =>
        args.Length == 1 && double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && (!positive || value > 0) ? value : null;

    private string Describe()
    {
        var buffs = _vitals.Buffs.Count == 0 ? "none" : string.Join(", ", _vitals.Buffs.Select(buff => string.Create(CultureInfo.InvariantCulture, $"{buff.ActorValue} {buff.Amount:+0.##;-0.##} ({buff.Left:0.##}s)")));
        return string.Create(CultureInfo.InvariantCulture,
            $"Health {_vitals.Health:0.##}/{_vitals.MaxHealth:0.##} (pending {_vitals.PendingHealth:0.##}); AP {_vitals.ActionPoints:0.##}/{_vitals.MaxActionPoints:0.##}; Rads {_vitals.Rads:0.##} (pending {_vitals.PendingRads:0.##}); buffs: {buffs}");
    }
}
