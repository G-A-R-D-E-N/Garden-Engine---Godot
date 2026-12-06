using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class ActorRuntimeHostBridge
{
    [ModuleInitializer]
    internal static void Install()
    {
        ActorProgressionPort.RecordReaderOverride = static () => UiRecordSources.Current()?.Records;
        NpcCombatRuntimePort.SceneBoundOverride = static (node, refKey) =>
            PapyrusRuntime.Find(node)?.SceneHost?.Overrides.Of(refKey) != null;
        PackageHostPort.PlayerBodySexOverride = PlayerController.CaptureBodySex;
        NpcDialoguePort.Host ??= new GodotNpcDialogueHost();
        SettlerWorkshopPort.Host ??= new GodotSettlerWorkshopHost();
    }

    private sealed class GodotNpcDialogueContext(GameSession? session, SceneRuntime? scenes) : INpcDialogueContext
    {
        public object? SessionToken => session;

        public IQuestState? LiveQuests => session is null ? null : SessionQuestState.From(session);

        public IQuestState? CaptureFrozenQuests() => session is null ? null : new FrozenQuestState(session.QuestStages.Capture());

        public IDialogueEffects? StageEffects(string refKey) => session is null ? null : QuestStageEffects.For(session, refKey);

        public ISceneStarter? SceneStarter() => scenes is null ? null : new SceneRuntimeStarter(scenes);
    }

    private sealed class GodotNpcDialogueHost : INpcDialogueHost
    {
        public double CurrentClockHour() => EnvironmentController.Active?.Clock.HourOfDay ?? 12.0;

        public bool HasUi => GameUI.Current is not null;

        public void PostSubtitle(string line, string speakerName, double seconds) =>
            GameUI.Current?.Hud.Subtitles.Post(line, speakerName, seconds);

        public bool OpenDialogue(DialogueSession session, Action<DialogueOutcome> onEnded) =>
            GameUI.Current?.OpenDialogue(session, onEnded) is not null;

        public bool OpenBarter(string refKey, string baseKey, string chestKey, string? capsId) =>
            BarterLauncher.Open(refKey, baseKey, chestKey, capsId);

        public void PrimeAliases() => UiRuntimeHost.PrimeAliasBindings();

        public Task WarmAliasesAsync() => UiRuntimeHost.WarmAliasBindingsAsync();

        public bool? CheckAliasRef(string quest, uint alias, string refKey, string? baseKey, Func<string, bool> isRunning) =>
            UiRuntimeHost.CheckAliasRef(quest, alias, refKey, baseKey, isRunning);

        public INpcDialogueContext? CaptureContext(Node3D reference)
        {
            var runtime = PapyrusRuntime.Find(reference);
            return runtime is null ? null : new GodotNpcDialogueContext(runtime.Session, runtime.Scenes);
        }
    }

    private sealed class GodotSettlerWorkshopHost : ISettlerWorkshopHost
    {
        public IRecordReader? CurrentUiRecords() => UiRecordSources.Current()?.Records;

        public void PostInfoToast(string text) => GameUI.Current?.Hud.Toasts.Post(text, ToastKind.Info);

        public bool? OpenMessageBox(IReadOnlyList<(string Label, int Id)> choices, Action<int> onChosen)
        {
            if (GameUI.Current?.MessageBox is not { } box) return false;
            if (box.IsOpen) return null;
            return box.Open("", choices, onChosen);
        }

        public bool InSameWorkshopArea(SceneTree tree, Godot.Vector3 first, Godot.Vector3 second) =>
            WorkshopBenches.InSameArea(tree, first, second);

        public bool InWorkshopArea(SceneTree tree, Godot.Vector3 position) =>
            WorkshopBenches.InSameArea(tree, position);

        public Func<Godot.Vector3, bool> WorkshopAreaOf(Node3D bench) =>
            WorkshopBenches.AreaOf(bench);

        public string BuiltObjectGroup => BuiltObjectSpawner.BuiltGroup;

        public CommandTarget? ReadWorkshopObject(ActivationTarget target) =>
            WorkshopObjectRecords.Of(target);
    }
}
