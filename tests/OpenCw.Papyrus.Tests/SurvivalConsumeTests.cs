namespace OpenCw.Papyrus.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class SurvivalConsumeTests
{
    private const string Player = "000014:Fallout4.esm";

    [Fact]
    public void EquippingAConsumableAppliesItUsesOneAndAnnouncesIt()
    {
        var consumed = new List<(string, string)>();
        var access = new OneStack(Player, "water", 2);
        var events = new ReferenceItemEvents(new EventRegistrations());
        var service = new LiveInventoryService(access, new ActorEquipment(), new ObjectModStack(_ => null, _ => false, (_, _) => false),
            events, _ => null, _ => null, _ => null, (_, _) => { })
        {
            Consume = (actor, item) => { consumed.Add((actor, item)); return item != "rifle"; },
        };

        Assert.True(service.EquipItem(Player, "water"));
        Assert.True(service.EquipItem(Player, "hunger potion"));
        Assert.False(service.EquipItem(Player, "rifle"));

        Assert.Equal(1, access.Count(Player, "water"));
        Assert.Equal(2, events.Queued.Count(queued => queued.Name == ReferenceItemEvents.Equipped));
        Assert.Equal(3, consumed.Count);
    }

    [Fact]
    public void TheScriptSeesAndDispelsActiveEffects()
    {
        var effects = new ActiveMagicEffects();
        effects.Apply(Player, "000101:Test.esm", "000102:Test.esm", "", 1, 30);
        IActorStateService actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), effects, null!);

        Assert.True(actors.HasActorMagicEffect(Player, "000102:Test.esm"));
        Assert.True(actors.DispelActorSpell(Player, "000101:Test.esm"));
        Assert.False(actors.HasActorMagicEffect(Player, "000102:Test.esm"));
        Assert.False(actors.DispelActorSpell(Player, "000101:Test.esm"));
    }

    [Fact]
    public void TheScriptSeesEffectsCarriedOutsideTheActiveStore()
    {
        var runtime = new LiveActorRuntime(new ActorRuntimeOverlay(), CarriedEffect: (actor, effect) => actor == Player && effect == "000102:Test.esm");
        IActorStateService actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(), null!,
            new LiveActorHosts(Runtime: runtime));

        Assert.True(actors.HasActorMagicEffect(Player, "000102:Test.esm"));
        Assert.False(actors.HasActorMagicEffect(Player, "000103:Test.esm"));
    }

    [Fact]
    public void RandomNativesStayInTheAskedRange()
    {
        var ints = Enumerable.Range(0, 200).Select(_ => ScriptHostLatentNativeAdapters.RandomInt(3, 5)).ToHashSet();
        Assert.Equal(new[] { 3, 4, 5 }, ints.Order());
        Assert.All(Enumerable.Range(0, 200), _ => Assert.InRange(ScriptHostLatentNativeAdapters.RandomFloat(0.25, 0.5), 0.25, 0.5));
        Assert.Equal(7, ScriptHostLatentNativeAdapters.RandomInt(7, 7));
        Assert.Equal(2.0, ScriptHostLatentNativeAdapters.RandomFloat(2.0, double.PositiveInfinity));
        Assert.Equal(0.0, ScriptHostLatentNativeAdapters.RandomFloat(double.NaN, 1.0));
    }

    private sealed class OneStack(string holder, string name, int count) : IReferenceInventoryAccess
    {
        private int _count = count;
        public bool TryAddItem(string reference, string item, int added) => true;
        public int Count(string reference, string? item) => reference == holder && item == name ? _count : 0;
        public IReadOnlyList<(string Item, int Count)> Held(string reference) => [];
        public int MoveItems(string reference, string? target, string? item, int moved)
        {
            _count -= moved;
            return moved;
        }
    }
}
