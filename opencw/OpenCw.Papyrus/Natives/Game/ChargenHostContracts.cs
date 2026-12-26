using System.Collections.Generic;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed record BinkPlaybackRequest(string FileName, bool Interruptible, bool MuteAudio, bool MuteMusic, bool Letterbox, bool IsNewGameBink);

public sealed record CharGenResult(string Sex, string PlayerName, string AppearancePreset, bool Confirmed);

public sealed record SpecialAllocationResult(IReadOnlyDictionary<string, int> Stats, string? PlayerName, bool Confirmed);

public interface IScriptPhysicsHost
{
    bool ApplyHavokImpulse(string reference, double x, double y, double z, double magnitude);
    bool SetMotionFixed(string reference, bool fixedInPlace);
    bool SetMotionType(string reference, int motionType) => SetMotionFixed(reference, motionType is 0 or 2);
    bool PushActorAway(string source, string actor, double force);
    bool ForceAddRagdollToWorld(string reference) => false;
    bool ForceRemoveRagdollFromWorld(string reference) => false;
}

public interface IChargenNativeHost
{
    bool MoveTo(string mover, string target, double[] offsets);
    void Log(string message);
    void EnqueueMenuEvent(string menu, bool opening);
    bool HasActorValueWriter { get; }
    void SetActorValue(string actor, string value, double amount);
    string? PlayerRefKey();
    bool HasSoundPlayer { get; }
    int? PlaySound(string sound, string? source);
    bool? PlayIdle(string actor, string idle);
    bool? Is3DLoaded(string reference);
    bool? TranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotationSpeed);
    bool? TranslateToRef(string reference, string targetReference, double speed, double maxRotationSpeed) => null;
    bool? SplineTranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double tangentMagnitude, double speed, double maxRotationSpeed) => null;
    bool? SplineTranslateToRef(string reference, string targetReference, double tangentMagnitude, double speed, double maxRotationSpeed) => null;
    void StopTranslation(string reference);
    string? CreateLayerId();
    bool? PlayIdleWithTarget(string actor, string idle, string target);
    void SetEquipped(string actor, string? item);
    string? BaseObject(string reference);
    string? PlayerBaseObject();
    string? FormType(string form);
    bool HasAliasResolver { get; }
    string? ResolveAlias(string quest, int aliasId);
    IActorPresentationHost? Presentation => null;
    IScriptPhysicsHost? Physics => null;
    bool HasCharacter => false;
    string? CharacterName => null;
}

public interface IGameHourSource
{
    double? TotalHours { get; }
}
