using System.Diagnostics;

namespace OpenCommonwealth.Launcher;

internal sealed class ConversionLog : IDisposable
{
    private const int Kept = 5;
    private readonly object _gate = new();
    private StreamWriter? _file;

    private ConversionLog() { }

    internal static ConversionLog Open()
    {
        var log = new ConversionLog();
        try
        {
            Directory.CreateDirectory(LauncherPaths.LogsDir);
            foreach (string old in Directory.GetFiles(LauncherPaths.LogsDir, "conversion-*.log").OrderDescending(StringComparer.Ordinal).Skip(Kept - 1))
                File.Delete(old);
            string path = Path.Combine(LauncherPaths.LogsDir, $"conversion-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
            log._file = new StreamWriter(path) { AutoFlush = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"GardenLauncher: conversion log unavailable: {ex.Message}");
        }
        return log;
    }

    internal void Write(string line) => Guard(file => file.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}"));

    public void Dispose() => Guard(file =>
    {
        _file = null;
        file.Dispose();
    });

    private void Guard(Action<StreamWriter> act)
    {
        lock (_gate)
        {
            if (_file is null) return;
            try { act(_file); }
            catch (IOException ex)
            {
                _file = null;
                Trace.WriteLine($"GardenLauncher: conversion log stopped: {ex.Message}");
            }
        }
    }
}
