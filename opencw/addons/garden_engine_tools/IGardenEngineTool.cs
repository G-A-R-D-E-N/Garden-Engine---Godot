#if TOOLS
namespace OpenCommonwealth;

public interface IGardenEngineTool
{
    string Title { get; }

    string Description { get; }

    string Icon { get; }

    string Category { get; }

    int Order { get; }

    bool IsAvailable { get; }

    void Run();
}
#endif
