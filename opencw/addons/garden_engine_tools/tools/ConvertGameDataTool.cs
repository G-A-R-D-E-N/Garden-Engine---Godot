#if TOOLS
namespace OpenCommonwealth;

public sealed class ConvertGameDataTool : IGardenEngineTool
{
    public string Title => "Convert & Compile Game Data";

    public string Description => "Convert meshes, textures, animations, cells and worldspaces from Fallout 4.";

    public string Icon => "convert";

    public string Category => "Assets";

    public int Order => 5;

    public bool IsAvailable => true;

    public void Run() => AssetConverterRunnerPlugin.ShowDialog();
}
#endif
