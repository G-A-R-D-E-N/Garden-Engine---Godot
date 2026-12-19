using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Service;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CombatRigMenusAndProfileGuardsTests
{
    private sealed class StubProfileStore : IProfileStore
    {
        public string ActiveId => "p1";
        public List<ProfileInfo> Profiles { get; } = new() { new("p1", "Nate") };
        public IReadOnlyList<ProfileInfo> List() => Profiles;
        public IReadOnlyList<ProfileInfo> Deleted() => Array.Empty<ProfileInfo>();
        public ProfileResult Create(string name) => new(true, string.Empty, new ProfileInfo("p2", name));
        public ServiceResult Rename(string id, string name)
        {
            int idx = Profiles.FindIndex(p => p.Id == id);
            if (idx < 0) return new(false, "missing");
            Profiles[idx] = Profiles[idx] with { Name = name };
            return new(true, string.Empty);
        }
        public ServiceResult Delete(string id) => new(true, string.Empty);
        public ServiceResult Restore(string id) => new(true, string.Empty);
        public ServiceResult Choose(string id) => new(true, string.Empty);
    }

    [Fact]
    public void StaggerClock_Ragdoll_and_PairedRecordReader_guard_edge_cases()
    {
        var clock = new StaggerClock();
        clock.ForceKnockdown(0.3);
        clock.Tick(0.05);
        clock.Tick(0.05);
        clock.Tick(0.05);
        Assert.Equal(StaggerState.Recovering, clock.State);

        var part = new BodyPartData(1, null, "Head", 1f, BodyPartData.SeverableFlag, 100, null);
        Assert.Equal(DismemberHit.None, RagdollRules.Evaluate(50f, part, lethal: true, explosive: false, gmsts: null!, roll: 0.0));

        Assert.False(PairedRecordReader.Truthy("NaN"));
        Assert.False(PairedRecordReader.Truthy("Infinity"));
        Assert.True(PairedRecordReader.Truthy("1"));
    }

    [Fact]
    public void MovementGate_RigBake_IniDocument_and_LipTrack_guard_backoff_notify_and_nan()
    {
        int calls = 0;
        var session = new MovementReadSession<string>("builtin", () => { calls++; throw new InvalidOperationException("fail"); });
        Assert.Equal("builtin", session.Current(hasLoadOrder: true, sessionId: 1, lockHeld: false));
        Assert.Equal("builtin", session.Current(hasLoadOrder: true, sessionId: 1, lockHeld: false));
        Assert.Equal("builtin", session.Current(hasLoadOrder: true, sessionId: 1, lockHeld: false));
        Assert.Equal("builtin", session.Current(hasLoadOrder: true, sessionId: 1, lockHeld: true));
        Assert.Equal("builtin", session.Current(hasLoadOrder: true, sessionId: 1, lockHeld: true));
        Assert.Equal("builtin", session.Current(hasLoadOrder: true, sessionId: 1, lockHeld: true));
        Assert.Equal("builtin", session.Current(hasLoadOrder: true, sessionId: 1, lockHeld: false));
        Assert.Equal(4, session.RetryIn);
        Assert.Equal(3, calls);

        var gate = new RigBakeFlightGate();
        int secondCalled = 0;
        gate.TryJoinOrStart("rigA", (_, _) => throw new InvalidOperationException("boom"));
        gate.TryJoinOrStart("rigA", (ok, baked) => { if (ok && baked) secondCalled++; });
        Assert.Throws<InvalidOperationException>(() => gate.CompleteAndNotify("rigA", ok: true, baked: true));
        Assert.Equal(1, secondCalled);

        var doc = new Fo4IniDocument();
        Assert.Throws<ArgumentException>(() => doc.Set("General", "sName", "ok\n[Injected]\nk=v"));

        int slotCount = MouthShape.FaceJawOpenSlot + 1;
        var weights = new float[slotCount];
        weights[MouthShape.FaceJawOpenSlot] = float.NaN;
        var track = new LipTrack(new LipAnimation(1, 0, 0, 0, weights) { FaceMorphCount = slotCount });
        Assert.Equal(0f, track.JawOpen(0.0));
    }

    [Fact]
    public void SleepWait_MusicRecordReader_and_ProfilePicker_guard_non_finite_nul_and_retry()
    {
        var ctx = new OpenCommonwealth.Services.Ui.Dialogs.SleepWaitContext { Mode = WaitMode.Sleep, Hours = 4, BedIsSleepFurniture = true };
        var sleepSettings = new SleepWaitSettings(1, 24, 0, 0.1, null, null);
        Assert.Equal(0.0, SleepWaitService.Apply(ctx, sleepSettings, new GameClock(1, 480), double.NaN, 100).HealAmount);
        Assert.Equal(0.0, SleepWaitService.Apply(ctx, sleepSettings, new GameClock(1, 480), 50, double.PositiveInfinity).HealAmount);

        var reader = new FakeRecordReader();
        var rec = reader.Add("000010:Test.esm", "MUST", "Track1");
        rec.Scalars["MUST\\TrackFileName"] = "\0 music/track1.xwm ";
        var track = MusicRecordReader.ReadMusicTrack(reader, "000010:Test.esm");
        Assert.NotNull(track);
        Assert.Equal("music/track1.xwm", track!.FilePath);

        var store = new StubProfileStore();
        var picker = new ProfilePickerModel(store);
        Assert.True(picker.RequestRename());
        Assert.False(picker.Rename("   "));
        Assert.True(picker.Rename("SoleSurvivor"));
        Assert.Equal("SoleSurvivor", store.Profiles[0].Name);

        var perkEntry = new PerkChartEntry("p1", "Toughness", PerkChartKind.Perk, 0, 0, 1, new[] { new PerkRankInfo("desc") }, true);
        var perkCtrl = new PerkChartController(PerkChartMode.Spend);
        perkCtrl.SetSnapshot(new PerkChartSnapshot(1, 5, 1, new[] { 5, 5, 5, 5, 5, 5, 5 }, new[] { perkEntry }));
        perkCtrl.Handle(MenuInputAction.Accept);
        perkCtrl.Confirm();
        int perkChanged = 0;
        perkCtrl.Changed += () => perkChanged++;
        perkCtrl.Tick(double.PositiveInfinity);
        Assert.Equal(0, perkChanged);
        perkCtrl.Tick(PerkChartController.ChoiceTimeoutSeconds + 1.0);
        Assert.Equal(1, perkChanged);
    }
}
