using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public static class CompanionAffinityLive
{
    private static CompanionAffinityFacts? _facts;
    private static int _session = int.MinValue;
    private static bool _subscribed;

    public static void Ensure()
    {
        if (_subscribed) return;
        _subscribed = true;
        ContainerLedger.Current.Affinities.Changed += OnChanged;
    }

    public static CompanionAffinityFacts? Facts(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var session = GameLoader.SessionId;
        if (_session != session)
        {
            _facts = null;
            _session = session;
        }
        _facts ??= CompanionAffinityRecords.Read(reader);
        return _facts;
    }

    internal static void ResetForTests()
    {
        _facts = null;
        _session = int.MinValue;
    }

    internal static void Record(IRecordReader reader, string refKey, string baseKey, double? previous, double value)
    {
        var book = ContainerLedger.Current.Affinities;
        if (previous is not { } prior)
        {
            book.Seed(refKey, value);
            return;
        }
        book.Seed(refKey, prior);
        if (Facts(reader) is not { } facts) return;
        Ensure();
        var change = book.Record(refKey, prior, value, facts.Thresholds, CompanionAffinityRecords.CompanionPerkOf(reader, baseKey));
        if (change is { PerkKey: { } granted } && PlayerPerks.Current.Add(granted))
            SettlerWorkshopPort.Current.PostInfoToast("Perk gained: " + (reader.Name(granted) is { Length: > 0 } name ? name : "companion perk"));
    }

    private static void OnChanged(CompanionAffinityChange change)
    {
        var puppet = ActorRegistry.Find(change.RefKey)?.Node;
        var name = puppet is not null && GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "";
        if (CompanionAffinityText.Notice(change, name) is { } text) SettlerWorkshopPort.Current.PostInfoToast(text);
    }
}
