using System;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IOwnerRecordKinds
{
    bool IsFaction(string formKey);
}

public sealed class WorldSwitchNativeAdapters(IScriptHost host, IScriptNativeHost scripts, IInputLayerService input,
    NativeWorldState world, ReferenceOverrides overrides, IOwnerRecordKinds? ownerKinds = null) : ScriptNativeBinding(host, scripts)
{
    private const string LayerPrefix = "InputEnableLayer:";

    public void Bind()
    {
        var none = PapyrusValue.None;
        Member("InputEnableLayer", "EnableFastTravel", none, (self, args) =>
        {
            input.SetLayerControlEnabled(RequireLayer(self), InputLayerFlags.FastTravel, args.Count == 0 || args[0].Flag);
            return none;
        });
        Member("InputEnableLayer", "DisableFastTravel", none, (self, _) =>
        {
            input.SetLayerControlEnabled(RequireLayer(self), InputLayerFlags.FastTravel, false);
            return none;
        });
        Member("InputEnableLayer", "IsFastTravelEnabled", PapyrusValue.FromBool(true), (self, _) =>
            PapyrusValue.FromBool(input.IsLayerControlEnabled(RequireLayer(self), InputLayerFlags.FastTravel)));
        static int RequireLayer(PapyrusValue self)
        {
            if (self.Reference is not EngineObjectReference { Identity: var identity }
                || !identity.StartsWith(LayerPrefix, StringComparison.OrdinalIgnoreCase)
                || !int.TryParse(identity.AsSpan(LayerPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var layer))
                throw new InvalidOperationException("the receiver is not an input layer");
            return layer;
        }
        Member("Cell", "EnableFastTravel", none, (self, args) =>
        {
            world.SetCellFastTravel(Form(self), args.Count == 0 || args[0].Flag);
            return none;
        });
        foreach (var function in new[] { "SetFactionOwner", "SetActorOwner" })
            Member("Cell", function, none, (self, args) =>
            {
                var owner = args.Count > 0 && args[0].Kind != PapyrusValueKind.None ? Form(args[0]) : null;
                overrides.SetOwner(Form(self), new OwnerOverride(owner, null, false));
                return none;
            });
        Member("Cell", "GetActorOwner", none, (self, _) =>
            overrides.TryGetOwner(Form(self), out var held) && held.Owner is { } owner
                && ownerKinds is not null && !ownerKinds.IsFaction(owner)
                ? PapyrusValue.FromObject(new EngineObjectReference(owner) { ScriptType = "ActorBase" })
                : none);
        Member("Cell", "GetFactionOwner", none, (self, _) =>
            overrides.TryGetOwner(Form(self), out var held) && held.Owner is { } owner
                && ownerKinds is not null && ownerKinds.IsFaction(owner)
                ? PapyrusValue.FromObject(new EngineObjectReference(owner) { ScriptType = "Faction" })
                : none);
        Member("Location", "IsCleared", PapyrusValue.FromBool(false), (self, _) =>
            PapyrusValue.FromBool(world.IsCleared(Form(self))));
        Member("Location", "SetCleared", none, (self, args) =>
        {
            world.SetCleared(Form(self), args.Count == 0 || args[0].Flag);
            return none;
        });
        Member("Location", "IsSameLocation", PapyrusValue.FromBool(false), (self, args) =>
            PapyrusValue.FromBool(args.Count > 0 && args[0].Kind != PapyrusValueKind.None
                && string.Equals(Form(self), Form(args[0]), StringComparison.OrdinalIgnoreCase)));
    }
}
