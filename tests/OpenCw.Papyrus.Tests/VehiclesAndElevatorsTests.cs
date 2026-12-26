using System;
using System.Numerics;
using OpenCommonwealth;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Placement;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class VehiclesAndElevatorsTests
{
    [Fact]
    public void ActorMountStateTracksRidersSeatsEventsAndDoorGun()
    {
        var state = new ActorMountState();
        string? enteredRider = null;
        string? enteredMount = null;
        DoorGunFireEvent? lastShot = null;
        state.PlayerEnteredVertibird += (rider, mount) => { enteredRider = rider; enteredMount = mount; };
        state.DoorGunFired += evt => lastShot = evt;

        Assert.True(state.Mount("00000014:Fallout4.esm", "0001ABCD:Fallout4.esm", "seat_gunner", isPlayer: true, new Vector3(1f, 0.5f, 0f), isVertibird: true));
        Assert.Equal("00000014:Fallout4.esm", enteredRider);
        Assert.Equal("0001ABCD:Fallout4.esm", enteredMount);
        Assert.True(state.IsRidingMount("00000014:Fallout4.esm"));
        Assert.True(state.IsPlayerRiding());
        Assert.True(state.IsPlayersLastRiddenMount("0001ABCD:Fallout4.esm"));
        Assert.Equal("seat_gunner", state.EntryOf("00000014:Fallout4.esm")?.SeatKey);

        Assert.False(state.RecordDoorGunShot("00000014:Fallout4.esm", new Vector3(0f, 0f, -1f), out _));
        state.AttachDoorGun("0001ABCD:Fallout4.esm", "000E1A18:Fallout4.esm");
        Assert.True(state.RecordDoorGunShot("00000014:Fallout4.esm", new Vector3(0f, 0f, -2f), out var shot));
        Assert.NotNull(shot);
        Assert.Equal("000E1A18:Fallout4.esm", shot!.WeaponKey);
        Assert.Equal(-1f, shot.AimDirection.Z, 4);
        Assert.Equal(shot, lastShot);

        Assert.True(state.Dismount("00000014:Fallout4.esm"));
        Assert.False(state.IsRidingMount("00000014:Fallout4.esm"));
        Assert.False(state.IsPlayerRiding());
        Assert.True(state.IsPlayersLastRiddenMount("0001ABCD:Fallout4.esm"));
    }

    [Fact]
    public void VertibirdTravelRouteTransitionsTakeoffCruiseLandingWithClearance()
    {
        var state = new ActorMountState();
        var origin = new Vector3(0f, 2f, 0f);
        var destination = new Vector3(120f, 4f, -80f);
        state.BeginTravelRoute("vbird_1", origin, destination, speedMetersPerSecond: 40f, cruiseAltitudeMeters: 30f);

        Assert.True(state.IsFlying("vbird_1"));
        Assert.Equal(ActorFlightPhase.TakingOff, state.FlightPhaseOf("vbird_1"));

        bool sawCruise = false;
        bool sawLanding = false;
        bool arrived = false;
        for (int i = 0; i < 400; i++)
        {
            var step = state.StepTravelRoute("vbird_1", 0.1f, groundHeight: 10f);
            Assert.NotNull(step);
            if (step!.Phase == ActorFlightPhase.Cruising)
            {
                sawCruise = true;
                Assert.True(step.Position.Y >= 18f);
            }
            if (step.Phase == ActorFlightPhase.Landing) sawLanding = true;
            if (step.Arrived)
            {
                arrived = true;
                Assert.Equal(ActorFlightPhase.Grounded, step.Phase);
                Assert.True(Vector3.Distance(step.Position, destination) < 0.01f);
                break;
            }
        }
        Assert.True(sawCruise);
        Assert.True(sawLanding);
        Assert.True(arrived);
        Assert.False(state.IsFlying("vbird_1"));
    }

    [Fact]
    public void AllowFlyingDisablingGroundsActor()
    {
        var state = new ActorMountState();
        state.SetFlightPhase("vbird_2", ActorFlightPhase.Cruising);
        Assert.True(state.IsFlying("vbird_2"));
        state.SetAllowFlying("vbird_2", false);
        Assert.False(state.AllowsFlying("vbird_2"));
        Assert.False(state.IsFlying("vbird_2"));
        Assert.Equal(0, state.FlyingStateInt("vbird_2"));

        state.BeginTravelRoute("vbird_3", Vector3.Zero, new Vector3(100f, 0f, 0f));
        state.SetAllowFlying("vbird_3", false);
        Assert.Null(state.StepTravelRoute("vbird_3", 0.25f));
        Assert.Equal(ActorFlightPhase.Grounded, state.FlightPhaseOf("vbird_3"));
        Assert.NotNull(state.RouteOf("vbird_3"));
    }

    [Fact]
    public void MountFlightRowsEvaluatesCtdaMountAndFlightFunctions()
    {
        var subject = new ActorFacts(null, null, null, null, null, false, IsRidingMount: true, IsFlying: true, FlyingState: (int)ActorFlightPhase.Cruising);
        var player = new ActorFacts(null, null, null, null, null, false, IsRidingMount: false, IsFlying: false, FlyingState: 0);

        Assert.NotNull(ConditionFunctions.IsRidingMount);
        Assert.True(MountFlightRows.Answers(ConditionFunctions.IsRidingMount!.Value));
        Assert.True(MountFlightRows.TryEvaluate(ConditionFunctions.IsRidingMount!.Value, subject, player, out var riding));
        Assert.Equal(1.0, riding);

        Assert.NotNull(ConditionFunctions.GetIsFlying);
        Assert.True(MountFlightRows.TryEvaluate(ConditionFunctions.GetIsFlying!.Value, subject, player, out var flying));
        Assert.Equal(1.0, flying);

        Assert.NotNull(ConditionFunctions.GetFlyingState);
        Assert.True(MountFlightRows.TryEvaluate(ConditionFunctions.GetFlyingState!.Value, subject, player, out var fstate));
        Assert.Equal((double)ActorFlightPhase.Cruising, fstate);

        Assert.NotNull(ConditionFunctions.IsPlayerRiding);
        Assert.True(MountFlightRows.TryEvaluate(ConditionFunctions.IsPlayerRiding!.Value, subject, player, out var pcRiding));
        Assert.Equal(0.0, pcRiding);
    }

    [Fact]
    public void PackageFlightSupportsTakeoffWaypointsClearanceBankingAndLanding()
    {
        var takeoff = new PackageFlight(HeightMeters: 15f, Mode: PackageFlightMode.TakeOff, ClearanceMeters: 10f);
        var tStep = takeoff.StepFlight(Vector3.Zero, Vector3.Zero, 5f, 0.25f, 0f, 0f, groundHeight: 2f);
        Assert.Equal(ActorFlightPhase.TakingOff, tStep.Phase);
        Assert.True(tStep.Position.Y >= 5f);

        var orbitFrom = new Vector3(12f, 5f, 0f);
        var orbit = new PackageFlight(HeightMeters: 20f, RingMeters: 12f, Turn: 1, Mode: PackageFlightMode.Orbit, ClearanceMeters: 10f);
        var oStep = orbit.StepFlight(orbitFrom, Vector3.Zero, 4f, 0.25f, 0f, 0f, groundHeight: 15f);
        Assert.Equal(ActorFlightPhase.Cruising, oStep.Phase);
        Assert.True(oStep.Position.Y > orbitFrom.Y);
        Assert.True(Vector3.Distance(orbitFrom, oStep.Position) <= 4f + 1e-4f);
        Assert.True(MathF.Abs(oStep.RollRadians) > 0.001f);

        var wpFlight = new PackageFlight(
            HeightMeters: 10f,
            Mode: PackageFlightMode.Travel,
            ClearanceMeters: 5f,
            Waypoints: [new Vector3(2f, 10f, 0f), new Vector3(20f, 10f, 0f)],
            WaypointReachMeters: 3f);
        var wStep = wpFlight.StepFlight(Vector3.Zero, Vector3.Zero, 3f, 0.25f, 0f, 0f, groundHeight: 8f, waypointIndex: 0);
        Assert.Equal(1, wStep.WaypointIndex);
        Assert.True(wStep.Position.Y > 0f);
        Assert.True(Vector3.Distance(Vector3.Zero, wStep.Position) <= 3f + 1e-4f);

        var land = new PackageFlight(Mode: PackageFlightMode.Land);
        var lStep = land.StepFlight(new Vector3(0f, 2f, 0f), Vector3.Zero, 5f, 0.25f, 0f, 0f, groundHeight: 0f);
        Assert.Equal(ActorFlightPhase.Grounded, lStep.Phase);
        Assert.True(lStep.ReachedGoal);
        Assert.Equal(0f, lStep.Position.Y, 4);
    }

    [Fact]
    public void ReferenceTranslationTrackInterpolatesRotationSplineAndAlmostComplete()
    {
        var linear = new ReferenceTranslationTrack(
            0, 0, 0, 10, 0, 0, speedMetersPerSecond: 10.0,
            startRx: 0, startRy: 0.1, startRz: 0,
            targetRx: 0, targetRy: -0.1, targetRz: 0,
            maxRotationSpeedRadiansPerSecond: 1.0);
        var half = linear.StepMotion(0.5);
        Assert.False(half.Completed);
        Assert.False(half.AlmostCompleted);
        Assert.Equal(5.0, half.X, 4);
        Assert.True(half.Ry < 0.09);

        var almost = linear.StepMotion(0.45);
        Assert.True(almost.AlmostCompleted);
        Assert.False(almost.Completed);

        var done = linear.StepMotion(0.2);
        Assert.False(done.AlmostCompleted);
        Assert.True(done.Completed);
        Assert.Equal(10.0, done.X, 4);
        Assert.Equal(-0.1, done.Ry, 4);

        var spline = new ReferenceTranslationTrack(
            0, 0, 0, 10, 0, 0, speedMetersPerSecond: 10.0,
            splineTangentMagnitude: 8.0, useSpline: true,
            startDirX: 0, startDirY: 1, startDirZ: 0,
            endDirX: 1, endDirY: 0, endDirZ: 0);
        var mid = spline.StepMotion(0.5);
        Assert.True(mid.Y > 0.5);
        Assert.False(mid.Completed);
        var end = spline.StepMotion(0.5);
        Assert.True(end.Completed);
        Assert.Equal(10.0, end.X, 4);
        Assert.Equal(0.0, end.Y, 4);
    }

    [Fact]
    public void ReferenceTranslationTrackDetectsExteriorCellBoundaryCrossing()
    {
        double cellSize = 58.514;
        Assert.False(ReferenceTranslationTrack.CrossedExteriorCell(10.0, -10.0, 20.0, -20.0, cellSize));
        Assert.True(ReferenceTranslationTrack.CrossedExteriorCell(55.0, -10.0, 62.0, -10.0, cellSize));
        Assert.True(ReferenceTranslationTrack.CrossedExteriorCell(10.0, -55.0, 10.0, -62.0, cellSize));
    }

    [Fact]
    public void TranslationEventsAreDispatchedThroughGameSession()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate), gate);
        var owner = PapyrusOwnerId.ForPlacedReference("00010000:Fallout4.esm", "00010001:Fallout4.esm");
        var player = PapyrusOwnerId.ForPlacedReference("00000007:Fallout4.esm", "00000014:Fallout4.esm");
        Assert.NotNull(session.TranslationAlmostComplete(owner));
        Assert.NotNull(session.TranslationFailed(owner));
        Assert.NotNull(session.TranslationComplete(owner));
        PlayerRemoteEvents.EnteredVertibird(session, player, owner);
    }

    [Fact]
    public void ActorMountStateCaptureAndRestoreRoundTripsAllStateAndRouteProgress()
    {
        var state = new ActorMountState();
        const string player = "00000014:Fallout4.esm";
        const string mount = "0001ABCD:Fallout4.esm";
        const string gun = "000E1A18:Fallout4.esm";
        Assert.True(state.Mount(player, mount, "seat_gunner", isPlayer: true, new Vector3(1f, 0.5f, 0f)));
        state.AttachDoorGun(mount, gun);
        state.SetAllowFlying("grounded_actor", false);
        state.BeginTravelRoute(mount, Vector3.Zero, new Vector3(100f, 0f, -50f), speedMetersPerSecond: 25f, cruiseAltitudeMeters: 30f);
        var stepped = state.StepTravelRoute(mount, 0.5f);
        Assert.NotNull(stepped);
        var snapshot = state.Capture();
        var capturedPos = state.RouteOf(mount)!.CurrentPosition;
        var capturedPhase = state.FlightPhaseOf(mount);

        // Mutate live state after capture to confirm the snapshot is independent.
        state.StepTravelRoute(mount, 1.0f);
        state.Clear();
        Assert.False(state.IsPlayerRiding());
        Assert.Null(state.DoorGunOf(mount));
        Assert.Null(state.RouteOf(mount));
        Assert.True(state.AllowsFlying("grounded_actor"));
        Assert.False(state.IsPlayersLastRiddenMount(mount));

        state.Restore(snapshot);
        Assert.True(state.IsPlayerRiding());
        Assert.Single(state.RidersOf(mount));
        Assert.Equal("seat_gunner", state.EntryOf(player)?.SeatKey);
        Assert.Equal(gun, state.DoorGunOf(mount));
        Assert.False(state.AllowsFlying("grounded_actor"));
        Assert.True(state.IsPlayersLastRiddenMount(mount));
        Assert.Equal(capturedPhase, state.FlightPhaseOf(mount));
        Assert.Equal(capturedPos, state.RouteOf(mount)!.CurrentPosition);
    }
}
