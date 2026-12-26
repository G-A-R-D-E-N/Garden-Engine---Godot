using System;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.MainMenu;

namespace OpenCommonwealth;

internal static class PapyrusRecordBinder
{
    internal static string? LoadedPlayerRefKey() => GameLoader.HasLoadOrder ? PlayerIdentity.PlayerRefKey : null;

    internal static string? ReferenceBaseObject(string refKey)
    {
        if (!GameLoader.TryParseKey(refKey, out var key)) return null;
        return PlayRecordAccess.TryReadRecords(records => records.Winner(key) is { } placed && records.Environment.PlacedReference(placed).Base is { } baseKey
            ? RecordKey.Format(baseKey) : null, out var baseObject, ex => GD.PushWarning($"PapyrusRecordBinder.ReferenceBaseObject record read failed: {ex.Message}")) ? baseObject : null;
    }

    internal static string? PlayerBaseObject() =>
        PlayRecordAccess.TryReadRecords(records => PlayerOwnership.PlayerBaseKey(records) is { } player ? RecordKey.Format(player) : null,
            out var baseObject, ex => GD.PushWarning($"PapyrusRecordBinder.PlayerBaseObject record read failed: {ex.Message}")) ? baseObject : null;

    internal static string? FormType(string form, Func<string, (string Key, string? Signature)?> resolve) =>
        resolve(form)?.Signature is { } signature ? FormScriptTypes.For(signature) : null;

    internal static string ResolveActorValueKey(string statId) =>
        PlayRecordAccess.TryReadActiveRecords<string>(records => ActorValues.KeyFor(records, statId),
            out var key, ex => GD.PushWarning($"[Papyrus] the AVIF lookup for {statId} failed ({ex.Message}); the S.P.E.C.I.A.L. stat is committed under its editor id"))
            ? key : EngineHardcodedActorValues.KeyOf(statId) ?? statId;

    internal static bool IsPluginInstalledFromLoadOrder(string name) =>
        GameLoader.HasLoadOrder
            ? GameLoader.PluginPaths.Any(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase))
            : throw new InvalidOperationException("Game.IsPluginInstalled: no load order is loaded");

    internal static void QueueScriptSave(bool automatic)
    {
        Callable.From(() =>
        {
            if (!SaveRoute.Current.Active) return;
            if (automatic)
            {
                AutosaveCellResetHost.RequestScriptAutosave(GameSaveService.DefaultDirectory, SaveRoute.Current.Autosave);
            }
            else if (EngineSettingDefaults.Whole("bAllowScriptedForceSave:SaveGame") != 0)
            {
                var player = (Godot.Engine.GetMainLoop() as SceneTree)?.GetFirstNodeInGroup("player") as Node3D;
                var source = new DiskSaveSource(ActivePlayCell.PauseSaveDirectory(player));
                if (!new NamedSaveWriter(source, SaveRoute.Current.Save).SaveNew().Ok)
                    GD.PushWarning($"[Papyrus] Game.RequestSave could not save the current session: {SaveRoute.Current.LastRefusal ?? "no save route"}");
            }
        }).CallDeferred();
    }

    internal static void QueueBedSave()
    {
        var save = SaveRoute.Current.DeferredBedSave("bed");
        Callable.From(() =>
        {
            if (!save())
                GD.PushWarning($"[Papyrus] bed save could not save the current session: {SaveRoute.Current.LastRefusal ?? "no save route"}");
        }).CallDeferred();
    }

    internal static string? AllocateInputLayerId() => PlayerControlLock.Current.AllocateLayerId();

    internal static void SetCamSwitch(string layer, bool enabled) =>
        PlayerControlLock.Current.SetFlag(layer, PlayerControlMask.CamSwitch, enabled);

    internal static ObjectStateHostCallbacks CreateObjectStateCallbacks(ScriptedDoorLocks doorLocks) => new()
    {
        IsLocked = doorLocks.IsLocked,
        IsLockBroken = ContainerLedger.Current.IsLockBroken,
        GetLockLevel = refKey => UiRecordSources.Current() is { } sources
            ? new RadicleLockFacts(sources.Records, _ => false).Level(refKey)
                ?? throw new InvalidOperationException($"GetLockLevel: no readable reference {refKey}")
            : throw new InvalidOperationException("GetLockLevel: no record source is loaded"),
        SetLocked = (refKey, locked, asOwner) =>
        {
            doorLocks.SetLocked(refKey, locked);
            GD.Print($"[Door] scripted {(locked ? "lock" : "unlock")} {refKey}{(asOwner ? " as owner" : "")}");
        },
    };
}
