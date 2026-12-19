using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services;

public static class NewGameRuntimeService
{
    public static IBinkVideoDecoderFactory BinkDecoderFactory { get; set; } = new RadicleBinkVideoDecoderFactory();

    public static INewGameTargetResolver TargetResolver { get; set; } = new DefaultNewGameTargetResolver();

    public static NewGameStartTarget ResolveStartTarget() => TargetResolver.Resolve();

    public static string ResolveLoadScene(string? location, string fallbackScene, string? hostScene = null) =>
        RoutesToNewGameScene(hostScene) ? NewGameConfig.Current.Scene
        : RoutesToWorldPlayScene(hostScene) ? WorldPlayScenePath
        : RoutesToPlayCellScene(hostScene) ? PlayCellScenePath
        : fallbackScene;

    public static bool RoutesToNewGameScene(string? hostScene) =>
        MatchesHostScene(hostScene, NewGameSceneHostName);

    public static bool RoutesToWorldPlayScene(string? hostScene) =>
        MatchesHostScene(hostScene, WorldPlaySceneHostName);

    public static bool RoutesToPlayCellScene(string? hostScene) =>
        MatchesHostScene(hostScene, PlayCellSceneHostName);

    private static bool MatchesHostScene(string? hostScene, string expected) =>
        !string.IsNullOrWhiteSpace(hostScene)
        && string.Equals(hostScene.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    public const string NewGameSceneHostName = "PrewarSanctuary";
    public const string WorldPlaySceneHostName = "WorldPlayMain";
    public const string WorldPlayScenePath = "res://scenes/play/world_play.tscn";
    public const string PlayCellSceneHostName = "PlayCellMain";
    public const string PlayCellScenePath = "res://scenes/play/play_cell.tscn";

    public static NewGameStartTarget ResolveStartTarget(IRecordReader? reader)
    {
        var start = NewGameConfig.Current;
        var quest = RadicleQuestStartup.ResolveOpeningQuest(reader);
        var marker = quest is not null ? RadicleQuestStartup.DiscoveredStartMarkerFromReader(reader, quest) : null;
        if (quest is null)
            DebugLog.Warn("NewGameRuntimeService", "no opening quest resolved from the loaded records");
        var resolved = start.WithDiscoveredQuest(quest, marker);
        var worldspace = ResolveWorldspace(reader, resolved.Worldspace) ?? resolved.Worldspace;
        return new NewGameStartTarget(resolved.Scene, worldspace, resolved.StartingQuest,
            new NewGameSpawn(resolved.X, resolved.Y, resolved.Z, resolved.Heading), resolved.SpawnMarker);
    }

    private static string? ResolveWorldspace(IRecordReader? reader, string worldspace)
    {
        if (reader is null || string.IsNullOrWhiteSpace(worldspace)) return null;
        var found = reader.FindEditorId(worldspace, "WRLD") ?? reader.FindEditorId(worldspace);
        return found is not null && reader.Signature(found) == "WRLD" ? worldspace : null;
    }

    public static BinkMediaPaths LocateIntroMedia(string? cacheRootAbs = null, Func<string?>? fallout4Root = null) =>
        LocateVideoMedia(BinkMediaLocator.IntroRelativePath, cacheRootAbs, fallout4Root);

    public static BinkMediaPaths LocateMainMenuLoopMedia(string? cacheRootAbs = null, Func<string?>? fallout4Root = null) =>
        LocateVideoMedia(BinkMediaLocator.MainMenuLoopRelativePath, cacheRootAbs, fallout4Root);

    public static BinkMediaPaths LocateScriptVideo(string? fileName)
    {
        var relativePath = BinkMediaLocator.ScriptVideoRelativePath(fileName);
        return relativePath is null ? new BinkMediaPaths(null, null) : LocateVideoMedia(relativePath);
    }

    private static BinkMediaPaths LocateVideoMedia(string relativeVideoPath, string? cacheRootAbs = null, Func<string?>? fallout4Root = null)
    {
        var roots = new List<string>();
        foreach (var root in GameLoader.DataRoots)
        {
            if (!string.IsNullOrWhiteSpace(root))
                roots.Add(root);
        }

        if (roots.Count == 0)
        {
            var resolvedCache = cacheRootAbs ?? ProjectSettings.GlobalizePath(AssetCachePaths.Root);
            if (ConvertSourceFile.Read(resolvedCache) is { } source)
            {
                try
                {
                    foreach (var root in source.DataRoots())
                    {
                        if (!string.IsNullOrWhiteSpace(root))
                            roots.Add(root);
                    }
                }
                catch (Exception ex)
                {
                    DebugLog.Warn("NewGameRuntimeService", "convert source data roots could not be read", ex.Message);
                }
            }
        }

        var installRoot = (fallout4Root ?? ToolPaths.Fallout4Root)();
        return BinkMediaLocator.Locate(relativeVideoPath, roots, installRoot);
    }

    public static NewGameRuntimeController CreateController(
        Node host,
        Func<NewGameStartTarget, bool> launchScene,
        INewGameReset saves,
        Action<NewGameIntroRequest, Action>? playIntro = null,
        Action? retirePreviousSession = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(launchScene);
        ArgumentNullException.ThrowIfNull(saves);

        return new NewGameRuntimeController(
            () => LocateIntroMedia(),
            BinkDecoderFactory,
            TargetResolver,
            retirePreviousSession ?? NoopRetirement,
            saves.ResetWorldForNewGame,
            launchScene,
            playIntro,
            static reason => GD.PushWarning($"[IntroVideo] intro not played: {reason}"));
    }

    private static void NoopRetirement()
    {
    }

    private sealed class DefaultNewGameTargetResolver : INewGameTargetResolver
    {
        public NewGameStartTarget Resolve()
        {
            var env = GameLoader.Environment;
            if (env is null) return NewGameRuntimeService.ResolveStartTarget(null);
            var reader = new RadicleRecordReader(env, GameLoader.RadicleStrings);
            return NewGameRuntimeService.ResolveStartTarget(reader);
        }
    }
}
