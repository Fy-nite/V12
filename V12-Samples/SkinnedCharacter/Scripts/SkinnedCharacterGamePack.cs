// SkinnedCharacter - V12 game pak entry point.
using V12;
using V12.Basic;
using V12.Components.Renderables;
using V12.Core;

namespace SkinnedCharacter
{
    /// <summary>
    /// Registers the engine systems this sample needs. The scene lives in
    /// <c>Scenes/Main.worldml</c>; camera and playback controls are driven by
    /// <see cref="Components.SkinnedCharacterController"/>.
    /// </summary>
    public sealed class SkinnedCharacterGamePack : IV12Gamepack
    {
        public string Name => "Skinned Character";

        public void Initialize()
        {
            var root = GameRoot.Instance
                ?? throw new InvalidOperationException("No active GameRoot when the gamepak initialized.");

            BasicRegistry.RegisterAll(root);

            // Touch the skeletal assembly so its model-import builder is
            // registered before OnStart imports the character.
            GC.KeepAlive(typeof(V12.Skeletal.Components.SkeletalManagerComponent));
        }

        public void OnStart()
        {
            // The scene owns the Character slot; the model import builds the
            // manager, player, skinned parts and materials under it once.
            var world = GameRoot.Instance?.SelectedWorld;
            var character = world is { Root.Count: > 0 }
                ? world.Root[0].FindChildByNameRecursive("Character")
                : null;

            if (character is not null && character.Children.Count == 0)
                ModelImporter.Import(character, "v12://Assets/CesiumMan.glb");

            GameRoot.Log?.Information("[SkinnedCharacter] Started");
        }
    }
}
