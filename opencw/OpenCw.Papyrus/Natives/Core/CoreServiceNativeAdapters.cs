using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class CoreServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Faction", "GetCrimeGold"),
        new("Faction", "GetCrimeGoldNonViolent"),
        new("Faction", "GetCrimeGoldViolent"),
        new("Faction", "ModCrimeGold"),
        new("Faction", "SetCrimeGold"),
        new("Faction", "SetCrimeGoldViolent"),
        new("Faction", "CanPayCrimeGold"),
        new("Faction", "PlayerPayCrimeGold"),
        new("Faction", "SendPlayerToJail"),
        new("Faction", "GetStolenItemValueCrime"),
        new("Faction", "GetStolenItemValueNoCrime"),
        new("Faction", "SendAssaultAlarm"),
        new("Actor", "SendAssaultAlarm"),
        new("InputEnableLayer", "Create"),
        new("Game", "EnableFastTravel"),
        new("Game", "IsFastTravelEnabled"),
        new("ImageSpaceModifier", "Remove"),
        new("ObjectReference", "SetRadioOn"),
        new("ObjectReference", "IsRadioOn"),
        new("InputEnableLayer", "Delete"),
        new("InputEnableLayer", "Reset"),
        new("InputEnableLayer", "EnableCamSwitch"),
        new("InputEnableLayer", "EnableMovement"),
        new("ImageSpaceModifier", "Apply"),
        new("ImageSpaceModifier", "ApplyCrossFade"),
        new("ImageSpaceModifier", "PopTo"),
        new("ImageSpaceModifier", "RemoveCrossFade"),
        new("Sound", "StopInstance"),
        new("Sound", "SetInstanceVolume"),
        new("Game", "IsPlayerRadioOn"),
        new("Game", "GetPlayerRadioFrequency"),
        new("Game", "TurnPlayerRadioOn"),
        new("Game", "IsPlayerInRadioRange"),
        new("Actor", "PlayIdle"),
        new("Actor", "PlayIdleAction"),
        new("ObjectReference", "PlayAnimation"),
        new("Actor", "SetLookAt"),
        new("Actor", "ClearLookAt"),
        new("Sound", "Play"),
        new("MusicType", "Add"),
        new("MusicType", "Remove"),
        new("Game", "FadeOutGame"),
        new("EffectShader", "Play"),
        new("EffectShader", "Stop"),
    };

    private const string LayerPrefix = "InputEnableLayer:";

    [PapyrusNative("Faction", "GetCrimeGold")]
    public static int TotalCrimeGold(IFactionService factions, EngineFormKey faction)
    {
        var key = Form(faction, "Faction.GetCrimeGold");
        return (int)Math.Min(int.MaxValue, (long)factions.GetCrimeGold(key) + factions.GetCrimeGold(key, violent: true));
    }

    [PapyrusNative("Faction", "GetCrimeGoldNonViolent")]
    public static int NonviolentCrimeGold(IFactionService factions, EngineFormKey faction) =>
        factions.GetCrimeGold(Form(faction, "Faction.GetCrimeGoldNonViolent"));

    [PapyrusNative("Faction", "GetCrimeGoldViolent")]
    public static int ViolentCrimeGold(IFactionService factions, EngineFormKey faction) =>
        factions.GetCrimeGold(Form(faction, "Faction.GetCrimeGoldViolent"), violent: true);

    [PapyrusNative("Faction", "ModCrimeGold")]
    public static void ModifyCrimeGold(IFactionService factions, EngineFormKey faction, int delta, bool violent = false) =>
        Applied(factions.ModifyCrimeGold(Form(faction, "Faction.ModCrimeGold"), delta, violent), "Faction.ModCrimeGold");

    [PapyrusNative("Faction", "SetCrimeGold")]
    public static void SetNonviolentCrimeGold(IFactionService factions, EngineFormKey faction, int amount) =>
        SetCrimeGold(factions, faction, amount, false, "Faction.SetCrimeGold");

    [PapyrusNative("Faction", "SetCrimeGoldViolent")]
    public static void SetViolentCrimeGold(IFactionService factions, EngineFormKey faction, int amount) =>
        SetCrimeGold(factions, faction, amount, true, "Faction.SetCrimeGoldViolent");

    [PapyrusNative("Faction", "CanPayCrimeGold")]
    public static bool CanPayCrimeGold(IFactionService factions, EngineFormKey faction) =>
        factions.CanPayCrimeGold(Form(faction, "Faction.CanPayCrimeGold"));

    [PapyrusNative("Faction", "PlayerPayCrimeGold")]
    public static void PlayerPayCrimeGold(IFactionService factions, EngineFormKey faction, bool removeStolenItems = true, bool goToJail = true) =>
        factions.PayCrimeGold(Form(faction, "Faction.PlayerPayCrimeGold"), removeStolenItems, goToJail);

    [PapyrusNative("Faction", "SendPlayerToJail")]
    public static void SendPlayerToJail(IFactionService factions, EngineFormKey faction, bool removeInventory = true, bool realJail = false) =>
        factions.SendPlayerToJail(Form(faction, "Faction.SendPlayerToJail"), removeInventory, realJail);

    [PapyrusNative("Faction", "GetStolenItemValueCrime")]
    public static int StolenValueWitnessed(IFactionService factions, EngineFormKey faction) =>
        factions.GetStolenItemValue(Form(faction, "Faction.GetStolenItemValueCrime"), true);

    [PapyrusNative("Faction", "GetStolenItemValueNoCrime")]
    public static int StolenValueUnwitnessed(IFactionService factions, EngineFormKey faction) =>
        factions.GetStolenItemValue(Form(faction, "Faction.GetStolenItemValueNoCrime"), false);

    [PapyrusNative("Faction", "SendAssaultAlarm")]
    public static void SendFactionAssaultAlarm(IFactionService factions, EngineFormKey faction) =>
        factions.SendAssaultAlarm(Form(faction, "Faction.SendAssaultAlarm"), false);

    [PapyrusNative("Actor", "SendAssaultAlarm")]
    public static void SendActorAssaultAlarm(IFactionService factions, [PapyrusReceiver] EngineValue receiver) =>
        factions.SendAssaultAlarm(Ref(receiver, "Actor.SendAssaultAlarm"), true);

    [PapyrusNative("InputEnableLayer", "Create", IsGlobal = true)]
    public static EngineRefHandle CreateLayer(IInputLayerService input)
    {
        var id = input.CreateLayer(InputLayerFlags.None, "Papyrus");
        Applied(id > 0, "InputEnableLayer.Create");
        return new EngineRefHandle(LayerPrefix + id.ToString(CultureInfo.InvariantCulture));
    }

    [PapyrusNative("InputEnableLayer", "Delete")]
    public static void DeleteLayer(IInputLayerService input, EngineRefHandle layer) =>
        input.ReleaseLayer(Layer(layer, "InputEnableLayer.Delete"));

    [PapyrusNative("InputEnableLayer", "Reset")]
    public static void ResetLayer(IInputLayerService input, EngineRefHandle layer) =>
        input.SetLayerFlags(Layer(layer, "InputEnableLayer.Reset"), InputLayerFlags.None);

    [PapyrusNative("InputEnableLayer", "EnableCamSwitch")]
    public static void EnableCamSwitch(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        Applied(input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableCamSwitch"), InputLayerFlags.CamSwitch, enabled), "InputEnableLayer.EnableCamSwitch");

    [PapyrusNative("InputEnableLayer", "EnableMovement")]
    public static void EnableMovement(IInputLayerService input, EngineRefHandle layer, bool enabled = true) =>
        Applied(input.SetLayerControlEnabled(Layer(layer, "InputEnableLayer.EnableMovement"), InputLayerFlags.Movement, enabled), "InputEnableLayer.EnableMovement");

    [PapyrusNative("Game", "EnableFastTravel", IsGlobal = true)]
    public static void EnableFastTravel(IInputLayerService input, bool enabled = true) =>
        Applied(input.SetFastTravelEnabled(enabled), "Game.EnableFastTravel");

    [PapyrusNative("Game", "IsFastTravelEnabled", IsGlobal = true)]
    public static bool IsFastTravelEnabled(IInputLayerService input) => input.IsFastTravelEnabled();

    [PapyrusNative("Actor", "PlayIdle")]
    public static bool PlayIdle(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver, EngineFormKey idle)
    {
        var actorKey = Ref(receiver, "Actor.PlayIdle");
        return !idle.IsEmpty && actor.PlayIdleAnimation(actorKey, idle.ToString());
    }

    [PapyrusNative("Actor", "PlayIdleAction")]
    public static bool PlayIdleAction(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver, EngineFormKey action,
        EngineRefHandle target = default)
    {
        var actorKey = Ref(receiver, "Actor.PlayIdleAction");
        return !action.IsEmpty && actor.PlayIdleAction(actorKey, action.ToString(), target.IsValid ? target.RefKey : null);
    }

    [PapyrusNative("ObjectReference", "PlayAnimation")]
    public static bool PlayAnimation(IActorPresentationService actor, EngineRefHandle receiver, string eventName)
    {
        var refKey = Ref(receiver, "ObjectReference.PlayAnimation");
        return !string.IsNullOrWhiteSpace(eventName) && actor.PlayGamebryoAnimation(refKey, eventName);
    }

    [PapyrusNative("Actor", "SetLookAt")]
    public static void SetLookAt(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver, EngineRefHandle target, bool pathing = false) =>
        actor.SetLookAtTarget(Ref(receiver, "Actor.SetLookAt"), target.IsValid ? target.RefKey : null, pathing);

    [PapyrusNative("Actor", "ClearLookAt")]
    public static void ClearLookAt(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver) =>
        actor.ClearLookAtTarget(Ref(receiver, "Actor.ClearLookAt"));

    [PapyrusNative("Actor", "SetHeadTracking")]
    public static void SetHeadTracking(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver, bool enabled = true) =>
        Applied(actor.SetHeadTrackingEnabled(Ref(receiver, "Actor.SetHeadTracking"), enabled), "Actor.SetHeadTracking");

    [PapyrusNative("Actor", "ClearExpressionOverride")]
    public static void ClearExpression(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver) =>
        Applied(actor.ClearExpressionOverride(Ref(receiver, "Actor.ClearExpressionOverride")), "Actor.ClearExpressionOverride");

    [PapyrusNative("Actor", "ChangeHeadPart")]
    public static void ChangeHeadPart(IActorPresentationService actor, [PapyrusReceiver] EngineValue receiver, EngineFormKey part,
        bool removePart = false, bool removeExtraParts = false)
    {
        const string key = "Actor.ChangeHeadPart";
        var target = Ref(receiver, key);
        var partKey = Form(part, key);
        if (removePart || removeExtraParts)
        {
            Applied(actor.RemoveHeadPart(target, partKey, removeExtraParts), key);
            return;
        }
        Applied(actor.AttachHeadPart(target, partKey), key);
    }

    [PapyrusNative("EffectShader", "Play")]
    public static void PlayEffectShader(IAudioVisualService av, EngineFormKey shader, EngineRefHandle target, float duration = -1f)
    {
        if (float.IsNaN(duration) || shader.IsEmpty || !target.IsValid || av.PlanEffectShader(shader.ToString(), duration) is not { } plan) return;
        av.RemoveEffectShader(target.RefKey, plan.EffectShaderKey);
        av.ApplyEffectShader(target.RefKey, plan);
    }

    [PapyrusNative("EffectShader", "Stop")]
    public static void StopEffectShader(IAudioVisualService av, EngineFormKey shader, EngineRefHandle target)
    {
        if (!shader.IsEmpty && target.IsValid) av.RemoveEffectShader(target.RefKey, shader.ToString());
    }

    [PapyrusNative("Sound", "Play")]
    public static int PlaySound(IAudioVisualService av, EngineFormKey sound, EngineRefHandle source)
    {
        const string key = "Sound.Play";
        if (sound.IsEmpty) return 0;
        var handle = av.PlaySound(sound.ToString(), source.IsValid ? source.RefKey : null);
        if (!handle.IsValid) return 0;
        if (handle.InstanceId <= int.MaxValue) return (int)handle.InstanceId;
        av.StopSound(handle);
        throw Refuse(key, RefusalReason.UnsupportedTarget, "playback handle exceeds the Papyrus integer range");
    }

    [PapyrusNative("Sound", "StopInstance", IsGlobal = true)]
    public static void StopSound(IAudioVisualService av, int instanceId)
    {
        if (instanceId > 0) av.StopSound(new AudioPlayHandle(instanceId));
    }

    [PapyrusNative("Sound", "SetInstanceVolume", IsGlobal = true)]
    public static void SetSoundVolume(IAudioVisualService av, int instanceId, float volume)
    {
        if (instanceId > 0) av.SetSoundVolume(new AudioPlayHandle(instanceId), volume);
    }

    [PapyrusNative("Game", "IsPlayerRadioOn", IsGlobal = true)]
    public static bool IsPlayerRadioOn(IAudioVisualService av) => av.PlayerRadio.Tuned is not null;

    [PapyrusNative("Game", "GetPlayerRadioFrequency", IsGlobal = true)]
    public static float GetPlayerRadioFrequency(IAudioVisualService av) => (float)(av.PlayerRadio.TunedFrequency ?? 0.0);

    [PapyrusNative("Game", "TurnPlayerRadioOn", IsGlobal = true)]
    public static void TurnPlayerRadioOn(IAudioVisualService av, bool on)
    {
        if (on) av.PlayerRadio.Resume();
        else av.PlayerRadio.Off();
    }

    [PapyrusNative("Game", "IsPlayerInRadioRange", IsGlobal = true)]
    public static bool IsPlayerInRadioRange(IAudioVisualService av, float frequency)
    {
        av.LoadRadioStations();
        return av.PlayerRadio.InRange(frequency, av.ListenerDistanceTo);
    }

    [PapyrusNative("MusicType", "Add")]
    public static void AddMusic(IAudioVisualService av, IScriptHostStateService state, EngineFormKey music) =>
        Music(av, state, music, true, "MusicType.Add");

    [PapyrusNative("MusicType", "Remove")]
    public static void RemoveMusic(IAudioVisualService av, IScriptHostStateService state, EngineFormKey music) =>
        Music(av, state, music, false, "MusicType.Remove");

    [PapyrusNative("ObjectReference", "SetRadioOn")]
    public static void SetRadio(IAudioVisualService av, EngineRefHandle receiver, bool active = true) =>
        Applied(av.SetRadioStationActive(Ref(receiver, "ObjectReference.SetRadioOn"), active), "ObjectReference.SetRadioOn");

    [PapyrusNative("ObjectReference", "IsRadioOn")]
    public static bool IsRadioOn(IAudioVisualService av, EngineRefHandle receiver) =>
        av.IsRadioStationActive(Ref(receiver, "ObjectReference.IsRadioOn"));

    [PapyrusNative("ImageSpaceModifier", "Apply")]
    public static void ApplyImageSpace(IAudioVisualService av, EngineFormKey modifier, double strength = 1.0)
    {
        const string key = "ImageSpaceModifier.Apply";
        Applied(av.ApplyImageSpaceModifier(Form(modifier, key), Floored(strength)), key);
    }

    [PapyrusNative("ImageSpaceModifier", "ApplyCrossFade")]
    public static void ApplyCrossFade(IAudioVisualService av, EngineFormKey modifier, double seconds = 1.0)
    {
        const string key = "ImageSpaceModifier.ApplyCrossFade";
        Applied(av.CrossFadeImageSpaceModifier(Form(modifier, key), Floored(seconds)), key);
    }

    [PapyrusNative("ImageSpaceModifier", "PopTo")]
    public static void PopImageSpace(IAudioVisualService av, EngineFormKey modifier, EngineFormKey target, double strength = 1.0)
    {
        const string key = "ImageSpaceModifier.PopTo";
        Applied(av.RemoveImageSpaceModifier(Form(modifier, key)), key);
        if (!target.IsEmpty) Applied(av.ApplyImageSpaceModifier(target.ToString(), Floored(strength)), key);
    }

    [PapyrusNative("ImageSpaceModifier", "Remove")]
    public static void RemoveImageSpace(IAudioVisualService av, EngineFormKey modifier) =>
        Applied(av.RemoveImageSpaceModifier(Form(modifier, "ImageSpaceModifier.Remove")), "ImageSpaceModifier.Remove");

    [PapyrusNative("ImageSpaceModifier", "RemoveCrossFade", IsGlobal = true)]
    public static void RemoveCrossFade(IAudioVisualService av, double seconds = 1.0)
    {
        const string key = "ImageSpaceModifier.RemoveCrossFade";
        Applied(av.RemoveCrossFadeImageSpaceModifiers(Floored(seconds)), key);
    }

    [PapyrusNative("Game", "FadeOutGame", IsGlobal = true)]
    public static void FadeGame(IAudioVisualService av, bool fadeOut = true, bool blackFade = true, double delay = 0.0, double duration = 1.0, bool stayFaded = false) =>
        av.TriggerScreenFade(fadeOut, blackFade, Floored(delay), Floored(duration), stayFaded);

    private static void Music(IAudioVisualService av, IScriptHostStateService state, EngineFormKey music, bool active, string operation)
    {
        if (av.SetMusicTypeActive(Form(music, operation), active)) return;
        state.ChargenRecordCosmeticNoop(operation);
        state.ChargenLog($"{operation}: no music system, nothing plays");
    }

    private static void SetCrimeGold(IFactionService factions, EngineFormKey faction, int amount, bool violent, string operation)
    {
        if (amount < 0) throw Refuse(operation, RefusalReason.InvalidArgument, "expected non-negative crime gold");
        var key = Form(faction, operation);
        Applied(factions.ModifyCrimeGold(key, amount - factions.GetCrimeGold(key, violent), violent), operation);
    }

    private static string Form(EngineFormKey form, string operation) => form.IsEmpty
        ? throw Refuse(operation, RefusalReason.InvalidArgument, "expected a form")
        : form.ToString();

    private static string Ref(EngineValue value, string operation) =>
        Ref(value.Kind == EngineValueKind.Reference ? value.Reference : EngineRefHandle.Empty, operation);

    private static string Ref(EngineRefHandle reference, string operation) => reference.IsValid
        ? reference.RefKey
        : throw Refuse(operation, RefusalReason.InvalidArgument, "expected a reference");

    private static int Layer(EngineRefHandle reference, string operation)
    {
        var key = Ref(reference, operation);
        if (key.StartsWith(LayerPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(key.AsSpan(LayerPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            return id;
        throw Refuse(operation, RefusalReason.InvalidArgument, "expected an input layer handle");
    }

    private static double Floored(double value) => double.IsFinite(value) && value > 0 ? value : 0;

    private static void Applied(bool accepted, string operation)
    {
        if (!accepted) throw Refuse(operation, RefusalReason.BlockedByState, "the engine service declined the operation");
    }

    private static UnimplementedNativeException Refuse(string operation, RefusalReason reason, string detail) =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation, detail, reason);
}
