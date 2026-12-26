using System;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Dialogs;
using FormKey = Radicle.Interop.FormKey;
using RecordKey = OpenCommonwealth.Services.Ui.Records.RecordKey;

namespace OpenCommonwealth.Services.Audio;

public partial class NpcVoice : Node
{
    public const string NodeName = "NpcVoice";
    private const float FallbackHeadHeight = 1.6f;

    private readonly LineClips<DialogueNode, VoiceClip> _clips = new();
    private readonly SessionKeyedCache<FormKey, string?> _voiceTypes = new();
    private readonly LoadSession.Stamp _session = new();
    private Node3D? _npc;
    private AudioStreamPlayer3D? _player;
    private AudioStreamPlayer? _playerLine;
    private string? _playerVoiceType;
    private bool _playerVoiceResolved;
    private LipSyncDriver? _lips;
    private Action? _completion;

    public static NpcVoice For(Node3D npc)
    {
        if (npc.GetNodeOrNull<NpcVoice>(NodeName) is { } existing)
        {
            existing.ProcessMode = ProcessModeEnum.Always;
            return existing;
        }
        var voice = new NpcVoice { Name = NodeName, ProcessMode = ProcessModeEnum.Always, _npc = npc };
        npc.AddChild(voice);
        return voice;
    }

    public DialogueNode Prepare(DialogueNode node)
    {
        SyncLoadSession();
        if (node.Voice is not { } voice || LoadClip(voice) is not { } clip) return node;
        return AttachPrepared(node, clip);
    }

    public DialogueNode AttachPrepared(DialogueNode node, VoiceClip? clip)
    {
        SyncLoadSession();
        if (clip is null) return node;
        int ms = VoiceTiming.LineMs(clip.Seconds);
        var voiced = ms > 0 ? node with { LineDurationMs = ms } : node;
        _clips.Set(voiced, clip);
        return voiced;
    }

    public static VoiceClip? PreloadVoice(DialogueNode node)
    {
        if (node.Voice is not { } voice) return null;
        try
        {
            string? voiceType = voice.PlayerLine ? ResolvePlayerVoiceTypeStatic() : voice.VoiceType is { } type ? ResolveVoiceTypeNameStatic(type) : null;
            var candidates = VoiceFiles.Candidates(voice, voiceType);
            var clip = GameAudio.LoadVoice(candidates);
            if (clip is null && GameLoader.ActiveRecords is not null) GD.Print($"[Voice] {voice.Info}: no voice file among {string.Join(", ", candidates)}.");
            return clip;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Voice] {voice.Info}: {e.Message}");
            return null;
        }
    }

    private static string? ResolveVoiceTypeNameStatic(FormKey type) =>
        PlayRecordAccess.TryReadActiveRecords<string?>(records => records.Environment.Winner(type) is { } record ? records.Environment.Info(record).EditorId : null, out var name, ex => GD.PushWarning($"WorldAudioVoice.ResolveVoiceTypeNameStatic record read failed: {ex.Message}"))
            ? name
            : null;

    private static string? ResolvePlayerVoiceTypeStatic()
    {
        if (VoiceFiles.LivePlayerFemale is { } liveFemale)
            return liveFemale ? VoiceFiles.PlayerVoiceFemale : VoiceFiles.PlayerVoiceMale;
        return PlayRecordAccess.TryReadActiveRecords(records => VoiceFiles.PlayerVoiceType(records), out var voice, ex => GD.PushWarning($"WorldAudioVoice.ResolvePlayerVoiceTypeStatic record read failed: {ex.Message}"))
            ? voice
            : null;
    }

    public void Play(DialogueNode node) => Play(node, null);

    public bool Play(DialogueNode node, Action? completion)
    {
        SyncLoadSession();
        Stop();
        if (!Alive || _npc is null || !GodotObject.IsInstanceValid(_npc)) return false;
        if (!_clips.TryGetValue(node, out var clip) && (node.Voice is not { } wanted || (clip = LoadClip(wanted)) is null)) return false;
        var emotion = EmotionOf(node);
        _completion = completion;
        if (node.Voice?.PlayerLine == true)
        {
            PlayerLinePlayer().Stream = clip.Stream;
            _playerLine!.Play();
            if (_playerLine.Playing)
                GD.Print($"[Audio] voice playback started (player): {node.Voice?.Info}");
            if (!_playerLine.Playing) { _completion = null; return false; }
            Lips().Begin(clip.Lip, null, _playerLine, _npc, emotion);
            return true;
        }
        var player = Player();
        player.Stream = clip.Stream;
        player.Play();
        VoiceOcclusion.Attach(player, SoundOcclusionRules.ActorLiftMeters, OcclusionProfile.Default, AudioRayPriority.Tier1Critical);
        if (player.Playing)
            GD.Print($"[Audio] voice playback started (npc): {node.Voice?.Info}");
        var lips = Lips();
        if (!player.Playing) { _completion = null; return false; }
        lips.Begin(clip.Lip, player, null, _npc, emotion);
        return true;
    }

    public void BuildFace() => Lips().BuildFace(_npc);

    public bool TrySetLiveEmotion(FaceEmotionBlend emotion, out int emotionMorphCount)
    {
        if (_lips is not null && GodotObject.IsInstanceValid(_lips) && _lips.IsActive)
        {
            _lips.SetEmotion(emotion, persistOnEnd: true);
            emotionMorphCount = _lips.EmotionMorphCount;
            return true;
        }
        emotionMorphCount = 0;
        return false;
    }

    public void InvalidateFaceCache()
    {
        if (_lips is not null && GodotObject.IsInstanceValid(_lips))
            _lips.InvalidateAppliedState();
    }

    private LipSyncDriver Lips()
    {
        if (_lips is null || !GodotObject.IsInstanceValid(_lips))
        {
            _lips = new LipSyncDriver { Name = LipSyncDriver.NodeName };
            AddChild(_lips);
        }
        return _lips;
    }

    private static FaceEmotionBlend EmotionOf(DialogueNode node)
    {
        if (node.Voice is not { } voice) return FaceEmotionBlend.None;
        string infoKey = RecordKey.Format(voice.SharedInfo ?? voice.Info);
        return EmotionReader(infoKey, voice.ResponseNumber);
    }

    private static FaceEmotionBlend EmotionReader(string infoKey, int responseNumber) =>
        PlayRecordAccess.TryReadActiveRecords(records => ReadEmotion(records, infoKey, responseNumber), out var emotion, ex => GD.PushWarning($"[Voice] emotion read failed: {ex.Message}"))
            ? emotion
            : FaceEmotionBlend.None;

    private static FaceEmotionBlend ReadEmotion(RecordSource records, string infoKey, int responseNumber)
    {
        if (!RecordKey.TryParse(infoKey, out var plugin, out var local)) return FaceEmotionBlend.None;
        if (records.Winner(new FormKey(plugin, local)) is not { } record) return FaceEmotionBlend.None;
        var source = new RecordInfoEmotionSource(records, record);
        return InfoEmotionReader.Read(
            source, infoKey, responseNumber,
            (id, path, index) => IndexedField(records, record, path, index),
            (id, path) => ListField(records, record, path));
    }

    private static string? IndexedField(RecordSource records, Radicle.Interop.Record record, string path, int index)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (index <= 0) return records.GetField(record, path, 0) ?? records.GetField(record, path);
        return records.GetField(record, path, index);
    }

    private static System.Collections.Generic.IReadOnlyList<string>? ListField(RecordSource records, Radicle.Interop.Record record, string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        System.Collections.Generic.List<string>? values = null;
        for (int i = 0; i < 65535 && records.GetField(record, path, i) is { } value; i++)
            (values ??= new System.Collections.Generic.List<string>()).Add(value);
        return values;
    }

    private sealed class RecordInfoEmotionSource : IInfoEmotionSource
    {
        private readonly RecordSource _records;
        private readonly Radicle.Interop.Record _record;

        public RecordInfoEmotionSource(RecordSource records, Radicle.Interop.Record record)
        {
            _records = records;
            _record = record;
        }

        public string? Signature(string id) => _records.Info(_record).Signature;

        public string? Scalar(string id, string path) =>
            string.IsNullOrEmpty(path) ? null : _records.GetField(_record, path);

        public System.Collections.Generic.IReadOnlyList<string>? List(string id, string path) => ListField(_records, _record, path);
    }

    private bool Alive => GodotObject.IsInstanceValid(this);

    public int Stops { get; private set; }

    public bool Reserved => _completion is not null;

    public void Stop()
    {
        if (!Alive) return;
        Stops++;
        if (_lips is { } lips && GodotObject.IsInstanceValid(lips)) lips.End();
        if (_player is { } player && GodotObject.IsInstanceValid(player)) player.Stop();
        if (_playerLine is { } line && GodotObject.IsInstanceValid(line)) line.Stop();
        CompletePlayback();
    }

    public void SetPaused(bool paused)
    {
        if (!Alive) return;
        if (_player is { } player && GodotObject.IsInstanceValid(player)) player.StreamPaused = paused;
        if (_playerLine is { } line && GodotObject.IsInstanceValid(line)) line.StreamPaused = paused;
    }

    private void CompletePlayback()
    {
        var completion = _completion;
        _completion = null;
        completion?.Invoke();
    }

    public override void _ExitTree()
    {
        Stop();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            if (_player is not null && GodotObject.IsInstanceValid(_player))
                _player.Finished -= CompletePlayback;
            if (_playerLine is not null && GodotObject.IsInstanceValid(_playerLine))
                _playerLine.Finished -= CompletePlayback;
        }
        base._Notification(what);
    }

    public void Reset()
    {
        SyncLoadSession();
        Stop();
        _clips.Clear();
    }

    private void SyncLoadSession()
    {
        if (!_session.Changed()) return;
        _clips.Clear();
        _playerVoiceType = null;
        _playerVoiceResolved = false;
        Stop();
    }

    private VoiceClip? LoadClip(VoiceRef voice)
    {
        try
        {
            string? voiceType = voice.PlayerLine ? PlayerVoiceType() : voice.VoiceType is { } type ? VoiceTypeName(type) : null;
            var candidates = VoiceFiles.Candidates(voice, voiceType);
            var clip = GameAudio.LoadVoice(candidates);
            if (clip is null && GameLoader.ActiveRecords is not null) GD.Print($"[Voice] {voice.Info}: no voice file among {string.Join(", ", candidates)}.");
            return clip;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Voice] {voice.Info}: {e.Message}");
            return null;
        }
    }

    private string? VoiceTypeName(FormKey type)
    {
        int sessionId = GameLoader.SessionId;
        return _voiceTypes.GetOrResolve(sessionId, type, () => GameLoader.SessionId, () =>
            PlayRecordAccess.TryReadActiveRecords<string?>(records => records.Environment.Winner(type) is { } record ? records.Environment.Info(record).EditorId : null, out var name, ex => GD.PushWarning($"WorldAudioVoice.VoiceTypeName record read failed: {ex.Message}"))
                ? (true, name)
                : (false, null));
    }

    private string? PlayerVoiceType()
    {
        SyncLoadSession();
        if (VoiceFiles.LivePlayerFemale is { } liveFemale)
            return liveFemale ? VoiceFiles.PlayerVoiceFemale : VoiceFiles.PlayerVoiceMale;
        if (_playerVoiceResolved) return _playerVoiceType;
        int sessionId = GameLoader.SessionId;
        if (!PlayRecordAccess.TryReadActiveRecords<string?>(records => VoiceFiles.PlayerVoiceType(records), out var voiceType, ex => GD.PushWarning($"WorldAudioVoice.PlayerVoiceType record read failed: {ex.Message}"))) return null;
        if (GameLoader.SessionId == sessionId)
        {
            _playerVoiceType = voiceType;
            _playerVoiceResolved = true;
        }
        return voiceType;
    }

    private AudioStreamPlayer PlayerLinePlayer()
    {
        if (_playerLine is { } existing && GodotObject.IsInstanceValid(existing)) return existing;
        _playerLine = new AudioStreamPlayer
        {
            Name = "PlayerVoice",
            Bus = MixBuses.ForClass(AudioSpatialClass.NonDiegeticVoice2D),
            ProcessMode = ProcessModeEnum.Always,
        };
        _playerLine.Finished += CompletePlayback;
        AddChild(_playerLine);
        return _playerLine;
    }

    private AudioStreamPlayer3D Player()
    {
        if (_player is { } existing && GodotObject.IsInstanceValid(existing)) return existing;
        _player = new AudioStreamPlayer3D
        {
            Name = "Voice",
            Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld, isVoice: true),
            ProcessMode = ProcessModeEnum.Always,
        };
        _player.Finished += CompletePlayback;
        var skeleton = FindSkeleton(_npc!);
        if (skeleton is not null && OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.TryFindHeadBone(skeleton, out _, out var headBoneName))
        {
            var attachment = new BoneAttachment3D { Name = "VoiceHead", BoneName = headBoneName };
            skeleton.AddChild(attachment);
            attachment.AddChild(_player);
        }
        else
        {
            _npc!.AddChild(_player);
            _player.Position = new Vector3(0, FallbackHeadHeight, 0);
        }
        VoiceOcclusion.Attach(_player, SoundOcclusionRules.ActorLiftMeters, OcclusionProfile.Default, AudioRayPriority.Tier1Critical);
        return _player;
    }

    private static Skeleton3D? FindSkeleton(Node node)
    {
        if (!GodotObject.IsInstanceValid(node)) return null;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Skeleton3D skeleton) return skeleton;
            if (FindSkeleton(child) is { } nested) return nested;
        }
        return null;
    }
}
