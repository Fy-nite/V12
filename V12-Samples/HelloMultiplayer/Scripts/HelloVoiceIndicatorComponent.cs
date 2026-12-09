using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace HelloMultiplayer;

/// <summary>
/// The little marker above an avatar. It pulses while that player is transmitting,
/// which makes the voice demo readable without any UI: talk and your cube lights up
/// for everyone in the session.
/// <para>
/// Presentation only. It writes the marker's scale, never replicated state, and runs
/// on every peer so the host and the replicas agree on what "talking" looks like.
/// </para>
/// </summary>
public sealed class HelloVoiceIndicatorComponent : ComponentBase
{
    private IWorldElement? _owner;
    private VoiceSpeakerComponent? _speaker;
    private Vector3 _basePosition;
    private Quaternion _baseRotation = Quaternion.Identity;
    private float _lastScale = -1f;
    private float _pulse;

    public HelloVoiceIndicatorComponent()
    {
        SimulationScope = ComponentSimulationScope.Everywhere;
    }

    public override string Name => "Voice Indicator";
    public override string Description => "Pulses while the player is talking";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);

        _owner = worldElement;
        _basePosition = worldElement.LocalTransform.Position;
        _baseRotation = worldElement.LocalTransform.Rotation;
        Apply(0f);
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        _owner = null;
        _speaker = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_owner is null)
            return;

        // The avatar root carries the speaker; the marker is its child.
        _speaker ??= _owner.Parent?.GetComponent<VoiceSpeakerComponent>();
        if (_speaker is null)
            return;

        bool speaking = _speaker.IsSpeaking;
        if (speaking)
            _pulse += deltaTime * 7f;

        float scale = speaking ? 0.9f + 0.22f * MathF.Sin(_pulse) : 0f;

        // An idle marker must not dirty the transform every tick.
        if (MathF.Abs(scale - _lastScale) < 0.015f)
            return;

        Apply(scale);
    }

    private void Apply(float scale)
    {
        if (_owner is null)
            return;

        _lastScale = scale;
        _owner.LocalTransform = new TRS(
            _basePosition,
            _baseRotation,
            new Vector3(scale));
    }
}
