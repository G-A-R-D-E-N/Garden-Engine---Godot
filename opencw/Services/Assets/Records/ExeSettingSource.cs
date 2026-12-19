using OpenCommonwealth.Core;
using EngineDefaults = Radicle.Interop.EngineDefaults;
using EngineSetting = Radicle.Interop.EngineSetting;
using ExeSettingType = Radicle.Interop.Native.ExeSettingType;

namespace OpenCommonwealth.Services;

public static class ExeSettingSource
{
    public static Func<string, object?> Open(string exe)
    {
        var defaults = new Lazy<EngineDefaults?>(() => Load(exe));
        return name => Value(Get(defaults.Value, name));
    }

    private static object? Value(EngineSetting? setting) => setting switch
    {
        { Type: ExeSettingType.Int or ExeSettingType.Uint or ExeSettingType.Bool } whole => (long)whole.Number,
        { Type: ExeSettingType.Float } real => real.Number,
        { Type: ExeSettingType.String } text => text.Text,
        _ => null,
    };

    private static EngineSetting? Get(EngineDefaults? defaults, string name)
    {
        try { return defaults?.Get(name); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            GardenLog.Warn($"[ExeSettingSource] {name}: {error.Message}");
            return null;
        }
    }

    private static EngineDefaults? Load(string exe)
    {
        try { return EngineDefaults.Load(exe); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            GardenLog.Warn($"[ExeSettingSource] {exe}: {error.Message}");
            return null;
        }
    }
}
