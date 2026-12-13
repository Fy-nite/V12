using System.Numerics;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using System.Reflection;

namespace HelloMultiplayer;

/// <summary>
/// Copies the local player rig's pose onto the avatar this peer owns. The engine
/// replicates the avatar transform: the host owns its own body, and each client is
/// assigned its avatar by the host, so no prediction or ack protocol is needed.
/// </summary>
[ComponentEntry("NETWORK", "Hello Avatar Sync", SingleInstance = true, SortOrder = 9, Icon = "account-arrow-right")]
public sealed class HelloAvatarSyncComponent : ComponentBase
{
    private static readonly MethodInfo? TeleportMethod =
        typeof(PlayerRigComponent).GetMethod("Teleport", new[] { typeof(Vector3) });

    // Older renderers shipped only Teleport(Vector3, yaw). It does the same body
    // reset, so a stale-but-usable build still gets its spawn instead of leaving
    // the rig at the scene position.
    private static readonly MethodInfo? TeleportWithYawMethod =
        typeof(PlayerRigComponent).GetMethod("Teleport", new[] { typeof(Vector3), typeof(float) });

    private IWorldElement? _owner;
    private IWorldElement? _avatar;
    private static readonly bool DebugSync =
        Environment.GetEnvironmentVariable("V12_MP_DEBUG") == "1";
    private float _debugTimer;

    /// <summary>Body centre above the floor rig origin.</summary>
    public float BodyCenterHeight { get; set; } = 0.65f;

    public override string Name => "Avatar Sync";
    public override string Description => "Copies the local player pose to its replicated avatar";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        _owner = null;
        _avatar = null;
        base.OnDetach(worldElement);
    }

    /// <summary>The avatar this peer controls, or null before the welcome resolves.</summary>
    public IWorldElement? Avatar => _avatar;

    public void SetAvatar(IWorldElement? avatar, bool teleport = true)
    {
        _avatar = avatar;
        if (avatar is null || _owner is null || !teleport)
            return;

        // Each peer starts at the spawn the host assigned, not at the scene's
        // authored Player position, or two players start inside each other.
        var spawn = avatar.LocalTransform.Position;
        var floor = new Vector3(spawn.X, 0f, spawn.Z);

        if (_owner.GetComponent<PlayerRigComponent>() is { } rig)
        {
            if (TeleportMethod is not null)
            {
                TeleportMethod.Invoke(rig, new object[] { floor });
            }
            else if (TeleportWithYawMethod is not null)
            {
                // Keep the direction the rig already faces.
                TeleportWithYawMethod.Invoke(rig, new object[] { floor, rig.Body.Yaw });
            }
            else
            {
                // No Teleport at all: report it once and move the element as a
                // last resort. The rig rewrites the element from its own body, so
                // this build cannot keep the assigned spawn.
                GameRoot.Log?.Error(
                    "[HelloMultiplayer] PlayerRigComponent.Teleport is missing; rebuild the renderer. " +
                    "Players will share the scene spawn until then.");
                _owner.LocalTransform = new TRS(floor, _owner.LocalTransform.Rotation, Vector3.One);
            }
        }
        else
        {
            _owner.LocalTransform = new TRS(floor, _owner.LocalTransform.Rotation, Vector3.One);
        }
    }

    public override void Update(float deltaTime)
    {
        if (_owner is null || _avatar is null)
            return;

        var local = _owner.LocalTransform;
        _avatar.LocalTransform = new TRS(
            local.Position + Vector3.UnitY * BodyCenterHeight,
            local.Rotation,
            Vector3.One);

        if (DebugSync)
        {
            _debugTimer += deltaTime;
            if (_debugTimer >= 1f)
            {
                _debugTimer = 0f;
                var avatar = _avatar.LocalTransform.Position;
                GameRoot.Log?.Information(
                    "[HelloMultiplayer] sync player=({PX:F2},{PZ:F2}) avatar=({AX:F2},{AZ:F2})",
                    local.Position.X, local.Position.Z, avatar.X, avatar.Z);
            }
        }
    }
}
