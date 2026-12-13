using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.UI;

namespace XRWhiteboard;

/// <summary>
/// Desktop and XR drawing for a <see cref="WhiteboardBoardComponent"/>.
///
/// Desktop casts a ray from the current camera through the pointer; XR casts
/// from the right hand. Pen pressure comes from <see cref="PenInputComponent"/>,
/// and an inverted pen or the secondary button erases. Saved strokes are
/// committed on release, so the board keeps working while the pointer moves.
/// </summary>
[ComponentEntry("GAMEPLAY", "Whiteboard Controller", SingleInstance = true, SortOrder = 22, Icon = "pencil-line")]
public sealed class WhiteboardControllerComponent : ComponentBase
{
    private const float MinPointDistanceSquared = 0.000002f;

    private readonly List<WhiteboardPoint> _points = new();

    private GameRoot? _root;
    private IWorldElement? _owner;
    private InputService? _input;
    private InputActionMap? _actions;
    private WhiteboardBoardComponent? _board;
    private PenInputComponent? _pen;
    private PlayerViewRigComponent? _view;

    private bool _drawing;
    private bool _erasing;

    public override string Name => "Whiteboard Controller";
    public override string Description => "Draws on the board with mouse, pen or XR hand";

    public override void OnAttach(IWorldElement element)
    {
        base.OnAttach(element);
        _owner = element;
        _root = GameRoot.Instance;
        _view = element.GetComponent<PlayerViewRigComponent>();
        _pen = element.GetComponent<PenInputComponent>();

        _actions = new InputActionMap { Name = "Whiteboard" };
        _actions.BindButton("Draw", "mouse_left");
        _actions.AddButton("Draw", "xr_right_trigger_click");
        _actions.BindButton("Erase", "mouse_right");
        _actions.AddButton("Erase", "xr_left_trigger_click");
        _actions.BindButton("Clear", InputKey.C);
        _actions.BindButton("Save", InputKey.F5);
        _actions.BindButton("Load", InputKey.F9);
        _actions.BindAxis("XrPressure", "xr_right_trigger", "");

        _input = _root?.Registry.Get<InputService>();
        if (_input is not null)
            _actions.Attach(_input);
    }

    public override void OnDetach(IWorldElement element)
    {
        if (_actions is not null && _input is not null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _board = null;
        _pen = null;
        _view = null;
        _owner = null;
        _root = null;
        _points.Clear();
        base.OnDetach(element);
    }

    public override void Update(float deltaTime)
    {
        if (_actions is null || _owner is null)
            return;

        EnsureInputAndBoard();
        _actions.Update(deltaTime);

        if (_actions.GetButtonDown("Clear") && _board is not null)
        {
            FinishStroke();
            _board.ClearBoard();
            GameRoot.Log.Information("[Whiteboard] Board cleared.");
        }

        if (_actions.GetButtonDown("Save") && _board is not null)
        {
            FinishStroke();
            _board.SaveWorldML();
        }

        if (_actions.GetButtonDown("Load") && _board is not null)
        {
            FinishStroke();
            _board.LoadWorldML();
        }

        if (_board is null)
            return;

        bool draw = _actions.GetButton("Draw");
        bool erase = _actions.GetButton("Erase") ||
                     (_pen is { IsInverted: true, TipDown: true });

        if (!draw && !erase)
        {
            FinishStroke();
            return;
        }

        if (!TryGetPointerRay(out Vector3 origin, out Vector3 direction))
        {
            FinishStroke();
            return;
        }

        if (!_board.TryMapRay(origin, direction, out Vector2 uv))
        {
            FinishStroke();
            return;
        }

        float pressure = ReadPressure(erase, draw);
        if (!_drawing)
        {
            _drawing = true;
            _erasing = erase;
            _points.Clear();
            _points.Add(new WhiteboardPoint(uv.X, uv.Y, pressure));
            _board.DrawDot(uv, pressure, _erasing);
            return;
        }

        var last = _points[^1];
        var delta = uv - last.Position;
        if (delta.LengthSquared() < MinPointDistanceSquared)
            return;

        _board.DrawSegment(last.Position, last.Pressure, uv, pressure, _erasing);
        _points.Add(new WhiteboardPoint(uv.X, uv.Y, pressure));
    }

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Whiteboard Controller");
        inspector.ReadOnly("Board", _board?.Owner?.Name ?? "(none)");
        inspector.ReadOnly("Pen", _pen is null ? "(none)" : _pen.IsPen ? "tablet" : "mouse/touch");
        inspector.ReadOnly("Drawing", _drawing ? (_erasing ? "erasing" : "drawing") : "idle");
        inspector.ReadOnly("Pressure", _pen?.Pressure.ToString("0.###") ?? "1");
        inspector.ReadOnly("Points", _points.Count.ToString());
    }

    private void EnsureInputAndBoard()
    {
        if (_root is null)
            _root = GameRoot.Instance;
        if (_root is null)
            return;

        if (_pen is null && _owner is not null)
            _pen = _owner.GetComponent<PenInputComponent>();

        if (_input is null)
        {
            _input = _root.Registry.Get<InputService>();
            if (_input is not null && _actions is not null)
                _actions.Attach(_input);
        }

        if (_board is not null && _board.Owner is not null)
            return;

        var world = _root.SelectedWorld;
        if (world is null)
            return;

        _board = _root
            .FindElement(world, element => element.GetComponent<WhiteboardBoardComponent>() is not null)
            ?.GetComponent<WhiteboardBoardComponent>();
    }

    private void FinishStroke()
    {
        if (!_drawing)
            return;

        _drawing = false;
        if (_board is not null && _points.Count > 0)
        {
            _board.CommitStroke(
                _points,
                _erasing,
                _board.BrushR,
                _board.BrushG,
                _board.BrushB,
                _board.BrushWidth);
        }

        _points.Clear();
        _erasing = false;
    }

    private float ReadPressure(bool erase, bool draw)
    {
        if (erase && _pen is not { IsPen: true })
            return 1f;

        if (_pen is not null)
        {
            float penPressure = _pen.Pressure;
            if (_pen.IsPen)
                return penPressure <= 0.001f && draw ? 1f : penPressure;

            return 1f;
        }

        var snapshot = _input?.GetSnapshot() ?? default;
        if (snapshot.PointerKind == InputPointerKind.Pen)
            return snapshot.PointerPressure <= 0.001f && draw ? 1f : snapshot.PointerPressure;

        return 1f;
    }

    private bool TryGetPointerRay(out Vector3 origin, out Vector3 direction)
    {
        origin = default;
        direction = default;
        if (_root is null)
            return false;

        bool xr = _root.Registry.Get("XRTrackingService") is not null;
        if (xr && _view?.RightHand is { } hand)
        {
            var transform = hand.WorldTransform;
            origin = transform.Translation;
            direction = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, transform));
            return direction.LengthSquared() > 1e-8f;
        }

        var camera = _view?.DesktopCamera;
        if (camera is null)
        {
            var world = _root.SelectedWorld;
            camera = world is null
                ? null
                : _root.FindElement(world, element => element.GetComponent<CameraComponent>()?.IsCurrent == true);
        }

        if (camera is null)
            return false;

        var cameraComponent = camera.GetComponent<CameraComponent>();
        if (cameraComponent is null)
            return false;

        var snapshot = _input?.GetSnapshot() ?? default;
        Vector2 pointer = snapshot.PointerNormalized;
        if (pointer == Vector2.Zero && _pen is not null)
            pointer = _pen.PointerNormalized;

        if (!Matrix4x4.Decompose(camera.WorldTransform, out _, out Quaternion rotation, out Vector3 position))
            return false;

        var window = _root.Window;
        float aspect = window is { Width: > 0, Height: > 0 }
            ? (float)window.Width / window.Height
            : 16f / 9f;

        float tangent = MathF.Tan(cameraComponent.Fov * MathF.PI / 360f);
        float ndcX = pointer.X * 2f - 1f;
        float ndcY = 1f - pointer.Y * 2f;
        var localDirection = new Vector3(ndcX * tangent * aspect, ndcY * tangent, -1f);

        origin = position;
        direction = Vector3.Normalize(Vector3.TransformNormal(
            localDirection, Matrix4x4.CreateFromQuaternion(rotation)));
        return direction.LengthSquared() > 1e-8f;
    }
}
