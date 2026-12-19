#if TOOLS
namespace OpenCommonwealth;

public sealed class BehaviorGraphTool : IGardenEngineTool
{
    public string Title => "Behaviour Graph Viewer";

    public string Description => "Open a Fallout 4 Havok behaviour, character or project .hkx and walk its graph.";

    public string Icon => "tools";

    public string Category => "Assets";

    public int Order => 30;

    public bool IsAvailable => true;

    public void Run() => BehaviorGraphWindow.ShowWindow();
}
#endif
