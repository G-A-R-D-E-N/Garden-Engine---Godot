using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal static class PapyrusWorkshopNativeBinder
{
    internal static AdapterReport Bind(GameSession session, Node hostNode, IInventoryService inventory)
    {
        var workshop = new PapyrusWorkshopHost(hostNode);
        if (inventory is LiveInventoryService live) live.Workshop = workshop;
        var report = new WorkshopNativeAdapters(session.Host, session.Gate, workshop, inventory).Bind();
        PapyrusBinderLog.PrintUnbound(report);
        return report;
    }
}
