using V12.Basic.Player;
using V12.Components;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Guards one-current-camera ownership. A player camera must not become a
/// second IsCurrent camera beside a scene camera, because a view with no
/// explicit CameraId resolves whichever current camera comes first in scene
/// order.
/// </summary>
public sealed class CameraOwnershipTests
{
    [Fact]
    public void ViewRig_YieldsToASceneCameraThatAlreadyOwnsTheView()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("ViewOwnershipWorld");

        var sceneCamera = new Element("SceneCamera");
        sceneCamera.AddComponent(new CameraComponent { IsCurrent = true });
        world.AddElement(sceneCamera);

        var body = new Element("PlayerBody");
        body.AddComponent(new PlayerRigComponent { Walk = true });
        world.AddElement(body);

        var player = new Element("Player");
        player.AddComponent(new PlayerViewRigComponent { FloorOffset = 0f });
        var playerCamera = new Element("DesktopCamera");
        playerCamera.AddComponent(new CameraComponent { IsCurrent = true });
        player.AddChild(playerCamera);
        world.AddElement(player);

        var view = player.GetComponent<PlayerViewRigComponent>();
        Assert.NotNull(view);
        view!.Update(0.01f);

        Assert.True(sceneCamera.GetComponent<CameraComponent>()!.IsCurrent);
        Assert.False(playerCamera.GetComponent<CameraComponent>()!.IsCurrent,
            "the view rig must not leave two current cameras");
    }

    [Fact]
    public void ViewRig_ClaimsTheViewWhenNothingElseIsCurrent()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("FreeViewWorld");

        var body = new Element("PlayerBody");
        body.AddComponent(new PlayerRigComponent { Walk = true });
        world.AddElement(body);

        var player = new Element("Player");
        player.AddComponent(new PlayerViewRigComponent { FloorOffset = 0f });
        var playerCamera = new Element("DesktopCamera");
        playerCamera.AddComponent(new CameraComponent { IsCurrent = false });
        player.AddChild(playerCamera);
        world.AddElement(player);

        var view = player.GetComponent<PlayerViewRigComponent>();
        Assert.NotNull(view);
        view!.Update(0.01f);

        Assert.True(playerCamera.GetComponent<CameraComponent>()!.IsCurrent);
    }
}
