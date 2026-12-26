#if TOOLS
namespace OpenCommonwealth;

public sealed class PapyrusCompilerTool : IGardenEngineTool
{
    public string Title => "Papyrus Compiler";
    public string Description => "Compile a local .psc with your installed Fallout 4 compiler and read its diagnostics.";
    public string Icon => "tools";
    public string Category => "Scripting";
    public int Order => 40;
    public bool IsAvailable => OperatingSystem.IsWindows();
    public void Run() => PapyrusCompilerWindow.ShowWindow();
}
#endif
