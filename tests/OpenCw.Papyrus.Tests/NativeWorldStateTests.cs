namespace OpenCw.Papyrus.Tests
{

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using Xunit;

public sealed class NativeWorldStateTests
{
    [Fact]
    public void A_terminal_lockout_end_survives_a_save_round_trip_and_can_be_cleared()
    {
        var state = new NativeWorldState();
        state.SetTerminalLockout("0001:A.esm", 120.5);

        var restored = new NativeWorldState();
        restored.Apply(state.Sections());

        Assert.Equal(120.5, restored.TerminalLockoutEnd("0001:A.esm"));
        restored.SetTerminalLockout("0001:A.esm", null);
        Assert.True(restored.IsEmpty);
    }
}

public sealed class LocationRefTypeOverlayTests
{
    private const string Ref = "0010:A.esm";
    private const string Location = "0020:A.esm";
    private const string Other = "0021:A.esm";

    [Fact]
    public void An_assignment_overrides_record_membership_in_that_location_only()
    {
        var overlay = new LocationRefTypeOverlay();
        overlay.SetLocRefType(Ref, Location, "0030:A.esm");

        Assert.True(overlay.Overrides(Ref, Location));
        Assert.False(overlay.Overrides(Ref, Other));
        Assert.False(overlay.Overrides("0011:A.esm", Location));
    }

    [Fact]
    public void Setting_none_suppresses_record_membership_and_a_later_assignment_replaces_it()
    {
        var overlay = new LocationRefTypeOverlay();
        overlay.SetLocRefType(Ref, Location, "0030:A.esm");
        overlay.SetLocRefType(Ref, Location, null);

        Assert.Empty(overlay.RefsOf(Location, "0030:A.esm"));
        Assert.True(overlay.Overrides(Ref, Location));
        Assert.False(overlay.Overrides(Ref, Other));

        overlay.SetLocRefType(Ref, Location, "0031:A.esm");
        Assert.Equal(Ref, Assert.Single(overlay.RefsOf(Location, "0031:A.esm")));
    }

    [Fact]
    public void Clearing_from_old_locations_suppresses_record_membership_everywhere_until_reset()
    {
        var overlay = new LocationRefTypeOverlay();
        overlay.SetLocRefType(Ref, Location, "0030:A.esm");
        overlay.ClearFromOldLocations(Ref);

        Assert.Empty(overlay.RefsOf(Location, "0030:A.esm"));
        Assert.True(overlay.Overrides(Ref, Location));
        Assert.True(overlay.Overrides(Ref, Other));

        overlay.Clear();
        Assert.False(overlay.Overrides(Ref, Other));
    }

    [Fact]
    public void Suppression_and_assignments_survive_the_world_state_save_round_trip()
    {
        var saved = new NativeWorldState();
        saved.LocationRefs.SetLocRefType(Ref, Location, "0030:A.esm");
        saved.LocationRefs.SetLocRefType("0011:A.esm", Location, null);
        saved.LocationRefs.ClearFromOldLocations("0012:A.esm");

        var restored = new NativeWorldState();
        restored.Apply(saved.Sections());

        Assert.Equal(Ref, Assert.Single(restored.LocationRefs.RefsOf(Location, "0030:A.esm")));
        Assert.True(restored.LocationRefs.Overrides("0011:A.esm", Location));
        Assert.False(restored.LocationRefs.Overrides("0011:A.esm", Other));
        Assert.True(restored.LocationRefs.Overrides("0012:A.esm", Other));
    }

    [Fact]
    public void Applying_a_save_without_the_section_resets_the_overlay()
    {
        var state = new NativeWorldState();
        state.LocationRefs.ClearFromOldLocations(Ref);

        state.Apply(new Dictionary<string, byte[]>());

        Assert.False(state.LocationRefs.Overrides(Ref, Location));
        Assert.True(state.IsEmpty);
    }
}


public sealed class WorkshopResourcePublishTests
{
    private const string Workshop = "0001:A.esm";
    private const string Key = "0010:A.esm";

    private static Dictionary<string, double> Totals(params (string Key, double Value)[] rows) =>
        rows.ToDictionary(row => row.Key, row => row.Value, StringComparer.OrdinalIgnoreCase);

    private static string[] Owned(NativeWorkshopState state) => state.ResourcesOf(Workshop).OrderBy(key => key, StringComparer.Ordinal).ToArray();

    private static Func<string, ActorValueMark?> Live(double value, long revision = 0) => _ => new ActorValueMark(value, revision);

    private static NativeWorkshopState Holding(double written, double? displaced = null, long? revision = 0, string key = Key)
    {
        var state = new NativeWorkshopState();
        state.SetResources(Workshop, new Dictionary<string, OwnedResource> { [key] = new OwnedResource(written, displaced, revision) });
        return state;
    }

    [Fact]
    public void A_blank_key_or_non_finite_total_writes_nothing_and_changes_no_ownership()
    {
        var state = Holding(3);
        var writes = new List<string>();

        Assert.Equal("", state.PublishResources(Workshop, Totals(("0011:A.esm", 4), ("", 2)), (key, _) => { writes.Add(key); return true; }, Live(3)));
        Assert.Equal("0012:A.esm", state.PublishResources(Workshop, Totals(("0012:A.esm", double.PositiveInfinity)), (key, _) => { writes.Add(key); return true; }, Live(3)));

        Assert.Empty(writes);
        Assert.Equal(new[] { Key }, Owned(state));
    }

    [Fact]
    public void A_refused_write_keeps_ownership_of_earlier_accepted_values()
    {
        var state = Holding(3);

        var failed = state.PublishResources(Workshop, Totals((Key, 3), ("0011:A.esm", 4), ("0012:A.esm", 2)), (key, _) => key != "0012:A.esm", Live(3));

        Assert.Equal("0012:A.esm", failed);
        Assert.Equal(new[] { Key, "0011:A.esm" }, Owned(state));
    }

    [Fact]
    public void A_successful_publish_owns_exactly_the_non_zero_totals()
    {
        var state = Holding(3);

        Assert.Null(state.PublishResources(Workshop, Totals((Key, 0), ("0011:A.esm", 4)), (_, _) => true, Live(3)));

        Assert.Equal(new[] { "0011:A.esm" }, Owned(state));
    }

    [Fact]
    public void The_last_contributor_leaving_zeroes_the_value_the_workshop_still_holds()
    {
        var state = Holding(3);
        var writes = new List<(string Key, double? Value)>();

        Assert.Null(state.PublishResources(Workshop, Totals(), (key, value) => { writes.Add((key, value)); return true; }, Live(3)));

        Assert.Equal(new[] { (Key, (double?)null) }, writes);
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void A_later_independent_write_to_an_owned_key_survives_the_last_contributor_leaving()
    {
        var state = Holding(3);
        var writes = new List<string>();

        Assert.Null(state.PublishResources(Workshop, Totals(), (key, _) => { writes.Add(key); return true; }, Live(50)));

        Assert.Empty(writes);
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void An_independent_write_of_the_same_amount_survives_the_last_contributor_leaving()
    {
        var state = new NativeWorkshopState();
        var revision = 0L;
        var value = 0.0;
        Func<string, double?, bool> write = (_, amount) => { value = amount ?? 0; revision++; return true; };
        Func<string, ActorValueMark?> read = _ => new ActorValueMark(value, revision);

        Assert.Null(state.PublishResources(Workshop, Totals((Key, 3)), write, read));
        value = 3;
        revision++;
        Assert.Null(state.PublishResources(Workshop, Totals(), write, read));

        Assert.Equal(3, value);
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void An_unreadable_owned_value_is_not_overwritten()
    {
        var state = Holding(3);
        var writes = new List<string>();

        Assert.Null(state.PublishResources(Workshop, Totals(), (key, _) => { writes.Add(key); return true; }, _ => null));

        Assert.Empty(writes);
    }

    [Fact]
    public void A_refused_cleanup_write_keeps_that_key_owned()
    {
        var state = Holding(3);

        Assert.Equal(Key, state.PublishResources(Workshop, Totals(), (_, _) => false, Live(3)));

        Assert.Equal(new[] { Key }, Owned(state));
    }

    [Fact]
    public void The_displaced_base_is_restored_when_the_last_contributor_leaves()
    {
        var state = new NativeWorkshopState();
        var value = 7.0;
        Func<string, double?, bool> write = (_, amount) => { value = amount ?? 0; return true; };
        Func<string, ActorValueMark?> read = _ => new ActorValueMark(value, 0);

        Assert.Null(state.PublishResources(Workshop, Totals((Key, 3)), write, read));
        Assert.Equal(3, value);
        Assert.Null(state.PublishResources(Workshop, Totals(), write, read));

        Assert.Equal(7, value);
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void The_displaced_base_is_kept_across_a_republish_of_the_workshops_own_value()
    {
        var state = new NativeWorkshopState();
        var value = 7.0;
        Func<string, double?, bool> write = (_, amount) => { value = amount ?? 0; return true; };
        Func<string, ActorValueMark?> read = _ => new ActorValueMark(value, 0);

        Assert.Null(state.PublishResources(Workshop, Totals((Key, 3)), write, read));
        Assert.Null(state.PublishResources(Workshop, Totals((Key, 5)), write, read));
        Assert.Null(state.PublishResources(Workshop, Totals(), write, read));

        Assert.Equal(7, value);
    }

    [Fact]
    public void An_independent_write_replaces_the_displaced_base_with_the_newer_value()
    {
        var state = new NativeWorkshopState();
        var value = 7.0;
        Func<string, double?, bool> write = (_, amount) => { value = amount ?? 0; return true; };
        Func<string, ActorValueMark?> read = _ => new ActorValueMark(value, 0);

        Assert.Null(state.PublishResources(Workshop, Totals((Key, 3)), write, read));
        value = 9;
        Assert.Null(state.PublishResources(Workshop, Totals((Key, 5)), write, read));
        Assert.Null(state.PublishResources(Workshop, Totals(), write, read));

        Assert.Equal(9, value);
    }

    [Fact]
    public void Ownership_with_the_written_and_displaced_values_survives_a_save_round_trip()
    {
        var state = Holding(3.5, 7);
        var restored = new NativeWorkshopState();
        restored.Apply(state.Sections());
        var writes = new List<(string Key, double? Value)>();

        Assert.Null(restored.PublishResources(Workshop, Totals(), (key, value) => { writes.Add((key, value)); return true; }, Live(3.5)));
        Assert.Equal(new[] { (Key, (double?)7.0) }, writes);

        var other = new NativeWorkshopState();
        other.Apply(state.Sections());
        writes.Clear();

        Assert.Null(other.PublishResources(Workshop, Totals(), (key, value) => { writes.Add((key, value)); return true; }, Live(3.5, 12)));
        Assert.Empty(writes);
    }

    [Fact]
    public void An_ownership_file_without_a_revision_still_loads_and_compares_by_value()
    {
        var state = new NativeWorkshopState();
        state.Apply(new Dictionary<string, byte[]> { [NativeWorkshopState.SectionName] = System.Text.Encoding.UTF8.GetBytes(
            "{\"resources\":{\"" + Workshop + "\":{\"" + Key + "\":{\"written\":3.5,\"displaced\":7}}},\"repeaters\":[]}") });
        var writes = new List<(string Key, double? Value)>();

        Assert.Null(state.PublishResources(Workshop, Totals(), (key, value) => { writes.Add((key, value)); return true; }, Live(3.5, 12)));

        Assert.Equal(new[] { (Key, (double?)7.0) }, writes);
    }

    private static (ActorValueOverlay Overlay, NativeWorkshopState State) SaveAndReload(ActorValueOverlay overlay, NativeWorkshopState state)
    {
        var reloaded = new ActorValueOverlay();
        reloaded.RestoreSnapshot(ActorValuesSave.Read(ActorValuesSave.Sections(overlay)));
        var restored = new NativeWorkshopState();
        restored.Apply(state.Sections());
        return (reloaded, restored);
    }

    private static string? Publish(NativeWorkshopState state, ActorValueOverlay overlay, params (string Key, double Value)[] rows) =>
        state.PublishResources(Workshop, Totals(rows), (key, amount) => { if (amount is { } set) overlay.SetBase(Workshop, key, set); else overlay.ClearBase(Workshop, key); return true; },
            key => overlay.BaseOf(Workshop, key) is { } value ? new ActorValueMark(value, overlay.Revision(Workshop, key)) : null);

    [Fact]
    public void An_independent_write_of_the_same_amount_after_a_reload_survives_the_last_contributor_leaving()
    {
        var overlay = new ActorValueOverlay();
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        var (reloaded, restored) = SaveAndReload(overlay, state);
        reloaded.SetBase(Workshop, Key, 3);
        Assert.Null(Publish(restored, reloaded));

        Assert.Equal(3.0, reloaded.BaseOf(Workshop, Key));
        Assert.Empty(Owned(restored));
    }

    [Fact]
    public void An_untouched_published_value_is_cleaned_up_after_a_reload()
    {
        var overlay = new ActorValueOverlay();
        overlay.SetBase(Workshop, Key, 7);
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        var (reloaded, restored) = SaveAndReload(overlay, state);
        Assert.Null(Publish(restored, reloaded));

        Assert.Equal(7.0, reloaded.BaseOf(Workshop, Key));
        Assert.Empty(Owned(restored));
    }

    [Fact]
    public void A_modifier_change_does_not_stop_the_displaced_base_being_restored_when_the_last_contributor_leaves()
    {
        var overlay = new ActorValueOverlay();
        overlay.SetBase(Workshop, Key, 7);
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        overlay.Modify(Workshop, Key, ActorValueModifier.Permanent, 2);
        overlay.Modify(Workshop, Key, ActorValueModifier.Temporary, 1);
        Assert.Null(Publish(state, overlay));

        Assert.Equal(7.0, overlay.BaseOf(Workshop, Key));
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void A_same_value_base_write_after_publishing_still_survives_the_last_contributor_leaving()
    {
        var overlay = new ActorValueOverlay();
        overlay.SetBase(Workshop, Key, 7);
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        overlay.SetBase(Workshop, Key, 3);
        Assert.Null(Publish(state, overlay));

        Assert.Equal(3.0, overlay.BaseOf(Workshop, Key));
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void Republishing_after_a_modifier_change_keeps_the_displaced_base()
    {
        var overlay = new ActorValueOverlay();
        overlay.SetBase(Workshop, Key, 7);
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        overlay.Modify(Workshop, Key, ActorValueModifier.Permanent, 2);
        Assert.Null(Publish(state, overlay, (Key, 5)));
        Assert.Equal(5.0, overlay.BaseOf(Workshop, Key));
        Assert.Null(Publish(state, overlay));

        Assert.Equal(7.0, overlay.BaseOf(Workshop, Key));
    }

    [Fact]
    public void A_value_that_had_no_base_is_removed_again_when_the_last_contributor_leaves()
    {
        var overlay = new ActorValueOverlay();
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));
        Assert.True(overlay.Has(Workshop, Key));

        Assert.Null(Publish(state, overlay));

        Assert.False(overlay.Has(Workshop, Key));
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void A_value_that_had_no_base_is_removed_again_after_a_save_and_reload()
    {
        var overlay = new ActorValueOverlay();
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        var (reloaded, restored) = SaveAndReload(overlay, state);
        Assert.Null(Publish(restored, reloaded));

        Assert.False(reloaded.Has(Workshop, Key));
    }

    [Fact]
    public void An_independent_write_to_a_value_that_had_no_base_is_not_removed()
    {
        var overlay = new ActorValueOverlay();
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        overlay.SetBase(Workshop, Key, 3);
        Assert.Null(Publish(state, overlay));

        Assert.Equal(3.0, overlay.BaseOf(Workshop, Key));
    }

    [Fact]
    public void A_modifier_applied_after_publishing_survives_the_withdrawal_of_a_value_that_had_no_base()
    {
        var overlay = new ActorValueOverlay();
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));

        overlay.Modify(Workshop, Key, ActorValueModifier.Permanent, 2);
        Assert.Null(Publish(state, overlay));

        Assert.Equal(new ActorValueState(0, 2, 0, 0), overlay.State(Workshop, Key));
        Assert.Empty(Owned(state));
    }

    [Fact]
    public void A_modifier_applied_after_publishing_survives_the_withdrawal_after_a_save_and_reload()
    {
        var overlay = new ActorValueOverlay();
        var state = new NativeWorkshopState();
        Assert.Null(Publish(state, overlay, (Key, 3)));
        overlay.Modify(Workshop, Key, ActorValueModifier.Permanent, 2);

        var (reloaded, restored) = SaveAndReload(overlay, state);
        Assert.Null(Publish(restored, reloaded));

        Assert.Equal(new ActorValueState(0, 2, 0, 0), reloaded.State(Workshop, Key));
    }
}

}
