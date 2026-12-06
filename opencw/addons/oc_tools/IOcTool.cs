#if TOOLS
namespace OpenCommonwealth;

public interface IOcTool
{
    string Title { get; }

    string Icon { get; }

    void Run();

    string Description => "";

    string Category => "";

    int Order => 100;

    bool IsAvailable => true;
}
#endif
