// ProceduralCharacter - V12 game pak entry point.
using System;
using V12;
using V12.Basic;
using V12.Components.Renderables;
using V12.Core;

namespace ProceduralCharacter
{
    /// <summary>
    /// Imports the biped once, then lets the scene's
    /// <c>SkeletalProceduralLocomotionComponent</c> own the pose. There is no
    /// animation clip in this sample: the walk and run are generated.
    /// </summary>
    public sealed class ProceduralCharacterGamePack : IV12Gamepack
    {
        public string Name => "Procedural Character";

        public void Initialize()
        {
            var root = GameRoot.Instance
                ?? throw new InvalidOperationException("No active GameRoot when the gamepak initialized.");

            BasicRegistry.RegisterAll(root);

            // Touch the skeletal assembly so the model-import builder is
            // registered before OnStart imports the character.
            GC.KeepAlive(typeof(V12.Skeletal.Components.SkeletalProceduralLocomotionComponent));
        }

        public void OnStart()
        {
            var world = GameRoot.Instance?.SelectedWorld;
            var character = world is { Root.Count: > 0 }
                ? world.Root[0].FindChildByNameRecursive("Character")
                : null;

            if (character is not null && character.Children.Count == 0)
            {
                // Attach the gait on the imported root, next to the manager the
                // importer just built. Adding it at runtime (rather than in the
                // scene) also guarantees it exists even if V12.Skeletal was not
                // loaded when WorldML parsed the scene.
                var imported = ModelImporter.Import(character, "v12://Assets/CesiumMan.glb");
                imported.AddComponent(new V12.Skeletal.Components.SkeletalProceduralLocomotionComponent
                {
                    WalkSpeed = 0.8f,
                    RunSpeed = 2.0f,
                    WalkCycleTime = 1.05f,
                    RunCycleTime = 0.58f,
                    StepHeight = 0.16f,
                    ArmSwingDegrees = 30f,
                    ArmRestDownDegrees = 58f,
                });
            }

            GameRoot.Log?.Information("[ProceduralCharacter] Started");
        }
    }
}
