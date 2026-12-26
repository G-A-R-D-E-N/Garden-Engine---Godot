namespace OpenCommonwealth.Services.Ui.Dialogs
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

public static class OwnedBedRule
{
    public const string MessageSetting = "sNoSleepInOwnedBed";
    public const string FactionSignature = "FACT";

    // Constraint: null is a failed cell lookup, "" is a cell that has no location.
    public static string? CellLocation(Func<string?>? foundCell) => foundCell is null ? null : foundCell() ?? "";

    public static bool Exempt(bool inLocation, bool locationCleared, bool factionOwner, Func<bool> factionMemberLoaded, Func<bool> ownerActorDead) =>
        inLocation ? locationCleared : factionOwner ? !factionMemberLoaded() : ownerActorDead();

    // Constraint: a null rank is an unreadable membership and keeps the bed refused.
    public static bool MayHaveLoadedMember(IEnumerable<int?> loadedRanks) => loadedRanks.Any(rank => rank is null or >= 0);

    public static bool IsOwnerActor(string? designatedRef, string ownerBase, string actorRef, string actorBase, Func<string?, string?, bool> sameForm) =>
        designatedRef is null ? sameForm(actorBase, ownerBase) : sameForm(actorRef, designatedRef);

    public static string? Refusal(IRecordReader? reader, string? owner, bool playerAllowed)
    {
        if (string.IsNullOrWhiteSpace(owner) || playerAllowed) return null;
        return (reader is null ? null : GmstSettings.Text(reader, MessageSetting)) ?? string.Empty;
    }
}
}
