using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;
using OpenCommonwealth.Net.Session;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Lockpick;

namespace OpenCommonwealth;

public static class LockpickLauncher
{
    private sealed class PerkLockpickSweetSpot : ILockpickSweetSpot
    {
        private readonly RadicleBarterPerks _perks;

        public PerkLockpickSweetSpot(RadicleBarterPerks perks) => _perks = perks;

        public double Adjust(string lockId, double value)
        {
            var scale = PlayerPerkValues.Apply(_perks, PlayerPerkValues.LockpickSweetSpot, 1.0);
            return double.IsFinite(scale) && scale > 0 ? value * scale : value;
        }
    }

    internal static double ResolveLockpickSkill(IActorStateService? actors, string? avKey, double? recordBase)
    {
        if (actors is not null && !string.IsNullOrWhiteSpace(avKey)
            && actors.TryGetActorValue(PlayerIdentity.PlayerRefKey, avKey, out var entry)
            && double.IsFinite(entry.CurrentValue))
            return Math.Clamp(entry.CurrentValue, 0.0, 100.0);
        return recordBase is { } fallback && double.IsFinite(fallback) ? Math.Clamp(fallback, 0.0, 100.0) : 0.0;
    }

    private static double LockpickSkill()
    {
        var node = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        var actors = ScriptRuntimeAccess.Of(node)?.Session?.Services?.ActorState;
        var playerBase = node?.GetMeta("fo4_base_form_key", "").AsString() ?? "";
        if (!PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var avKey = ActorValues.KeyFor(records, "Lockpicking");
            double? recordBase = PlayRecordAccess.TryParseFormKey(playerBase, out var key)
                ? ActorValues.RecordBase(records, key, "Lockpicking")
                : null;
            return ResolveLockpickSkill(actors, avKey, recordBase);
        }, out var value, ex => GD.PushWarning($"[Lockpick] player Lockpicking read failed: {ex.Message}")))
            return 0.0;
        return value;
    }

    public static Func<RadicleBarterPerks, double>? StartingAngleFractionPerk { get; set; }

    public static Func<RadicleBarterPerks, double>? KeyRewardChancePerk { get; set; }

    internal static bool HasMasterKey(IRecordReader records, PlayerItems items) =>
        HasMasterKey(DefaultObjectMasterKey, records, items);

    internal static bool HasMasterKey(Func<string, string?> defaultObjectLookup, IRecordReader? records, PlayerItems items)
    {
        if (defaultObjectLookup(BobbyPinSessions.MasterKeyDefaultObjectUse) is { Length: > 0 } fromManager
            && items.CountOf(fromManager) > 0)
            return true;
        if (records is not null
            && records.FindEditorId(BobbyPinSessions.MasterKeyDefaultObject, BobbyPinSessions.DefaultObjectSignature) is { } dfob
            && RecordRows.Link(records, dfob, BobbyPinSessions.DefaultObjectLinkPath) is { Length: > 0 } fromDefaultObject
            && items.CountOf(fromDefaultObject) > 0)
            return true;
        return false;
    }

    private static string? DefaultObjectMasterKey(string use)
    {
        if (GameLoader.ActiveRecords is not { } active || !LoadSession.IsCurrent(active.Environment))
            return null;
        var managers = active.WinnersOf("DOBJ");
        for (var i = 0; i < managers.Count; i++)
        {
            if (active.Environment.DefaultObjectManager(managers[i])?.Find(use) is { } found)
                return RecordKey.Format(found);
        }
        return null;
    }

    public static LockpickStartResult Start(string refKey, Action<bool> finished)
    {
        var ui = GameUI.Current;
        var sources = UiRecordSources.Current();
        if (ui is null || sources is null) return LockpickStartResult.Failed;
        var activeNet = NetSessionController.Active is { IsNetworked: true } netSession ? netSession : null;
        var localId = activeNet?.Client is { LocalPlayerId.IsValid: true } c ? c.LocalPlayerId : PlayerId.Primary;
        if (activeNet is not null
            && !activeNet.InteractionLocks.TryAcquire(refKey, WorldInteractionLockKind.Lockpick, localId, Time.GetTicksMsec() / 1000.0, out _))
        {
            ui.Hud.Toasts.Post("Another player is currently picking this lock.", ToastKind.Info);
            return LockpickStartResult.Refused;
        }
        LockpickMenuModel? model;
        string reason;
        LockpickGmstSettings gmst;
        LockLevel level = LockLevel.Novice;
        double keyRewardChance = 0.0;
        string? lockKeyItem = null;
        using (LoadSession.Hold())
        {
            var pinKey = sources.Records.FindEditorId(BobbyPinSessions.EditorId, BobbyPinSessions.Signature);
            IPinStock? pins = pinKey is null ? null : new PlayerPinStock(PlayerItems.Current, pinKey);
            Func<bool> hasMasterKey = () => HasMasterKey(sources.Records, PlayerItems.Current);
            gmst = LockpickGmstSettings.Read(sources.Records);
            var perks = new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty,
                new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => sources.Records, keywords: () => EngineLiveState.Store.Keywords));
            var tuning = sources.LockpickTuning();
            var tiers = new EntryPointPerkTiers(perks, sources.Records);
            var playerSkill = LockpickSkill();
            var startFraction = StartingAngleFractionPerk?.Invoke(perks) ?? 0.0;
            keyRewardChance = KeyRewardChancePerk?.Invoke(perks) ?? 0.0;
            if (sources.Records.Lock(refKey) is { HasLockData: true, Key: { } keyForm })
                lockKeyItem = RecordKey.Format(keyForm);
            var sessions = new BobbyPinSessions(new BobbyPinSessionsConfig(pins, new PerkLockpickSweetSpot(perks), tuning,
                new BobbyPinSessionSkillSources(_ => playerSkill, gmst),
                () => PlayerPerkValues.Apply(perks, PlayerPerkValues.LockpickUnbreakable, 0) >= 1,
                hasMasterKey,
                gmst.BrokenPinSweetSpotBonus(sources.Records),
                _ => startFraction));
            var rules = new RecordLockpickRules(sources.Records, sessions, perks: tiers, playerKey: PlayerIdentity.PlayerRefKey,
                kind: new RadicleLockFacts(sources.Records, static _ => false).Lock,
                isBroken: ContainerLedger.Current.IsLockBroken);
            model = LockpickMenuModel.TryOpen(rules, refKey, out reason);
            if (model is not null) level = model.View.Level;
        }
        if (model is null)
        {
            activeNet?.InteractionLocks.Release(refKey, localId);
            ui.Hud.State.Toasts?.Show(reason, ToastKind.Info);
            MenuSounds.PlayEditorId(ui, "DRSLocked");
            return LockpickStartResult.Refused;
        }
        var menu = new LockpickMenu(model);
        var crimeWitnessed = false;
        model.PinBroken += _ =>
        {
            if (!NotifyCrime(refKey))
                return;
            crimeWitnessed = true;
            model.Abort();
        };
        menu.Finished += (outcome, _) =>
        {
            activeNet?.InteractionLocks.Release(refKey, localId);
            if (outcome == LockpickOutcome.Unlocked)
            {
                Services.Ui.Character.PlayerStats.Current.Add(Services.Ui.Character.PlayerStats.LocksPicked);
                OnUnlocked(refKey, level, gmst, crimeWitnessed, lockKeyItem, keyRewardChance);
                if (activeNet is not null)
                {
                    if (activeNet.IsAuthority)
                    {
                        activeNet.Server?.BroadcastMessage(new DoorStateDeltaMessage(refKey, false, false, 0), DeliveryChannel.WorldEvents);
                    }
                    else if (activeNet.IsClient)
                    {
                        activeNet.SendActivateRequest(refKey);
                    }
                }
            }
            else if (outcome == LockpickOutcome.LockBroken)
            {
                ContainerLedger.Current.MarkLockBroken(refKey);
                GameUI.Current?.Hud.Toasts.Post(GameText.Of("sLockBroken", "The lock has been broken."), ToastKind.Info);
            }
            finished(outcome == LockpickOutcome.Unlocked);
        };
        var opened = ui.OpenMenu(menu);
        if (!opened)
        {
            activeNet?.InteractionLocks.Release(refKey, localId);
        }
        return opened ? LockpickStartResult.Opened : LockpickStartResult.Failed;
    }

    private static void OnUnlocked(string refKey, LockLevel level, LockpickGmstSettings gmst, bool crimeWitnessed, string? lockKeyItem, double keyRewardChance)
    {
        var xp = gmst.XpFor(level);
        if (xp > 0) PlayerXp.Reward(xp, false);
        var witnessed = NotifyCrime(refKey) || crimeWitnessed;
        TryGrantKeyOnUnlock(lockKeyItem, keyRewardChance);
        NotifyStory(refKey, witnessed);
        NotifyPapyrus(refKey);
        CompanionPackDriver.SendAffinityEvent(GameUI.Current, CompanionAffinityStore.EventLockpick);
    }

    internal static bool TryGrantKeyOnUnlock(string? lockKeyItem, double keyRewardChance, double? roll = null)
    {
        if (string.IsNullOrWhiteSpace(lockKeyItem) || !double.IsFinite(keyRewardChance) || keyRewardChance <= 0.0)
            return false;
        var sample = roll is { } r && double.IsFinite(r) ? r : Random.Shared.NextDouble() * 100.0;
        if (sample >= Math.Clamp(keyRewardChance, 0.0, 100.0))
            return false;
        PlayerItems.Current.Add(lockKeyItem, 1);
        return true;
    }

    private static void NotifyStory(string refKey, bool crime)
    {
        if (GameUI.Current is not { } ui) return;
        PapyrusRuntime.Find(ui)?.Flow.QueueEngineStoryEvent("OnStoryPickLock", new[]
        {
            PapyrusValue.FromObject(new EngineObjectReference(PlayerIdentity.PlayerRefKey)),
            PapyrusValue.FromObject(new EngineObjectReference(refKey)),
            PapyrusValue.FromBool(crime),
        });
    }

    private static bool NotifyCrime(string refKey)
    {
        if (ReferenceEnable.Find(refKey) is not { } node || !GodotObject.IsInstanceValid(node)) return false;
        try { return TrespassHost.ReportAndCheckWitnessed(node); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PrintErr($"[Crime] lockpick report failed: {ex.Message}");
            return false;
        }
    }

    private static void NotifyPapyrus(string refKey)
    {
        if (ReferenceEnable.Find(refKey) is not { } node || !GodotObject.IsInstanceValid(node)) return;
        var runtime = ScriptRuntimeAccess.Of(node);
        if (runtime?.Session is not { } session) return;
        if (ScriptRuntimeAccess.OwnerOf?.Invoke(node, out var owner) != true) return;
        var args = new[] { PapyrusValue.FromObject(new EngineObjectReference(PlayerIdentity.PlayerRefKey)) };
        Callable.From(() =>
        {
            if (!ReferenceEquals(runtime.Session, session)) return;
            session.SendToReferenceAndAliases("OnLockPicked", owner, args);
            session.SendToReferenceAndAliases("OnUnlock", owner, new[] { PapyrusValue.FromObject(new EngineObjectReference(PlayerIdentity.PlayerRefKey)) });
        }).CallDeferred();
    }
}
