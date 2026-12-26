using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using ActorBodyPart = OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart;
using WorldScale = OpenCommonwealth.Services.WorldScale;

namespace OpenCommonwealth.Services.Audio;

/* Requires: main thread, apart from the line build. */
internal static class CombatVoice
{
    private const string DialogueOutputModelUse = "DOP2";
    private const string VoiceChild = "Voice";

    private static readonly SpeechTurns Turns = new();
    private static CombatSpeechGate? _gate;
    private static int _session;
    private static int _serial;
    private static bool _attenuationRead;
    private static double? _attenuation;

    [ModuleInitializer]
    internal static void Install()
    {
        ActorCombat.Hit += OnHit;
        ActorCombat.Dying += OnDying;
        ActorCombat.Downed += OnDowned;
    }

    private static void OnHit(ActorCombat combat, ActorIdentity? source, string? weapon, ActorBodyPart? part, float? mitigated, bool multiplied)
    {
        if (!combat.State.IsDead && combat.GetParent() is Node3D puppet)
            Say(puppet, SpeechSubtypes.Hit, source?.RefKey);
    }

    private static void OnDowned(ActorCombat combat)
    {
        if (combat.GetParent() is Node3D puppet)
            Say(puppet, SpeechSubtypes.Bleedout, puppet.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain.Target);
    }

    public static void Attacked(Node3D puppet, WeaponKind weapon, string target)
    {
        if (weapon == WeaponKind.Melee) Say(puppet, SpeechSubtypes.Attack, target);
        else if (weapon == WeaponKind.Thrown) Say(puppet, SpeechSubtypes.Grenade, target);
    }

    private static void OnDying(Node puppet, ActorIdentity identity)
    {
        if (puppet is Node3D actor)
            Say(actor, SpeechSubtypes.Death, ActorCombat.Of(actor)?.State.Killer);
    }

    public static double? Seconds(string elapsed) => Gate().Seconds(elapsed, Random.Shared.NextDouble());

    public static double? Seconds(string minName, string maxName) => Gate().Seconds(minName, maxName, Random.Shared.NextDouble());

    public static double? Value(string setting) => Gate().Value(setting);

    private static CombatSpeechGate Gate()
    {
        if (_gate is not null && _session == GameLoader.SessionId) return _gate;
        _session = GameLoader.SessionId;
        Turns.Clear();
        _attenuationRead = false;
        return _gate = new CombatSpeechGate(Setting);
    }

    private static double? Setting(string name)
    {
        if (PlayRecordAccess.TryReadActiveRecords(records => GmstSettings.FloatValue(new RadicleRecordReader(records), name), out var value,
                e => GD.PushWarning($"[Audio] {name} read failed: {e.Message}")) && value is not null)
            return value;
        GD.PushWarning($"[Audio] combat speech setting {name} cannot be read.");
        return null;
    }

    private static double? MaxAttenuation()
    {
        if (_attenuationRead) return _attenuation;
        _attenuationRead = PlayRecordAccess.TryReadActiveRecords(ReadMaxAttenuation, out _attenuation,
            e => GD.PushWarning($"[Audio] dialogue output model read failed: {e.Message}"));
        return _attenuation;
    }

    private static double? ReadMaxAttenuation(RecordSource records)
    {
        foreach (var manager in records.WinnersOf("DOBJ"))
            if (records.Environment.DefaultObjectManager(manager).Find(DialogueOutputModelUse) is { } key && records.Winner(key) is { } model)
                return SoundDescriptors.Number(records.GetField(model, "SOPM\\FadeOutDistanceEnd"));
        return null;
    }

    private static double? DistanceToEars(Node3D speaker) =>
        speaker.GetViewport()?.GetCamera3D() is { } camera
            ? camera.GlobalPosition.DistanceTo(speaker.GlobalPosition) * (double)WorldScale.Fo4UnitsPerMeter
            : null;

    private static bool Playing(Node3D speaker, string refKey) =>
        SceneSpeechPlayer.IsActorTalking(refKey) || speaker.FindChild(VoiceChild, true, false) is AudioStreamPlayer3D { Playing: true };

    private static bool Talking(Node3D speaker, string refKey, double now) =>
        Turns.Talking(refKey, now) || Playing(speaker, refKey);

    private static bool SameDeath(Node3D reference, int? deaths) =>
        GodotObject.IsInstanceValid(reference) && (ActorCombat.Of(reference)?.State is not { } state || (state.IsDead && state.Deaths == deaths));

    public static bool Say(Node3D reference, BarkKind kind) => Say(reference, BarkKindRules.CodeFor(kind));

    /* owner names whose cooldown the line uses; the speaker's own when null. */
    public static bool Say(Node3D speaker, string code, string? listener = null, string? owner = null)
    {
        if (!GodotObject.IsInstanceValid(speaker) || !speaker.IsInsideTree() || !ActorEnableState.IsEnabled(speaker)
            || CombatSpeechGate.RuleOf(code) is null)
            return false;
        var deaths = ActorCombat.Of(speaker)?.State.Deaths;
        if (code != SpeechSubtypes.Death && (NpcDialogue.ActiveRefKey is not null || ActorCombat.Of(speaker)?.State.IsDead == true))
            return false;
        using var meta = speaker.GetMeta(NpcPuppetMeta.RefKeyMeta, "");
        var refKey = meta.AsString();
        if (refKey.Length == 0) return false;
        var gate = Gate();
        var now = NpcDialogue.BarkClockSeconds;
        owner ??= refKey;
        if (!gate.Ready(owner, code, now) || !CombatSpeechGate.MayStart(code, Talking(speaker, refKey, now))) return false;
        var audible = DistanceToEars(speaker) is not { } distance || gate.Audible(code, distance, MaxAttenuation());
        if (!gate.TryTake(owner, code, now, Random.Shared.NextDouble(), out var reservation)) return false;
        var request = new Request(speaker, refKey, code, listener == PlayerIdentity.PlayerRefKey ? null : listener, ++_serial, deaths, new Cooldown(owner, reservation)) { Audible = audible };
        if (!Build(request, waits: 3))
        {
            Refuse(request);
            return false;
        }
        if (audible) Turns.Ask(refKey, request.Serial);
        return audible;
    }

    private sealed record Cooldown(string Owner, long Reservation);

    private sealed record Request(Node3D Speaker, string RefKey, string Code, string? Listener, int Serial, int? Deaths, Cooldown Held)
    {
        public bool Audible { get; init; }
    }

    private static void Drop(Request request) => Turns.Drop(request.RefKey, request.Serial);

    private static void Refuse(Request request)
    {
        Drop(request);
        _gate?.Cancel(request.Held.Owner, request.Code, request.Held.Reservation);
    }

    // Invariant: nothing thrown here reaches the combat event that asked, so its later listeners still run.
    private static bool Build(Request request, int waits)
    {
        try
        {
            return Start(request, waits);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PrintErr($"[Audio] {request.RefKey}: {request.Code} line failed ({e.GetType().Name}: {e.Message}).");
            return false;
        }
    }

    // Invariant: waits bounds how many failed index builds one line outlives.
    private static bool Start(Request request, int waits)
    {
        var reference = request.Speaker;
        if (!GodotObject.IsInstanceValid(reference)) return false;
        var (capture, npc, sources, pending) = NpcDialogue.CaptureShout(reference);
        if (pending is not null && request.Code is SpeechSubtypes.Death or SpeechSubtypes.NormalToCombat or SpeechSubtypes.NormalToAlert or SpeechSubtypes.NormalToLost && waits > 0)
        {
            var session = GameLoader.SessionId;
            pending.ContinueWith(_ => Callable.From(() => { if (session == GameLoader.SessionId && !Build(request, waits - 1)) Refuse(request); }).CallDeferred());
            return true;
        }
        if (capture is null) return false;
        Task.Run(() =>
        {
            try
            {
                using var aim = SpeechAim.At(request.Code);
                using var target = DialogueAim.At(request.Listener);
                var conversation = NpcDialogueBuild.Finish(capture, npc, sources, NpcDialogue.VendorChests, barkOnly: true, barkKind: BarkKind.Speech);
                var clip = conversation is null || !request.Audible ? null : NpcVoice.PreloadVoice(conversation.First);
                Callable.From(() =>
                {
                    if (conversation is null || !(request.Audible ? MayPlay(request, sources) : StillApplies(request, sources)))
                    {
                        Refuse(request);
                        return;
                    }
                    if (!request.Audible)
                    {
                        ApplyUnheard(conversation);
                        return;
                    }
                    var voice = NpcVoice.For(reference);
                    voice.Reset();
                    var first = voice.AttachPrepared(conversation.First, clip);
                    Turns.Play(request.RefKey, request.Serial, NpcDialogue.BarkClockSeconds + first.SpeakingMs / 1000.0);
                    NpcDialogue.PlayBarkGreeting(npc, conversation, voice, first,
                        request.Code == SpeechSubtypes.Death ? () => SameDeath(reference, request.Deaths) : null);
                }).CallDeferred();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GD.PrintErr($"[Audio] {npc}: {request.Code} line failed ({e.GetType().Name}: {e.Message}).");
                Callable.From(() => Refuse(request)).CallDeferred();
            }
        });
        return true;
    }

    private static bool StillApplies(Request request, RecordSource sources)
    {
        var reference = request.Speaker;
        if (!LoadSession.IsCurrent(sources) || !GodotObject.IsInstanceValid(reference) || !reference.IsInsideTree() || !ActorEnableState.IsEnabled(reference))
            return false;
        return request.Code == SpeechSubtypes.Death
            ? SameDeath(reference, request.Deaths)
            : NpcDialogue.ActiveRefKey is null && ActorCombat.Of(reference)?.State.IsDead != true;
    }

    /* A line nobody can hear still runs its begin and end results. */
    private static void ApplyUnheard(DialogueConversation conversation)
    {
        var lines = conversation.Heard(conversation.First);
        conversation.BarkEnded(lines[^1].Id, speakerLoaded: true);
    }

    private static bool MayPlay(Request request, RecordSource sources)
    {
        if (!StillApplies(request, sources) || !Turns.Current(request.RefKey, request.Serial))
            return false;
        if (request.Code == SpeechSubtypes.Death) return true;
        var reference = request.Speaker;
        return !NpcVoice.For(reference).Reserved
            && CombatSpeechGate.MayStart(request.Code, Playing(reference, request.RefKey));
    }
}
