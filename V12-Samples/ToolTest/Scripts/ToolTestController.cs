using System;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using Label = V12.Components.UI.LabelComponent;

namespace ToolTest;

/// <summary>
/// Demo controller for the tool stack: switches <see cref="WorldEditorTool"/>
/// modes with 1..8, toggles the laser beam with F, and drives the HUD so the
/// current mode and the last action are visible while testing.
///
/// It also wires the three physical buttons. A pressed button proves the aim
/// port: <c>ButtonSystem</c> now finds the player by its rig and aims through
/// <c>ToolAim</c> instead of the legacy player component.
/// </summary>
[ComponentEntry("GAMEPLAY", "Tool Test Controller", SingleInstance = true, SortOrder = 21, Icon = "screwdriver-wrench")]
public sealed class ToolTestController : ComponentBase
{
    private static readonly (InputKey Key, WorldEditMode Mode)[] ModeKeys =
    {
        (InputKey.D1, WorldEditMode.Select),
        (InputKey.D2, WorldEditMode.Move),
        (InputKey.D3, WorldEditMode.Rotate),
        (InputKey.D4, WorldEditMode.Scale),
        (InputKey.D5, WorldEditMode.Spawn),
        (InputKey.D6, WorldEditMode.Inspect),
        (InputKey.D7, WorldEditMode.Delete),
        (InputKey.D8, WorldEditMode.Paint),
    };

    private GameRoot? _root;
    private IWorldElement? _owner;
    private InputService? _input;
    private InputActionMap? _actions;
    private ToolComponent? _tool;
    private WorldEditorTool? _editor;
    private Label? _modeLabel;
    private Label? _eventLabel;
    private bool _buttonsWired;
    private string _event = "Ready";

    public override string Name => "Tool Test Controller";
    public override string Description => "World-editor modes, buttons and HUD for the tool demo";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        BindInput();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions != null && _input != null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _root = null;
        _owner = null;
        _tool = null;
        _editor = null;
        _modeLabel = null;
        _eventLabel = null;
        _buttonsWired = false;

        base.OnDetach(worldElement);
    }

    private void BindInput()
    {
        _actions = new InputActionMap { Name = "ToolTest" };
        for (int i = 0; i < ModeKeys.Length; i++)
            _actions.BindButton($"Mode{i + 1}", ModeKeys[i].Key);
        _actions.BindButton("ToggleBeam", InputKey.F);

        _input = _root?.Registry.Get<InputService>();
        if (_input != null)
            _actions.Attach(_input);
    }

    public override void Update(float deltaTime)
    {
        EnsureInput();
        Resolve();
        EnsureButtons();

        // The map stages edges in OnInputEvent and only turns them into
        // GetButtonDown/GetButtonUp results here. Every other user of
        // InputActionMap (rig, tools, grabber, view rig) calls this too.
        _actions?.Update(deltaTime);

        if (_actions != null && _editor != null)
        {
            for (int i = 0; i < ModeKeys.Length; i++)
            {
                if (!_actions.GetButtonDown($"Mode{i + 1}"))
                    continue;

                _editor.Mode = ModeKeys[i].Mode;
                Report($"Mode {ModeKeys[i].Mode}");
            }

            if (_actions.GetButtonDown("ToggleBeam") && _tool?.Laser is { } laser)
            {
                laser.ShowBeam = !laser.ShowBeam;
                Report($"Laser beam {(laser.ShowBeam ? "on" : "off")}");
            }
        }

        UpdateHud();
    }

    private void EnsureInput()
    {
        if (_input != null || _actions == null)
            return;

        _input = GameRoot.Instance?.Registry.Get<InputService>();
        if (_input != null)
            _actions.Attach(_input);
    }

    private void Resolve()
    {
        if (_tool == null && _owner != null)
            _tool = _owner.GetComponent<ToolComponent>();

        if (_editor == null && _tool?.Tool is WorldEditorTool editor)
            _editor = editor;

        if (_modeLabel != null && _eventLabel != null)
            return;

        var root = _owner?.GetRoot();
        if (root == null)
            return;

        _modeLabel ??= root.FindChildByNameRecursive("ModeLabel")?.GetComponent<Label>();
        _eventLabel ??= root.FindChildByNameRecursive("EventLabel")?.GetComponent<Label>();
    }

    /// <summary>
    /// Buttons are resolved lazily: the HUD and the scene props may attach after
    /// the player, and a code callback cannot be authored in WorldML.
    /// </summary>
    private void EnsureButtons()
    {
        if (_buttonsWired)
            return;

        var root = _owner?.GetRoot();
        if (root == null)
            return;

        var blue = root.FindChildByNameRecursive("Button_Blue")?.GetComponent<ButtonComponent>();
        var orange = root.FindChildByNameRecursive("Button_Orange")?.GetComponent<ButtonComponent>();
        var green = root.FindChildByNameRecursive("Button_Green")?.GetComponent<ButtonComponent>();
        if (blue == null || orange == null || green == null)
            return;

        blue.OnPressed = () => Report("Blue pressed: try the Spawn mode (5) and click the ground");
        orange.OnPressed = () => Report("Orange pressed: try the Rotate mode (3) on a selected box");
        green.OnPressed = () => Report("Green pressed: try the Delete mode (7) on a selected box");

        _buttonsWired = true;
    }

    private void UpdateHud()
    {
        if (_modeLabel != null)
            _modeLabel.Text = _editor != null
                ? $"MODE {_editor.Mode.ToString().ToUpperInvariant()}"
                : "MODE unavailable";

        if (_eventLabel != null)
            _eventLabel.Text = _event;
    }

    private void Report(string message)
    {
        _event = message;
        GameRoot.Log?.Information("[ToolTest] {Message}", message);
    }
}
