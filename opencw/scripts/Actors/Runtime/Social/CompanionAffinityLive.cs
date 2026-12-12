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
    private static bool _subscribed;
    private static bool _muted;

    public static void Ensure()
    {
        if (_subscribed) return;
        _subscribed = true;
        ContainerLedger.Current.Affinities.Changed += OnChanged;
    }

    public static CompanionAffinityFacts? Facts(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _facts ??= CompanionAffinityRecords.Read(reader);
        return _facts;
    }

    internal static void ResetForTests()
    {
        _facts = null;
    }

    public static CompanionAffinityChange? ApplyEvent(Node3D npc, float delta, string displayName)
    {
        if (!GodotObject.IsInstanceValid(npc)) return null;
        var reader = SettlerWorkshopPort.Current.CurrentUiRecords();
        if (reader is null) return null;
        var facts = Facts(reader);
        if (facts is null) return null;
        var refKey = npc.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        if (refKey.Length == 0) return null;
        var baseKey = NpcSnapshots.BaseKeyOf(npc);
        var perkKey = CompanionAffinityRecords.CompanionPerkOf(reader, baseKey);
        var book = ContainerLedger.Current.Affinities;
        _muted = true;
        CompanionAffinityChange? change;
        try { change = book.ApplyDelta(refKey, delta, facts.Thresholds, perkKey); }
        finally { _muted = false; }
        if (change is { PerkKey: { } granted } && PlayerPerks.Current.Add(granted))
            SettlerWorkshopPort.Current.PostInfoToast("Perk gained: " + (reader.Name(granted) is { Length: > 0 } name ? name : "companion perk"));
        return change;
    }

    public static string? ApplyCommand(Node3D npc, CompanionMenuEntry entry, string displayName)
    {
        if (!GodotObject.IsInstanceValid(npc)) return null;
        if (entry == CompanionMenuEntry.Follow) return ApplyAndNotice(npc, 1f, displayName);
        if (entry == CompanionMenuEntry.Wait) return ApplyAndNotice(npc, -1f, displayName);
        if (entry == CompanionMenuEntry.Dismiss) return ApplyAndNotice(npc, -1f, displayName);
        return null;
    }

    private static string? ApplyAndNotice(Node3D npc, float sign, string displayName)
    {
        var reader = SettlerWorkshopPort.Current.CurrentUiRecords();
        if (reader is null || Facts(reader) is not { } facts) return null;
        var step = CompanionAffinityStep.Of(facts.Thresholds);
        return ApplyEvent(npc, sign * step, displayName) is { } change ? CompanionAffinityText.Notice(change, displayName) : null;
    }

    private static void OnChanged(CompanionAffinityChange change)
    {
        if (_muted) return;
        var puppet = ActorRegistry.Find(change.RefKey)?.Node;
        var name = puppet is not null && GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "";
        if (CompanionAffinityText.Notice(change, name) is { } text) SettlerWorkshopPort.Current.PostInfoToast(text);
    }
}
