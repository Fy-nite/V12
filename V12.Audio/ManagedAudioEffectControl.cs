namespace V12.Audio;

/// <summary>
/// One editable parameter of a managed effect. Values are floats; booleans and
/// enums can be represented as 0/1 or an integer and converted by the effect.
/// </summary>
public readonly record struct ManagedAudioParameterInfo(
    string Name,
    float Min,
    float Max,
    float Default,
    string? Label = null)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Name : Label!;
}

/// <summary>
/// Optional control surface for a managed effect. Effects that do not implement
/// this still run, but expose no named parameters to the editor.
///
/// Implementations are called from the game thread while building or editing the
/// chain, never from inside <see cref="IManagedEffect.Process"/>. Keep the setters
/// cheap and non-allocating.
/// </summary>
public interface IManagedAudioEffectControl
{
    /// <summary>Author-facing effect name, e.g. "Reverb".</summary>
    string DisplayName { get; }

    /// <summary>Parameter schema used by the effect component to seed defaults.</summary>
    IReadOnlyList<ManagedAudioParameterInfo> Parameters { get; }

    /// <summary>Sets a named parameter. Unknown names are ignored.</summary>
    void SetParameter(string name, float value);

    /// <summary>Reads a named parameter, or 0 when it does not exist.</summary>
    float GetParameter(string name);
}
