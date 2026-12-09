using V12.Basic.UI;
using V12.Core.Input;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// The gamepad add-on is separate from the wheel. These tests drive a fake
/// <see cref="IRadialMenu"/> so the input layer can be reused with a custom
/// world-space menu.
/// </summary>
public sealed class RadialMenuControllerTests
{
    [Fact]
    public void BumperCombo_OpensTheMenu()
    {
        var input = new InputService();
        var menu = new FakeMenu();
        var controller = Controller(input, menu);

        Down(input, GamepadButton.LeftShoulder);
        Down(input, GamepadButton.RightShoulder);
        controller.Update(0.02f);

        Assert.True(menu.IsOpen);
        Assert.Equal(1, menu.OpenCount);
    }

    [Fact]
    public void LeftStick_SelectsASector()
    {
        var input = new InputService();
        var menu = new FakeMenu();
        var controller = Controller(input, menu);

        OpenWithCombo(input, controller);
        input.SendEvent(Axis(GamepadAxis.LeftX, 1f));
        controller.Update(0.02f);

        Assert.Equal(1, menu.SelectedIndex);
    }

    [Fact]
    public void ReleasingBumper_Confirms()
    {
        var input = new InputService();
        var menu = new FakeMenu();
        var controller = Controller(input, menu);

        OpenWithCombo(input, controller);
        Up(input, GamepadButton.RightShoulder);
        controller.Update(0.02f);

        Assert.Equal(1, menu.ConfirmCount);
        Assert.False(menu.IsOpen);
    }

    [Fact]
    public void ProgrammaticOpen_ConfirmsWithFaceButton()
    {
        var input = new InputService();
        var menu = new FakeMenu();
        var controller = Controller(input, menu);

        menu.Open();
        controller.Update(0.02f);

        Down(input, GamepadButton.A);
        controller.Update(0.02f);

        Assert.Equal(1, menu.ConfirmCount);
    }

    [Fact]
    public void SingleButton_OpensAndConfirmsOnRelease()
    {
        var input = new InputService();
        var menu = new FakeMenu();
        var controller = Controller(input, menu);
        controller.OpenMode = RadialMenuOpenMode.SingleButton;
        controller.OpenButton = GamepadButton.LeftShoulder;

        Down(input, GamepadButton.LeftShoulder);
        controller.Update(0.02f);
        Assert.True(menu.IsOpen);

        Up(input, GamepadButton.LeftShoulder);
        controller.Update(0.02f);
        Assert.Equal(1, menu.ConfirmCount);
    }

    [Fact]
    public void RightStickWheel_UsesTheRightStickOnly()
    {
        var input = new InputService();
        var menu = new FakeMenu();
        var controller = Controller(input, menu);
        controller.OpenMode = RadialMenuOpenMode.SingleButton;
        controller.OpenButton = GamepadButton.RightShoulder;
        controller.Stick = RadialMenuStick.Right;

        Down(input, GamepadButton.RightShoulder);
        controller.Update(0.02f);
        Assert.True(menu.IsOpen);

        input.SendEvent(Axis(GamepadAxis.LeftX, 1f));
        controller.Update(0.02f);
        Assert.Equal(0, menu.SelectedIndex);

        input.SendEvent(Axis(GamepadAxis.RightX, 1f));
        controller.Update(0.02f);
        Assert.Equal(1, menu.SelectedIndex);
    }

    [Fact]
    public void CancelButton_ClosesWithoutConfirming()
    {
        var input = new InputService();
        var menu = new FakeMenu();
        var controller = Controller(input, menu);

        OpenWithCombo(input, controller);
        Down(input, GamepadButton.B);
        controller.Update(0.02f);

        Assert.Equal(1, menu.CancelCount);
        Assert.Equal(0, menu.ConfirmCount);
        Assert.False(menu.IsOpen);
    }

    private static RadialMenuControllerComponent Controller(InputService input, FakeMenu menu) => new()
    {
        Input = input,
        Menu = menu,
        OpenDelay = 0.01f,
    };

    private static void OpenWithCombo(InputService input, RadialMenuControllerComponent controller)
    {
        Down(input, GamepadButton.LeftShoulder);
        Down(input, GamepadButton.RightShoulder);
        controller.Update(0.02f);
    }

    private static void Down(InputService input, GamepadButton button)
    {
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = button.ToString(),
            PadButton = button,
            Device = 0,
        });
    }

    private static void Up(InputService input, GamepadButton button)
    {
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonUp,
            Name = button.ToString(),
            PadButton = button,
            Device = 0,
        });
    }

    private static InputEvent Axis(GamepadAxis axis, float value) => new()
    {
        Type = InputEventType.Axis,
        Name = axis.ToString(),
        PadAxis = axis,
        Device = 0,
        Value = value,
    };

    private sealed class FakeMenu : IRadialMenu
    {
        public bool IsOpen { get; private set; }
        public int ItemCount => 4;
        public int SelectedIndex { get; set; }
        public int OpenCount { get; private set; }
        public int ConfirmCount { get; private set; }
        public int CancelCount { get; private set; }

        public void Open()
        {
            IsOpen = true;
            OpenCount++;
        }

        public void Close() => IsOpen = false;

        public void Confirm()
        {
            ConfirmCount++;
            IsOpen = false;
        }

        public void Cancel()
        {
            CancelCount++;
            IsOpen = false;
        }
    }
}
