using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class LiveCapsPurse(string capsItem) : ICapsPurse
{
    public int Caps => PlayerItems.Current.CountOf(capsItem);

    public bool Take(int amount) => PlayerItems.Current.Remove(capsItem, amount);

    /* Requires: main thread; the caps item is whatever MISC the records name by the barter caps editor id, with no constant fallback. */
    public static LiveCapsPurse Resolve() =>
        PlayRecordAccess.TryReadRecords(records => records.FindEditorId(BarterPricing.CapsEditorId, "MISC") is { } caps
                ? RecordKey.Format(records.Info(caps).FormKey) : null,
            out var key, ex => GD.PushWarning($"LiveCapsPurse.Resolve record read failed: {ex.Message}")) && key is not null
            ? new LiveCapsPurse(key)
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "LiveCapsPurse.Resolve",
                "the records name no caps item", RefusalReason.MissingService);
}

internal static class LiveCrimeCustody
{
    public static bool CanPay(string faction) => CrimePayments.CanPay(CrimeLedger.Current, faction, LiveCapsPurse.Resolve());

    public static int Pay(string faction)
    {
        var settled = CrimePayments.Pay(CrimeLedger.Current, faction, LiveCapsPurse.Resolve());
        if (settled.Outcome == BountyOutcome.Insufficient)
            GD.PushWarning($"LiveCrimeCustody.Pay: {faction} not paid, {settled.Remaining} crime gold still owed");
        else if (settled.Outcome == BountyOutcome.Paid)
            GD.PushWarning($"LiveCrimeCustody.Pay: {faction} paid; removing stolen items and going to jail are not implemented");
        return settled.Paid;
    }

    public static int StolenValue(string faction, bool witnessed) => CrimeLedger.Current.StolenValue(faction, witnessed);

    public static bool AssaultAlarm(string key, bool isActor)
    {
        if (!isActor)
        {
            var factions = new RadicleActorFactions();
            return CrimeAlarm.NearestMember(CrimeLedger.Current, actor => factions.Rank(actor, key) >= 0) is { } member && AssaultAlarm(member, true);
        }
        if (LiveFactionOwner.IsPlayer(key) || ActorRegistry.Find(key) is not { } found || !GodotObject.IsInstanceValid(found.Node)
            || !found.Node.IsInsideTree() || !NpcPuppetMeta.IsEnabled(found.Node) || ActorDetection.IsDead(found)) return false;
        LiveCrimeAlarms.Engage(key, PlayerIdentity.PlayerRefKey);
        return RadicleCrimeFactions.FactionOfKey(key) is { } faction
            && LiveCrimeAlarms.Alarm(CrimeLedger.Current, faction, PlayerIdentity.PlayerRefKey).AlarmedRefs.Count > 0;
    }
}
