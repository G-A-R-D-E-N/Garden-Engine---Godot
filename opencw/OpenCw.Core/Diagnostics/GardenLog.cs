using System;

namespace OpenCommonwealth.Core;

public enum GardenLogLevel
{
    Info,
    Warn,
    Error,
}

public static class GardenLog
{
    private static Action<GardenLogLevel, string> _sink = WriteToConsole;

    public static void SetSink(Action<GardenLogLevel, string>? sink) =>
        _sink = sink ?? WriteToConsole;

    public static void Info(string message) => Write(GardenLogLevel.Info, message);

    public static void Warn(string message) => Write(GardenLogLevel.Warn, message);

    public static void Error(string message) => Write(GardenLogLevel.Error, message);

    private static void Write(GardenLogLevel level, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _sink(level, message);
    }

    private static void WriteToConsole(GardenLogLevel level, string message)
    {
        if (level == GardenLogLevel.Error)
        {
            Console.Error.WriteLine(message);
            return;
        }

        Console.Out.WriteLine(message);
    }
}
