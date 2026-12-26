#if TOOLS
using System;

namespace OpenCommonwealth;

public sealed class CellViewerTool(Action openCellViewer) : IGardenEngineTool
{
    public string Title => "Cell Viewer";

    public string Description => "Browse, compile and open interior cells.";

    public string Icon => "cell";

    public string Category => "World";

    public int Order => 10;

    public bool IsAvailable => CellViewerPlugin.IsActive;

    public void Run() => openCellViewer();
}
#endif
