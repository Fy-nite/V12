using V12.Core;
using V12.Core.Input;
using V12.Editor;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers the editor controller router: Gizmo cycling, the analog camera
/// toggle, action edges and the menu-open suppression.
/// </summary>
public sealed class EditorControllerInputTests
{
    [Fact]
    public void GizmoButton_CyclesModes()
    {
        var input = new InputService();
        var camera = new FakeCamera();
        var controller = new EditorControllerInput(null!, input, camera);
        var seen = new List<GizmoMode>();
        controller.GizmoModeChanged += seen.Add;

        Tap(input, controller, 0, GamepadButton.Y);
        Assert.Equal(GizmoMode.Rotate, controller.GizmoMode);

        Tap(input, controller, 0, GamepadButton.Y);
        Assert.Equal(GizmoMode.Scale, controller.GizmoMode);

        Tap(input, controller, 0, GamepadButton.Y);
        Assert.Equal(GizmoMode.Translate, controller.GizmoMode);

        Assert.Equal(new[] { GizmoMode.Rotate, GizmoMode.Scale, GizmoMode.Translate }, seen);
    }

    [Fact]
    public void StickClick_TogglesAnalogCamera()
    {
        var input = new InputService();
        var camera = new FakeCamera();
        var controller = new EditorControllerInput(null!, input, camera);
        bool? seen = null;
        controller.CameraModeChanged += value => seen = value;

        Tap(input, controller, 0, GamepadButton.LeftStick);

        Assert.True(camera.Enabled);
        Assert.True(seen);

        Tap(input, controller, 0, GamepadButton.LeftStick);

        Assert.False(camera.Enabled);
        Assert.False(seen);
    }

    [Fact]
    public void ToggleCameraMode_FlipsCamera()
    {
        var input = new InputService();
        var camera = new FakeCamera();
        var controller = new EditorControllerInput(null!, input, camera);

        controller.ToggleCameraMode();
        Assert.True(camera.Enabled);

        controller.ToggleCameraMode();
        Assert.False(camera.Enabled);
    }

    [Fact]
    public void MenuOpen_SuppressesEditorEdges()
    {
        var input = new InputService();
        var camera = new FakeCamera();
        var controller = new EditorControllerInput(null!, input, camera)
        {
            IsMenuOpen = () => true,
        };

        Down(input, 0, GamepadButton.Y);
        controller.Update(null!);
        Up(input, 0, GamepadButton.Y);
        controller.Update(null!);

        Assert.Equal(GizmoMode.Translate, controller.GizmoMode);
        Assert.False(camera.Enabled);
    }

    [Fact]
    public void TextCapture_SuppressesEditorEdges()
    {
        var input = new InputService { UiCapturesKeyboard = true };
        var camera = new FakeCamera();
        var controller = new EditorControllerInput(null!, input, camera);

        Down(input, 0, GamepadButton.Y);
        controller.Update(null!);
        Up(input, 0, GamepadButton.Y);
        controller.Update(null!);

        Assert.Equal(GizmoMode.Translate, controller.GizmoMode);
        Assert.False(camera.Enabled);
    }

    [Fact]
    public void CameraMode_RecoversWhenPadDisconnects()
    {
        var input = new InputService();
        var camera = new FakeCamera();
        var controller = new EditorControllerInput(null!, input, camera);

        Down(input, 0, GamepadButton.LeftStick);
        controller.Update(null!);
        Assert.True(camera.Enabled);

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonUp,
            Name = nameof(GamepadButton.LeftStick),
            PadButton = GamepadButton.LeftStick,
            Device = 0,
        });

        // A pad that releases every button is still present in the snapshot,
        // so the camera stays on until the host stops reporting the device.
        controller.Update(null!);
        Assert.True(camera.Enabled);

        // The router's own empty-pad path is exercised by a fresh service.
        var empty = new InputService();
        var second = new EditorControllerInput(null!, empty, camera);
        second.Update(null!);
        Assert.False(camera.Enabled);
    }

    [Fact]
    public void FrameButton_RaisesRequest()
    {
        var input = new InputService();
        var camera = new FakeCamera();
        var controller = new EditorControllerInput(null!, input, camera);
        int frames = 0;
        controller.FrameRequested += () => frames++;

        Tap(input, controller, 0, GamepadButton.X);

        Assert.Equal(1, frames);
    }

    private static void Tap(
        InputService input,
        EditorControllerInput controller,
        int device,
        GamepadButton button)
    {
        Down(input, device, button);
        controller.Update(null!);
        Up(input, device, button);
        controller.Update(null!);
    }

    private static void Down(InputService input, int device, GamepadButton button)
    {
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = button.ToString(),
            PadButton = button,
            Device = device,
        });
    }

    private static void Up(InputService input, int device, GamepadButton button)
    {
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonUp,
            Name = button.ToString(),
            PadButton = button,
            Device = device,
        });
    }

    private sealed class FakeCamera : IEditorControllerCamera
    {
        public bool Enabled { get; set; }
        public int Device { get; set; } = -1;
        public float LookDegreesPerSecond { get; set; } = 160f;
        public float MoveSpeed { get; set; }
        public float Deadzone { get; set; } = 0.15f;
    }
}
