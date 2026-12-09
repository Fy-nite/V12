using System;
using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The rig is one intent pipeline with one exclusive source and one exclusive
/// motion mode. These use a null/remote source and a trivial mode so the flow is
/// testable without input devices, physics or a renderer.
/// </summary>
public sealed class PlayerRigTests
{
    private sealed class MoveMode : IPlayerMotionMode
    {
        public string Name => "move";

        public int Enters { get; private set; }
        public int Exits { get; private set; }
        public int Ticks { get; private set; }

        public void Enter(in PlayerContext context, ref PlayerBody body) => Enters++;
        public void Exit(in PlayerContext context, ref PlayerBody body) => Exits++;

        public void Tick(
            in PlayerContext context,
            in PlayerIntent intent,
            ref PlayerBody body,
            ref PlayerCommand command)
        {
            Ticks++;
            command.DesiredVelocity = new Vector3(intent.Move.X, 0f, intent.Move.Y) * 2f;
            body.Yaw += intent.Look.X * context.DeltaTime;
        }
    }

    private static (PlayerRigComponent Rig, IWorldElement Player, MoveMode Mode) CreateRig()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("RigWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent();
        player.AddComponent(rig);

        var mode = new MoveMode();
        rig.SetMotionMode(mode);

        return (rig, player, mode);
    }

    [Fact]
    public void NullInputLeavesTheBodyStill()
    {
        var (rig, player, mode) = CreateRig();
        rig.SetInputSource(NullInputSource.Instance);

        rig.Update(1f);

        Assert.Equal(0f, player.LocalTransform.Position.Z, 3);
        Assert.Equal(1, mode.Enters);
        Assert.Equal(1, mode.Ticks);
    }

    [Fact]
    public void RemoteIntentRunsTheSamePipeline()
    {
        var (rig, player, _) = CreateRig();
        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);

        remote.Write(new PlayerIntent
        {
            Move = new Vector2(0f, 1f),
            Look = new Vector2(1f, 0f),
        });

        rig.Update(1f);

        Assert.Equal(2f, player.LocalTransform.Position.Z, 3);
        Assert.Equal(1f, rig.Body.Yaw, 3);
    }

    [Fact]
    public void SwappingMotionModeExitsTheOldOneFirst()
    {
        var (rig, _, first) = CreateRig();
        rig.SetInputSource(NullInputSource.Instance);
        rig.Update(1f);

        var second = new MoveMode();
        rig.SetMotionMode(second);

        Assert.Equal(1, first.Exits);
        Assert.Equal(1, second.Enters);
        Assert.Same(second, rig.MotionMode);

        rig.Update(1f);
        Assert.Equal(1, first.Ticks);
        Assert.Equal(1, second.Ticks);
    }

    [Fact]
    public void SwappingInputSourceDoesNotRestartTheMode()
    {
        var (rig, _, mode) = CreateRig();
        rig.SetInputSource(NullInputSource.Instance);
        rig.SetInputSource(new RemoteInputSource());

        Assert.Equal(1, mode.Enters);
        Assert.Equal(0, mode.Exits);
    }

    [Fact]
    public void WalkModeMovesForwardAndLookTurns()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("WalkWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent
        {
            Walk = true,
            MoveSpeed = 2f,
            LookSpeed = 1f,
        };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);

        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });
        rig.Update(1f);
        Assert.Equal(-2f, player.LocalTransform.Position.Z, 3);

        remote.Write(new PlayerIntent { Look = new Vector2(1f, 0f) });
        rig.Update(1f);
        Assert.Equal(-1f, rig.Body.Yaw, 3);
    }

    [Fact]
    public void NullInputFlagLeavesTheBodyStill()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("NullWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent { NullInput = true, Walk = true };
        player.AddComponent(rig);

        rig.Update(1f);

        Assert.Equal(0f, player.LocalTransform.Position.Z, 3);
        Assert.Equal("null", rig.InputSource?.Name);
        Assert.Equal("walk", rig.MotionMode?.Name);
    }

    [Fact]
    public void PhysicsStepReadsBackAndAppliesTheCommand()
    {
        var fake = new FakePhysicsBody
        {
            Position = new Vector3(1f, 2f, 3f),
            LinearVelocity = new Vector3(0f, -1f, 0f),
            IsOnFloor = true,
        };

        var step = new PhysicsCharacterBodyStep(fake) { JumpSpeed = 5f };
        var body = default(PlayerBody);

        var command = new PlayerCommand
        {
            DesiredVelocity = new Vector3(2f, 0f, 0f),
            Force = new Vector3(0f, 0f, 1f),
            Impulse = new Vector3(0f, 0f, 2f),
            Jump = true,
        };

        var root = new GameRoot();
        var world = root.CreateWorld("PhysicsWorld");
        var element = new Element("Body");
        world.AddElement(element);
        var context = new PlayerContext(root, element, 0.02f);

        step.Read(context, ref body);
        step.Apply(context, command, ref body);

        Assert.Equal(fake.Position, body.Position);
        Assert.Equal(new Vector3(2f, 5f, 0f), fake.LinearVelocity);
        Assert.Equal(1, fake.ForceCalls);
        Assert.Equal(1, fake.ImpulseCalls);
        Assert.True(body.Grounded);
        Assert.True(fake.LockRotation);
    }

    [Fact]
    public void PhysicsBodyFlagUsesTheOwnersBodyStep()
    {
        var fake = new FakePhysicsBody
        {
            Position = new Vector3(1f, 2f, 3f),
            IsOnFloor = true,
        };

        var root = new GameRoot();
        var world = root.CreateWorld("PhysicsRig");
        var player = new Element("Player");
        world.AddElement(player);

        var physics = new PhysicsBodyComponent { Body = fake };
        player.AddComponent(physics);

        var rig = new PlayerRigComponent
        {
            PhysicsBody = true,
            Walk = true,
            MoveSpeed = 2f,
        };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });

        rig.Update(1f);

        Assert.IsType<PhysicsCharacterBodyStep>(rig.BodyStep);
        Assert.Equal(-2f, fake.LinearVelocity.Z, 3);
        Assert.False(rig.BodyStep.WritesBodyTransform);

        // The physics system syncs a simulated body's element from its pose. The
        // rig must not overwrite that with the pre-step read.
        Assert.Equal(Vector3.Zero, player.LocalTransform.Position);
    }

    [Fact]
    public void DynamicBodyGetsTheImpulseStep()
    {
        var fake = new FakePhysicsBody { IsCharacterController = false, IsOnFloor = true };
        fake.Mass = 2f;
        fake.Position = new Vector3(0f, 0.9f, 0f);

        var root = new GameRoot();
        var world = root.CreateWorld("DynamicRig");
        var player = new Element("PlayerBody");
        world.AddElement(player);
        player.AddComponent(new PhysicsBodyComponent { Body = fake });

        var rig = new PlayerRigComponent { PhysicsBody = true, Walk = true, MoveSpeed = 2f };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });

        rig.Update(0.1f);

        Assert.IsType<PhysicsDynamicBodyStep>(rig.BodyStep);
        Assert.NotEqual(Vector3.Zero, fake.LastImpulse);
        Assert.False(rig.BodyStep.WritesBodyTransform);
    }

    [Fact]
    public void DynamicStepAcceleratesWithACappedImpulse()
    {
        var fake = new FakePhysicsBody { IsCharacterController = false, IsOnFloor = true, Mass = 2f };
        var step = new PhysicsDynamicBodyStep(fake) { GroundAcceleration = 10f, JumpSpeed = 5f };
        var body = new PlayerBody { Grounded = true };

        var context = ContextFor(0.05f);
        var command = new PlayerCommand { DesiredVelocity = new Vector3(5f, 0f, 0f) };
        step.Read(context, ref body);
        step.Apply(context, command, ref body);

        // 10 m/s^2 for 0.05s caps the delta at 0.5 m/s, times mass 2 = 1 kg*m/s.
        Assert.Equal(new Vector3(1f, 0f, 0f), fake.LastImpulse);
        Assert.Equal(1, fake.ImpulseCalls);
    }

    [Fact]
    public void DynamicStepJumpsWithAnUpwardImpulse()
    {
        var fake = new FakePhysicsBody { IsCharacterController = false, IsOnFloor = true, Mass = 2f };
        var step = new PhysicsDynamicBodyStep(fake) { JumpSpeed = 5f };
        var body = new PlayerBody { Grounded = true };

        var context = ContextFor(0.02f);
        step.Read(context, ref body);
        step.Apply(context, new PlayerCommand { Jump = true }, ref body);

        Assert.Equal(0f, fake.LastImpulse.X, 3);
        Assert.Equal(10f, fake.LastImpulse.Y, 3);
        Assert.Equal(0f, fake.LastImpulse.Z, 3);
    }

    [Fact]
    public void DynamicStepDoesNotJumpInTheAir()
    {
        var fake = new FakePhysicsBody { IsCharacterController = false, IsOnFloor = false, Mass = 1f };
        var step = new PhysicsDynamicBodyStep(fake) { JumpSpeed = 5f };
        var body = new PlayerBody { Grounded = false };

        var context = ContextFor(0.02f);
        step.Read(context, ref body);
        step.Apply(context, new PlayerCommand { Jump = true }, ref body);

        Assert.True(fake.LastImpulse.Y <= 0f);
    }

    [Fact]
    public void ExternalVelocityIsAddedToTheModeOutput()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("CarryWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent { ExternalVelocity = new Vector3(0f, 0f, 1.5f) };
        rig.SetMotionMode(new WalkMotionMode { MoveSpeed = 2f });
        player.AddComponent(rig);
        rig.SetInputSource(NullInputSource.Instance);

        rig.Update(1f);

        Assert.InRange(rig.Body.Position.Z, 0.01f, 1.6f);
    }

    [Fact]
    public void MouseLookDeltaTurnsTheBodyWithoutAFrameRateTerm()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("MouseWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent();
        rig.SetMotionMode(new WalkMotionMode { LookSpeed = 0f });
        player.AddComponent(rig);
        rig.SetInputSource(NullInputSource.Instance);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { LookDelta = new Vector2(0.25f, 0f) });

        rig.Update(0.5f);

        Assert.Equal(-0.25f, rig.Body.Yaw, 3);
    }

    [Fact]
    public void ViewPitchIsClamped()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("PitchWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent { PitchLimit = 0.5f };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { LookDelta = new Vector2(0f, 10f) });
        rig.Update(0.02f);

        Assert.Equal(-0.5f, rig.ViewPitch, 3);
    }

    [Fact]
    public void ResetToSpawnRestoresThePoseAndRaisesTheEvent()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("ResetWorld");
        var player = new Element("Player");
        player.LocalTransform = new TRS(new Vector3(2f, 0f, 3f), Quaternion.Identity, Vector3.One);
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });
        rig.Update(0.5f);
        Assert.NotEqual(new Vector3(2f, 0f, 3f), player.LocalTransform.Position);

        int resets = 0;
        rig.ResetRequested += () => resets++;
        rig.ResetToSpawn();

        Assert.Equal(1, resets);
        Assert.Equal(new Vector3(2f, 0f, 3f), player.LocalTransform.Position);
        Assert.Equal(0f, rig.Body.Velocity.Z, 3);
    }

    [Fact]
    public void TrackedOffsetMovesTheBodyOnTheNextTick()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("TrackedWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent();
        player.AddComponent(rig);

        rig.AddTrackedOffset(new Vector3(1f, 0f, 0f));
        rig.Update(0.1f);

        Assert.Equal(1f, rig.Body.Position.X, 3);
        Assert.Equal(1f, player.LocalTransform.Position.X, 3);
    }

    [Fact]
    public void AutoInputFallsBackToDesktopAndSwitchesWhenTrackingAppears()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("AutoWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent { AutoInput = true };
        player.AddComponent(rig);

        Assert.IsType<AutoInputSource>(rig.InputSource);
        rig.Update(0f);
        Assert.False(rig.IsXr);
        Assert.Equal("auto:desktop", rig.InputSource!.Name);

        root.Registry.Register("XRTrackingService", new object());
        rig.Update(0f);

        Assert.True(rig.IsXr);
        Assert.Equal("auto:xr", rig.InputSource!.Name);
    }

    [Fact]
    public void DynamicStepAppliesPositionOffset()
    {
        var fake = new FakePhysicsBody { IsCharacterController = false, IsOnFloor = true, Mass = 1f };
        var step = new PhysicsDynamicBodyStep(fake);
        var body = new PlayerBody();

        step.Read(ContextFor(0.02f), ref body);
        var context = ContextFor(0.02f);
        step.Apply(context, new PlayerCommand { PositionOffset = new Vector3(0f, 0f, 0.4f) }, ref body);

        Assert.Equal(0.4f, fake.Position.Z, 3);
    }

    [Fact]
    public void ForwardInputMovesTowardNegativeZ()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("ForwardWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true, MoveSpeed = 2f };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });
        rig.Update(0.1f);

        Assert.True(rig.Body.Position.Z < 0f,
            $"forward should move toward -Z, got {rig.Body.Position.Z}");
        Assert.Equal(0f, rig.Body.Position.X, 3);
    }

    [Fact]
    public void StrafeRightMovesTowardPositiveX()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("StrafeWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true, MoveSpeed = 2f };
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(1f, 0f) });
        rig.Update(0.1f);

        Assert.True(rig.Body.Position.X > 0f,
            $"strafe right should move toward +X, got {rig.Body.Position.X}");
    }

    [Fact]
    public void CarrierVelocityDoesNotCompoundOnADynamicBody()
    {
        // Standing still on a platform moving at 1.2 m/s must settle at the
        // platform speed, not add it to itself every tick.
        var fake = new FakePhysicsBody
        {
            IsCharacterController = false,
            IsOnFloor = true,
            Mass = 1f,
            IntegrateImpulses = true,
        };

        var mode = new WalkMotionMode { MoveSpeed = 4.2f, GroundAcceleration = 40f, GroundFriction = 12f };
        var step = new PhysicsDynamicBodyStep(fake);
        var body = default(PlayerBody);
        var carrier = new Vector3(0f, 0f, 1.2f);

        for (int i = 0; i < 120; i++)
        {
            var context = ContextFor(1f / 60f);
            body.CarrierVelocity = carrier;
            step.Read(context, ref body);
            var command = default(PlayerCommand);
            mode.Tick(context, default, ref body, ref command);
            step.Apply(context, command, ref body);
        }

        Assert.InRange(fake.LinearVelocity.Z, 0.9f, 1.5f);
    }

    [Fact]
    public void MovementFollowsTheHeadYawWhenSet()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("HeadYawWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent { Walk = true, MoveSpeed = 2f };
        player.AddComponent(rig);

        // Headset looking toward -X while the rig itself faces -Z.
        rig.SetMovementYaw(MathF.PI / 2f);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });
        rig.Update(0.1f);

        Assert.True(rig.Body.Position.X < 0f,
            $"stick forward should follow the head toward -X, got {rig.Body.Position.X}");
        Assert.Equal(0f, rig.Body.Position.Z, 3);
    }

    [Fact]
    public void DynamicStepJumpsWithinCoyoteTime()
    {
        var fake = new FakePhysicsBody
        {
            IsCharacterController = false,
            IsOnFloor = true,
            Mass = 1f,
        };
        var step = new PhysicsDynamicBodyStep(fake) { JumpSpeed = 5f, CoyoteTime = 0.12f };
        var body = new PlayerBody();

        var context = ContextFor(0.02f);
        step.Read(context, ref body);
        Assert.True(body.Grounded);

        // The probe drops for a frame; the jump should still register.
        fake.IsOnFloor = false;
        step.Read(context, ref body);
        step.Apply(context, new PlayerCommand { Jump = true }, ref body);

        Assert.Equal(5f, fake.LastImpulse.Y, 3);
    }

    private static PlayerContext ContextFor(float deltaTime)
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Steps");
        var element = new Element("Body");
        world.AddElement(element);
        return new PlayerContext(root, element, deltaTime);
    }

    private sealed class FakePhysicsBody : V12.Core.Interfaces.Physics.IPhysicsBody
    {
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; } = Quaternion.Identity;
        public Vector3 LinearVelocity { get; set; }
        public Vector3 AngularVelocity { get; set; }
        public bool IsDynamic => true;
        public bool IsCharacterController { get; set; } = true;
        public bool IsOnFloor { get; set; }
        public bool LockRotation { get; set; }
        public float Mass { get; set; } = 1f;

        public int ForceCalls { get; private set; }
        public int ImpulseCalls { get; private set; }
        public Vector3 LastImpulse { get; private set; }

        public void AddForce(Vector3 force) => ForceCalls++;
        public void AddTorque(Vector3 torque) { }
        public void AddImpulse(Vector3 impulse)
        {
            ImpulseCalls++;
            LastImpulse = impulse;
            if (IntegrateImpulses)
                LinearVelocity += impulse / (Mass > 0f ? Mass : 1f);
        }
        public void SetKinematic(bool kinematic) { }

        /// <summary>Behave like a real backend: an impulse changes velocity immediately.</summary>
        public bool IntegrateImpulses { get; set; }
    }

    [Fact]
    public void WalkModeAcceleratesFromRest()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("AccelWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var rig = new PlayerRigComponent();
        rig.SetMotionMode(new WalkMotionMode
        {
            MoveSpeed = 2f,
            GroundAcceleration = 2f,
            GroundFriction = 2f,
        });
        player.AddComponent(rig);

        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);
        remote.Write(new PlayerIntent { Move = new Vector2(0f, 1f) });

        rig.Update(0.1f);

        Assert.InRange(rig.Body.Velocity.Z, -1.99f, -0.01f);
    }

    [Fact]
    public void OneRigWritesOneTransform()
    {
        var (rig, player, _) = CreateRig();
        var remote = new RemoteInputSource();
        rig.SetInputSource(remote);

        remote.Write(new PlayerIntent { Move = new Vector2(1f, 0f) });
        rig.Update(1f);

        Assert.Equal(2f, player.LocalTransform.Position.X, 3);
        Assert.Equal(1f, player.LocalTransform.Scale.X, 3);
    }
}
