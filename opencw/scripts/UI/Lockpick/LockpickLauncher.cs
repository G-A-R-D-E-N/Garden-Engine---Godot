using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Lockpick;

namespace OpenCommonwealth;

public static class LockpickLauncher
{
    private sealed class PerkTierGate : IPerkTierGate
    {
        private readonly IRecordReader _reader;

        public PerkTierGate(IRecordReader reader) => _reader = reader;

        public int LocksmithRank(string playerKey) => DevicePerkGates.RankOf(_reader, DevicePerkGates.LocksmithPerks, PlayerPerks.Current.RankOf);

        public int HackerRank(string playerKey) => DevicePerkGates.RankOf(_reader, DevicePerkGates.HackerPerks, PlayerPerks.Current.RankOf);
    }

    private static readonly string[] LocksmithEditorIds = DevicePerkGates.LocksmithPerks;

    private sealed class PerkLockpickSweetSpot : ILockpickSweetSpot
    {
        private readonly RadicleBarterPerks _perks;

        public PerkLockpickSweetSpot(RadicleBarterPerks perks) => _perks = perks;

        public double Adjust(string lockId, double value) => PlayerPerkValues.Apply(_perks, PlayerPerkValues.LockpickSweetSpot, value);
    }

    private static double LockpickSkill(IRecordReader reader) =>
        DevicePerkGates.RankOf(reader, LocksmithEditorIds, PlayerPerks.Current.RankOf);

    public static bool Start(string refKey, Action<bool> finished)
    {
        var ui = GameUI.Current;
        var sources = UiRecordSources.Current();
        if (ui is null || sources is null) return false;
        LockpickMenuModel? model;
        string reason;
        LockpickGmstSettings gmst;
        LockLevel level = LockLevel.Novice;
        using (LoadSession.Hold())
        {
            var pinKey = sources.Records.FindEditorId(BobbyPinSessions.EditorId, BobbyPinSessions.Signature);
            IPinStock? pins = pinKey is null ? null : new PlayerPinStock(PlayerItems.Current, pinKey);
            gmst = LockpickGmstSettings.Read(sources.Records);
            var perks = new RadicleBarterPerks(LoadSession.Records, PlayerPerks.Current, string.Empty,
                new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => sources.Records, keywords: () => EngineLiveState.Store.Keywords));
            var tuning = sources.LockpickTuning();
            var sessions = new BobbyPinSessions(new BobbyPinSessionsConfig(pins, new PerkLockpickSweetSpot(perks), tuning,
                new BobbyPinSessionSkillSources(_ => LockpickSkill(sources.Records), gmst),
                () => PlayerPerkValues.Apply(perks, PlayerPerkValues.LockpickUnbreakable, 0) >= 1));
            var rules = new RecordLockpickRules(sources.Records, sessions, perks: new PerkTierGate(sources.Records), playerKey: PlayerIdentity.PlayerRefKey);
            model = LockpickMenuModel.TryOpen(rules, refKey, out reason);
            if (model is not null) level = model.View.Level;
        }
        if (model is null) return ui.OpenMessage(reason, new[] { ("OK", 0) }, _ => { });
        var menu = new LockpickMenu(model);
        menu.Finished += (outcome, _) =>
        {
            if (outcome == LockpickOutcome.Unlocked)
            {
                Services.Ui.Character.PlayerStats.Current.Add(Services.Ui.Character.PlayerStats.LocksPicked);
                OnUnlocked(refKey, level, gmst);
            }
            finished(outcome == LockpickOutcome.Unlocked);
        };
        return ui.OpenMenu(menu);
    }

    private static void OnUnlocked(string refKey, LockLevel level, LockpickGmstSettings gmst)
    {
        var xp = gmst.XpFor(level);
        if (xp > 0) PlayerXp.Reward(xp, true);
        NotifyCrime(refKey);
        NotifyStory(refKey);
        NotifyPapyrus(refKey);
    }

    private static void NotifyStory(string refKey)
    {
        if (GameUI.Current is not { } ui) return;
        PapyrusRuntime.Find(ui)?.Flow.QueueEngineStoryEvent("OnStoryPickLock", new[]
        {
            PapyrusValue.FromObject(new EngineObjectReference(PlayerIdentity.PlayerRefKey)),
            PapyrusValue.FromObject(new EngineObjectReference(refKey)),
        });
    }

    private static void NotifyCrime(string refKey)
    {
        if (ReferenceEnable.Find(refKey) is not { } node || !GodotObject.IsInstanceValid(node)) return;
        try { TrespassHost.Report(node); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PrintErr($"[Crime] lockpick report failed: {ex.Message}"); }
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
