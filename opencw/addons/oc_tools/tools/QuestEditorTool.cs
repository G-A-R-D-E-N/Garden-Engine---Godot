#if TOOLS
namespace OpenCommonwealth;

public sealed class QuestEditorTool : IOcTool
{
    public string Title => "Quest Editor";

    public string Description => "Edit quest stage logs, objectives and alias names and save them to OpenCommonwealth.esp.";

    public string Icon => "tools";

    public string Category => "Scripting";

    public int Order => 45;

    public void Run() => QuestEditorWindow.ShowWindow();
}
#endif
