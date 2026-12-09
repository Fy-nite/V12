using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;

namespace HelloMultiplayer;

/// <summary>
/// The only input the engine player rig does not cover: voice keys and a
/// left-click pointer capture. Movement and look belong to
/// <see cref="V12.Basic.Player.PlayerRigComponent"/> and
/// <see cref="V12.Basic.Player.PlayerViewRigComponent"/>.
/// </summary>
[ComponentEntry("AUDIO", "Hello Voice Input", SingleInstance = true, SortOrder = 8, Icon = "microphone")]
public sealed class HelloVoiceInputComponent : ComponentBase
{
    private InputActionMap? _actions;
    private InputService? _input;
    private IWorldElement? _owner;
    private VoiceMicrophoneComponent? _microphone;
    private bool _muted;
    private bool _warned;

    public override string Name => "Hello Voice Input";
    public override string Description => "M mutes, T toggles push-to-talk, V talks, left-click captures";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _input = GameRoot.Instance?.Registry.Get<InputService>();
        if (_input is null)
        {
            GameRoot.Log?.Warning("[HelloMultiplayer] No InputService; voice keys are disabled.");
            return;
        }

        var actions = new InputActionMap { Name = "HelloVoiceInput" };
        actions.AddButton("Mute", InputKey.M);
        actions.AddButton("PushToTalk", InputKey.T);
        actions.AddButton("Talk", InputKey.V);
        actions.BindButton("CaptureMouse", "mouse_left");
        actions.Attach(_input);
        _actions = actions;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions is not null && _input is not null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _owner = null;
        _microphone = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_actions is null || _owner is null)
            return;

        _actions.Update(deltaTime);

        var capture = GameRoot.Instance?.MouseCapture;
        if (capture is not null && !capture.IsCaptured && _actions.GetButtonDown("CaptureMouse"))
            capture.Capture();

        _microphone ??= _owner.GetComponent<VoiceMicrophoneComponent>();
        if (_microphone is null)
        {
            if (!_warned)
            {
                _warned = true;
                GameRoot.Log?.Warning(
                    "[HelloMultiplayer] No VoiceMicrophoneComponent on the player; voice keys are disabled.");
            }
            return;
        }

        if (_actions.GetButtonDown("Mute"))
        {
            _muted = !_muted;
            _microphone.Muted = _muted;
            GameRoot.Log?.Information(
                "[HelloMultiplayer] Microphone {State}", _muted ? "muted" : "live");
        }

        if (_actions.GetButtonDown("PushToTalk"))
        {
            _microphone.PushToTalk = !_microphone.PushToTalk;
            GameRoot.Log?.Information(
                "[HelloMultiplayer] Push-to-talk {State}",
                _microphone.PushToTalk ? "on (hold V)" : "off (open mic)");
        }

        _microphone.Held = _actions.GetButton("Talk");
    }
}
