using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using V12.Basic.Player;
using V12.Basic.Scene;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Physics;
using V12.Vehicle;
using V12.Vehicle.Rail;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers the rail package from the pure curve up: arc-length sampling and
/// projection, then the dynamic carrier guided by capped spring forces on a
/// real physics backend, where derailing is what happens when the rails cannot
/// hold it any more.
/// </summary>
public sealed class RailTests
{
    private const float Dt = 1f / 60f;

    // ── RailPath ──────────────────────────────────────────────────────────────

    [Fact]
    public void StraightPath_SamplesUniformArcLengthAndFrames()
    {
        var path = StraightPath(20f);

        Assert.False(path.Closed);
        Assert.Equal(20f, path.Length, 2);

        RailFrame start = path.Sample(0f);
        AssertVec(new Vector3(0f, 0f, 0f), start.Position);
        AssertVec(-Vector3.UnitZ, start.Tangent);
        AssertVec(Vector3.UnitX, start.Right);
        AssertVec(Vector3.UnitY, start.Up);

        AssertVec(new Vector3(0f, 0f, -10f), path.Sample(10f).Position);
        AssertVec(new Vector3(0f, 0f, -20f), path.Sample(25f).Position);
        AssertVec(new Vector3(0f, 0f, -20f), path.Sample(500f).Position);
    }

    [Fact]
    public void CirclePath_WrapsAndHasOrthonormalFrames()
    {
        var path = MakeCircle(20f, 8);

        Assert.True(path.Closed);
        Assert.InRange(path.Length, 124f, 127f);

        RailFrame start = path.Sample(0f);
        RailFrame wrapped = path.Sample(path.Length);
        AssertVec(start.Position, wrapped.Position);
        AssertVec(start.Tangent, wrapped.Tangent);

        for (int i = 0; i < 16; i++)
        {
            RailFrame frame = path.Sample(path.Length * i / 16f);
            Assert.Equal(1f, frame.Tangent.Length(), 3);
            Assert.Equal(1f, frame.Right.Length(), 3);
            Assert.Equal(1f, frame.Up.Length(), 3);
            Assert.Equal(0f, Vector3.Dot(frame.Tangent, frame.Right), 3);
            Assert.Equal(0f, Vector3.Dot(frame.Tangent, frame.Up), 3);
            Assert.Equal(0f, Vector3.Dot(frame.Right, frame.Up), 3);

            // Every frame point sits on the circle.
            float radius = new Vector2(frame.Position.X, frame.Position.Z).Length();
            Assert.InRange(radius, 19.7f, 20.3f);
        }
    }

    [Fact]
    public void Project_FindsNearestPointOnCurveAndHonoursHintWindow()
    {
        var path = MakeCircle(30f, 12);

        // Just outside the circle's +X point: nearest s is the seam at 0.
        RailSample outside = path.Project(new Vector3(33f, 0f, 0f));
        float seamDelta = MathF.Min(outside.S, path.Length - outside.S);
        Assert.True(seamDelta < 0.5f, $"expected the seam, got s={outside.S}");
        Assert.Equal(3f, Vector3.Distance(outside.Frame.Position, new Vector3(33f, 0f, 0f)), 1);

        // The opposite side of the loop, with a hint near that branch, stays there.
        float quarter = path.Length * 0.5f;
        RailFrame opposite = path.Sample(quarter);
        Vector3 beyond = opposite.Position + Vector3.Normalize(new Vector3(opposite.Position.X, 0f, opposite.Position.Z));
        RailSample hinted = path.Project(beyond + (beyond - opposite.Position) * 2f, quarter);
        Assert.True(path.SDelta(hinted.S, quarter) < 1.5f,
            $"hint should keep the projection on its branch: s={hinted.S}, hint={quarter}");
    }

    [Fact]
    public void MovingTrackPoint_RebuildsPathAndBumpsVersion()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("RailEdit");
        RailTrackComponent track = world.SpawnRailLoop("Loop", Vector3.Zero, 20f, segments: 8);

        float lengthBefore = track.Length;
        int versionBefore = track.Version;
        Assert.Equal(8, track.Path.SegmentCount);

        IWorldElement point = track.Owner!.Children.First(c => c.GetComponent<RailPointComponent>() is not null);
        Vector3 moved = point.LocalTransform.Position;
        moved.X += 15f;
        point.LocalTransform = new TRS(moved, point.LocalTransform.Rotation, point.LocalTransform.Scale);

        float lengthAfter = track.Length;
        Assert.NotEqual(lengthBefore, lengthAfter);
        Assert.True(track.Version > versionBefore, "moving a point should bump the path version");
    }

    [Fact]
    public void PointRotation_BanksTheTrackFrameAtThatPoint()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("RailRoll");

        var trackElement = new Element("Track");
        world.AddElement(trackElement);
        trackElement.AddComponent(new RailTrackComponent { Closed = false, Gauge = 1.435f });

        // Straight line along -Z with zero handles. The middle point is rolled
        // 30 degrees around its forward axis: rotating a point element must
        // bank the track frame there, not just rotate its (zero) handles.
        Vector3[] positions =
        {
            new(0f, 0f, 0f),
            new(0f, 0f, -20f),
            new(0f, 0f, -40f),
        };
        Quaternion rolled = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30f * MathF.PI / 180f);

        for (int i = 0; i < positions.Length; i++)
        {
            var point = new Element($"Point{i}");
            point.LocalTransform = new TRS(
                positions[i],
                i == 1 ? rolled : Quaternion.Identity,
                Vector3.One);
            point.AddComponent(new RailPointComponent());
            trackElement.AddChild(point);
        }

        var track = trackElement.GetComponent<RailTrackComponent>()!;

        RailFrame atRolledPoint = track.Path.Sample(20f);
        Vector3 expectedUp = Vector3.Transform(Vector3.UnitY, rolled);
        Assert.True(Vector3.Dot(atRolledPoint.Up, expectedUp) > 0.99f,
            $"rolled point should bank the frame: up={atRolledPoint.Up}, expected ~{expectedUp}");
        Assert.True(MathF.Abs(atRolledPoint.Up.Y - MathF.Cos(30f * MathF.PI / 180f)) < 0.02f,
            $"frame up should tilt by 30 degrees, got up.Y={atRolledPoint.Up.Y:F3}");

        // The far end is unrotated again, so the frame is upright there.
        RailFrame atEnd = track.Path.Sample(40f);
        Assert.True(Vector3.Dot(atEnd.Up, Vector3.UnitY) > 0.99f,
            $"unrotated end point should keep an upright frame, got up={atEnd.Up}");

        // Orthonormality is preserved under the rolled frame.
        Assert.Equal(0f, Vector3.Dot(atRolledPoint.Tangent, atRolledPoint.Up), 3);
        Assert.Equal(0f, Vector3.Dot(atRolledPoint.Right, atRolledPoint.Up), 3);
        Assert.Equal(1f, atRolledPoint.Up.Length(), 3);
    }

    [Fact]
    public void PointPitchAndYaw_SteerTheTangentAtThatPoint()
    {
        // Straight points along -Z with zero handles. Rotating the middle
        // point pitched (around X, nose up) and yawed should steer the
        // tangent there: the point's forward axis becomes the curve tangent.
        var root = new GameRoot();
        var world = root.CreateWorld("RailPitch");

        var trackElement = new Element("Track");
        world.AddElement(trackElement);
        trackElement.AddComponent(new RailTrackComponent { Closed = false, Gauge = 1.435f });

        Vector3[] positions =
        {
            new(0f, 0f, 0f),
            new(0f, 0f, -20f),
            new(0f, 0f, -40f),
        };

        // Pitch nose-up by 30 degrees around X, then yaw 20 degrees.
        Quaternion pitched = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 30f * MathF.PI / 180f)
                             * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 20f * MathF.PI / 180f);
        // Composition above is for building the expected forward only; the
        // element rotation itself is a single quaternion with both effects.
        Vector3 expectedForward = Vector3.Transform(-Vector3.UnitZ, pitched);

        for (int i = 0; i < positions.Length; i++)
        {
            var point = new Element($"Point{i}");
            point.LocalTransform = new TRS(
                positions[i],
                i == 1 ? pitched : Quaternion.Identity,
                Vector3.One);
            point.AddComponent(new RailPointComponent());
            trackElement.AddChild(point);
        }

        var track = trackElement.GetComponent<RailTrackComponent>()!;

        RailFrame atPoint = track.Path.Sample(20f);
        Assert.True(Vector3.Dot(atPoint.Tangent, expectedForward) > 0.99f,
            $"pitched/yawed point should steer the tangent to its forward axis: tangent={atPoint.Tangent}, expected ~{expectedForward}");
        Assert.True(atPoint.Tangent.Y > 0.2f,
            $"pitch should climb through the point, tangent.Y={atPoint.Tangent.Y:F3}");

        // Endpoints stay exactly on the authored point positions (the curved
        // path is longer than the 40 m chord, so sample by path length).
        AssertVec(new Vector3(0f, 0f, 0f), track.Path.Sample(0f).Position);
        AssertVec(new Vector3(0f, 0f, -40f), track.Path.Sample(track.Path.Length).Position);
    }

    [Fact]
    public void UpHintAndRollDegrees_StackInTheFrame()
    {
        // Hint tilts up 30 degrees around the -Z travel direction (negative
        // around +Z); RollDegrees adds another 30 in the same rotational
        // sense (positive rolls the right edge down).
        Quaternion hintRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -30f * MathF.PI / 180f);
        Vector3 hint = Vector3.Transform(Vector3.UnitY, hintRotation);

        var path = RailPath.Create(new[]
        {
            new RailPathPoint(new Vector3(0f, 0f, 0f), Vector3.Zero, Vector3.Zero, RollDegrees: 30f, UpHint: hint),
            new RailPathPoint(new Vector3(0f, 0f, -20f), Vector3.Zero, Vector3.Zero, RollDegrees: 30f, UpHint: hint),
        }, closed: false);

        RailFrame frame = path.Sample(10f);
        Assert.True(MathF.Abs(frame.Up.Y - 0.5f) < 0.02f,
            $"hint 30 + roll 30 should tilt up by 60 degrees (up.Y=0.5), got up={frame.Up}");
        Assert.True(Vector3.Dot(frame.Tangent, frame.Up) > -0.001f && Vector3.Dot(frame.Tangent, frame.Up) < 0.001f,
            $"frame must stay orthonormal, tangent·up={Vector3.Dot(frame.Tangent, frame.Up):F4}");
    }

    [Fact]
    public void TrackRender_GeneratesMeshAndRebuildsWhenAPointMoves()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("RailRender");
        RailTrackComponent track = world.SpawnRailLoop("Loop", Vector3.Zero, 25f, segments: 8);
        var render = track.Owner!.GetComponent<RailTrackRenderComponent>()!;

        render.Update(Dt);

        Assert.NotNull(render.Mesh);
        var mesh = render.Mesh!;
        Assert.Equal(MeshShape.Custom, mesh.Shape);
        Assert.True(mesh.CustomMeshPoints is { Length: > 300 }, "rail sweep should produce vertices");
        Assert.Equal(0, mesh.CustomIndices!.Length % 3);
        Assert.Equal(track.Version, render.BuiltVersion);

        double[] before = (double[])mesh.CustomMeshPoints!.Clone();
        int rebuildsBefore = render.RebuildCount;

        IWorldElement point = track.Owner.Children.First(c => c.GetComponent<RailPointComponent>() is not null);
        Vector3 moved = point.LocalTransform.Position;
        moved.X += 12f;
        point.LocalTransform = new TRS(moved, point.LocalTransform.Rotation, point.LocalTransform.Scale);

        render.Update(Dt);

        Assert.Equal(rebuildsBefore + 1, render.RebuildCount);
        Assert.Equal(track.Version, render.BuiltVersion);
        Assert.False(before.SequenceEqual(mesh.CustomMeshPoints!),
            "moving a rail point should regenerate the rail mesh");
    }

    // ── Guidance physics ──────────────────────────────────────────────────────

    [Fact]
    public void Carrier_RestsOnStraightRailWithoutDerailing()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;

        var path = StraightPath(200f);
        var body = CreateCarriageBody(backend, new Vector3(2f, 2f, 6f), 1_000f);
        var dynamics = CreateDynamics(1_000f, bogieOffset: 1.5f);
        dynamics.Place(body, path, 10f);

        for (int i = 0; i < 180; i++)
        {
            dynamics.Step(backend, body, path, default, Dt);
            service.Step(Dt);
        }

        Assert.False(dynamics.IsDerailed, $"unexpected derail: {dynamics.DerailReason}");
        Assert.True(MathF.Abs(body.Position.X) < 0.1f, $"lateral drift x={body.Position.X:F3}");
        Assert.True(MathF.Abs(body.Position.Y - 1f) < 0.25f, $"height y={body.Position.Y:F3}");
        Assert.True(MathF.Abs(body.Position.Z + 10f) < 0.5f, $"longitudinal drift z={body.Position.Z:F3}");
        Assert.Equal(9_810f, dynamics.TotalLoad, 0); // 1000 kg * 9.81 within a few newtons
    }

    [Fact]
    public void Throttle_DrivesAlongTheRailLimitedByAdhesion()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;

        var path = StraightPath(300f);
        var body = CreateCarriageBody(backend, new Vector3(2f, 2f, 6f), 1_000f);
        var dynamics = CreateDynamics(1_000f, bogieOffset: 1.5f);
        dynamics.Place(body, path, 0f);

        var command = new RailDriveCommand { DriveForce = 20_000f };
        for (int i = 0; i < 180; i++)
        {
            dynamics.Step(backend, body, path, command, Dt);
            service.Step(Dt);
            if (dynamics.IsDerailed)
                break;
        }

        Assert.False(dynamics.IsDerailed, $"unexpected derail: {dynamics.DerailReason}");
        Assert.True(dynamics.ForwardSpeed > 3f, $"speed={dynamics.ForwardSpeed:F2}");
        Assert.True(body.Position.Z < -4f, $"should drive toward -Z, z={body.Position.Z:F2}");
        Assert.True(dynamics.AppliedDriveForce <= 0.22f * dynamics.TotalLoad + 5f,
            $"traction {dynamics.AppliedDriveForce:F0} N exceeded adhesion cap");
        Assert.True(dynamics.AdhesionUsage > 0.9f, $"expected adhesion saturation, got {dynamics.AdhesionUsage:F2}");
    }

    [Fact]
    public void Brake_StopsTheCarrierAndHoldsIt()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;

        var path = StraightPath(300f);
        var body = CreateCarriageBody(backend, new Vector3(2f, 2f, 6f), 1_000f);
        var dynamics = CreateDynamics(1_000f, bogieOffset: 1.5f);
        dynamics.Place(body, path, 0f);

        var drive = new RailDriveCommand { DriveForce = 20_000f };
        for (int i = 0; i < 120; i++)
        {
            dynamics.Step(backend, body, path, drive, Dt);
            service.Step(Dt);
        }

        float speedBefore = dynamics.ForwardSpeed;
        Assert.True(speedBefore > 2f, $"never got moving: {speedBefore:F2}");

        var brake = new RailDriveCommand { BrakeForce = 30_000f };
        for (int i = 0; i < 180; i++)
        {
            dynamics.Step(backend, body, path, brake, Dt);
            service.Step(Dt);
        }

        Assert.False(dynamics.IsDerailed);
        Assert.True(MathF.Abs(dynamics.ForwardSpeed) < 0.3f, $"did not stop: {dynamics.ForwardSpeed:F2}");
    }

    [Fact]
    public void CurveAtModerateSpeed_StaysOnTheRail()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;

        var path = MakeCircle(40f, 12);
        var body = CreateCarriageBody(backend, new Vector3(2f, 2f, 6f), 1_000f);
        var dynamics = CreateDynamics(1_000f, bogieOffset: 1.5f);
        dynamics.Place(body, path, 0f);
        body.LinearVelocity = path.Sample(0f).Tangent * 8f;

        for (int i = 0; i < 300; i++)
        {
            dynamics.Step(backend, body, path, default, Dt);
            service.Step(Dt);
            if (dynamics.IsDerailed)
                break;
        }

        Assert.False(dynamics.IsDerailed, $"8 m/s around a 40 m curve should hold: {dynamics.DerailReason}");
        float radius = new Vector2(body.Position.X, body.Position.Z).Length();
        Assert.InRange(radius, 38f, 42f);
        Assert.True(dynamics.S > 20f, $"carrier should have travelled along the loop: s={dynamics.S:F1}");
    }

    [Fact]
    public void CurveAtHighSpeed_DerailsAndFalls_FreeAndCanRerail()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;

        var path = MakeCircle(40f, 12);
        var body = CreateCarriageBody(backend, new Vector3(2f, 2f, 6f), 1_000f);
        var dynamics = CreateDynamics(1_000f, bogieOffset: 1.5f);
        dynamics.Place(body, path, 0f);
        body.LinearVelocity = path.Sample(0f).Tangent * 30f;

        bool derailed = false;
        for (int i = 0; i < 60 && !derailed; i++)
        {
            dynamics.Step(backend, body, path, default, Dt);
            service.Step(Dt);
            derailed = dynamics.IsDerailed;
        }

        Assert.True(derailed, "30 m/s around a 40 m curve should derail");
        Assert.Equal(RailDerailReason.LateralForce, dynamics.DerailReason);

        for (int i = 0; i < 60; i++)
            service.Step(Dt);

        Assert.True(body.Position.Y < -1f, $"a derailed body should fall freely, y={body.Position.Y:F2}");

        dynamics.Place(body, path, 0f);
        Assert.False(dynamics.IsDerailed);
        Assert.Equal(RailDerailReason.None, dynamics.DerailReason);

        for (int i = 0; i < 60; i++)
        {
            dynamics.Step(backend, body, path, default, Dt);
            service.Step(Dt);
        }

        Assert.False(dynamics.IsDerailed);
        Assert.True(MathF.Abs(body.Position.Y - 1f) < 0.3f, $"re-railed height y={body.Position.Y:F2}");
    }

    [Fact]
    public void SingleBeamGuide_StaysUprightWithRollServo()
    {
        using var service = CreateService();
        var backend = (IPhysicsBackend)service;

        var path = MakeCircle(30f, 12);
        var body = CreateCarriageBody(backend, new Vector3(1.6f, 2f, 6f), 800f);
        var dynamics = new RailGuideDynamics { Settings = RailGuideSettings.ForMass(800f, 2, gauge: 0f) };
        dynamics.AddGuidePoint(new Vector3(0f, -1f, -1.5f));
        dynamics.AddGuidePoint(new Vector3(0f, -1f, 1.5f));
        dynamics.Place(body, path, 0f);
        body.LinearVelocity = path.Sample(0f).Tangent * 6f;

        for (int i = 0; i < 240; i++)
        {
            dynamics.Step(backend, body, path, default, Dt);
            service.Step(Dt);
            if (dynamics.IsDerailed)
                break;
        }

        Assert.False(dynamics.IsDerailed, $"single-beam carrier derailed: {dynamics.DerailReason}");
        Vector3 up = Vector3.Transform(Vector3.UnitY, body.Rotation);
        Assert.True(up.Y > 0.9f, $"carrier should stay upright, up.Y={up.Y:F2}");
    }

    // ── Built track, train and coupling ──────────────────────────────────────

    [Fact]
    public void BuiltTrain_SpawnsCoupledOnTheLoop_AndDrives()
    {
        var root = new GameRoot();
        V12.Basic.BasicRegistry.RegisterAll(root);
        VehicleRegistration.RegisterAll(root);

        var world = root.CreateWorld("RailWorld");
        RailTrackComponent track = world.SpawnRailLoop("Loop", Vector3.Zero, 60f, segments: 12);
        RailTrainInstance train = world.SpawnTrain(track, startDistance: 10f, name: "TestTrain");

        root.Initialize();
        root.SelectWorld(world);
        world.TickingEnabled = true;

        Assert.Equal(3, train.Carriages.Count);
        Assert.NotNull(train.Motor);
        Assert.NotNull(train.DriverSeat);

        // Spawn relaxation leaves coupled anchors coincident, so no coupler
        // starts preloaded and yanks a carriage off the rails on tick one.
        for (int i = 1; i < train.Carriages.Count; i++)
        {
            var prev = train.Carriages[i - 1];
            var cur = train.Carriages[i];
            Vector3 a0 = Vector3.Transform(prev.Coupler!.RearAnchor, prev.Element.LocalTransform.Rotation) + prev.Element.LocalTransform.Position;
            Vector3 b0 = Vector3.Transform(cur.Coupler!.FrontAnchor, cur.Element.LocalTransform.Rotation) + cur.Element.LocalTransform.Position;
            Assert.True(Vector3.Distance(a0, b0) < 0.02f,
                $"coupler {i} starts preloaded by {Vector3.Distance(a0, b0):F3} m");
        }

        for (int i = 0; i < 120; i++)
            root.FixedUpdate(Dt);

        foreach (var carriage in train.Carriages)
        {
            Assert.NotNull(carriage.Carrier.Body);
            Assert.False(carriage.Carrier.IsDerailed,
                $"{carriage.Name} derailed early: {carriage.Carrier.DerailReason}");
        }

        // Each trailing carriage's front coupler owns the joint to the car ahead.
        for (int i = 1; i < train.Carriages.Count; i++)
            Assert.True(train.Carriages[i].Coupler!.IsCoupled, $"carriage {i} is not coupled");

        float spacing = Vector3.Distance(
            train.Carriages[0].Element.LocalTransform.Position,
            train.Carriages[1].Element.LocalTransform.Position);
        Assert.InRange(spacing, 14.5f, 16.5f); // 8 + 0.5 + 7 m centres along the curve

        // Drive: no driver needed for the test, feed full throttle through an
        // input source and make sure the whole consist follows the loop.
        var motor = train.Motor!;
        motor.RequiresDriver = false;
        motor.DesktopInput = false;
        motor.SetInputSource(new ConstantInputSource(1f, 0f));

        Vector3 leadBefore = train.LeadCarrier.Position;
        for (int i = 0; i < 180; i++)
            root.FixedUpdate(Dt);

        Vector3 leadAfter = train.LeadCarrier.Position;
        string driveState =
            $"moved {Vector3.Distance(leadBefore, leadAfter):F2} m, v={train.LeadCarrier.ForwardSpeed:F2} m/s " +
            $"({train.Consist.SpeedKph:F1} km/h), drive={train.LeadCarrier.AppliedDriveForce:F0} N, " +
            $"usage={train.LeadCarrier.AdhesionUsage:F2}, load={train.LeadCarrier.TotalLoad:F0}, " +
            $"throttle={motor.Throttle:F2}, input={motor.InputDebug}, " +
            $"derailed={train.LeadCarrier.IsDerailed} ({train.LeadCarrier.DerailReason})";
        Assert.True(Vector3.Distance(leadBefore, leadAfter) > 3f, "train should have moved: " + driveState);
        Assert.True(train.Consist.SpeedKph > 5f, "speed dropped: " + driveState);

        foreach (var carriage in train.Carriages)
        {
            Assert.False(carriage.Carrier.IsDerailed,
                $"{carriage.Name} derailed while driving: {carriage.Carrier.DerailReason}");
            Vector3 pos = carriage.Carrier.Position;
            float radius = new Vector2(pos.X, pos.Z).Length();
            Assert.InRange(radius, 57.5f, 62.5f);
        }

        // Derail the lead and let it fall; the consist reports it and re-rail
        // puts every member back on the track.
        train.LeadCarrier.Derail();
        for (int i = 0; i < 45; i++)
            root.FixedUpdate(Dt);

        Assert.True(train.Consist.IsAnyDerailed);
        Assert.True(train.LeadCarrier.IsDerailed);
        Assert.True(train.LeadCarrier.Position.Y < 0.5f,
            $"derailed locomotive should have dropped, y={train.LeadCarrier.Position.Y:F2}");

        train.Consist.RerailAll();
        Assert.False(train.LeadCarrier.IsDerailed);
        Assert.True(train.LeadCarrier.Position.Y > 0.5f,
            $"re-railed locomotive should be back on the rail, y={train.LeadCarrier.Position.Y:F2}");
    }

    [Fact]
    public void TrainDemo_BuildsWavyLoopStationAndDrivableTrain()
    {
        var root = new GameRoot();
        V12.Basic.BasicRegistry.RegisterAll(root);
        VehicleRegistration.RegisterAll(root);

        // Simulate the NovaV2 host fallback camera: at startup the loaded
        // world has no camera yet (the bootstrap builds the scene on the first
        // fixed tick), so the host adds GameCamera with IsCurrent = true.
        // The scene must release it or the player view rig yields to it and
        // the static fallback framing wins the screen.
        var world = root.CreateWorld("TrainDemo");
        var fallback = new Element("GameCamera");
        fallback.LocalTransform = new TRS(new Vector3(0f, 2f, 6f), Quaternion.Identity, Vector3.One);
        fallback.AddComponent(new CameraComponent { IsCurrent = true, Fov = 60f, NearClip = 0.05f, FarClip = 500f });
        world.AddElement(fallback);

        TrainDemo.TrainDemoScene.BuildInto(world);
        root.Initialize();
        world.TickingEnabled = true;
        root.SelectWorld(world);

        // The loop is closed, long, and genuinely wavy in height.
        RailTrackComponent track = world.Enumerate()
            .Select(e => e.GetComponent<RailTrackComponent>())
            .OfType<RailTrackComponent>()
            .First();
        Assert.True(track.Closed);
        Assert.True(track.Length > 900f, $"loop too short: {track.Length:F0} m");
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < 64; i++)
        {
            float y = track.Path.Sample(track.Length * i / 64f).Position.Y;
            minY = MathF.Min(minY, y);
            maxY = MathF.Max(maxY, y);
        }

        Assert.True(maxY - minY > 8f, $"loop is not wavy enough: {minY:F1}..{maxY:F1} m");

        // The player starts on the station platform within the seat controller's
        // reach of the cab seat, measured the way the controller measures it
        // (rig body position to seat anchor).
        var player = world.Enumerate().Single(e => e.Name == "Player");
        var seatController = player.GetComponent<VehicleSeatController>();
        Assert.NotNull(seatController);
        var playerBodyElement = world.Enumerate().Single(e => e.Name == "PlayerBody");
        var seatElement = world.Enumerate().Single(e => e.Name == "DriverSeat");
        var seat = seatElement.GetComponent<SeatComponent>()!;
        float spawnToSeat = Vector3.Distance(
            playerBodyElement.WorldTransform.Translation,
            seat.SeatPosition);
        Assert.True(spawnToSeat < seatController!.Reach,
            $"player spawn is {spawnToSeat:F2} m from the cab seat; reach is {seatController.Reach:F2} m");

        for (int i = 0; i < 90; i++)
            root.FixedUpdate(Dt);

        Assert.True(seatController.TryGetNearestSeat(out var nearestSeat) && nearestSeat is not null,
            "player should be able to board the locomotive straight from the station spawn");

        // The host fallback camera seeded above must have been released;
        // otherwise two cameras stay current and the static fallback framing
        // competes with the player view by scene order.
        Assert.False(fallback.GetComponent<CameraComponent>()!.IsCurrent,
            "demo scene should release the host GameCamera fallback");

        // Exactly one current camera in the world, and it is the player's
        // desktop camera. Two current cameras make the fallback view bind by
        // scene order, which is the "camera doesn't work" bug class.
        List<IWorldElement> currentCameras = world.Enumerate()
            .Where(e => e.GetComponent<CameraComponent>() is { IsCurrent: true })
            .ToList();
        Assert.True(currentCameras.Count == 1,
            $"expected exactly one current camera, found {currentCameras.Count}" +
            (currentCameras.Count > 0 ? ": " + string.Join(", ", currentCameras.Select(e => e.Name)) : string.Empty));

        IWorldElement cameraElement = world.Enumerate().Single(e => e.Name == "DesktopCamera");
        var camera = cameraElement.GetComponent<CameraComponent>()!;
        Assert.True(camera.IsCurrent, "the player's desktop camera should be current");
        Assert.Equal(950f, camera.FarClip);

        // The view rig must drive that camera, not some other element.
        var viewRig = player.GetComponent<PlayerViewRigComponent>()!;
        Assert.NotNull(viewRig.DesktopCamera);
        Assert.Same(cameraElement, viewRig.DesktopCamera);
        Assert.True(viewRig.DesktopCamera!.GetComponent<CameraComponent>()!.IsCurrent);

        // The rig also follows the body: after a few ticks the player element
        // sits at the body's floor, and the camera sits at eye height above it.
        Vector3 rigPosition = player.LocalTransform.Position;
        Vector3 bodyPosition = playerBodyElement.LocalTransform.Position;
        Assert.True(MathF.Abs(rigPosition.Y - (bodyPosition.Y - 0.9f)) < 0.05f,
            $"player view rig should sit at body floor: rigY={rigPosition.Y:F2} bodyY={bodyPosition.Y:F2}");
        Vector3 cameraWorld = cameraElement.WorldTransform.Translation;
        Assert.True(MathF.Abs(cameraWorld.Y - (rigPosition.Y + 1.6f)) < 0.05f,
            $"desktop camera should sit at eye height above the rig: camY={cameraWorld.Y:F2} rigY={rigPosition.Y:F2}");
        Assert.True(Vector3.Distance(new Vector3(cameraWorld.X, 0f, cameraWorld.Z), new Vector3(rigPosition.X, 0f, rigPosition.Z)) < 0.05f,
            $"desktop camera should be above the rig centre: cam={cameraWorld} rig={rigPosition}");

        var leadElement = world.Enumerate().Single(e => e.Name == "Express_0");
        var lead = leadElement.GetComponent<RailCarrierComponent>()!;
        var motor = leadElement.GetComponent<RailMotorComponent>()!;
        Assert.NotNull(lead.Body);
        Assert.False(lead.IsDerailed, $"demo train derailed at rest: {lead.DerailReason}");

        motor.RequiresDriver = false;
        motor.DesktopInput = false;
        motor.SetInputSource(new ConstantInputSource(1f, 0f));

        Vector3 before = lead.Position;
        for (int i = 0; i < 240; i++)
            root.FixedUpdate(Dt);

        Vector3 after = lead.Position;
        List<RailCarrierComponent> carriers = world.Enumerate()
            .Select(e => e.GetComponent<RailCarrierComponent>())
            .OfType<RailCarrierComponent>()
            .ToList();
        Assert.Equal(3, carriers.Count);
        foreach (var carrier in carriers)
        {
            Assert.False(carrier.IsDerailed,
                $"{carrier.Owner?.Name} derailed while driving: {carrier.DerailReason}");
        }

        Assert.True(Vector3.Distance(before, after) > 3f,
            $"demo train barely moved: {Vector3.Distance(before, after):F2} m, v={lead.ForwardSpeed:F2} m/s");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static RailPath StraightPath(float length)
        => RailPath.Create(new[]
        {
            new RailPathPoint(new Vector3(0f, 0f, 0f), Vector3.Zero, Vector3.Zero),
            new RailPathPoint(new Vector3(0f, 0f, -length), Vector3.Zero, Vector3.Zero),
        }, closed: false);

    private static RailPath MakeCircle(float radius, int segments)
    {
        var points = new List<RailPathPoint>(segments);
        float theta = 2f * MathF.PI / segments;
        float handle = (4f / 3f) * MathF.Tan(theta * 0.25f) * radius;

        for (int i = 0; i < segments; i++)
        {
            float angle = theta * i;
            Vector3 unit = new(MathF.Cos(angle), 0f, MathF.Sin(angle));
            Vector3 tangent = new(-MathF.Sin(angle), 0f, MathF.Cos(angle));
            points.Add(new RailPathPoint(unit * radius, -tangent * handle, tangent * handle));
        }

        return RailPath.Create(points, closed: true);
    }

    private static PhysicsService CreateService()
    {
        var service = new PhysicsService
        {
            AutoStep = false,
            Gravity = new Vector3(0f, -9.81f, 0f),
            MaxSubStep = Dt,
            MaxSubStepsPerCall = 8,
        };
        service.Initialize(new GameRoot());
        return service;
    }

    private static IPhysicsBody CreateCarriageBody(IPhysicsBackend backend, Vector3 size, float mass)
        => backend.CreateBody(new PhysicsBodyDesc(
            Vector3.Zero,
            Quaternion.Identity,
            MeshShape.Box,
            size,
            mass: mass,
            type: PhysicsBodyType.Dynamic,
            gravityScale: 1f,
            canSleep: false));

    private static RailGuideDynamics CreateDynamics(float mass, float bogieOffset)
    {
        var dynamics = new RailGuideDynamics
        {
            Settings = RailGuideSettings.ForMass(mass, 2, gauge: 1.435f),
        };
        dynamics.AddGuidePoint(new Vector3(0f, -1f, -bogieOffset));
        dynamics.AddGuidePoint(new Vector3(0f, -1f, bogieOffset));
        return dynamics;
    }

    private static void AssertVec(Vector3 expected, Vector3 actual, float tolerance = 1e-3f)
    {
        Assert.True(Vector3.Distance(expected, actual) <= tolerance,
            $"expected {expected}, got {actual} (distance {Vector3.Distance(expected, actual):F5})");
    }

    private sealed class ConstantInputSource : IVehicleInputSource
    {
        private readonly float _throttle;
        private readonly float _brake;

        public ConstantInputSource(float throttle, float brake)
        {
            _throttle = throttle;
            _brake = brake;
        }

        public string Name => "test-constant";

        public void Sample(in VehicleContext context, ref VehicleIntent intent)
        {
            intent.Throttle = _throttle;
            intent.Brake = _brake;
        }
    }
}
