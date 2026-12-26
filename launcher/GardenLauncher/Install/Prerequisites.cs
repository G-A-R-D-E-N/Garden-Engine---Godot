namespace OpenCommonwealth.Launcher;

internal sealed record MissingTool(string Message, string Button, string Url);

internal static class Prerequisites
{
    private static readonly string[] VcRuntimeDlls =
        ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_2.dll", "msvcp140_atomic_wait.dll"];

    internal static MissingTool? FirstMissing(bool gitRuns, bool isWindows, Func<string, bool> systemDllExists)
    {
        if (!gitRuns)
            return new("Git is not installed. Install it, then restart the launcher.", "Get Git", "https://git-scm.com/downloads");
        if (isWindows && !VcRuntimeDlls.All(systemDllExists))
            return new("The Microsoft Visual C++ runtime is missing. Install it, then restart the launcher.", "Get VC++", "https://aka.ms/vs/17/release/vc_redist.x64.exe");
        return null;
    }
}
