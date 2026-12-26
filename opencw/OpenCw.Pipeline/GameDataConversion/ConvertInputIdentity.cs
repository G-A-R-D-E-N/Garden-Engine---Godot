using OpenCommonwealth.Services.Compression;
using OpenCommonwealth.Services.GameDataConversion.Cells;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class ConvertInputIdentity
{
    public static Dictionary<ConvertStage, StageState> Apply(IReadOnlyDictionary<ConvertStage, StageState> probed, string root,
        ConvertExpectation expected, IReadOnlyList<string>? iniArchives, bool checkCells, Action<string> warn,
        string? projectDir = null)
    {
        var states = new Dictionary<ConvertStage, StageState>(probed);
        foreach (var stage in new[] { ConvertStage.Cells, ConvertStage.Audio, ConvertStage.Hkx, ConvertStage.Ba2 })
        {
            if (stage == ConvertStage.Cells && !checkCells)
                continue;
            try
            {
                if (Changed(stage, root, expected, iniArchives, projectDir))
                    states[stage] = states[stage] with { Complete = false };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warn($"{stage} input stamp unreadable: {ex.Message}");
                states[stage] = states[stage] with { Complete = false };
            }
        }
        return states;
    }

    public static bool Changed(ConvertStage stage, string root, ConvertExpectation expected, IReadOnlyList<string>? iniArchives,
        string? projectDir = null) =>
        stage switch
        {
            ConvertStage.Cells => CellStageOrchestrator.NavVersionChanged(root)
                || (iniArchives is not null && CellStageOrchestrator.ArchiveListChanged(root, iniArchives))
                || CellStageOrchestrator.LacksFixtureShells(root, projectDir),
            ConvertStage.Audio => AudioChanged(root, expected),
            ConvertStage.Hkx => AnimationChanged(root, "hkx", expected),
            ConvertStage.Ba2 => AnimationChanged(root, "ba2", expected),
            _ => false,
        };

    private static bool AudioChanged(string root, ConvertExpectation expected)
    {
        string path = AudioCacheLayout.PackStampPath(root);
        return expected is { DataRoots: { } dataRoots, Archives: { } archives }
            && File.Exists(path)
            && !string.Equals(
                File.ReadAllText(path).Trim(),
                AudioCacheLayout.ComputePackStamp(AudioCacheLayout.ActiveCodec(), dataRoots, archives),
                StringComparison.Ordinal);
    }

    private static bool AnimationChanged(string root, string stage, ConvertExpectation expected)
    {
        if (AnimationPackPublish.HasOlderStamp(root, stage))
            return true;
        return expected is { DataRoots: { } dataRoots, Archives: { } archives }
            && File.Exists(AnimationPackPublish.InputStampPath(root, stage))
            && !AnimationPackPublish.InputStampMatches(
                root,
                stage,
                AnimationPackPublish.ComputeInputStamp(dataRoots.Reverse().ToArray(), archives.Where(File.Exists).ToArray()));
    }
}
