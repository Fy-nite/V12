using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace VehicleDemo;

/// <summary>
/// The world file stays tiny on purpose: it only names the bootstrap. The yard
/// is C# because it is built from <c>V12.Vehicle</c> presets, but the scene is
/// assembled after the world parse so adding root elements cannot take the world
/// write lock while the parser still holds the read lock.
/// </summary>
[ComponentEntry("GAMEPLAY", "Vehicle Demo Bootstrap", SingleInstance = true)]
public sealed class VehicleDemoBootstrap : ComponentBase
{
    public override string Name => "Vehicle Demo Bootstrap";
    public override string Description => "Builds the vehicle test yard once the world is unlocked";

    private GameRoot? _root;
    private World? _world;
    private bool _built;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _root = GameRoot.Instance;
        _world = _root?.GetWorldForElement(worldElement);

        if (_root is not null)
            _root.OnFixedUpdate += OnFixedUpdate;
    }

    // Deliberately not in Update: BuildInto adds root elements, and Update runs
    // under the world read lock. OnFixedUpdate runs after the world pass.
    private void OnFixedUpdate(float deltaTime) => TryBuild();

    private void TryBuild()
    {
        if (_built)
            return;

        _world ??= Owner is { } owner ? GameRoot.Instance?.GetWorldForElement(owner) : null;
        _world ??= GameRoot.Instance?.SelectedWorld;
        if (_world is null)
            return;

        _built = true;
        VehicleDemoScene.BuildInto(_world);

        if (_root is not null)
            _root.OnFixedUpdate -= OnFixedUpdate;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_root is not null)
            _root.OnFixedUpdate -= OnFixedUpdate;

        _root = null;
        _world = null;
        base.OnDetach(worldElement);
    }

    public override IWorldElement BuildUI() => new Element();
}
