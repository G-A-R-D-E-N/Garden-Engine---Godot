using System.Runtime.CompilerServices;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Session;

public sealed class LiveScriptHostState(
    ScriptTimers timers,
    ScriptTimers gameTimers,
    EventRegistrations registrations,
    CustomEventRegistry customEvents,
    Func<ReferenceAnimations?> animations,
    Func<FormListRuntime?> formLists,
    Func<ObjectModStack?> objectMods,
    Func<LooksMenuNativeAdapters?> looks,
    Func<IChargenNativeHost?> chargen,
    ScriptUpdateQueue? updates = null,
    ActiveEffectBindings? effects = null) : IScriptHostStateService
{
    private static ScriptInstance Script(object script) =>
        script as ScriptInstance ?? throw new InvalidOperationException("the script host state needs an attached script as receiver");

    private static T Need<T>(T? value, [CallerMemberName] string member = "") where T : class =>
        value ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "IScriptHostStateService." + member,
            "the script host object behind this call is not bound yet", RefusalReason.MissingService);

    public bool StartTimer(object script, double interval, int timerId, bool gameTime) =>
        (gameTime ? gameTimers : timers).Start(Script(script), interval, timerId);

    public bool CancelTimer(object script, int timerId, bool gameTime) =>
        (gameTime ? gameTimers : timers).Cancel(Script(script), timerId);

    public bool RegisterSingleUpdate(object script, bool gameTime) => RegisterSingleUpdate(script, 0, gameTime);

    public bool RegisterSingleUpdate(object script, double interval, bool gameTime) =>
        updates is null ? false : gameTime ? updates.RegisterGameTime(Script(script), interval) : updates.Register(Script(script), interval);

    public bool UnregisterSingleUpdate(object script, bool gameTime) =>
        updates is null ? false : gameTime ? updates.UnregisterGameTime(Script(script)) : updates.Unregister(Script(script));

    public string? ActiveEffectTarget(object script) => effects?.TargetOf(Script(script));

    public string? ActiveEffectCaster(object script) => effects?.CasterOf(Script(script));

    public void AddEventRegistration(object script, string kind, string filter) => registrations.Add(Script(script), kind, filter);

    public void RemoveEventRegistration(object script, string kind, string filter) => registrations.Remove(Script(script), kind, filter);

    public IReadOnlyList<string> EventRegistrationFilters(object script, string kind)
    {
        var instance = Script(script);
        return registrations.Of(kind).Where(entry => ReferenceEquals(entry.Receiver, instance)).Select(entry => entry.Filter).ToArray();
    }

    public void RegisterCustomEvent(object script, string senderKey, string eventName) => customEvents.Register(Script(script), senderKey, eventName);

    public void UnregisterCustomEvent(object script, string senderKey, string eventName) => customEvents.Unregister(Script(script), senderKey, eventName);

    public bool PlayAnimation(string refKey, string animation, string? waitEvent = null, long waitToken = 0) =>
        Need(animations()).Play(refKey, animation, waitEvent, waitToken);

    public int? AnimationOpenState(string refKey) => Need(animations()).OpenState(refKey);

    public void UnregisterAnimationEvent(object script, string sourceKey, string eventName) =>
        Need(animations()).Unregister(Script(script), sourceKey, eventName);

    public void UnregisterAllAnimationEvents(object script) => animations()?.UnregisterAll(Script(script));

    public bool IsFormList(string? listKey) => Need(formLists()).IsFormList(listKey);

    public bool FormListAdd(string? listKey, string? form) => Need(formLists()).AddForm(listKey, form);

    public bool FormListRemoveAdded(string? listKey, string? form) => Need(formLists()).RemoveAddedForm(listKey, form);

    public int FormListRevert(string? listKey) => Need(formLists()).Revert(listKey);

    public int FormListFind(string? listKey, string? form) => Need(formLists()).Find(listKey, form);

    public bool FormListHas(string? listKey, string? form) => Need(formLists()).HasForm(listKey, form);

    public string? FormListAt(string? listKey, int index) => Need(formLists()).At(listKey, index);

    public int FormListSize(string? listKey) => Need(formLists()).Size(listKey);

    public bool AttachObjectMod(string holder, string item, string mod) => Need(objectMods()).Attach(holder, item, mod);

    public bool RemoveObjectMod(string holder, string item, string mod) => Need(objectMods()).Remove(holder, item, mod);

    public int RemoveAllObjectMods(string holder, string item) => Need(objectMods()).RemoveAll(holder, item);

    public IReadOnlyList<string> ObjectModsOf(string holder, string item) => Need(objectMods()).ModsOf(holder, item);

    public void EnqueueLooksMenuEvent(string menu, bool opening) => Need(looks()).EnqueueMenuEvent(menu, opening);

    public bool ChargenMoveTo(string mover, string target, double[] offsets) => Need(chargen()).MoveTo(mover, target, offsets);

    public void ChargenLog(string message) => Need(chargen()).Log(message);

    public void ChargenEnqueueMenuEvent(string menu, bool opening) => Need(chargen()).EnqueueMenuEvent(menu, opening);

    public bool ChargenHasActorValueWriter() => Need(chargen()).HasActorValueWriter;

    public void ChargenSetActorValue(string actor, string value, double amount) => Need(chargen()).SetActorValue(actor, value, amount);

    public IPlayerContextScope? PlayerContext { get; set; } = AsyncLocalPlayerContextScope.Current;

    private string? TryActiveNonPrimaryPlayerRefKey()
    {
        if (PlayerContext is { } scope
            && scope.ActivePlayerId.IsValid
            && scope.ActivePlayerId != PlayerId.Primary
            && !string.IsNullOrWhiteSpace(scope.ActivePlayerRefKey))
        {
            return scope.ActivePlayerRefKey;
        }

        return null;
    }

    public string? ChargenPlayerRefKey() => TryActiveNonPrimaryPlayerRefKey() ?? Need(chargen()).PlayerRefKey();

    public bool ChargenHasSoundPlayer() => Need(chargen()).HasSoundPlayer;

    public int? ChargenPlaySound(string sound, string? source) => Need(chargen()).PlaySound(sound, source);

    public bool? ChargenPlayIdle(string actor, string idle) => Need(chargen()).PlayIdle(actor, idle);

    public bool? ChargenIs3DLoaded(string reference) => Need(chargen()).Is3DLoaded(reference);

    public bool? ChargenTranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotationSpeed) =>
        Need(chargen()).TranslateTo(reference, x, y, z, rx, ry, rz, speed, maxRotationSpeed);

    public bool? ChargenTranslateToRef(string reference, string targetReference, double speed, double maxRotationSpeed) =>
        Need(chargen()).TranslateToRef(reference, targetReference, speed, maxRotationSpeed);

    public bool? ChargenSplineTranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double tangentMagnitude, double speed, double maxRotationSpeed) =>
        Need(chargen()).SplineTranslateTo(reference, x, y, z, rx, ry, rz, tangentMagnitude, speed, maxRotationSpeed);

    public bool? ChargenSplineTranslateToRef(string reference, string targetReference, double tangentMagnitude, double speed, double maxRotationSpeed) =>
        Need(chargen()).SplineTranslateToRef(reference, targetReference, tangentMagnitude, speed, maxRotationSpeed);

    public void ChargenStopTranslation(string reference) => Need(chargen()).StopTranslation(reference);

    public string? ChargenCreateLayerId() => Need(chargen()).CreateLayerId();

    public bool? ChargenPlayIdleWithTarget(string actor, string idle, string target) => Need(chargen()).PlayIdleWithTarget(actor, idle, target);

    public void ChargenSetEquipped(string actor, string? item) => Need(chargen()).SetEquipped(actor, item);

    public string? ChargenBaseObject(string reference)
    {
        var host = Need(chargen());
        return Scenes.FormKeyComparer.Instance.Equals(reference, host.PlayerRefKey()) ? host.PlayerBaseObject() : host.BaseObject(reference);
    }

    public string? ChargenFormType(string form) => Need(chargen()).FormType(form);

    public bool ChargenHasAliasResolver() => Need(chargen()).HasAliasResolver;

    public string? ChargenResolveAlias(string quest, int aliasId) => Need(chargen()).ResolveAlias(quest, aliasId);

    public Func<WorldNativeHost?>? WorldHostSource { get; set; }

    public WorldNativeHost? WorldHost => WorldHostSource?.Invoke();

    public Func<string, long, bool>? StatSink { get; set; }

    public bool TryIncrementStat(string name, int amount) => StatSink?.Invoke(name, amount) ?? false;

    public Func<string, long>? StatSource { get; set; }

    public long QueryStat(string name) => StatSource?.Invoke(name) ?? 0;

    private WorldNativeHost World([CallerMemberName] string member = "") => Need(WorldHost, member);

    public void WorldLog(string line) => World().Log(line);

    public int? FormGoldValue(string key) => Need(World().GoldValue)(key);

    public double? WorldGameDays() => World().GameDays();

    public double? WorldGameSettingFloat(string name) => Need(World().GameSettingFloat)(name);

    public double? WorldRealHoursPlayed() => World().Startup.RealHoursPlayed();

    public void WorldPassTime(long hours) => World().PassTime(hours);

    public double? WorldGlobalValue(string key) => World().GlobalValue(key);

    public void WorldSetGlobalValue(string key, double value) => World().SetGlobalValue(key, value);

    public void WorldRequestSave(bool auto)
    {
        var startup = World().Startup;
        if (!auto)
        {
            startup.RequestSave();
            return;
        }
        startup.RequestAutoSave();
        startup.Log("Game.RequestAutoSave: queued");
    }

    public bool WorldIsInMenuMode() => World().Startup.IsInMenuMode();

    public void WorldPreloadTargetArea(string refKey)
    {
        var startup = World().Startup;
        startup.PreloadTargetArea(refKey);
        startup.Log($"ObjectReference.PreloadTargetArea: {refKey}");
    }

    public bool WorldHasDirectLos(string viewer, string target, string sourceNode, string targetNode) =>
        World().Startup.HasDirectLos(viewer, target, sourceNode, targetNode);

    public void WorldSetLocked(string refKey, bool locked, bool asOwner) => World().ObjectState.SetLocked(refKey, locked, asOwner);

    public bool WorldIsLocked(string refKey) => World().ObjectState.IsLocked(refKey);

    public bool WorldIsLockBroken(string refKey) => World().ObjectState.IsLockBroken(refKey);

    public int WorldLockLevel(string refKey) => World().ObjectState.GetLockLevel(refKey);

    public void WorldSetKeyword(string form, string keyword, bool present) => World().Keywords.Set(form, keyword, present);

    public void WorldResetKeyword(string form, string keyword) => World().Keywords.Reset(form, keyword);

    public bool WorldHasKeyword(string form, string keyword)
    {
        var world = World();
        return world.Keywords.Changed(form, keyword) ?? ReferenceKeywords(world, form)?.Contains(keyword, StringComparer.OrdinalIgnoreCase) ?? false;
    }

    // Invariant: mods attached to the reference itself add and remove keywords on top of its records.
    private IReadOnlyCollection<string>? ReferenceKeywords(WorldNativeHost world, string form)
    {
        var recorded = world.RecordKeywords(form);
        return objectMods() is { } mods && mods.ModsOf(form, ObjectModStack.Self).Count > 0 ? mods.Keywords(form, ObjectModStack.Self, recorded) : recorded;
    }

    public bool WorldHasKeywordInList(string form, string list)
    {
        var world = World();
        var members = formLists()?.Members(list) ?? Array.Empty<string>();
        var held = ReferenceKeywords(world, form);
        return members.Any(keyword => world.Keywords.Changed(form, keyword) ?? held?.Contains(keyword, StringComparer.OrdinalIgnoreCase) ?? false);
    }

    public void WorldClearFromOldLocations(string refKey)
    {
        var world = World();
        world.LocationRefTypes.ClearFromOldLocations(refKey);
        world.Log($"ObjectReference.ClearFromOldLocations {refKey}");
    }

    public void WorldSetLocRefType(string refKey, string location, string? refType)
    {
        var world = World();
        world.LocationRefTypes.SetLocRefType(refKey, location, refType);
        world.Log($"ObjectReference.SetLocRefType {refKey} location={location} refType={refType ?? "None"}");
    }

    public bool WorldIsWithinBuildableArea(string workshop, string target) => World().IsWithinBuildableArea(workshop, target);

    public string? WorldPlayerRefKey() => TryActiveNonPrimaryPlayerRefKey() ?? Need(World().PlayerRef)();

    public bool WorldResolveForm(string key, out string? formKey, out string? signature)
    {
        var found = Need(World().ResolveForm)(key);
        formKey = found?.Key;
        signature = found?.Signature;
        return found is not null;
    }

    public void ChargenRecordCosmeticNoop(string native) =>
        (Need(chargen()) as ChargenHostContext)?.Silent.Record(SilentOutcome.CosmeticNoop, native);

    public bool ChargenHasPresentationHost() => chargen()?.Presentation is not null;

    private IActorPresentationHost Presentation([CallerMemberName] string member = "") =>
        Need(chargen()).Presentation ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "IScriptHostStateService." + member,
            "no actor presentation host is connected", RefusalReason.MissingService);

    public bool ChargenChangeAnimArchetype(string actor, string? keyword) => Presentation().ChangeAnimArchetype(actor, keyword);

    public bool ChargenChangeAnimFaceArchetype(string actor, string? keyword) => Presentation().ChangeAnimFaceArchetype(actor, keyword);

    public bool ChargenChangeAnimFlavor(string actor, string? keyword) => Presentation().ChangeAnimFlavor(actor, keyword);

    public bool ChargenSnapIntoInteraction(string actor, string target) => Presentation().SnapIntoInteraction(actor, target);

    public bool ChargenSetOutfit(string actor, string? outfit, bool sleepOutfit) => Presentation().SetOutfit(actor, outfit, sleepOutfit);

    public LinkedRefReader? LinkedRefSource { get; set; }

    public LinkedRefChildrenReader? LinkedRefChildrenSource { get; set; }

    public bool HasLinkedRefSource => LinkedRefSource is not null;

    public bool HasLinkedRefChildrenSource => LinkedRefChildrenSource is not null;

    public bool SupportsWorldStateNative(string script, string function) =>
        WorldHost is { } world && world.Supports(new NativeId(script, function));

    public string? ReadLinkedRef(string refKey, string? keywordKey) => Need(LinkedRefSource)(refKey, keywordKey);

    public IReadOnlyList<string> ReadLinkedRefChildren(string refKey, string? keywordKey) => Need(LinkedRefChildrenSource)(refKey, keywordKey);

    public Func<string, string?>? ParentCellSource { get; set; }

    public string? ReadParentCell(string refKey) => Need(ParentCellSource)(refKey);

    public Func<string, long?>? ScriptedPlacementSource { get; set; }

    public long? BeginScriptedPlacement(string refKey) => ScriptedPlacementSource?.Invoke(refKey);

    public Func<string, string?>? CurrentLocationSource { get; set; }

    public string? ReadCurrentLocation(string refKey) => Need(CurrentLocationSource)(refKey);

    public Func<string, string?>? WorldSpaceSource { get; set; }

    public string? ReadWorldSpace(string refKey) => Need(WorldSpaceSource)(refKey);

    public Func<string, int>? SitStateSource { get; set; }

    public int ReadSitState(string actorKey) => Need(SitStateSource)(actorKey);

    public IFormPlacer? FormPlacer { get; set; }

    public bool HasFormPlacer() => FormPlacer is not null;

    public bool FormPlacerSupports(string baseFormKey) => Need(FormPlacer).Supports(baseFormKey);

    public string? FormPlacerScriptType(string baseFormKey) => Need(FormPlacer).ScriptType(baseFormKey);

    public bool SendCustomEvent(object script, string eventName, EngineValue args) =>
        customEvents.SendCustom(PapyrusValue.FromObject(Script(script)), eventName, ToPapyrusValue(args));

    public bool QueueScriptCall(object script, string function, EngineValue args) =>
        customEvents.QueueCall(Script(script), function, args.Elements?.Select(ToPapyrusValue).ToArray() ?? []);

    public bool RegisterAnimationEvent(object script, EngineRefHandle sender, string sourceKey, string eventName)
    {
        var senderValue = sender.OwnerKind == nameof(PapyrusOwnerKind.QuestAlias)
            ? PapyrusValue.FromObject(new EngineObjectReference(sourceKey))
            : PapyrusValue.FromObject(NativeReferenceKeys.Reference(sender));
        return Need(animations()).Register(Script(script), senderValue, sourceKey, eventName);
    }

    public bool SendAnimationEvent(string sourceKey, string eventName)
    {
        return animations()?.SendRequest(sourceKey, eventName) == true;
    }

    public bool SetAnimationVariableFloat(string refKey, string name, double value) =>
        animations()?.SetVariable(refKey, name, value) == true;

    public bool SetAnimationVariableInt(string refKey, string name, int value) =>
        SetAnimationVariableFloat(refKey, name, value);

    public bool SetAnimationVariableBool(string refKey, string name, bool value) =>
        SetAnimationVariableFloat(refKey, name, value ? 1 : 0);

    public bool TryGetAnimationVariable(string refKey, string name, out double value)
    {
        value = 0;
        return animations()?.TryGetVariable(refKey, name, out value) == true;
    }

    public string? ActiveBehaviourClip(string refKey) => animations()?.ActiveGraphClip(refKey);

    public void SetCharGenSkeleton(string actorKey, bool has) => animations()?.SetCharGenSkeleton(actorKey, has);

    public void SendStoryEvent(string keyword, IReadOnlyList<EngineValue> arguments) =>
        Need(World().DispatchStoryEvent)(keyword, arguments.Select(ToPapyrusValue).ToArray());

    private static PapyrusValue ToPapyrusValue(EngineValue value) => value.Kind switch
    {
        EngineValueKind.Reference => ReferenceToPapyrusValue(value.Reference),
        EngineValueKind.Array => PapyrusValue.FromArray(value.Elements!.Select(ToPapyrusValue).ToArray()),
        EngineValueKind.Struct => PapyrusValue.FromStruct(value.Members!.ToDictionary(pair => pair.Key, pair => ToPapyrusValue(pair.Value))),
        _ => NativeReferenceKeys.FromEngineValue(value),
    };

    private static PapyrusValue ReferenceToPapyrusValue(EngineRefHandle handle)
    {
        if (handle.IsValid) return PapyrusValue.FromObject(NativeReferenceKeys.Reference(handle));
        if (handle.OwnerKind is { } kind && handle.Identity is { } identity)
        {
            var colon = identity.IndexOf(':');
            var hash = identity.LastIndexOf('#');
            if (colon > 0 && hash > colon + 1 && Enum.TryParse<PapyrusOwnerKind>(kind, out var parsed))
            {
                var owner = PapyrusOwnerId.From(parsed, identity.Substring(colon + 1, hash - colon - 1), identity[(hash + 1)..]);
                return PapyrusValue.FromObject(new EngineObjectReference(owner) { ScriptType = handle.ScriptType });
            }
        }
        return PapyrusValue.None;
    }

    public Func<ChargenNativeAdapters?>? ChargenAdaptersSource { get; set; }

    public Func<ReferenceAnimationNativeAdapters?>? ReferenceAnimationsAdapterSource { get; set; }

    public Func<StoryEventWaitNatives?>? StoryEventWaitAdapterSource { get; set; }

    public Func<UiServices?>? UiServicesSource { get; set; }

    public Func<IScriptHost?>? ScriptHostSource { get; set; }

    public void SetInCharGen(bool active) => Need(ChargenAdaptersSource?.Invoke()).ApplyInCharGen(active);

    public void SetCharGenHudMode(int mode) => Need(ChargenAdaptersSource?.Invoke()).ApplyCharGenHudMode(mode);

    public void ShowSpecialMenu() => Need(ChargenAdaptersSource?.Invoke()).TriggerSpecialMenu();

    public void ShowSpecialMenu(bool hideName, int bonusPoints) => Need(ChargenAdaptersSource?.Invoke()).TriggerSpecialMenu(hideName, bonusPoints);

    public long? TryBeginSpecialMenuWait() => Need(ChargenAdaptersSource?.Invoke()).TryBeginSpecialMenuWait();

    public long? TryBeginSpecialMenuWait(bool hideName, int bonusPoints) => Need(ChargenAdaptersSource?.Invoke()).TryBeginSpecialMenuWait(hideName, bonusPoints);

    public bool IsReference3DLoaded(string refKey) =>
        ChargenAdaptersSource?.Invoke() is { } adapter
            ? adapter.IsReference3DLoaded(refKey)
            : Need(chargen()).Is3DLoaded(refKey) ?? false;

    public void ShowRaceMenu(int mode, string? femaleSpouse = null, string? maleSpouse = null) => Need(looks()).OpenRaceMenu(mode, femaleSpouse, maleSpouse);

    public void ShowRaceMenu(int mode, string? femaleSpouse, string? maleSpouse, string? menuTarget, string? vendor) =>
        Need(looks()).OpenRaceMenu(mode, femaleSpouse, maleSpouse, menuTarget, vendor);

    public long BeginUtilityWait(double seconds) => Need(ChargenAdaptersSource?.Invoke()).BeginUtilityWait(seconds);

    public long BeginUtilityWaitMenuMode(double seconds) => Need(ChargenAdaptersSource?.Invoke()).BeginUtilityWaitMenuMode(seconds);

    public long BeginGameTimeWait(double hours) => Need(ChargenAdaptersSource?.Invoke()).BeginGameTimeWait(hours);

    public long? TryBeginPlayBink(string fileName, bool interruptible, bool muteAudio, bool muteMusic, bool letterbox, bool isNewGameBink) =>
        Need(ChargenAdaptersSource?.Invoke()).TryBeginPlayBink(fileName, interruptible, muteAudio, muteMusic, letterbox, isNewGameBink);

    public bool TryBeginWaitFor3DLoad(string refKey, out long? waitToken) =>
        Need(ChargenAdaptersSource?.Invoke()).TryBeginWaitFor3DLoad(refKey, out waitToken);

    public bool TryPlayAnimationAndWait(string refKey, string animation, string? eventName, out long? waitToken) =>
        Need(ReferenceAnimationsAdapterSource?.Invoke()).TryPlayAnimationAndWait(refKey, animation, eventName, out waitToken);

    public bool TryPlayAnimationAndWait(string refKey, string animation, string? eventName, bool callerIsInitializing, out long? waitToken) =>
        Need(ReferenceAnimationsAdapterSource?.Invoke()).TryPlayAnimationAndWait(refKey, animation, eventName, callerIsInitializing, out waitToken);

    public bool TryWaitForAnimationEvent(string refKey, string eventName, bool callerIsInitializing, out long? waitToken) =>
        Need(ReferenceAnimationsAdapterSource?.Invoke()).TryWaitForAnimationEvent(refKey, eventName, callerIsInitializing, out waitToken);

    public bool TryPlaySyncedAnimationAndWait(string refKey, string animation, string eventName, string? otherKey, string otherAnimation, string otherEvent,
        bool callerIsInitializing, out long? waitToken) =>
        Need(ReferenceAnimationsAdapterSource?.Invoke())
            .TryPlaySyncedAnimationAndWait(refKey, animation, eventName, otherKey, otherAnimation, otherEvent, callerIsInitializing, out waitToken);

    public void CancelAnimationWait(long token) =>
        Need(ReferenceAnimationsAdapterSource?.Invoke()).CancelWait(token);

    public void BindAnimationWait(long token, ulong caller) =>
        Need(ReferenceAnimationsAdapterSource?.Invoke()).BindCaller(token, caller);

    public long BeginStoryEventWait(string keyword, IReadOnlyList<EngineValue> arguments) =>
        Need(StoryEventWaitAdapterSource?.Invoke()).BeginSendAndWait(keyword, arguments.Select(ToPapyrusValue).ToArray());

    public long? BeginMessageShow(string? receiverIdentity, string? explicitText, IReadOnlyList<double> numbers)
    {
        var ui = UiServicesSource?.Invoke() ?? (ScriptHostSource?.Invoke() is { } host ? UiServices.ForHost(host) : null);
        return Need(ui).BeginShow(receiverIdentity, explicitText, numbers);
    }
}

public sealed record WorldNativeHost(
    Action<long> PassTime,
    Func<double?> GameDays,
    Action<string> Log,
    Func<string, double?> GlobalValue,
    Action<string, double> SetGlobalValue,
    IStartupNativeHost Startup,
    IObjectStateNativeHost ObjectState,
    KeywordOverlay Keywords,
    Func<string, IReadOnlyCollection<string>?> RecordKeywords,
    LocationRefTypeOverlay LocationRefTypes,
    Func<string, string, bool> IsWithinBuildableArea,
    Func<string?>? PlayerRef = null,
    Func<string, (string Key, string? Signature)?>? ResolveForm = null,
    Action<string, IReadOnlyList<PapyrusValue>>? DispatchStoryEvent = null,
    Func<string, int?>? GoldValue = null,
    Func<string, double?>? GameSettingFloat = null)
{
    public bool Supports(NativeId native) =>
        (native.Script + "." + native.Function).ToUpperInvariant() switch
        {
            "GAME.REQUESTAUTOSAVE" => Startup.HasRequestAutoSave,
            "GAME.REQUESTSAVE" => Startup.HasRequestSave,
            "GAME.ISINMENUMODE" => Startup.HasIsInMenuMode,
            "GAME.GETREALHOURSPASSED" => Startup.HasRealHoursPlayed,
            "OBJECTREFERENCE.PRELOADTARGETAREA" => Startup.HasPreloadTargetArea,
            "OBJECTREFERENCE.HASDIRECTLOS" or "ACTOR.HASDETECTIONLOS" => Startup.HasHasDirectLos,
            "OBJECTREFERENCE.LOCK" => ObjectState.CanSetLocked,
            "OBJECTREFERENCE.ISLOCKED" => ObjectState.CanReadLocked,
            "OBJECTREFERENCE.ISLOCKBROKEN" => ObjectState.CanReadLockBroken,
            "OBJECTREFERENCE.GETLOCKLEVEL" => ObjectState.CanReadLockLevel,
            "GAME.GETPLAYER" => PlayerRef is not null,
            "FORM.GETGOLDVALUE" => GoldValue is not null,
            "GAME.GETGAMESETTINGFLOAT" => GameSettingFloat is not null,
            "GAME.GETFORMFROMFILE" or "FORMLIST.GETAT" => ResolveForm is not null,
            _ => true,
        };
}
