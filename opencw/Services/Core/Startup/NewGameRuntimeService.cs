using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.MainMenu;

namespace OpenCommonwealth.Services;

public static class NewGameRuntimeService
{
    private const string OpeningWorldspace = "SanctuaryHillsWorld";
    private static readonly NewGameSpawn OpeningSpawn = new(-80302.86f, 90827.945f, 7856f, 2.5376022f);
    private const string OpeningSpawnMarker = "0A7D33:Fallout4.esm";

    public static IBinkVideoDecoderFactory BinkDecoderFactory { get; set; } = new RadicleBinkVideoDecoderFactory();

    public static INewGameTargetResolver TargetResolver { get; set; } = new DefaultNewGameTargetResolver();

    public static NewGameStartTarget ResolveStartTarget() => TargetResolver.Resolve();

    public static string ResolveLoadScene(string? location, string fallbackScene, string? hostScene = null) =>
        hostScene == "PrewarSanctuary" || location == "PrewarSanctuary" ? ResolveWorldspaceHostScene(OpeningWorldspace) : fallbackScene;

    private static string ResolveWorldspaceHostScene(string worldspaceName) =>
        string.Equals(worldspaceName, OpeningWorldspace, StringComparison.OrdinalIgnoreCase)
            ? "res://scenes/play/sanctuary_prewar.tscn"
            : "res://scenes/play/play_cell.tscn";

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
                catch
                {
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
            null,
            static reason => GD.PushWarning($"[IntroVideo] intro not played: {reason}"));
    }

    private static void NoopRetirement()
    {
    }

    private sealed class DefaultNewGameTargetResolver : INewGameTargetResolver
    {
        public NewGameStartTarget Resolve()
        {
            var openingQuest = RadicleQuestStartup.OpeningQuests.FirstOrDefault() ?? string.Empty;
            var scenePath = ResolveWorldspaceHostScene(OpeningWorldspace);
            return new NewGameStartTarget(scenePath, OpeningWorldspace, openingQuest, OpeningSpawn, OpeningSpawnMarker);
        }

    }
}
