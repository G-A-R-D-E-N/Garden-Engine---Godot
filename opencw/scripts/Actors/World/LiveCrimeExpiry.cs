using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

/* Requires: main thread only. */
internal static class LiveCrimeExpiry
{
    public static void Tick(string playerRefKey)
    {
        var ledger = CrimeLedger.Current;
        long removed = 0;
        foreach (var crime in ledger.Expire())
        {
            removed += crime.Gold;
            if (crime.Faction is { } faction && ledger.IsEnemy(faction)) continue;
            if (ActorRegistry.Find(crime.Owner)?.Node is { } victim && GodotObject.IsInstanceValid(victim)
                && victim.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { } detection && detection.AggroTarget == playerRefKey)
                detection.ClearAggro();
        }
        if (removed > 0 && GameText.Of("sRemoveCrimeGold", "") is { Length: > 0 } text)
            GameUI.Current?.Hud?.Toasts.Post(text.Contains("%d") ? text.Replace("%d", removed.ToString()) : $"{removed} {text}", ToastKind.Info);
    }
}
