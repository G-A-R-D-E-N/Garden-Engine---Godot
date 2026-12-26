using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed class PapyrusWorkshopSimNatives(
    IScriptHost host, IEngineServices services, LocationRefTypeOverlay locRefTypes, IReferenceOwnerRecords owners, Node hostNode)
{
    public void Bind()
    {
        var ctx = new WorkshopNativeContext(host, services, owners, hostNode);
        new WorkshopFormNatives(ctx).Bind();
        new WorkshopLocationNatives(ctx, locRefTypes).Bind();
        new WorkshopPowerNatives(ctx).Bind();
        new WorkshopRepeaterNatives(ctx).Bind();
        new WorkshopResourceNatives(ctx).Bind();
        new WorkshopDamageNatives(ctx).Bind();
        new WorkshopObjectStateNatives(ctx).Bind();
        new WorkshopNodeNatives(ctx).Bind();
        new WorkshopComponentNatives(ctx).Bind();
        new WorkshopAttackNatives(ctx).Bind();
    }
}
