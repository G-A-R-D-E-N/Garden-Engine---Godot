using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopFormNatives(WorkshopNativeContext ctx)
{
    private const int PluginShift = 24;
    private const int LightShift = 12;
    private const uint LightMarker = 254;

    public void Bind()
    {
        ctx.Reg("Game", "GetForm", (_, a) => GetForm(a), NativeTargetKind.Static);
        ctx.Reg("ActorBase", "GetUniqueActor", (r, _) => GetUniqueActor(r));
    }

    private static PapyrusValue GetForm(IReadOnlyList<PapyrusValue> arguments)
    {
        var id = unchecked((uint)(arguments.Count > 0 ? arguments[0].Integer : 0));
        if (!PlayRecordAccess.TryReadRecords(
                records => records.Environment.Plugins.Select(plugin => (plugin.Filename, Light: plugin.Kind == Radicle.Interop.Native.PluginKind.Light)).ToList(),
                out var plugins))
            throw Refused("Game.GetForm", "the record sources are not loaded", RefusalReason.MissingService);
        var light = id >> PluginShift == LightMarker;
        var pool = plugins.Where(plugin => plugin.Light == light).Select(plugin => plugin.Filename).ToList();
        var shift = light ? LightShift : PluginShift;
        var index = (int)((id >> shift) & ((1u << (light ? PluginShift - LightShift : 8)) - 1));
        if (index >= pool.Count) return PapyrusValue.None;
        var local = id & ((1u << shift) - 1);
        var key = string.Create(CultureInfo.InvariantCulture, $"{local:X6}:{pool[index]}");
        return RadicleFormLookup.Resolve(key) is { } found
            ? Form(found.Key, found.Signature is { } signature ? FormScriptTypes.For(signature) : null)
            : PapyrusValue.None;
    }

    private PapyrusValue GetUniqueActor(PapyrusValue receiver)
    {
        var baseKey = NativeReferenceKeys.ObjectKey(receiver);
        if (!ctx.Services.ActorState.TryGetActorBaseFlag(baseKey, (int)ActorBaseFlag.Unique, out var unique) || !unique) return PapyrusValue.None;
        if (ActorRegistry.Npcs(true).FirstOrDefault(actor => SceneActorLookup.SameForm(actor.BaseKey, baseKey)) is not { } live) return PapyrusValue.None;
        return PapyrusValue.FromObject(live.Owner is { } owner
            ? new EngineObjectReference(owner) { ScriptType = "Actor" }
            : new EngineObjectReference(live.RefKey) { ScriptType = "Actor" });
    }
}
