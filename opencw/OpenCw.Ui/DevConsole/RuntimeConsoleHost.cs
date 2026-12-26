using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.DevConsole;

public sealed class RuntimeConsoleHost(
    IConsoleHost inner,
    Func<string>? diagnosticsReader = null,
    Func<bool?, (bool Applied, string Message)>? debugControl = null,
    Func<string?, (bool Applied, string Message)>? carSpawner = null) : IConsoleHost
{
    private static readonly string[] CommandNames = ["debug", "diag", "spawn_car", "spawn_vehicle"];

    private readonly IConsoleHost _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public ConsoleResult Execute(string line, ConsoleTarget? target)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return _inner.Execute(line, target);

        if (string.Equals(parts[0], "debug", StringComparison.OrdinalIgnoreCase))
        {
            if (debugControl is null) return ConsoleResult.Error("Master debug control unavailable.");
            if (parts.Length == 1 || (parts.Length == 2 && string.Equals(parts[1], "status", StringComparison.OrdinalIgnoreCase)))
            {
                var (_, statusMessage) = debugControl(null);
                return ConsoleResult.Info(statusMessage);
            }
            if (parts.Length == 2 && string.Equals(parts[1], "on", StringComparison.OrdinalIgnoreCase))
            {
                var (applied, message) = debugControl(true);
                return applied ? ConsoleResult.Info(message) : ConsoleResult.Error(message);
            }
            if (parts.Length == 2 && string.Equals(parts[1], "off", StringComparison.OrdinalIgnoreCase))
            {
                var (applied, message) = debugControl(false);
                return applied ? ConsoleResult.Info(message) : ConsoleResult.Error(message);
            }
            return ConsoleResult.Error("Usage: debug <on|off|status>");
        }

        if (string.Equals(parts[0], "diag", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length != 1) return ConsoleResult.Error("Usage: diag");
            var snapshot = diagnosticsReader?.Invoke() ?? "Diagnostics unavailable.";
            var lines = snapshot
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => new ConsoleLine(ConsoleSeverity.Info, entry))
                .ToList();
            if (lines.Count == 0) lines.Add(new ConsoleLine(ConsoleSeverity.Info, "No diagnostics."));
            return new ConsoleResult(lines);
        }

        if (string.Equals(parts[0], "spawn_car", StringComparison.OrdinalIgnoreCase)
            || string.Equals(parts[0], "spawn_vehicle", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length > 2) return ConsoleResult.Error("Usage: spawn_vehicle [corvega|flea|pickup|wagon|bus|apc|tank|train|monorail|jet|plane|vertibird|gyro|prydwen|boat|constitution]");
            if (carSpawner is null) return ConsoleResult.Error("Vehicle spawner unavailable.");
            var (applied, message) = carSpawner(parts.Length == 2 ? parts[1] : null);
            return applied ? ConsoleResult.Info(message) : ConsoleResult.Error(message);
        }

        return _inner.Execute(line, target);
    }

    public IReadOnlyList<string> Complete(string prefix)
    {
        var filter = prefix ?? string.Empty;
        return CommandNames
            .Where(name => name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
            .Concat(_inner.Complete(filter))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    public ConsoleTarget? Pick(double x, double y) => _inner.Pick(x, y);
}
