using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Input;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Guards the stock fly mode. Packed games used to get no movement at all
/// because the host never published the named axes, and even with input the
/// flying branch updated position but never yaw, so the view could not turn.
/// </summary>
public sealed class PlayerComponentFlightTests
{
    [Fact]
    public void FlyingPlayer_MovesForwardAndTurns()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("FlightWorld");
        var player = new Element("Player");
        world.AddElement(player);

        var cameraElement = new Element("PlayerCamera3D");
        cameraElement.AddComponent(new CameraComponent { IsCurrent = true });
        player.AddChild(cameraElement);

        var playerComponent = new PlayerComponent { IsFlying = true, FlySpeed = 10f };
        player.AddComponent(playerComponent);

        var input = root.Registry.Get<InputService>();
        Assert.NotNull(input);

        input!.SendEvent(new InputEvent
        {
            Type = InputEventType.Axis,
            Name = "move_forward",
            Value = 1f,
        });

        playerComponent.Update(0.1f);

        Assert.True(
            player.LocalTransform.Position.Z < -0.5f,
            $"forward input should fly toward -Z, got {player.LocalTransform.Position}");

        // Mouse X feeds yaw. The camera only carries pitch, so the player
        // element has to receive the yaw for the view to turn while flying.
        playerComponent.AddMouseDelta(100f, 0f);
        playerComponent.Update(0.1f);

        Quaternion rotation = player.LocalTransform.Rotation;
        float yaw = MathF.Atan2(
            2f * (rotation.W * rotation.Y + rotation.X * rotation.Z),
            1f - 2f * (rotation.Y * rotation.Y + rotation.X * rotation.X));

        Assert.False(float.IsNaN(yaw));
        Assert.True(
            MathF.Abs(yaw) > 0.01f,
            $"mouse look should yaw the flying player, got yaw {yaw}");
    }

    [Fact]
    public void PlayerCamera_DoesNotStealAnExistingCurrentCamera()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("CameraOwnershipWorld");

        // A scene or spectator camera already owns the view.
        var sceneCamera = new Element("SceneCamera");
        sceneCamera.AddComponent(new CameraComponent { IsCurrent = true });
        world.AddElement(sceneCamera);

        var player = new Element("Player");
        world.AddElement(player);
        player.AddComponent(new PlayerComponent());

        var playerCamera = player.FindChildByName("PlayerCamera3D");
        Assert.NotNull(playerCamera);
        Assert.False(playerCamera!.GetComponent<CameraComponent>()!.IsCurrent,
            "the player camera must not become a second current camera");
        Assert.True(sceneCamera.GetComponent<CameraComponent>()!.IsCurrent);
    }

    [Fact]
    public void PlayerCamera_ClaimsTheViewWhenNothingElseIsCurrent()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("EmptyCameraWorld");
        var player = new Element("Player");
        world.AddElement(player);
        player.AddComponent(new PlayerComponent());

        var playerCamera = player.FindChildByName("PlayerCamera3D");
        Assert.NotNull(playerCamera);
        Assert.True(playerCamera!.GetComponent<CameraComponent>()!.IsCurrent);
    }
}
