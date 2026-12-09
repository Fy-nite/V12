using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.Interfaces.Renderer;
using V12.Core.Rendering;
using V12.Editor;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The editor viewport consumes pad sticks directly when the controller camera
/// is enabled. These tests pin the analog path so it cannot silently fall back
/// to mouse synthesis.
/// </summary>
public sealed class ViewportControllerCameraTests
{
    [Fact]
    public void RightStick_ChangesCameraRotation()
    {
        var (root, camera, input, service) = Create();
        var before = camera.LocalTransform.Rotation;

        input.SendEvent(Axis(0, GamepadAxis.RightX, 1f));
        service.Update(0.1f);

        Assert.NotEqual(before, camera.LocalTransform.Rotation);
    }

    [Fact]
    public void LeftStick_MovesCamera()
    {
        var (root, camera, input, service) = Create();
        var before = camera.LocalTransform.Position;

        input.SendEvent(Axis(0, GamepadAxis.LeftY, -1f));
        service.Update(0.1f);

        Assert.NotEqual(before, camera.LocalTransform.Position);
    }

    [Fact]
    public void DisabledControllerCamera_IgnoresSticks()
    {
        var (root, camera, input, service) = Create();
        service.Enabled = false;
        var before = camera.LocalTransform;

        input.SendEvent(Axis(0, GamepadAxis.RightX, 1f));
        input.SendEvent(Axis(0, GamepadAxis.LeftY, -1f));
        service.Update(0.1f);

        Assert.Equal(before.Position, camera.LocalTransform.Position);
        Assert.Equal(before.Rotation, camera.LocalTransform.Rotation);
    }

    [Fact]
    public void DeviceFilter_UsesTheRequestedPad()
    {
        var (root, camera, input, service) = Create();
        service.Device = 1;
        var before = camera.LocalTransform.Rotation;

        input.SendEvent(Axis(0, GamepadAxis.RightX, 1f));
        service.Update(0.1f);
        Assert.Equal(before, camera.LocalTransform.Rotation);

        input.SendEvent(Axis(1, GamepadAxis.RightX, 1f));
        service.Update(0.1f);
        Assert.NotEqual(before, camera.LocalTransform.Rotation);
    }

    private static (GameRoot Root, Element Camera, InputService Input, ViewportInteractionService Service) Create()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("ControllerCameraWorld");
        var camera = new Element("EditorCamera");
        camera.AddComponent(new CameraComponent
        {
            Active = true,
            IsCurrent = true,
            Fov = 60f,
            NearClip = 0.05f,
            FarClip = 1000f,
        });
        camera.LocalTransform = new TRS(
            new Vector3(0f, 2.6f, 7f),
            Quaternion.CreateFromYawPitchRoll(0f, -0.35f, 0f),
            Vector3.One);
        world.AddElement(camera);

        var input = new InputService();
        var service = new ViewportInteractionService(root, new EmptyViewports(), input)
        {
            Enabled = true,
            Device = 0,
        };
        service.SetEditorCamera(camera);
        return (root, camera, input, service);
    }

    private static InputEvent Axis(int device, GamepadAxis axis, float value) => new()
    {
        Type = InputEventType.Axis,
        Name = axis.ToString(),
        PadAxis = axis,
        Device = device,
        Value = value,
    };

    private sealed class EmptyViewports : IViewportRegistry
    {
        public IReadOnlyList<ViewportInfo> Viewports { get; } = Array.Empty<ViewportInfo>();
    }
}
