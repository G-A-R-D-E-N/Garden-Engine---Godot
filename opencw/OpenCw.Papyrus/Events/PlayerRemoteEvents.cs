using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Events;

public sealed class PlayerRemoteEvents(Func<int> difficulty, Func<bool> swimming, Action<bool>? survivalRules = null)
{
    private GameSession? _session;
    private int _difficulty;
    private bool _swimming;
    private bool _loaded;
    private int _tail;
    private readonly Queue<(int Old, int Now)> _transitions = new();

    public void GameLoaded()
    {
        _loaded = true;
        _transitions.Clear();
        _difficulty = _tail = difficulty();
    }

    public void Retire()
    {
        _session = null;
        _transitions.Clear();
    }

    public void DifficultyChanged(int now)
    {
        if (_session is null || now == _tail) return;
        _transitions.Enqueue((_tail, now));
        _tail = now;
    }

    public void Deliver(GameSession session, PapyrusOwnerId player)
    {
        var now = difficulty();
        if (!ReferenceEquals(_session, session))
        {
            var previous = _difficulty;
            (_session, _difficulty, _tail, _swimming) = (session, now, now, false);
            _transitions.Clear();
            SurvivalRulesFor(previous, now);
        }
        if (_loaded)
        {
            _loaded = false;
            survivalRules?.Invoke(now == GameDifficulty.ScriptSurvival);
            session.SendToReferenceAndAliases("OnPlayerLoadGame", player, []);
        }
        while (_transitions.Count > 0)
        {
            var (old, to) = _transitions.Dequeue();
            _difficulty = to;
            SurvivalRulesFor(old, to);
            session.SendToReferenceAndAliases("OnDifficultyChanged", player, [PapyrusValue.FromInt(old), PapyrusValue.FromInt(to)]);
        }
        if (now != _difficulty)
        {
            var old = _difficulty;
            _difficulty = _tail = now;
            SurvivalRulesFor(old, now);
            session.SendToReferenceAndAliases("OnDifficultyChanged", player, [PapyrusValue.FromInt(old), PapyrusValue.FromInt(now)]);
        }
        var wet = swimming();
        if (wet && !_swimming) session.SendToReferenceAndAliases("OnPlayerSwimming", player, []);
        _swimming = wet;
    }

    public static void UsedWorkbench(GameSession session, PapyrusOwnerId player, PapyrusOwnerId bench) =>
        session.SendToReferenceAndAliases("OnPlayerUseWorkBench", player, [PapyrusValue.FromObject(new EngineObjectReference(bench) { ScriptType = "ObjectReference" })]);

    public static void ModdedItem(GameSession session, PapyrusOwnerId player, string item, string? itemSignature, string mod) =>
        session.SendToReferenceAndAliases("OnPlayerModArmorWeapon", player, [
            PapyrusValue.FromObject(new EngineObjectReference(item) { ScriptType = FormScriptTypes.For(itemSignature ?? string.Empty) }),
            PapyrusValue.FromObject(new EngineObjectReference(mod) { ScriptType = "ObjectMod" })]);

    private void SurvivalRulesFor(int old, int now)
    {
        if (now == GameDifficulty.ScriptSurvival) survivalRules?.Invoke(true);
        else if (old == GameDifficulty.ScriptSurvival) survivalRules?.Invoke(false);
    }

    public static void Killed(GameSession session, PapyrusOwnerId killer, PapyrusOwnerId victim) =>
        session.SendToReferenceAndAliases("OnKill", killer, [PapyrusValue.FromObject(new EngineObjectReference(victim) { ScriptType = "Actor" })]);

    public static void FellLongDistance(GameSession session, PapyrusOwnerId player, float damage) =>
        session.SendToReferenceAndAliases("OnPlayerFallLongDistance", player, [PapyrusValue.FromFloat(damage)]);

    public static void EnteredVertibird(GameSession session, PapyrusOwnerId player, PapyrusOwnerId? vertibird = null) =>
        session.SendToReferenceAndAliases("OnPlayerEnterVertibird", player,
            vertibird is { } mount
                ? [PapyrusValue.FromObject(new EngineObjectReference(mount) { ScriptType = "Actor" })]
                : []);
}
