using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace TrainDemo;

/// <summary>
/// The world file stays tiny on purpose: it only names the bootstrap. The loop,
/// station and train are C# because they are built from <c>V12.Vehicle.Rail</c>
/// builders, and the scene is assembled after the world parse so adding root
/// elements cannot take the world write lock while the parser holds the read
/// lock.
/// </summary>
[ComponentEntry("GAMEPLAY", "Train Demo Bootstrap", SingleInstance = true)]
public sealed class TrainDemoBootstrap : ComponentBase
{
    public override string Name => "Train Demo Bootstrap";
    public override string Description => "Builds the wavy rail loop and train once the world is unlocked";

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
        TrainDemoScene.BuildInto(_world);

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
