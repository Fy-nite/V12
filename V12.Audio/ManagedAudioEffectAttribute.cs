namespace V12.Audio;

/// <summary>
/// Marks a managed effect class for automatic registration. The class needs a
/// public parameterless constructor. Project scripts can use this instead of
/// calling <see cref="ManagedAudioEffectRegistry.Register"/> themselves.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ManagedAudioEffectAttribute : Attribute
{
    public ManagedAudioEffectAttribute(string id, string? displayName = null)
    {
        Id = id;
        DisplayName = displayName;
    }

    public string Id { get; }
    public string? DisplayName { get; }
}
