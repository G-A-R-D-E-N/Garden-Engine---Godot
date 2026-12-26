using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Dialogs;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public static class VoiceFiles
{
    private const uint LocalIdMask = 0x00FFFFFF;

    public const string PlayerVoiceMale = "PlayerVoiceMale01";

    public const string PlayerVoiceFemale = "PlayerVoiceFemale01";

    public static bool? LivePlayerFemale { get; set; }

    private static readonly ConcurrentDictionary<string, byte> LoggedCandidateFailures = new();

    public static string PlayerVoiceType(string? recordVoiceType, bool female)
    {
        if (!string.IsNullOrWhiteSpace(recordVoiceType))
        {
            return recordVoiceType;
        }
        return female ? PlayerVoiceFemale : PlayerVoiceMale;
    }

    public static string PlayerVoiceType(RecordSource records)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (LivePlayerFemale is { } liveFemale)
        {
            return liveFemale ? PlayerVoiceFemale : PlayerVoiceMale;
        }
        if (records.FindEditorId(PlayerIdentity.BaseEditorId, PlayerIdentity.BaseSignature) is not { } record)
        {
            return PlayerVoiceType(null, false);
        }
        var fromRecord = records.Link(record, "NPC_\\Voice") is { } voiceType
            ? records.Info(voiceType).EditorId
            : null;
        return PlayerVoiceType(fromRecord, records.Environment.NpcVisual(record, 1, 0).Female);
    }

    public static IReadOnlyList<string> Candidates(VoiceRef voice, string? voiceTypeEditorId)
    {
        var paths = new List<string>(2);
        if (voice.ResponseNumber < 1 || string.IsNullOrWhiteSpace(voiceTypeEditorId))
        {
            return paths;
        }
        if (voice.SharedInfo is { } shared)
        {
            Add(paths, shared, voiceTypeEditorId, voice.ResponseNumber);
        }
        Add(paths, voice.Info, voiceTypeEditorId, voice.ResponseNumber);
        return paths;
    }

    private static void Add(List<string> paths, FormKey info, string voiceType, int responseNumber)
    {
        try
        {
            paths.Add(SoundPaths.FormatVoicePath(info.Plugin, voiceType, info.LocalId & LocalIdMask, (uint)responseNumber));
        }
        catch (RadicleException ex)
        {
            if (LoggedCandidateFailures.Count < 256 && LoggedCandidateFailures.TryAdd(ex.Message, 0))
            {
                Console.Error.WriteLine($"voice candidate {info} dropped: {ex.Message}");
            }
        }
    }
}
