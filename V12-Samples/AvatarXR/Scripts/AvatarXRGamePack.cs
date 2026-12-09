using V12;
using V12.Basic;
using V12.Components.Renderables;
using V12.Core;
using V12.Skeletal.Components;

namespace AvatarXR;

/// <summary>
/// Registers the basic gameplay systems. Tracking and IK are engine/host
/// concerns; the game only provides the scene and the systems it uses.
/// </summary>
public sealed class AvatarXRGamePack : IV12Gamepack
{
    public string Name => "Avatar XR";

    public void Initialize()
    {
        var root = GameRoot.Instance
            ?? throw new InvalidOperationException("No active GameRoot when the gamepak initialized.");

        BasicRegistry.RegisterAll(root);

        // Touch the skeletal assembly so its model-import builder is registered
        // before OnStart imports the avatar parts.
        GC.KeepAlive(typeof(V12.Skeletal.Components.SkeletalManagerComponent));
    }

    public void OnStart()
    {
        // The scene owns the Avatar slot and its IK wiring; the model importer
        // adds the skinned parts and reuses the existing manager.
        var world = GameRoot.Instance?.SelectedWorld;
        var avatar = world is { Root.Count: > 0 }
            ? world.Root[0].FindChildByNameRecursive("Avatar")
            : null;

        if (avatar is not null
            && !avatar.Children.Any(child => child.GetComponent<SkinnedMeshComponent>() is not null))
        {
            ModelImporter.Import(avatar, "v12://Assets/CesiumMan.glb");
        }

        GameRoot.Log?.Information("[AvatarXR] Started");
    }
}
