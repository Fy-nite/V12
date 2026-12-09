using V12.Core.Input;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Covers <see cref="InputService"/> dispatch semantics: raw key edges must
/// reach game action maps even when a UI handler consumes them, while pointer
/// events still stop at the first consumer.
/// </summary>
public sealed class InputServiceTests
{
    [Fact]
    public void RawKeyEdge_ReachesGameActionMap_AfterUiHandlerConsumes()
    {
        var input = new InputService();
        input.RegisterHandler(new ConsumingHandler());

        var map = new InputActionMap();
        map.BindButton("Boost", InputKey.B);
        map.Attach(input);

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = nameof(InputKey.B),
            Key = InputKey.B,
        });
        map.Update(0f);

        Assert.True(map.GetButtonDown("Boost"));

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonUp,
            Name = nameof(InputKey.B),
            Key = InputKey.B,
        });
        map.Update(0f);

        Assert.True(map.GetButtonUp("Boost"));
    }

    [Fact]
    public void PointerEvent_StopsAtHandled()
    {
        var input = new InputService();
        var first = new ConsumingHandler();
        var second = new RecordingHandler();
        input.RegisterHandler(first);
        input.RegisterHandler(second);

        input.SendEvent(new InputEvent { Type = InputEventType.PointerMove });

        Assert.True(first.SawPointer);
        Assert.False(second.SawPointer);
    }

    [Fact]
    public void PadState_TracksButtonsAndAxesPerDevice()
    {
        var input = new InputService();

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = nameof(GamepadButton.A),
            PadButton = GamepadButton.A,
            Device = 0,
        });
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.Axis,
            Name = nameof(GamepadAxis.LeftX),
            PadAxis = GamepadAxis.LeftX,
            Device = 1,
            Value = 0.65f,
        });
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.Axis,
            Name = nameof(GamepadAxis.TriggerRight),
            PadAxis = GamepadAxis.TriggerRight,
            Device = 0,
            Value = 0.4f,
        });

        var pad0 = input.GetPadState(0);
        var pad1 = input.GetPadState(1);

        Assert.NotNull(pad0);
        Assert.NotNull(pad1);
        Assert.True(pad0!.IsDown(GamepadButton.A));
        Assert.Equal(0.4f, pad0.GetAxis(GamepadAxis.TriggerRight));
        Assert.False(pad1!.IsDown(GamepadButton.A));
        Assert.Equal(0.65f, pad1.GetAxis(GamepadAxis.LeftX));
        Assert.Equal(0, input.LastPadDevice);

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonUp,
            Name = nameof(GamepadButton.A),
            PadButton = GamepadButton.A,
            Device = 0,
        });

        Assert.False(input.GetPadState(0)!.IsDown(GamepadButton.A));
    }

    [Fact]
    public void PadStates_AreIndependentCopies()
    {
        var input = new InputService();
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = nameof(GamepadButton.X),
            PadButton = GamepadButton.X,
            Device = 3,
        });

        var snapshot = input.GetPadStates();
        Assert.Single(snapshot);
        Assert.True(snapshot[0].IsDown(GamepadButton.X));

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonUp,
            Name = nameof(GamepadButton.X),
            PadButton = GamepadButton.X,
            Device = 3,
        });

        Assert.True(snapshot[0].IsDown(GamepadButton.X));
        Assert.False(input.GetPadState(3)!.IsDown(GamepadButton.X));
    }

    private sealed class ConsumingHandler : IInputHandler
    {
        public bool SawPointer { get; private set; }

        public void OnInputEvent(InputEvent evt)
        {
            if (evt.Type == InputEventType.PointerMove)
                SawPointer = true;

            if (evt.Key.HasValue ||
                evt.Type is InputEventType.PointerMove)
            {
                evt.Handled = true;
            }
        }
    }

    private sealed class RecordingHandler : IInputHandler
    {
        public bool SawPointer { get; private set; }

        public void OnInputEvent(InputEvent evt)
        {
            if (evt.Type == InputEventType.PointerMove)
                SawPointer = true;
        }
    }
}
