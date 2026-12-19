using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public readonly record struct RecordedOwner(string? Owner, bool NoCrime, int Rank);

public interface IReferenceOwnerRecords
{
    RecordedOwner OwnerOf(string refKey);
    bool IsFaction(string ownerKey);
    string? ActorBaseOf(string actorRefKey);
    bool Owns(string actorRefKey, string ownerKey, int rank);
    string? ResolveAlias(string questKey, int aliasId);
    void Warn(string message);
}

public sealed class ReferenceOverrideNativeAdapters(IScriptHost host, ReferenceOverrides overrides, IReferenceOwnerRecords records)
{
    public static readonly IReadOnlyList<string> Functions =
    [
        "SetLinkedRef", "IsOwnedBy", "HasActorRefOwner", "GetActorRefOwner", "GetActorOwner", "GetFactionOwner",
        "SetActorOwner", "SetActorRefOwner", "SetFactionOwner",
    ];

    public void Bind()
    {
        foreach (var function in Functions)
            host.TryRegisterNative(new NativeId("ObjectReference", function),
                (receiver, arguments) => Call(function, receiver, arguments), NativeTargetKind.EngineObject);
    }

    private PapyrusValue Call(string function, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        try
        {
            var self = NativeReferenceKeys.RefKey(receiver, records.ResolveAlias);
            return function switch
            {
                "SetLinkedRef" => SetLinkedRef(self, arguments),
                "IsOwnedBy" => PapyrusValue.FromBool(IsOwnedBy(self, arguments)),
                "HasActorRefOwner" => PapyrusValue.FromBool(Effective(self).Owner.ActorRef is not null),
                "GetActorRefOwner" => Handle(Effective(self).Owner.ActorRef, "Actor"),
                "GetActorOwner" => OwnerForm(self, faction: false),
                "GetFactionOwner" => OwnerForm(self, faction: true),
                "SetActorRefOwner" => SetActorRefOwner(self, arguments),
                _ => SetOwner(self, Form(arguments), null, arguments),
            };
        }
        catch (InvalidOperationException ex)
        {
            records.Warn($"ObjectReference.{function}: {ex.Message}");
            return function is "IsOwnedBy" or "HasActorRefOwner" ? PapyrusValue.FromBool(false) : PapyrusValue.None;
        }
    }

    private PapyrusValue SetLinkedRef(string self, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2) throw new InvalidOperationException("takes a reference and an optional keyword");
        var keyword = arguments.Count > 1 && arguments[1].Kind != PapyrusValueKind.None
            ? NativeReferenceKeys.ObjectKey(arguments[1])
            : null;
        overrides.SetLink(self, keyword, Reference(arguments[0]));
        return PapyrusValue.None;
    }

    private bool IsOwnedBy(string self, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || Reference(arguments[0]) is not { } actor) return false;
        var (held, rank) = Effective(self);
        if (held.ActorRef is { } only) return string.Equals(only, actor, StringComparison.OrdinalIgnoreCase);
        return held.Owner is { } owner && records.Owns(actor, owner, rank);
    }

    private PapyrusValue OwnerForm(string self, bool faction) =>
        Effective(self).Owner.Owner is { } owner && records.IsFaction(owner) == faction
            ? Handle(owner, faction ? "Faction" : "ActorBase")
            : PapyrusValue.None;

    private PapyrusValue SetActorRefOwner(string self, IReadOnlyList<PapyrusValue> arguments)
    {
        var actor = arguments.Count > 0 ? Reference(arguments[0]) : null;
        var basis = actor is null ? null : (records.ActorBaseOf(actor) ?? throw new InvalidOperationException("the actor has no resolvable base"));
        return SetOwner(self, basis, actor, arguments);
    }

    private PapyrusValue SetOwner(string self, string? owner, string? actorRef, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2) throw new InvalidOperationException("takes an owner and an optional abNoCrime");
        overrides.SetOwner(self, new OwnerOverride(owner, actorRef, arguments.Count > 1 && arguments[1].Flag));
        return PapyrusValue.None;
    }

    private (OwnerOverride Owner, int Rank) Effective(string self)
    {
        if (overrides.TryGetOwner(self, out var held)) return (held, 0);
        var recorded = records.OwnerOf(self);
        return (new OwnerOverride(recorded.Owner, null, recorded.NoCrime), recorded.Rank);
    }

    private string? Reference(PapyrusValue value) =>
        value.Kind == PapyrusValueKind.None ? null
        : value.Reference is EngineObjectReference { Owner: null, Identity: "player" } ? SceneRuntime.PlayerRefKey
        : NativeReferenceKeys.RefKey(value, records.ResolveAlias);

    private static string? Form(IReadOnlyList<PapyrusValue> arguments) =>
        arguments.Count == 0 || arguments[0].Kind == PapyrusValueKind.None ? null : NativeReferenceKeys.ObjectKey(arguments[0]);

    private static PapyrusValue Handle(string? key, string scriptType) =>
        key is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = scriptType });
}
