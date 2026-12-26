using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Character;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

[Collection("PlayerHealth")]
public sealed class PlayerScriptValueTests
{
    private const string Player = "0A11CE:PlayerScriptValue.esm";
    private const string Health = "000001:PlayerScriptValue.esm";
    private const string Rads = "000002:PlayerScriptValue.esm";
    private const string LegCondition = "000003:PlayerScriptValue.esm";
    private const string Unrelated = "000004:PlayerScriptValue.esm";

    private static (PlayerLiveValues Values, PlayerVitals Vitals, PlayerLimbs Limbs) Build(double? limbBase = 80)
    {
        var vitals = new PlayerVitals(200, 50, 100, 20);
        vitals.AddRads(30);
        var limbs = new PlayerLimbs();
        limbs.SetRule(LimbKind.LeftLeg, new LimbRule(1, 1, LegCondition));
        limbs.Set(LimbKind.LeftLeg, 0);
        var values = new PlayerLiveValues(Player, () => vitals, limbs,
            key => key == Health ? "Health" : key == Rads ? "Rads" : null,
            key => key == LegCondition ? limbBase : null);
        return (values, vitals, limbs);
    }

    [Fact]
    public void AnActorThatIgnoresCrippledLimbsHasNoCrippledLimb()
    {
        var limbs = new PlayerLimbs { IgnoresCrippling = () => true, OneLegCrippledSpeedMult = 0.5 };

        Assert.False(limbs.ApplyDamage(LimbKind.LeftLeg, 5));
        Assert.False(limbs.IsCrippled(LimbKind.LeftLeg));
        Assert.Equal(0, limbs.CrippledCount);
        Assert.Equal(1, limbs.MoveSpeedMult);
        limbs.IgnoresCrippling = null;
        Assert.False(limbs.IsCrippled(LimbKind.LeftLeg));
        Assert.Equal(0, limbs.CrippledCount);
        Assert.Equal(1, limbs.MoveSpeedMult);
        limbs.ReplaceAll(new Dictionary<LimbKind, LimbCondition>(limbs.All));
        Assert.False(limbs.IsCrippled(LimbKind.LeftLeg));
        Assert.True(limbs.ApplyDamage(LimbKind.LeftLeg, 5));
        Assert.Equal(0.5, limbs.MoveSpeedMult);

        var npc = PapyrusOwnerId.ForPlacedReference("000900:Base.esm", "000A00");
        var npcLimbs = new ActorLimbs { IgnoresCrippling = _ => true };
        Assert.False(npcLimbs.Apply(npc, ActorBodyPart.LeftLeg, 5));
        Assert.False(npcLimbs.Condition(npc, ActorBodyPart.LeftLeg).Crippled);
    }

    private static EngineValue Ref(string key) => EngineValue.FromReference(new EngineRefHandle(key));

    [Fact]
    public void ScriptHealthChangesReachAnotherActorsCombatHealth()
    {
        const string Npc = "0BEEF0:PlayerScriptValue.esm";
        var (player, _, _) = Build();
        var health = 100.0;
        var values = new ActorHealthValues(player,
            actor => actor == Npc ? (health, 100) : null,
            (_, delta) => health += delta,
            key => key == Health ? "Health" : null);
        ActorValueServiceNativeAdapters.Player = values;
        try
        {
            ActorValueServiceNativeAdapters.DamageValue(null!, Ref(Npc), Ref(Health), 40);
            Assert.Equal(60, health);
            Assert.Equal(60, ActorValueServiceNativeAdapters.GetValue(null!, Ref(Npc), Ref(Health)));
            Assert.Equal(100, ActorValueServiceNativeAdapters.GetBaseValue(null!, Ref(Npc), Ref(Health)));
            Assert.Equal(0.6, ActorValueServiceNativeAdapters.GetValuePercentage(null!, Ref(Npc), Ref(Health)), 6);
            ActorValueServiceNativeAdapters.RestoreValue(null!, Ref(Npc), Ref(Health), 10);
            Assert.Equal(70, health);
            Assert.False(values.TryChange(Npc, Rads, -1));
        }
        finally
        {
            ActorValueServiceNativeAdapters.Player = null;
        }
    }

    [Fact]
    public void ScriptRestoresReachThePlayer()
    {
        var (values, vitals, limbs) = Build();
        ActorValueServiceNativeAdapters.Player = values;
        try
        {
            ActorValueServiceNativeAdapters.RestoreValue(null!, Ref(Player), Ref(Rads), 30);
            ActorValueServiceNativeAdapters.RestoreValue(null!, Ref(Player), Ref(Health), 9999);
            ActorValueServiceNativeAdapters.RestoreValue(null!, Ref(Player), Ref(LegCondition), 9999);

            Assert.Equal(vitals.EffectiveMaxHealth, vitals.Health);
            Assert.False(limbs.IsCrippled(LimbKind.LeftLeg));
            Assert.Equal(0, vitals.Rads);
            Assert.Equal(80, ActorValueServiceNativeAdapters.GetValue(null!, Ref(Player), Ref(LegCondition)));
            Assert.Equal(1, ActorValueServiceNativeAdapters.GetValuePercentage(null!, Ref(Player), Ref(LegCondition)));
        }
        finally
        {
            ActorValueServiceNativeAdapters.Player = null;
        }
    }

    [Fact]
    public void LimbDamageAndReadsUseTheRecordBase()
    {
        var (values, _, limbs) = Build();
        limbs.Set(LimbKind.LeftLeg, 1);

        Assert.True(values.TryChange(Player, LegCondition, -20));

        Assert.Equal(60, values.Current(Player, LegCondition));
        Assert.Equal(80, values.Maximum(Player, LegCondition));
    }

    [Fact]
    public void GodModeKeepsScriptDamageOffLimbs()
    {
        var (values, _, limbs) = Build();
        limbs.Set(LimbKind.LeftLeg, 1);
        var wasGodMode = PlayerHealth.GodMode;
        try
        {
            PlayerHealth.GodMode = true;

            Assert.True(values.TryChange(Player, LegCondition, -80));

            Assert.False(limbs.IsCrippled(LimbKind.LeftLeg));
            Assert.Equal(80, values.Current(Player, LegCondition));
        }
        finally
        {
            PlayerHealth.GodMode = wasGodMode;
        }
    }

    [Fact]
    public void GodModeKeepsScriptRadsOffThePlayer()
    {
        var (values, vitals, _) = Build();
        var wasGodMode = PlayerHealth.GodMode;
        try
        {
            PlayerHealth.GodMode = true;

            Assert.True(values.TryChange(Player, Rads, -100));
            Assert.Equal(30, vitals.Rads);
            Assert.True(values.TryChange(Player, Rads, 10));
            Assert.Equal(20, vitals.Rads);
        }
        finally
        {
            PlayerHealth.GodMode = wasGodMode;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(-5d)]
    public void OtherActorsOtherValuesAndUnusableBasesFallThrough(double? limbBase)
    {
        var (values, _, limbs) = Build(limbBase);

        Assert.False(values.TryChange("0B0B:PlayerScriptValue.esm", Health, 10));
        Assert.False(values.TryChange(Player, Unrelated, 10));
        Assert.False(values.TryChange(Player, LegCondition, 10));
        Assert.Null(values.Current(Player, LegCondition));
        Assert.Null(values.Maximum(Player, LegCondition));
        Assert.True(limbs.IsCrippled(LimbKind.LeftLeg));
    }
}
