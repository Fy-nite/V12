using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Input;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class PenInputTests
{
    [Fact]
    public void PenPressureIsExposedAndMapped()
    {
        var (root, pen, input) = CreatePen();

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.PointerMove,
            PointerKind = InputPointerKind.Pen,
            Pressure = 0.5f,
            Tilt = new Vector2(0.2f, 0.1f),
            PointerNormalized = new Vector2(0.25f, 0.75f),
        });

        pen.Update(1f / 60f);

        Assert.True(pen.IsPen);
        Assert.Equal(0.5f, pen.RawPressure, 3);
        Assert.Equal(0.5f, pen.Pressure, 3);
        Assert.Equal(new Vector2(0.2f, 0.1f), pen.Tilt);
        Assert.Equal(new Vector2(0.25f, 0.75f), pen.PointerNormalized);

        var snapshot = input.GetSnapshot();
        Assert.Equal(InputPointerKind.Pen, snapshot.PointerKind);
        Assert.Equal(0.5f, snapshot.PointerPressure, 3);
        Assert.Equal(new Vector2(0.25f, 0.75f), snapshot.PointerNormalized);
    }

    [Fact]
    public void PressureCurveAndDeadZoneApply()
    {
        var (root, pen, input) = CreatePen();
        pen.PressureMin = 0.2f;
        pen.PressureMax = 0.8f;
        pen.PressureExponent = 2f;
        pen.DeadZone = 0f;

        SendPen(input, 0.5f);
        pen.Update(1f / 60f);
        Assert.Equal(0.25f, pen.Pressure, 3);

        // A remapped value below the dead zone reads as no pressure.
        pen.DeadZone = 0.1f;
        SendPen(input, 0.25f);
        pen.Update(1f / 60f);
        Assert.Equal(0f, pen.Pressure, 3);
    }

    [Fact]
    public void MouseReportsFullPressureAndPenEraserStateIsKept()
    {
        var (root, pen, input) = CreatePen();

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.PointerMove,
            PointerKind = InputPointerKind.Mouse,
            Pressure = 0f,
        });
        pen.Update(1f / 60f);
        Assert.False(pen.IsPen);
        Assert.Equal(1f, pen.Pressure, 3);

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.PointerMove,
            PointerKind = InputPointerKind.Pen,
            Pressure = 0.4f,
            PenInverted = true,
        });
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = "mouse_left",
            Button = PointerButton.Left,
            IsPressed = true,
            PointerKind = InputPointerKind.Pen,
            Pressure = 0.4f,
            PenInverted = true,
        });
        pen.Update(1f / 60f);

        Assert.True(pen.IsPen);
        Assert.True(pen.IsInverted);
        Assert.True(pen.TipDown);
        Assert.Equal(0.4f, pen.Pressure, 3);
    }

    [Fact]
    public void PenTipWithoutAPressureSampleStillDraws()
    {
        var (_, pen, input) = CreatePen();

        input.SendEvent(new InputEvent
        {
            Type = InputEventType.ButtonDown,
            Name = "mouse_left",
            Button = PointerButton.Left,
            IsPressed = true,
            PointerKind = InputPointerKind.Pen,
            Pressure = 0f,
        });
        pen.Update(1f / 60f);

        Assert.True(pen.TipDown);
        Assert.Equal(1f, pen.Pressure, 3);
    }

    private static (GameRoot Root, PenInputComponent Pen, InputService Input) CreatePen()
    {
        var root = new GameRoot();
        var pen = new PenInputComponent { Smoothing = 0f, DeadZone = 0f };
        var player = new Element("Player");
        player.AddComponent(pen);
        var world = root.CreateWorld("Pen");
        world.AddElement(player);
        root.Initialize();

        return (root, pen, root.Registry.Get<InputService>()!);
    }

    private static void SendPen(InputService input, float pressure) =>
        input.SendEvent(new InputEvent
        {
            Type = InputEventType.PointerMove,
            PointerKind = InputPointerKind.Pen,
            Pressure = pressure,
        });
}
