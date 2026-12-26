using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class ChargenHostContext : IChargenNativeHost
{
    public IActorPresentationHost? Presentation { get; init; }
    public IScriptPhysicsHost? Physics { get; init; }
    public bool HasCharacter { get; init; }
    public string? CharacterName { get; init; }
    public required Func<string, string, double[], bool> MoveTo { get; init; }
    public required Action<string> Log { get; init; }
    public Action<string, bool>? EnqueueMenuEvent { get; init; }
    public Action<string, string, double>? SetActorValue { get; init; }
    public Func<string?>? PlayerRefKey { get; init; }
    public Func<string, string?, int>? PlaySound { get; init; }
    public Func<string, string, bool>? PlayIdle { get; init; }
    public Func<string, bool>? Is3DLoaded { get; init; }
    public Func<string, double, double, double, double, double, double, double, double, bool>? TranslateTo { get; init; }
    public Action<string>? StopTranslation { get; init; }
    public Func<string>? CreateLayerId { get; init; }
    public Func<string, string, string, bool>? PlayIdleWithTarget { get; init; }
    public Action<string, string?>? SetEquipped { get; init; }
    public Func<string, string?>? BaseObject { get; init; }
    public string? PlayerBaseObject { get; init; }
    public Func<string, string?>? FormType { get; init; }
    public Func<string, int, string?>? ResolveAlias { get; init; }

    bool IChargenNativeHost.MoveTo(string arg0, string arg1, double[] arg2) => MoveTo(arg0, arg1, arg2);
    void IChargenNativeHost.Log(string arg0) => Log(arg0);
    public SilentOutcomeLog Silent { get; init; } = new();

    private T? Missing<T>(string name)
    {
        Silent.Record(SilentOutcome.NullCallback, "Chargen." + name);
        return default;
    }

    void IChargenNativeHost.EnqueueMenuEvent(string arg0, bool arg1) { if (EnqueueMenuEvent is { } call) call(arg0, arg1); else Missing<object>(nameof(EnqueueMenuEvent)); }
    bool IChargenNativeHost.HasActorValueWriter => SetActorValue is not null;
    void IChargenNativeHost.SetActorValue(string arg0, string arg1, double arg2) { if (SetActorValue is { } call) call(arg0, arg1, arg2); else Missing<object>(nameof(SetActorValue)); }
    string? IChargenNativeHost.PlayerRefKey() => PlayerRefKey is { } call ? call() : Missing<string>(nameof(PlayerRefKey));
    bool IChargenNativeHost.HasSoundPlayer => PlaySound is not null;
    int? IChargenNativeHost.PlaySound(string arg0, string? arg1) => PlaySound is { } call ? call(arg0, arg1) : Missing<int?>(nameof(PlaySound));
    bool? IChargenNativeHost.PlayIdle(string arg0, string arg1) => PlayIdle is { } call ? call(arg0, arg1) : Missing<bool?>(nameof(PlayIdle));
    bool? IChargenNativeHost.Is3DLoaded(string arg0) => Is3DLoaded is { } call ? call(arg0) : Missing<bool?>(nameof(Is3DLoaded));
    bool? IChargenNativeHost.TranslateTo(string arg0, double arg1, double arg2, double arg3, double arg4, double arg5, double arg6, double arg7, double arg8) =>
        TranslateTo is { } call ? call(arg0, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8) : Missing<bool?>(nameof(TranslateTo));
    void IChargenNativeHost.StopTranslation(string arg0) { if (StopTranslation is { } call) call(arg0); else Missing<object>(nameof(StopTranslation)); }
    string? IChargenNativeHost.CreateLayerId() => CreateLayerId is { } call ? call() : Missing<string>(nameof(CreateLayerId));
    bool? IChargenNativeHost.PlayIdleWithTarget(string arg0, string arg1, string arg2) => PlayIdleWithTarget is { } call ? call(arg0, arg1, arg2) : Missing<bool?>(nameof(PlayIdleWithTarget));
    void IChargenNativeHost.SetEquipped(string arg0, string? arg1) { if (SetEquipped is { } call) call(arg0, arg1); else Missing<object>(nameof(SetEquipped)); }
    string? IChargenNativeHost.BaseObject(string arg0) => BaseObject is { } call ? call(arg0) : Missing<string>(nameof(BaseObject));
    string? IChargenNativeHost.PlayerBaseObject() => PlayerBaseObject ?? Missing<string>(nameof(PlayerBaseObject));
    string? IChargenNativeHost.FormType(string arg0) => FormType is { } call ? call(arg0) : Missing<string>(nameof(FormType));
    bool IChargenNativeHost.HasAliasResolver => ResolveAlias is not null;
    string? IChargenNativeHost.ResolveAlias(string arg0, int arg1) => ResolveAlias is { } call ? call(arg0, arg1) : Missing<string>(nameof(ResolveAlias));
}

public readonly record struct SpecialMenuRequest(bool HideName, int BonusPoints);

public sealed class ChargenNativeAdapters
{
    private readonly IScriptHost host;
    private readonly EvidenceGate gate;
    private readonly IChargenNativeHost context;

    public ChargenNativeAdapters(IScriptHost host, EvidenceGate gate, IChargenNativeHost context)
    {
        this.host = host;
        this.gate = gate;
        this.context = context;
        Silent = (context as ChargenHostContext)?.Silent ?? new();
    }

    public ChargenNativeAdapters(
        IScriptHost host,
        EvidenceGate gate,
        Func<string, string, double[], bool> moveTo,
        Action<string> log,
        Action<string, bool>? enqueueMenuEvent = null,
        Action<string, string, double>? setActorValue = null,
        Func<string?>? playerRefKey = null,
        Func<string, string?, int>? playSound = null,
        Func<string, string, bool>? playIdle = null,
        Func<string, bool>? is3DLoaded = null,
        Func<string, double, double, double, double, double, double, double, double, bool>? translateTo = null,
        Action<string>? stopTranslation = null,
        Func<string>? createLayerId = null,
        Func<string, string, string, bool>? playIdleWithTarget = null,
        Action<string, string?>? setEquipped = null,
        Func<string, string?>? baseObject = null,
        Func<string, string?>? formType = null,
        Func<string, int, string?>? resolveAlias = null)
        : this(host, gate, new ChargenHostContext
        {
            MoveTo = moveTo,
            Log = log,
            EnqueueMenuEvent = enqueueMenuEvent,
            SetActorValue = setActorValue,
            PlayerRefKey = playerRefKey,
            PlaySound = playSound,
            PlayIdle = playIdle,
            Is3DLoaded = is3DLoaded,
            TranslateTo = translateTo,
            StopTranslation = stopTranslation,
            CreateLayerId = createLayerId,
            PlayIdleWithTarget = playIdleWithTarget,
            SetEquipped = setEquipped,
            BaseObject = baseObject,
            FormType = formType,
            ResolveAlias = resolveAlias,
        })
    {
    }

    private AdapterReport BindAnimationVariable(string script, string function)
    {
        gate.Gate(SystemKey);
        var family = Family(script, function);
        var name = $"{script}.{function}";
        PapyrusValue Run(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
        {
            string actor;
            try { actor = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null); }
            catch (InvalidOperationException)
            {
                context.Log($"{name}: there is no reference to apply it to; nothing applied");
                return DefaultFor(function);
            }
            var presentation = context.Presentation;
            if (presentation == null)
            {
                Silent.Record(SilentOutcome.CosmeticNoop, name);
                context.Log($"{name} on {actor}: no animation host connected; nothing applied");
                return DefaultFor(function);
            }
            if (ChargenAnimationVariableApply.Apply(presentation, actor, function, arguments, out var answer)) return answer;
            return DefaultFor(function);
        }
        var registered = host.TryRegisterNative(family.Native, Run, NativeTargetKind.EngineObject);
        var outcome = registered
            ? new AdapterOutcome(family, AdapterState.Bound, "bound to the live behaviour graph host")
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
        return new AdapterReport(new[] { outcome }, registered ? 1 : 0, registered ? 0 : 1);
    }

    private static PapyrusValue DefaultFor(string function) => function switch
    {
        "GetAnimationVariableFloat" => PapyrusValue.FromFloat(0),
        "GetAnimationVariableInt" => PapyrusValue.FromInt(0),
        "GetAnimationVariableBool" => PapyrusValue.FromBool(false),
        _ => PapyrusValue.None,
    };

    public const string SystemKey = "system.chargen_opening";

    public static readonly IReadOnlyList<(string Script, string Function, NativeTargetKind Kind)> Presentation = new (string, string, NativeTargetKind)[]
    {
        ("Game", "PrecacheCharGen", NativeTargetKind.Static), ("Game", "PrecacheCharGenClear", NativeTargetKind.Static),
        ("VisualEffect", "Play", NativeTargetKind.EngineObject),
        ("Game", "ForceDisableSSRGodraysDirLight", NativeTargetKind.Static),
        ("Game", "ShakeController", NativeTargetKind.Static), ("Weather", "EnableAmbientParticles", NativeTargetKind.Static),
        ("Actor", "SetHasCharGenSkeleton", NativeTargetKind.EngineObject),
        ("Actor", "ChangeAnimArchetype", NativeTargetKind.EngineObject), ("Actor", "ChangeAnimFaceArchetype", NativeTargetKind.EngineObject),
        ("Actor", "ChangeAnimFlavor", NativeTargetKind.EngineObject), ("Actor", "SetLookAt", NativeTargetKind.EngineObject),
        ("Actor", "ClearLookAt", NativeTargetKind.EngineObject), ("Actor", "SnapIntoInteraction", NativeTargetKind.EngineObject),
        ("Actor", "SetOutfit", NativeTargetKind.EngineObject),
        ("SoundCategory", "Push", NativeTargetKind.EngineObject), ("SoundCategory", "Remove", NativeTargetKind.EngineObject),
        ("SoundCategorySnapshot", "Push", NativeTargetKind.EngineObject), ("SoundCategorySnapshot", "Remove", NativeTargetKind.EngineObject),
        ("Game", "ForceThirdPerson", NativeTargetKind.Static),
        ("ObjectReference", "MoveToMyEditorLocation", NativeTargetKind.EngineObject),
        ("ObjectReference", "SetAnimationVariableFloat", NativeTargetKind.EngineObject),
        ("ObjectReference", "SetAnimationVariableInt", NativeTargetKind.EngineObject),
        ("ObjectReference", "SetAnimationVariableBool", NativeTargetKind.EngineObject),
        ("ObjectReference", "GetAnimationVariableFloat", NativeTargetKind.EngineObject),
        ("ObjectReference", "GetAnimationVariableInt", NativeTargetKind.EngineObject),
        ("ObjectReference", "GetAnimationVariableBool", NativeTargetKind.EngineObject),
        ("Actor", "SendAnimationEvent", NativeTargetKind.EngineObject),
        ("ObjectReference", "GetAngleX", NativeTargetKind.EngineObject), ("ObjectReference", "GetAngleY", NativeTargetKind.EngineObject),
        ("ObjectReference", "IsFurnitureInUse", NativeTargetKind.EngineObject),
        ("Weapon", "Fire", NativeTargetKind.EngineObject),
    };

    private static readonly IReadOnlyDictionary<string, PapyrusValue> SinkAnswers = new Dictionary<string, PapyrusValue>
    {
        ["ObjectReference.GetAngleX"] = PapyrusValue.FromFloat(0),
        ["ObjectReference.GetAngleY"] = PapyrusValue.FromFloat(0),
        ["ObjectReference.IsFurnitureInUse"] = PapyrusValue.FromBool(false),
    };

    public const double DefaultWait3DLoadTimeoutSeconds = 30.0;

    private static long s_lastToken = 2L << 40;
    private readonly List<(long Token, double Due)> _waits = new();
    private readonly List<(long Token, double Due)> _menuWaits = new();
    private readonly List<(long Token, double DueGameHours)> _gameWaits = new();
    private readonly ConcurrentQueue<(long Token, int Generation)> _binkCompleted = new();
    private int _binkGeneration;
    private readonly ConcurrentQueue<(long Token, int Generation)> _specialCompleted = new();
    private long _specialWaitToken;
    private int _specialWaitGeneration;
    private int _specialClearGeneration;
    private readonly List<(long Token, string RefKey, double Deadline)> _wait3DLoads = new();
    private readonly HashSet<string> _loaded3D = new(StringComparer.OrdinalIgnoreCase);
    private double _clock;
    private double _menuClock;
    public IUiMenuService? UiMenus { get; set; }
    private long _layers;
    private int _chargenGeneration;
    private int _specialGeneration;

    public double Wait3DLoadTimeoutSeconds { get; set; } = DefaultWait3DLoadTimeoutSeconds;
    public SilentOutcomeLog Silent { get; }
    public bool InCharGen { get; private set; }
    private bool _creatorStarted;
    public int CharGenHudMode { get; private set; }
    public bool IsCharGenOpen { get; private set; }
    public bool IsSpecialMenuOpen { get; private set; }
    public CharGenResult? LastCharGenResult { get; private set; }
    public SpecialAllocationResult? LastSpecialResult { get; private set; }
    public Func<BinkPlaybackRequest, Action, bool>? PlayBink { get; set; }
    public Func<Action<CharGenResult>, bool>? OpenCharGen { get; set; }
    public Func<string?, Action<SpecialAllocationResult>, bool>? OpenSpecialMenu { get; set; }
    public SpecialMenuRequest PendingSpecialMenu { get; private set; }
    public event Action<bool>? CharGenChanged;
    public event Action<int>? CharGenHudModeChanged;
    public event Action<CharGenResult>? CharGenCompleted;
    public event Action<SpecialAllocationResult>? SpecialCompleted;
    public int PendingWaits => _waits.Count;
    public IGameHourSource? GameHours { get; set; }
    public int PendingGameTimeWaits => _gameWaits.Count;
    public int Loaded3DReferences => _loaded3D.Count;
    public int Pending3DLoadWaits => _wait3DLoads.Count;

    public AdapterReport Bind(IReadOnlySet<NativeId>? skip = null)
    {
        var sinks = Presentation
            .Where(entry => skip is null || !skip.Contains(new NativeId(entry.Script, entry.Function)))
            .Select(entry => entry.Script == "Actor" && IsUnsupportedActorPresentation(entry.Function)
                ? context.Presentation is not null && IsHostedActorPresentation(entry.Function)
                    ? BindHostedActorPresentation(entry.Kind, entry.Function, context.Presentation)
                    : BindUnsupportedActorPresentation(entry.Kind, entry.Function)
                : entry.Function.StartsWith("SetAnimationVariable", StringComparison.Ordinal)
                    || entry.Function.StartsWith("GetAnimationVariable", StringComparison.Ordinal)
                    || entry.Function == "SendAnimationEvent"
                    ? BindAnimationVariable(entry.Script, entry.Function)
                    : Bind(entry.Kind, new NativeBinding.Native(Family(entry.Script, entry.Function), Sink(entry.Script, entry.Function))));
        var reports = sinks.Append(Bind(NativeTargetKind.Static,
                new NativeBinding.Native(Family("Game", "PlayBink"), StartBink),
                new NativeBinding.Native(Family("Game", "SetInCharGen"), SetInCharGen),
                new NativeBinding.Native(Family("Game", "SetCharGenHUDMode"), SetCharGenHudMode),
                new NativeBinding.Native(Family("Game", "ShowSPECIALMenu"), ShowSpecialMenu),
                new NativeBinding.Native(Family("InputEnableLayer", "Create"), CreateLayer),
                new NativeBinding.Native(Family("Utility", "Wait"), Wait)))
            .Append(Bind(NativeTargetKind.EngineObject,
                new NativeBinding.Native(Family("Actor", "PlayIdle"), PlayIdle),
                new NativeBinding.Native(Family("Actor", "PlayIdleWithTarget"), PlayIdleWithTarget),
                new NativeBinding.Native(Family("Sound", "Play"), PlaySound),
                new NativeBinding.Native(Family("ObjectReference", "MoveTo"), MoveTo),
                new NativeBinding.Native(Family("ObjectReference", "Is3DLoaded"), Is3DLoaded),
                new NativeBinding.Native(Family("ObjectReference", "GetBaseObject"), GetBaseObject),
                new NativeBinding.Native(Family("ObjectReference", "WaitFor3DLoad"), WaitFor3DLoad),
                new NativeBinding.Native(Family("ObjectReference", "TranslateTo"), TranslateTo),
                new NativeBinding.Native(Family("ObjectReference", "TranslateToRef"), TranslateToRef),
                new NativeBinding.Native(Family("ObjectReference", "SplineTranslateTo"), SplineTranslateTo),
                new NativeBinding.Native(Family("ObjectReference", "SplineTranslateToRef"), SplineTranslateToRef),
                new NativeBinding.Native(Family("ObjectReference", "StopTranslation"), StopTranslation),
                new NativeBinding.Native(Family("ObjectReference", "ApplyHavokImpulse"), ApplyHavokImpulse),
                new NativeBinding.Native(Family("ObjectReference", "SetMotionType"), SetMotionType),
                new NativeBinding.Native(Family("ObjectReference", "PushActorAway"), PushActorAway),
                new NativeBinding.Native(Family("ObjectReference", "ForceAddRagdollToWorld"), ForceAddRagdollToWorld),
                new NativeBinding.Native(Family("ObjectReference", "ForceRemoveRagdollFromWorld"), ForceRemoveRagdollFromWorld)))
            .ToList();
        return new AdapterReport(reports.SelectMany(report => report.Natives).ToList(), reports.Sum(report => report.Bound), reports.Sum(report => report.Unbound));
    }

    // Invariant: script waits belong to the running game, so only a load or a new game drops them. Clear runs after the loaded quests have started theirs.
    public Action DropScriptWaits()
    {
        var timed = _waits.ToArray();
        var menuTimed = _menuWaits.ToArray();
        var gameTimed = _gameWaits.ToArray();
        var loads = _wait3DLoads.ToArray();
        _waits.Clear();
        _menuWaits.Clear();
        _gameWaits.Clear();
        _wait3DLoads.Clear();
        return () =>
        {
            _waits.Clear();
            _waits.AddRange(timed);
            _menuWaits.Clear();
            _menuWaits.AddRange(menuTimed);
            _gameWaits.Clear();
            _gameWaits.AddRange(gameTimed);
            _wait3DLoads.Clear();
            _wait3DLoads.AddRange(loads);
        };
    }

    public Action CaptureLoaded3D()
    {
        var loaded = _loaded3D.ToArray();
        return () =>
        {
            _loaded3D.Clear();
            _loaded3D.UnionWith(loaded);
        };
    }

    public void Clear()
    {
        var endCreator = InCharGen && _creatorStarted;
        _creatorStarted = false;
        var wasHudMode = CharGenHudMode;
        _binkGeneration++;
        _chargenGeneration++;
        _specialGeneration++;
        _specialClearGeneration++;
        _specialWaitToken = 0;
        IsCharGenOpen = false;
        IsSpecialMenuOpen = false;
        InCharGen = false;
        CharGenHudMode = 0;
        LastCharGenResult = null;
        LastSpecialResult = null;
        _loaded3D.Clear();
        if (endCreator) CharGenChanged?.Invoke(false);
        if (wasHudMode != 0) CharGenHudModeChanged?.Invoke(0);
    }

    public int Notify3DLoaded(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return 0;
        var key = refKey.Trim();
        _loaded3D.Add(key);
        if (_wait3DLoads.Count == 0 || !IsLoadedNow(key)) return 0;
        List<long>? readyTokens = null;
        for (var i = _wait3DLoads.Count - 1; i >= 0; i--)
        {
            if (!string.Equals(_wait3DLoads[i].RefKey, key, StringComparison.OrdinalIgnoreCase)) continue;
            (readyTokens ??= new List<long>()).Add(_wait3DLoads[i].Token);
            _wait3DLoads.RemoveAt(i);
        }
        if (readyTokens is null) return 0;
        var completed = 0;
        for (var i = readyTokens.Count - 1; i >= 0; i--)
            if (host.CompleteLatent(readyTokens[i], PapyrusValue.FromBool(true))) completed++;
        return completed;
    }

    public void Notify3DUnloaded(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        _loaded3D.Remove(refKey.Trim());
    }

    public int Tick(double seconds)
    {
        _menuClock += seconds;
        var inMenu = UiMenus?.IsInMenuMode() == true;
        if (!inMenu) _clock += seconds;
        var completed = DrainDueWaits(_menuWaits, _menuClock) + DrainDueWaits(_waits, _clock) + DrainDueGameTimeWaits();
        while (_binkCompleted.TryDequeue(out var bink))
            if (bink.Generation == _binkGeneration && host.CompleteLatent(bink.Token, PapyrusValue.None)) completed++;
        while (_specialCompleted.TryDequeue(out var special))
            if (special.Generation == _specialClearGeneration && host.CompleteLatent(special.Token, PapyrusValue.None)) completed++;
        if (_wait3DLoads.Count > 0)
        {
            var resolved = new List<(long Token, bool Loaded)>();
            for (var i = _wait3DLoads.Count - 1; i >= 0; i--)
            {
                var pending = _wait3DLoads[i];
                if (IsLoadedNow(pending.RefKey))
                {
                    _wait3DLoads.RemoveAt(i);
                    resolved.Add((pending.Token, true));
                }
                else if (pending.Deadline <= _menuClock)
                {
                    _wait3DLoads.RemoveAt(i);
                    resolved.Add((pending.Token, false));
                }
            }
            for (var i = resolved.Count - 1; i >= 0; i--)
                if (host.CompleteLatent(resolved[i].Token, PapyrusValue.FromBool(resolved[i].Loaded)))
                    completed++;
        }
        return completed;
    }

    private int DrainDueWaits(List<(long Token, double Due)> waits, double clock)
    {
        if (waits.Count == 0) return 0;
        List<long>? dueTokens = null;
        for (var i = waits.Count - 1; i >= 0; i--)
        {
            if (waits[i].Due > clock) continue;
            (dueTokens ??= new List<long>()).Add(waits[i].Token);
            waits.RemoveAt(i);
        }
        if (dueTokens is null) return 0;
        var completed = 0;
        for (var i = dueTokens.Count - 1; i >= 0; i--)
            if (host.CompleteLatent(dueTokens[i], PapyrusValue.None)) completed++;
        return completed;
    }

    private int DrainDueGameTimeWaits()
    {
        if (_gameWaits.Count == 0 || GameHours?.TotalHours is not { } now) return 0;
        var completed = 0;
        for (var i = 0; i < _gameWaits.Count;)
        {
            if (_gameWaits[i].DueGameHours > now) { i++; continue; }
            var token = _gameWaits[i].Token;
            _gameWaits.RemoveAt(i);
            if (host.CompleteLatent(token, PapyrusValue.None)) completed++;
        }
        return completed;
    }

    private bool IsLoadedNow(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        var key = refKey.Trim();
        return context.Is3DLoaded(key) ?? _loaded3D.Contains(key);
    }

    private AdapterReport Bind(NativeTargetKind kind, params NativeBinding.Native[] natives) =>
        NativeBinding.Bind(host, gate, SystemKey, "bound for the MQ101 opening", kind, null, natives);

    private static GameplayNativeFamily Family(string script, string function) => NativeBinding.Family("chargen", SystemKey, script, function);

    private static bool IsUnsupportedActorPresentation(string function) => function is
        "ChangeAnimArchetype" or "ChangeAnimFaceArchetype" or "ChangeAnimFlavor" or "SetLookAt" or "ClearLookAt" or "SnapIntoInteraction" or "SetOutfit";

    private static bool IsHostedActorPresentation(string function) => function is
        "ChangeAnimArchetype" or "ChangeAnimFaceArchetype" or "ChangeAnimFlavor" or "SnapIntoInteraction" or "SetOutfit";

    private AdapterReport BindHostedActorPresentation(NativeTargetKind kind, string function, IActorPresentationHost presentation)
    {
        gate.Gate(SystemKey);
        var family = Family("Actor", function);
        var name = $"Actor.{function}";
        string? OptionalForm(IReadOnlyList<PapyrusValue> arguments, int index) =>
            index < arguments.Count && arguments[index].Kind == PapyrusValueKind.Object ? EnableNativeAdapters.ObjectKey(arguments[index]) : null;
        PapyrusValue Run(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
        {
            string actor;
            try { actor = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null); }
            catch (InvalidOperationException)
            {
                context.Log($"{name}: there is no actor to apply it to (unfilled alias or none); nothing applied");
                return function is "ChangeAnimArchetype" or "ChangeAnimFlavor" ? PapyrusValue.FromBool(false) : PapyrusValue.None;
            }
            var applied = function switch
            {
                "ChangeAnimArchetype" => presentation.ChangeAnimArchetype(actor, OptionalForm(arguments, 0)),
                "ChangeAnimFaceArchetype" => presentation.ChangeAnimFaceArchetype(actor, OptionalForm(arguments, 0)),
                "ChangeAnimFlavor" => presentation.ChangeAnimFlavor(actor, OptionalForm(arguments, 0)),
                "SnapIntoInteraction" => OptionalForm(arguments, 0) is { } target
                    ? presentation.SnapIntoInteraction(actor, target)
                    : false,
                _ => presentation.SetOutfit(actor, OptionalForm(arguments, 0), arguments.Count > 1 && arguments[1].Kind == PapyrusValueKind.Bool && arguments[1].Flag),
            };
            if (!applied) context.Log($"{name} on {actor}: the actor is not loaded; nothing applied");
            return function is "ChangeAnimArchetype" or "ChangeAnimFlavor" ? PapyrusValue.FromBool(applied) : PapyrusValue.None;
        }
        var registered = host.TryRegisterNative(family.Native, Run, kind);
        var outcome = registered
            ? new AdapterOutcome(family, AdapterState.Bound, "bound to the actor presentation host")
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
        return new AdapterReport(new[] { outcome }, registered ? 1 : 0, registered ? 0 : 1);
    }

    private AdapterReport BindUnsupportedActorPresentation(NativeTargetKind kind, string function)
    {
        gate.Gate(SystemKey);
        var family = Family("Actor", function);
        var name = $"Actor.{function}";
        var message = $"{name} is not supported: Garden has no actor presentation host connected";
        PapyrusValue Refuse(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
        {
            Silent.Record(SilentOutcome.CosmeticNoop, name);
            context.Log(message);
            return function is "ChangeAnimArchetype" or "ChangeAnimFlavor" ? PapyrusValue.FromBool(false) : PapyrusValue.None;
        }
        var registered = host.TryRegisterNative(family.Native, Refuse, kind);
        var outcome = registered
            ? new AdapterOutcome(family, AdapterState.Unsupported, message)
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
        return new AdapterReport(new[] { outcome }, 0, 1);
    }

    private Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> Sink(string script, string function)
    {
        var name = $"{script}.{function}";
        var message = $"{name}: presentation only, nothing is drawn";
        var answer = SinkAnswers.GetValueOrDefault(name, PapyrusValue.None);
        return (receiver, arguments) =>
        {
            Silent.Record(SilentOutcome.CosmeticNoop, name);
            context.Log(message);
            return answer;
        };
    }

    internal bool IsReference3DLoaded(string refKey) => IsLoadedNow(refKey);

    internal long? TryBeginPlayBink(string fileName, bool interruptible, bool muteAudio, bool muteMusic, bool letterbox, bool isNewGameBink)
    {
        var wait = gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed) throw new InvalidOperationException($"{wait.Key}: {wait.Reason}");
        var request = new BinkPlaybackRequest(fileName, interruptible, muteAudio, muteMusic, letterbox, isNewGameBink);
        var token = Interlocked.Increment(ref s_lastToken);
        var generation = _binkGeneration;
        try
        {
            if (PlayBink is null) Silent.Record(SilentOutcome.NullCallback, nameof(PlayBink));
            if (PlayBink?.Invoke(request, () => _binkCompleted.Enqueue((token, generation))) == true)
                return token;
        }
        catch (Exception exception) { context.Log($"Game.PlayBink: {exception.Message}"); }
        context.Log($"Game.PlayBink: unable to play {request.FileName}");
        return null;
    }

    private PapyrusValue StartBink(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 6 || arguments[0].Kind != PapyrusValueKind.String || arguments.Skip(1).Any(value => value.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Game.PlayBink takes a filename and five bools");
        if (TryBeginPlayBink(arguments[0].Text ?? "", arguments[1].Flag, arguments[2].Flag, arguments[3].Flag, arguments[4].Flag, arguments[5].Flag) is { } token)
            throw new NativeWait(token);
        return PapyrusValue.None;
    }

    internal void ApplyInCharGen(bool active)
    {
        InCharGen = active;
        context.Log(active ? "Game.SetInCharGen: character generation started" : "Game.SetInCharGen: character generation ended");
        if (LastCharGenResult is not null || (active ? context.HasCharacter : !_creatorStarted)) return;
        _creatorStarted = active;
        CharGenChanged?.Invoke(active);
    }

    private PapyrusValue SetInCharGen(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 3 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Game.SetInCharGen takes three bools");
        ApplyInCharGen(arguments[0].Flag || arguments[1].Flag || arguments[2].Flag);
        return PapyrusValue.None;
    }

    internal void ApplyCharGenHudMode(int mode)
    {
        CharGenHudMode = mode;
        context.Log($"Game.SetCharGenHUDMode: mode={mode}");
        CharGenHudModeChanged?.Invoke(mode);
    }

    private PapyrusValue SetCharGenHudMode(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("Game.SetCharGenHUDMode takes one int");
        ApplyCharGenHudMode((int)arguments[0].Integer);
        return PapyrusValue.None;
    }

    public void RecordCharGenResult(CharGenResult result)
    {
        LastCharGenResult = result;
        InCharGen = false;
        context.Log($"Game.ShowRaceMenu: character generation completed (confirmed={result.Confirmed}, sex={result.Sex}, name={result.PlayerName})");
        CharGenChanged?.Invoke(false);
        CharGenCompleted?.Invoke(result);
    }

    public bool RequestCharGen()
    {
        if (IsCharGenOpen) return false;
        var generation = ++_chargenGeneration;
        IsCharGenOpen = true;
        context.EnqueueMenuEvent(LooksMenuNativeAdapters.MenuName, true);
        bool shown;
        try
        {
            if (OpenCharGen is null) Silent.Record(SilentOutcome.NullCallback, nameof(OpenCharGen));
            shown = OpenCharGen?.Invoke(result => CompleteCharGen(generation, result)) ?? false;
        }
        catch (Exception exception)
        {
            context.Log($"Game.SetInCharGen: the character generation menu failed to open ({exception.Message}); continuing without it");
            shown = false;
        }
        if (!shown) CompleteCharGen(generation, new CharGenResult("male", string.Empty, "preset_default", false));
        return shown;
    }

    private void CompleteCharGen(int generation, CharGenResult result)
    {
        if (!IsCharGenOpen || generation != _chargenGeneration) return;
        IsCharGenOpen = false;
        InCharGen = false;
        LastCharGenResult = result;
        context.Log($"Game.SetInCharGen: character generation completed (confirmed={result.Confirmed}, sex={result.Sex}, name={result.PlayerName})");
        CharGenChanged?.Invoke(false);
        CharGenCompleted?.Invoke(result);
        context.EnqueueMenuEvent(LooksMenuNativeAdapters.MenuName, false);
    }

    internal void TriggerSpecialMenu(bool hideName = false, int bonusPoints = 0)
    {
        if (IsSpecialMenuOpen) return;
        var generation = ++_specialGeneration;
        IsSpecialMenuOpen = true;
        context.EnqueueMenuEvent(LooksMenuNativeAdapters.SpecialMenuName, true);
        var name = context.CharacterName is { } saved && !string.IsNullOrWhiteSpace(saved) ? saved : LastCharGenResult?.PlayerName;
        bool shown;
        PendingSpecialMenu = new SpecialMenuRequest(hideName, bonusPoints);
        try
        {
            if (OpenSpecialMenu is null) Silent.Record(SilentOutcome.NullCallback, nameof(OpenSpecialMenu));
            shown = OpenSpecialMenu?.Invoke(name, result => CompleteSpecialMenu(generation, result)) ?? false;
        }
        catch (Exception exception)
        {
            context.Log($"Game.ShowSPECIALMenu: the SPECIAL menu failed to open ({exception.Message}); continuing without it");
            shown = false;
        }
        finally
        {
            PendingSpecialMenu = default;
        }
        if (!shown) CompleteSpecialMenu(generation, new SpecialAllocationResult(new Dictionary<string, int>(), name, false));
    }

    internal long? TryBeginSpecialMenuWait(bool hideName = false, int bonusPoints = 0)
    {
        if (IsSpecialMenuOpen) return null;
        var wait = gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed) throw new InvalidOperationException($"{wait.Key}: {wait.Reason}");
        var token = Interlocked.Increment(ref s_lastToken);
        _specialWaitToken = token;
        _specialWaitGeneration = _specialGeneration + 1;
        TriggerSpecialMenu(hideName, bonusPoints);
        if (!IsSpecialMenuOpen)
        {
            _specialWaitToken = 0;
            return null;
        }
        return token;
    }

    private PapyrusValue ShowSpecialMenu(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 2) throw new InvalidOperationException("Game.ShowSPECIALMenu takes at most two arguments");
        var hideName = arguments.Count > 0 && arguments[0].Kind == PapyrusValueKind.Bool && arguments[0].Flag;
        var bonusPoints = arguments.Count > 1 && arguments[1].Kind == PapyrusValueKind.Int ? (int)Math.Max(0, arguments[1].Integer) : 0;
        if (TryBeginSpecialMenuWait(hideName, bonusPoints) is { } token) throw new NativeWait(token);
        return PapyrusValue.None;
    }

    private void CompleteSpecialMenu(int generation, SpecialAllocationResult result)
    {
        if (!IsSpecialMenuOpen || generation != _specialGeneration) return;
        IsSpecialMenuOpen = false;
        LastSpecialResult = result;
        if (result.Confirmed && !string.IsNullOrWhiteSpace(result.PlayerName) && LastCharGenResult is { } character)
            LastCharGenResult = character with { PlayerName = result.PlayerName };
        if (result.Confirmed && context.HasActorValueWriter && context.PlayerRefKey() is { } playerKey)
        {
            foreach (var pair in result.Stats)
                context.SetActorValue(playerKey, pair.Key, pair.Value);
        }
        context.Log($"Game.ShowSPECIALMenu: SPECIAL allocation completed (confirmed={result.Confirmed}, stats={result.Stats.Count})");
        SpecialCompleted?.Invoke(result);
        context.EnqueueMenuEvent(LooksMenuNativeAdapters.SpecialMenuName, false);
        if (_specialWaitToken != 0 && _specialWaitGeneration == generation)
        {
            _specialCompleted.Enqueue((_specialWaitToken, _specialClearGeneration));
            _specialWaitToken = 0;
        }
    }

    private PapyrusValue CreateLayer(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        PapyrusValue.FromObject(new EngineObjectReference(context.CreateLayerId() ?? $"InputEnableLayer:{Interlocked.Increment(ref _layers)}") { ScriptType = "InputEnableLayer" });

    internal long BeginUtilityWait(double seconds)
    {
        var wait = gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed) throw new InvalidOperationException($"{wait.Key}: {wait.Reason}");
        var token = Interlocked.Increment(ref s_lastToken);
        _waits.Add((token, _clock + Events.ScriptTimers.ClampWaitSeconds(seconds)));
        return token;
    }

    internal long BeginUtilityWaitMenuMode(double seconds)
    {
        var wait = gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed) throw new InvalidOperationException($"{wait.Key}: {wait.Reason}");
        var token = Interlocked.Increment(ref s_lastToken);
        _menuWaits.Add((token, _menuClock + Events.ScriptTimers.ClampWaitSeconds(seconds)));
        return token;
    }

    internal long BeginGameTimeWait(double hours)
    {
        var wait = gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed) throw new InvalidOperationException($"{wait.Key}: {wait.Reason}");
        if (GameHours?.TotalHours is not { } now) throw new InvalidOperationException("Utility.WaitGameTime needs the game clock");
        var token = Interlocked.Increment(ref s_lastToken);
        _gameWaits.Add((token, now + Math.Max(0, hours)));
        return token;
    }

    private PapyrusValue Wait(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind is not (PapyrusValueKind.Float or PapyrusValueKind.Int))
            throw new InvalidOperationException("Utility.Wait takes one number of seconds");
        var seconds = arguments[0].Kind == PapyrusValueKind.Float ? arguments[0].Real : arguments[0].Integer;
        if (!double.IsFinite(seconds) || seconds <= 0.0) return PapyrusValue.None;
        throw new NativeWait(BeginUtilityWait(seconds));
    }

    private PapyrusValue PlayIdle(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("Actor.PlayIdle takes one idle");
        var actorKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        if (arguments[0].Kind != PapyrusValueKind.Object)
        {
            context.Log($"Actor.PlayIdle on {actorKey}: no idle was given");
            return PapyrusValue.FromBool(false);
        }
        var idleKey = EnableNativeAdapters.ObjectKey(arguments[0]);
        var played = context.PlayIdle(actorKey, idleKey);
        if (played is null)
        {
            context.Log($"Actor.PlayIdle {idleKey} on {actorKey}: no animation host configured");
            return PapyrusValue.FromBool(false);
        }
        return PapyrusValue.FromBool(played.Value);
    }

    private PapyrusValue PlayIdleWithTarget(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2) throw new InvalidOperationException("Actor.PlayIdleWithTarget takes one idle and one target");
        var actorKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        if (arguments[0].Kind != PapyrusValueKind.Object)
        {
            context.Log($"Actor.PlayIdleWithTarget on {actorKey}: no idle was given");
            return PapyrusValue.FromBool(false);
        }
        if (arguments[1].Kind != PapyrusValueKind.Object)
        {
            context.Log($"Actor.PlayIdleWithTarget on {actorKey}: no target was given");
            return PapyrusValue.FromBool(false);
        }
        var idleKey = EnableNativeAdapters.ObjectKey(arguments[0]);
        var targetKey = EnableNativeAdapters.RefKey(arguments[1], context.HasAliasResolver ? context.ResolveAlias : null);
        var played = context.PlayIdleWithTarget(actorKey, idleKey, targetKey);
        if (played is null)
        {
            context.Log($"Actor.PlayIdleWithTarget {idleKey} on {actorKey} toward {targetKey}: no animation host configured");
            return PapyrusValue.FromBool(false);
        }
        return PapyrusValue.FromBool(played.Value);
    }

    private PapyrusValue PlaySound(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (!context.HasSoundPlayer)
        {
            Silent.Record(SilentOutcome.NullCallback, "Chargen.PlaySound");
            context.Log("Sound.Play: no audio host configured");
            return PapyrusValue.FromInt(0);
        }
        var soundKey = receiver.Kind == PapyrusValueKind.Object ? EnableNativeAdapters.ObjectKey(receiver) : string.Empty;
        var sourceKey = arguments.Count > 0 && arguments[0].Kind == PapyrusValueKind.Object
            ? EnableNativeAdapters.RefKey(arguments[0], context.HasAliasResolver ? context.ResolveAlias : null)
            : null;
        var played = context.PlaySound(soundKey, sourceKey);
        return PapyrusValue.FromInt(played ?? 0);
    }

    private PapyrusValue MoveTo(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 5) throw new InvalidOperationException("ObjectReference.MoveTo takes a target, three offsets and a rotation flag");
        var mover = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        var target = EnableNativeAdapters.RefKey(arguments[0], context.HasAliasResolver ? context.ResolveAlias : null);
        var offsets = new[]
        {
            NumberArg(arguments, 1, 0.0),
            NumberArg(arguments, 2, 0.0),
            NumberArg(arguments, 3, 0.0),
        };
        if (!context.MoveTo(mover, target, offsets))
            context.Log($"ObjectReference.MoveTo {mover} -> {target}: move skipped because mover or target is unavailable");
        return PapyrusValue.None;
    }

    private PapyrusValue GetBaseObject(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.GetBaseObject takes no arguments");
        var key = EnableNativeAdapters.ObjectKey(receiver);
        var owner = (receiver.Reference as EngineObjectReference)?.Owner;
        var result = owner is { Kind: OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerKind.PlacedReference or OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerKind.DynamicReference }
            ? owner.Value.BaseFormKey : context.BaseObject(key);
        return string.IsNullOrWhiteSpace(result) ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(result) { ScriptType = context.FormType(result) });
    }

    private PapyrusValue Is3DLoaded(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.Is3DLoaded takes no arguments");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        return PapyrusValue.FromBool(IsLoadedNow(refKey));
    }

    internal bool TryBeginWaitFor3DLoad(string refKey, out long? waitToken)
    {
        if (IsLoadedNow(refKey))
        {
            waitToken = null;
            return true;
        }
        var wait = gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed)
        {
            waitToken = null;
            return false;
        }
        var token = Interlocked.Increment(ref s_lastToken);
        _wait3DLoads.Add((token, refKey.Trim(), _menuClock + Math.Max(0, Wait3DLoadTimeoutSeconds)));
        waitToken = token;
        return false;
    }

    private PapyrusValue WaitFor3DLoad(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.WaitFor3DLoad takes no arguments");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        if (TryBeginWaitFor3DLoad(refKey, out var token)) return PapyrusValue.FromBool(true);
        if (token is { } waitToken) throw new NativeWait(waitToken);
        return PapyrusValue.FromBool(false);
    }

    private PapyrusValue TranslateTo(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 7 or > 8)
            throw new InvalidOperationException("ObjectReference.TranslateTo takes position, rotation, speed and optional rotation speed");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        var x = NumberArg(arguments, 0, 0.0);
        var y = NumberArg(arguments, 1, 0.0);
        var z = NumberArg(arguments, 2, 0.0);
        var rx = NumberArg(arguments, 3, 0.0);
        var ry = NumberArg(arguments, 4, 0.0);
        var rz = NumberArg(arguments, 5, 0.0);
        var speed = NumberArg(arguments, 6, 0.0);
        var maxRot = NumberArg(arguments, 7, 0.0);
        if (context.TranslateTo(refKey, x, y, z, rx, ry, rz, speed, maxRot) != true)
            context.Log($"ObjectReference.TranslateTo {refKey}: translation skipped because reference or driver is unavailable");
        return PapyrusValue.None;
    }

    private PapyrusValue TranslateToRef(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 2 or > 3)
            throw new InvalidOperationException("ObjectReference.TranslateToRef takes a target, speed and optional rotation speed");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        var targetKey = EnableNativeAdapters.RefKey(arguments[0], context.HasAliasResolver ? context.ResolveAlias : null);
        var speed = NumberArg(arguments, 1, 0.0);
        var maxRot = NumberArg(arguments, 2, 0.0);
        if (context.TranslateToRef(refKey, targetKey, speed, maxRot) != true)
            context.Log($"ObjectReference.TranslateToRef {refKey} -> {targetKey}: translation skipped because reference, target, or driver is unavailable");
        return PapyrusValue.None;
    }

    private PapyrusValue SplineTranslateTo(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 8 or > 9)
            throw new InvalidOperationException("ObjectReference.SplineTranslateTo takes position, rotation, tangent magnitude, speed and optional rotation speed");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        var x = NumberArg(arguments, 0, 0.0);
        var y = NumberArg(arguments, 1, 0.0);
        var z = NumberArg(arguments, 2, 0.0);
        var rx = NumberArg(arguments, 3, 0.0);
        var ry = NumberArg(arguments, 4, 0.0);
        var rz = NumberArg(arguments, 5, 0.0);
        var tangent = NumberArg(arguments, 6, 0.0);
        var speed = NumberArg(arguments, 7, 0.0);
        var maxRot = NumberArg(arguments, 8, 0.0);
        if (context.SplineTranslateTo(refKey, x, y, z, rx, ry, rz, tangent, speed, maxRot) != true)
            context.Log($"ObjectReference.SplineTranslateTo {refKey}: translation skipped because reference or driver is unavailable");
        return PapyrusValue.None;
    }

    private PapyrusValue SplineTranslateToRef(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 3 or > 4)
            throw new InvalidOperationException("ObjectReference.SplineTranslateToRef takes a target, tangent magnitude, speed and optional rotation speed");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        var targetKey = EnableNativeAdapters.RefKey(arguments[0], context.HasAliasResolver ? context.ResolveAlias : null);
        var tangent = NumberArg(arguments, 1, 0.0);
        var speed = NumberArg(arguments, 2, 0.0);
        var maxRot = NumberArg(arguments, 3, 0.0);
        if (context.SplineTranslateToRef(refKey, targetKey, tangent, speed, maxRot) != true)
            context.Log($"ObjectReference.SplineTranslateToRef {refKey} -> {targetKey}: translation skipped because reference, target, or driver is unavailable");
        return PapyrusValue.None;
    }

    private PapyrusValue StopTranslation(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.StopTranslation takes no arguments");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        context.StopTranslation(refKey);
        return PapyrusValue.None;
    }

    private PapyrusValue ApplyHavokImpulse(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 4) throw new InvalidOperationException("ObjectReference.ApplyHavokImpulse takes a direction and a magnitude");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        if (Physics()?.ApplyHavokImpulse(refKey, NumberArg(arguments, 0, 0.0), NumberArg(arguments, 1, 0.0),
                NumberArg(arguments, 2, 0.0), NumberArg(arguments, 3, 0.0)) != true)
            context.Log($"ObjectReference.ApplyHavokImpulse {refKey}: there is no loaded physics body to push");
        return PapyrusValue.None;
    }

    private PapyrusValue SetMotionType(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2) throw new InvalidOperationException("ObjectReference.SetMotionType takes a motion type and an activate flag");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        // Constraint: ObjectReference.Motion_Fixed is 0 and Motion_Keyframed is 2; Motion_Dynamic (1) and every other motion type moves under physics.
        if (Physics()?.SetMotionType(refKey, (int)NumberArg(arguments, 0, 0.0)) != true)
            context.Log($"ObjectReference.SetMotionType {refKey}: there is no loaded physics body to change");
        return PapyrusValue.None;
    }

    private PapyrusValue PushActorAway(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2) throw new InvalidOperationException("ObjectReference.PushActorAway takes an actor and a force");
        var source = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        var actor = EnableNativeAdapters.RefKey(arguments[0], context.HasAliasResolver ? context.ResolveAlias : null);
        if (Physics()?.PushActorAway(source, actor, NumberArg(arguments, 1, 0.0)) != true)
            context.Log($"ObjectReference.PushActorAway {source} -> {actor}: push skipped because one of them is not loaded");
        return PapyrusValue.None;
    }

    private PapyrusValue ForceAddRagdollToWorld(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.ForceAddRagdollToWorld takes no arguments");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        if (Physics()?.ForceAddRagdollToWorld(refKey) != true)
            context.Log($"ObjectReference.ForceAddRagdollToWorld {refKey}: no loaded ragdoll host available");
        return PapyrusValue.None;
    }

    private PapyrusValue ForceRemoveRagdollFromWorld(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.ForceRemoveRagdollFromWorld takes no arguments");
        var refKey = EnableNativeAdapters.RefKey(receiver, context.HasAliasResolver ? context.ResolveAlias : null);
        if (Physics()?.ForceRemoveRagdollFromWorld(refKey) != true)
            context.Log($"ObjectReference.ForceRemoveRagdollFromWorld {refKey}: no active ragdoll to remove");
        return PapyrusValue.None;
    }

    private IScriptPhysicsHost? Physics()
    {
        if (context.Physics is { } physics) return physics;
        Silent.Record(SilentOutcome.NullCallback, "Chargen.Physics");
        return null;
    }

    private static double NumberArg(IReadOnlyList<PapyrusValue> arguments, int index, double fallback)
    {
        if (index >= arguments.Count) return fallback;
        return arguments[index].Kind switch
        {
            PapyrusValueKind.Float => arguments[index].Real,
            PapyrusValueKind.Int => arguments[index].Integer,
            _ => fallback,
        };
    }
}
