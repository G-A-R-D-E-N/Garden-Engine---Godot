using System;
using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Compression;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class RuntimeIniHudNavVolleysAndVoiceTests
{
    [Fact]
    public void IniPrefs_and_LruCache_guard_windowed_mode_and_eviction_overflow()
    {
        var doc = new Fo4IniDocument();
        Fo4IniPrefsMapping.ApplyGameSettings(doc, new Dictionary<string, double> { ["window_mode"] = 0 });
        var read = Fo4IniPrefsMapping.ReadGameSettings(doc);
        Assert.Equal(0, read["window_mode"]);

        var cache = new BoundedByteLruCache<string, int>(long.MaxValue);
        Assert.True(cache.TryAdd("a", 1, long.MaxValue - 10));
        Assert.True(cache.TryAdd("b", 2, 100));
        Assert.Equal(100, cache.CurrentBytes);
        Assert.Equal(1, cache.Count);
        Assert.Equal(1, cache.Evictions);
    }

    [Fact]
    public void HudPrefs_Subtitles_MenuInput_StatAlloc_and_LevelUp_guard_non_finite_and_overflow()
    {
        var doc = HudPrefs.ToDocument(new HudColor(double.NaN, 0.5, double.PositiveInfinity));
        Assert.True(doc.TryGetInt("Interface", "iHUDColorR", out int r));
        Assert.Equal((int)Math.Round(HudColor.Min * 255), r);
        Assert.True(doc.TryGetInt("Interface", "iHUDColorB", out int b));
        Assert.Equal(255, b);

        var queue = new SubtitleQueue(s => s.Length * 10, 200)
        {
            CharsPerSecond = double.NaN,
            MinSeconds = double.PositiveInfinity,
            FadeSeconds = double.PositiveInfinity,
        };
        queue.Add("Hello world", "NPC");
        Assert.Single(queue.Visible);
        Assert.Equal(1.0, queue.Visible[0].Alpha);
        queue.Tick(5.0);
        Assert.Empty(queue.Visible);

        var mapper = new MenuInputMapper();
        Assert.Contains(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, 1.0)), c => c.Phase == MenuPhase.Press);
        Assert.Contains(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, double.NaN)), c => c.Phase == MenuPhase.Release);
        Assert.Empty(mapper.Map(MenuInputEvent.FromAxis(MenuPadAxis.LeftY, double.PositiveInfinity)));

        var model = new StatAllocationModel([new StatDef("s", "S", 0, int.MaxValue, 2)], pool: 10, requireAllSpent: false);
        Assert.False(model.SetValue("s", 1_500_000_000));
        Assert.Equal(0, model.Spent);

        int reminders = 0;
        var watcher = new LevelUpWatcher(() => true) { PerkPoints = 1, ReminderDelaySeconds = double.PositiveInfinity };
        watcher.ReminderDue += _ => reminders++;
        watcher.Tick(double.PositiveInfinity);
        Assert.Equal(0, reminders);
        watcher.Tick(LevelUpWatcher.ReminderSeconds);
        Assert.Equal(1, reminders);
    }

    [Fact]
    public void NavBounds_Kinematics_ClothVec3_Cache_and_Los_guard_non_finite_and_exceptions()
    {
        var acc = new NavGlobalBoundsAccumulator();
        acc.Include(new MutableNavGlobalNavmesh("a") { HasLocation = true, X = float.NaN, Y = 0f, Z = 0f });
        acc.Include(new MutableNavGlobalNavmesh("b") { HasLocation = true, X = 10f, Y = 20f, Z = 30f });
        acc.Include(new MutableNavGlobalNavmesh("c") { HasLocation = true, X = float.PositiveInfinity, Y = 0f, Z = 0f });
        var bounds = acc.Result;
        Assert.NotNull(bounds);
        Assert.Equal(10f, bounds.Value.MinX);
        Assert.Equal(10f, bounds.Value.MaxX);
        Assert.Equal(20f, bounds.Value.MinY);
        Assert.Equal(30f, bounds.Value.MinZ);

        Assert.Equal(0.0, PlayerMovementKinematics.ClampSwimRiseVelocity(double.NaN, 10.0, 1.5f, 5.0, 0.016f));
        Assert.Equal(0.0, PlayerMovementKinematics.ClampSwimRiseVelocity(double.PositiveInfinity, 10.0, 1.5f, 5.0, 0.016f));
        Assert.False(PlayerMovementKinematics.IsStepLandingValid(0.5f, float.NaN, 0.6f, 0.2, 0.9, 0.7));
        Assert.False(PlayerMovementKinematics.IsStepLandingValid(0.5f, 0.1f, float.NaN, 0.2, 0.9, 0.7));
        Assert.False(PlayerMovementKinematics.IsStepLandingValid(0.5f, 0.1f, 0.6f, 0.2, 0.9, double.NegativeInfinity));

        Assert.Equal(ClothVec3.Zero, new ClothVec3(float.PositiveInfinity, 0f, 0f).Normalized());
        var huge = new ClothVec3(1e20f, 0f, 0f).Normalized();
        Assert.Equal(1f, huge.X, 4);
        Assert.Equal(0f, huge.Y, 4);

        var cache = new StampedResourceCache<string>();
        int calls = 0;
        var stamp = new PathStamp(true, 1, 10);
        Assert.Throws<InvalidOperationException>(() =>
            cache.GetOrLoad("a.bin", stamp, _ => { calls++; throw new InvalidOperationException("boom"); }));
        Assert.Equal("ok", cache.GetOrLoad("a.bin", stamp, _ => { calls++; return ("ok", null); }));
        Assert.Equal(2, calls);

        int casts = 0;
        var viewer = new LosSubject("v", new LosPoint(double.NaN, 0, 0), true, true);
        var target = new LosSubject("t", new LosPoint(5, 0, 0), true, true);
        Assert.False(DirectLosEvaluator.Evaluate(viewer, target, "", "", (_, _) => null, (_, _) => { casts++; return LosHitKind.Clear; }));
        Assert.Equal(0, casts);
    }

    [Fact]
    public void Volleys_WeaponFlags_RadiantLimits_and_Factions_guard_bounds_and_keys()
    {
        var volleys = new WeaponVolleys(new PackageWeaponUse(InVolleys: true, Volleys: 1, ShotsMin: 2, ShotsMax: 2), 0.1f, new Random(1));
        Assert.Equal(0.1f, volleys.AfterShot());
        Assert.Null(volleys.AfterShot());
        Assert.Null(volleys.AfterShot());
        var wide = new WeaponVolleys(new PackageWeaponUse(InVolleys: true, Volleys: 1, ShotsMin: int.MaxValue - 1, ShotsMax: int.MaxValue), 0.1f, new Random(1));
        Assert.Equal(0.1f, wide.AfterShot());

        var signedMask = unchecked((int)0x80000020u).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var info = WeaponInfoReader.Read(
            path => path == "WEAP\\Flags" ? signedMask : null,
            _ => null,
            null,
            null,
            (_, name) => name.EndsWith(WeaponInfoReader.AutomaticName, StringComparison.Ordinal) ? 0x20L : 0L);
        Assert.True(info.Automatic);

        var q1 = new FormKey("Test.esm", 1u);
        var q2 = new FormKey("Test.esm", 2u);
        var nodes = new[]
        {
            StoryTreeNode.Event(1u, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2 }, maxConcurrent: 1u),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(q1, null), new StoryQuestEntry(q2, null) }),
        };
        var ctx = new StoryDispatchContext((_, _) => RuleVerdict.True, _ => false, () => 0);
        Assert.Single(StoryManagerRadiant.Dispatch(new StoryManagerTree(nodes, new[] { 0 }), 1u, ctx));
        var hugeWantNodes = new[]
        {
            StoryTreeNode.Event(1u, new[] { 1 }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(q1, null), new StoryQuestEntry(q2, null) }, numToRun: uint.MaxValue,
                flags: StoryManagerNodeFlags.NumQuestsToRun),
        };
        Assert.Equal(2, StoryManagerRadiant.Dispatch(new StoryManagerTree(hugeWantNodes, new[] { 0 }), 1u, ctx).Count);
        nodes[1] = StoryTreeNode.Branch(new[] { 2 }, maxConcurrent: uint.MaxValue);
        Assert.Single(StoryManagerRadiant.Dispatch(new StoryManagerTree(nodes, new[] { 0 }), 1u,
            ctx with { IsRunning = quest => quest == q1 }));

        var factions = new PlayerFactions();
        Assert.True(factions.SetRank("MyCustomFaction", 3));
        Assert.Equal(3, factions.Rank("MyCustomFaction", null));
    }

    [Fact]
    public void VoiceTiming_DialogueGate_and_ImageSpaceTrack_guard_overflow_reentry_and_nan()
    {
        Assert.Equal(int.MaxValue, VoiceTiming.LineMs(1e9));
        Assert.Equal(0, VoiceTiming.LineMs(double.NaN));

        int enters = 0;
        int exits = 0;
        bool queued = DialogueStartGate.OpenCamera(
            (enter, _) => { enter(); return false; },
            () => enters++,
            () => exits++);
        Assert.False(queued);
        Assert.Equal(1, enters);
        Assert.Equal(1, exits);

        int exitsOnce = 0;
        Assert.False(DialogueStartGate.OpenCamera(
            (enter, finish) => { enter(); finish(); return false; },
            () => { },
            () => exitsOnce++));
        Assert.Equal(1, exitsOnce);

        var track = new ImageSpaceCrossFadeTrack();
        track.ApplyCrossFade("modA", 2.0);
        track.Tick(0.5);
        track.ApplyCrossFade("modB", 2.0);
        track.Tick(0.5);
        track.ApplyCrossFade("modC", 2.0);
        var saved = track.ToSavedState(Array.Empty<ImageSpaceSavedEntry>());
        double beforeBadTick = track.Weight;
        track.Tick(-1.0);
        Assert.Equal(beforeBadTick, track.Weight);
        track.Tick(0.5);
        Assert.Equal(0.25, track.Weight, 6);
        track.Tick(double.NaN);
        Assert.True(double.IsFinite(track.Weight));
        track.Restore(saved);
        Assert.Equal("modC", track.Current);
        Assert.True(track.WeightOf("modA") > 0.0);
        track.ApplyCrossFade("modD", double.NaN);
        Assert.Equal("modD", track.Current);
        Assert.Equal(1.0, track.Weight);
        track.RemoveCrossFade(double.NaN);
        Assert.Null(track.Current);
    }
}
