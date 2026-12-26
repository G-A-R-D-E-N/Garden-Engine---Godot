using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth;

public partial class WorldBuildMain : Node
{
    private static readonly object PrintGate = new();

    public override void _Ready()
    {
        base._Ready();
        int exitCode;
        try
        {
            var menuArt = Path.GetFullPath(ProjectSettings.GlobalizePath(CachePathCase.ProjectRoot + "/UI/MainMenu"));
            exitCode = WorldBuild.Run(OS.GetCmdlineUserArgs(), RunScene, line => GD.Print(line), menuArt, SteamRoots());
        }
        catch (Exception ex) { GD.PrintErr($"[worldbuild] unhandled: {ex}"); exitCode = 1; }
        GetTree()?.Quit(exitCode);
    }

    private static int RunScene(string scene, IReadOnlyList<string> args, Action<string> onLine)
    {
        var psi = new ProcessStartInfo(ConvertHost.ConsoleExe())
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "--path", ProjectSettings.GlobalizePath("res://").TrimEnd('/', (char)92), "--headless", scene, "--" }) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        GD.Print($"> {psi.FileName} {string.Join(" ", psi.ArgumentList)}");
        using var p = ProcessRunner.Start(psi) ?? throw new InvalidOperationException($"could not start {psi.FileName}");
        void Relay(string? line)
        {
            if (line == null) return;
            lock (PrintGate)
            {
                GD.Print(line);
                onLine(line);
            }
        }
        p.OutputDataReceived += (_, e) => Relay(e.Data);
        p.ErrorDataReceived += (_, e) => Relay(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        return p.ExitCode;
    }

    private static IEnumerable<string> SteamRoots()
    {
        if (System.Environment.GetEnvironmentVariable("STEAM_DIR") is { Length: > 0 } fromEnv) yield return fromEnv;
        if (OperatingSystem.IsWindows() && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string fromRegistry)
            yield return fromRegistry;
        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".steam", "steam");
        yield return Path.Combine(home, "Library", "Application Support", "Steam");
    }
}
