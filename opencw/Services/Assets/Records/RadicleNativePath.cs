using System;
using System.IO;
using System.Runtime.CompilerServices;
using Radicle.Interop;

namespace OpenCommonwealth.Services
{
internal static class RadicleNativePath
{
    private static readonly string FileName = OperatingSystem.IsWindows() ? "radicle.dll" : "libradicle.so";

    [ModuleInitializer]
    internal static void Register()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RADICLE_NATIVE_PATH"))) return;
        var file = ResolveLibraryPath();
        if (!string.IsNullOrEmpty(file)) RadicleLibrary.SetPath(file);
    }

    internal static string? ResolveLibraryPath()
    {
        var env = Environment.GetEnvironmentVariable("RADICLE_NATIVE_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;
        var beside = Path.GetDirectoryName(typeof(RadicleEnvironment).Assembly.Location);
        if (!string.IsNullOrEmpty(beside))
        {
            var besideFile = Path.Combine(beside, FileName);
            if (File.Exists(besideFile)) return besideFile;
        }
        if (Materials.OpenPbr.GardenBakerConverterBridge.IsGodotNativeInitialized())
        {
            var dir = Godot.ProjectSettings.GlobalizePath("res://native/radicle/bin");
            var resFile = Path.Combine(dir, FileName);
            if (File.Exists(resFile)) return resFile;
        }
        return null;
    }
}
}
