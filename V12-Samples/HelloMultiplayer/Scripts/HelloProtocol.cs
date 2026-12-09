using System.Text.Json;

namespace HelloMultiplayer;

/// <summary>Host-to-client assignment of the avatar this client owns.</summary>
public sealed class PlayerWelcome
{
    public long PlayerId { get; set; }
    public long AvatarId { get; set; }
    public Guid AvatarUid { get; set; }
}

/// <summary>JSON settings for game protocol DTOs. Vector3/Quaternion are fields.</summary>
public static class HelloJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
    };
}
