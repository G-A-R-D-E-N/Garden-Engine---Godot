using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PowerArmorCoreSwapTests
{
    [Fact]
    public void Draining_a_core_dry_loads_the_carried_spare()
    {
        var items = new PlayerItems();
        var session = new PowerArmorSession(_ => true, key => key == "core", items,
            new PowerArmorDrain(new PowerArmorDrainRates(PerJump: 1), Capacity: 1, DamageRate: 1));
        var frame = session.Frame("ref1");
        items.Add("core", 2);
        session.InsertCore(frame, "core", 1, items);
        session.Enter(frame);

        session.Drain(PowerArmorDrainKind.Jump);

        Assert.Equal(1, frame.CoreCharge);
        Assert.Equal(0, items.CountOf("core"));
        session.Drain(PowerArmorDrainKind.Jump);
        Assert.Equal(0, frame.CoreCharge);
    }

    [Fact]
    public void A_spare_of_another_kind_waits_for_its_own_drain_model()
    {
        var items = new PlayerItems();
        var session = new PowerArmorSession(_ => true, key => key is "core" or "other", items,
            new PowerArmorDrain(new PowerArmorDrainRates(PerJump: 1), Capacity: 1, DamageRate: 1));
        var frame = session.Frame("ref1");
        items.Add("core", 1);
        session.InsertCore(frame, "core", 1, items);
        items.Add("other", 1);
        session.Enter(frame);

        session.Drain(PowerArmorDrainKind.Jump);
        session.Drain(PowerArmorDrainKind.Jump);

        Assert.Equal("other", frame.CoreKey);
        Assert.Equal(1, frame.CoreCharge);
        Assert.Null(session.Model);
    }
}
