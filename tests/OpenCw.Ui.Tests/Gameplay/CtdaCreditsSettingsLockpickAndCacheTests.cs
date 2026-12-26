using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Credits;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CtdaCreditsSettingsLockpickAndCacheTests
{
    private sealed class CountingBinkSession : IBinkVideoSession
    {
        private int _framesLeft;
        public CountingBinkSession(int frameCount) => _framesLeft = frameCount;
        public BinkVideoInfo GetInfo() => new(2, 2, 10, 0, 30, 1, false, 0, -1, 48000, 2, 16, 64);
        public bool DecodeNextFrame(Span<byte> rgbaBuffer, Span<byte> pcmBuffer, out int pcmBytesWritten)
        {
            pcmBytesWritten = 0;
            if (_framesLeft <= 0) return false;
            _framesLeft--;
            rgbaBuffer.Fill(0x7F);
            return true;
        }
        public void SeekFrame(uint frameIndex) { }
        public void Dispose() { }
    }

    [Fact]
    public void EnableStoreCtdaBakeLedgerAffinityAndRetryCacheGuardEdgeCases()
    {
        var parsed = ActorEnableOverrideStore.ParseSections(new Dictionary<string, byte[]>
        {
            [ActorEnableOverrideStore.SectionName] = Encoding.UTF8.GetBytes("[{\"ref\":\"000001F4:Fallout4.esm\",\"enabled\":true},{\"ref\":\"000001f4:fallout4.esm\",\"enabled\":false}]"),
        });
        Assert.True(parsed.TryGetValue("000001F4:FALLOUT4.ESM", out bool enabled) && !enabled);

        var rule = new CtdaRule(1 << 5, BitConverter.SingleToUInt32Bits(1f), 42, 0, 0);
        Assert.Equal(CtdaVerdict.Unevaluable, CtdaEvaluator.Evaluate([rule], [new CtdaInput(true, double.NaN, false, 0, 0, 0)]).Verdict);
        var nanRule = new CtdaRule(1 << 5, BitConverter.SingleToUInt32Bits(float.NaN), 42, 0, 0);
        Assert.Equal(CtdaVerdict.Unevaluable, CtdaEvaluator.Evaluate([nanRule], [new CtdaInput(true, 1.0, false, 0, 0, 0)]).Verdict);

        var bake = new NpcBakeFailureLedger();
        bake.RecordNpcFailure("000010:Fallout4.esm");
        Assert.True(bake.ClearFailure("000010:fallout4.esm"));
        Assert.Null(bake.LastFailedKey);

        var retry = new RetryLedger(() => 10.0);
        var batch = retry.TryClaim("skel.hkx", ["walk.hkx", "WALK.HKX", "run.hkx"], () => "root");
        Assert.Equal(2, batch!.Entries.Count);

        var schedule = new IdleMarkerSchedule();
        schedule.Configure(true, 1, true, false, 2.0f);
        schedule.SelectNext(_ => 0, i => $"idle_{i}", _ => true);
        Assert.False(schedule.IsReplayDue(float.NaN, false));
        Assert.False(schedule.IsReplayDue(1.0f, false));
        Assert.True(schedule.IsReplayDue(1.0f, false));

        var cache = new BoundedResourceCache<int, string>(int.MaxValue);
        for (int i = 0; i < 64; i++) cache.Set(i, $"val_{i}");
        Assert.True(cache.Remove(0));
        Assert.Equal(63, cache.Count);
    }

    [Fact]
    public void CreditsBinkProgressionTextFitSettingsAndLockpickRigGuardNaNAndBounds()
    {
        var roll = new CreditsRoll(["Line 1", "Line 2"], _ => 24.0, 400.0);
        roll.Wheel(3.0, -1.0);
        Assert.Equal(0.0, roll.Position);
        Assert.Equal(0.0, roll.OpacityOf(double.NaN));

        using var bink = new PrefetchingBinkVideoSession(new CountingBinkSession(6), depth: 2);
        for (int i = 0; i < 4; i++) Assert.Throws<ArgumentException>(() => bink.DecodeNextFrame(new byte[4], new byte[64], out _));
        var full = new byte[16];
        Assert.True(bink.DecodeNextFrame(full, new byte[64], out _));
        Assert.Equal(0x7F, full[0]);

        var perk = new PerkDef("perk.a", "Toughness", "Endurance", [new PerkRank("R1"), new PerkRank("R2")]);
        var levelUp = new LevelUpModel([perk], new Dictionary<string, int> { ["perk.a"] = -3 }, 1);
        Assert.Equal(PerkStatus.Available, Assert.Single(levelUp.Entries).Status);

        Assert.Equal(TextFit.MinScale, TextFit.Fit("Hello World", 20.0, s => s.Length * 10.0, double.NaN).Scale);
        var fitted = TextFit.Fit("AB\U0001F600CD", 36.0, s => s.Length * 10.0, 1.0);
        Assert.All(fitted.Text, c => Assert.False(char.IsHighSurrogate(c)));

        Assert.False(SettingDef.Slider("v", SettingCategory.Audio, "V", 0.5, 0.0, 1.0, double.PositiveInfinity).TryNormalize(SettingValue.Slider(0.5), out _));
        Assert.False(SettingDef.Slider("v", SettingCategory.Audio, "V", 0.5, 1.0, 0.0, 0.1).TryNormalize(SettingValue.Slider(0.5), out _));
        var badStep = Assert.Throws<ArgumentException>(() => SettingDef.Slider("v", SettingCategory.Audio, "V", 0.5, 0.0, 1.0, -0.1).Validate());
        Assert.Contains("Step", badStep.Message);
        var cd = new RevertCountdown();
        cd.Start(double.PositiveInfinity);
        Assert.Equal(0, cd.WholeSecondsLeft);
        cd.Start(1e12);
        Assert.Equal(int.MaxValue, cd.WholeSecondsLeft);

        var deltas = LockpickRig.Deltas([new LockpickRigNode("Cylinder", null, Matrix4x4.Identity)],
            new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase) { ["Cylinder"] = Matrix4x4.CreateTranslation(1f, 0f, 0f) },
            1f, new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase));
        Assert.True(deltas.ContainsKey("Cylinder"));
        var anim = new LockpickAnimator(double.NaN, double.PositiveInfinity, double.NaN, double.NaN, 2.0);
        anim.Open();
        anim.Tick(0.1, false);
        Assert.Equal(0.0, anim.LockTime(double.NaN));
    }
}
