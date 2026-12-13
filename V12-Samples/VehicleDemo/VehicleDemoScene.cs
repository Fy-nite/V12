using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using V12.Basic.Building;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Vehicle;
using V12.Vehicle.Building;

namespace VehicleDemo;

/// <summary>
/// Builds the test yard: a dusk proving ground with one surface per grip type,
/// a slalom, two ramps and four cars. The scene is C# rather than WorldML so the
/// cars come from <see cref="VehicleBuilder"/> and every surface patch is one
/// line of authored intent.
/// </summary>
public static class VehicleDemoScene
{
    /// <summary>Builds the yard into a fresh world. Used by tests and by a host that has no world file.</summary>
    public static void Build(GameRoot root)
    {
        var world = root.CreateWorld("VehicleDemo");
        BuildInto(world);
        root.SelectWorld(world);
    }

    /// <summary>
    /// Builds the yard into an existing world. The NovaV2 `--game` host loads
    /// <c>Scenes/Main.worldml</c> first; its bootstrap element calls this once the
    /// world is unlocked, so the C# scene does not race the parse.
    /// </summary>
    public static void BuildInto(World world)
    {
        if (world.Root.Any(e => e.Name == "Player"))
        {
            Console.WriteLine("[VehicleDemo] scene already built; skipping hot-reload rebuild");
            return;
        }

        world.TickingEnabled = true;
        BuildEnvironment(world);
        BuildGround(world);
        BuildProps(world);

        var player = BuildPlayer(world, new Vector3(0f, 0f, 18f));
        var cars = BuildCars(world);
        BuildHud(world);

        // Seat entry is the reusable V12.Vehicle component; the demo controller
        // only keeps the HUD, the reset key and the palette.
        player.AddComponent(new VehicleSeatController());

        var controller = new VehicleDemoController { Cars = cars };
        player.AddComponent(controller);

        Console.WriteLine(
            "[VehicleDemo] controls: F enter/leave seat, W/S throttle and brake, " +
            "A/D steer, Space handbrake, T reset cars, mouse look, right click capture.");
    }

    private static void BuildEnvironment(World world)
    {
        var environment = new Element("Environment");
        environment.AddComponent(new EnvironmentComponent(
            BackgroundMode.SolidColor, 0.28f, 0.34f, 0.39f)
        {
            AmbientR = 0.72f,
            AmbientG = 0.74f,
            AmbientB = 0.68f,
            AmbientEnergy = 1.2f,
            ShadowsEnabled = true,
            ShadowDistance = 100f,
            ShadowBias = 2f,
            ShadowNormalBias = 1f,
        });
        world.AddElement(environment);

        // Warm key from behind and to the right of the start line, so the car
        // rears are lit for the opening view. The fill is cool and weaker.
        var sun = new Element("Sun");
        sun.SetRotation(-35f, 25f, 0f);
        sun.AddComponent(new GenericLightComponent
        {
            Type = LightType.Directional,
            Energy = 2.1f,
            ColorR = 1f,
            ColorG = 0.95f,
            ColorB = 0.86f,
            ShadowEnabled = true,
        });
        world.AddElement(sun);

        var fill = new Element("Fill");
        fill.SetRotation(-18f, 205f, 0f);
        fill.AddComponent(new GenericLightComponent
        {
            Type = LightType.Directional,
            Energy = 0.55f,
            ColorR = 0.44f,
            ColorG = 0.58f,
            ColorB = 0.70f,
            ShadowEnabled = false,
        });
        world.AddElement(fill);
    }

    private static void BuildGround(World world)
    {
        // Base asphalt: the big static slab every other patch sits on.
        SurfacePatch(
            world, "Asphalt", new Vector3(200f, 1f, 200f), new Vector3(0f, -0.5f, 0f),
            "asphalt", new Vector3(0.20f, 0.21f, 0.20f), roughness: 0.94f);

        // One clear strip per grip type. Each patch is raised above the asphalt
        // so the wheel ray finds the patch body, and the surface zone registers
        // that body in the shared catalog.
        SurfacePatch(
            world, "IceStrip", new Vector3(12f, 0.10f, 60f), new Vector3(20f, 0.05f, -10f),
            "ice", new Vector3(0.55f, 0.68f, 0.74f), roughness: 0.18f, metallic: 0.05f);

        SurfacePatch(
            world, "RubberMat", new Vector3(12f, 0.10f, 44f), new Vector3(-20f, 0.05f, -10f),
            "rubber", new Vector3(0.085f, 0.090f, 0.085f), roughness: 0.82f);

        SurfacePatch(
            world, "ConcretePad", new Vector3(28f, 0.10f, 22f), new Vector3(0f, 0.05f, -27f),
            "concrete", new Vector3(0.52f, 0.50f, 0.46f), roughness: 0.92f);

        SurfacePatch(
            world, "GravelRunoff", new Vector3(34f, 0.08f, 18f), new Vector3(0f, 0.04f, 30f),
            "gravel", new Vector3(0.37f, 0.34f, 0.28f), roughness: 0.98f);

        SurfacePatch(
            world, "GrassWest", new Vector3(26f, 0.08f, 150f), new Vector3(-58f, 0.04f, 0f),
            "grass", new Vector3(0.26f, 0.31f, 0.19f), roughness: 1f);

        SurfacePatch(
            world, "GrassEast", new Vector3(26f, 0.08f, 150f), new Vector3(58f, 0.04f, 0f),
            "grass", new Vector3(0.26f, 0.31f, 0.19f), roughness: 1f);

        // A deliberately undriveable oil patch on the concrete.
        SurfacePatch(
            world, "OilSpill", new Vector3(7f, 0.12f, 7f), new Vector3(11f, 0.11f, -20f),
            "slippery", new Vector3(0.055f, 0.065f, 0.060f), roughness: 0.06f);

        // Two ramps on the concrete pad. Rotation +X lifts the -Z end, which is
        // the car's forward direction.
        SurfacePatch(
            world, "RampWest", new Vector3(6f, 0.4f, 12f), new Vector3(-7f, 1.1f, -40f),
            "concrete", new Vector3(0.38f, 0.37f, 0.34f), roughness: 0.90f,
            rotation: new Vector3(9f, 0f, 0f));

        SurfacePatch(
            world, "RampEast", new Vector3(6f, 0.4f, 12f), new Vector3(7f, 1.1f, -40f),
            "concrete", new Vector3(0.38f, 0.37f, 0.34f), roughness: 0.90f,
            rotation: new Vector3(9f, 0f, 0f));

        // Yard edges. Solid, dark, and easy to read against the grass.
        StaticBox(world, "BarrierWest", new Vector3(1f, 1.1f, 150f),
            new Vector3(-39f, 0.55f, 0f), new Vector3(0.21f, 0.20f, 0.18f));
        StaticBox(world, "BarrierEast", new Vector3(1f, 1.1f, 150f),
            new Vector3(39f, 0.55f, 0f), new Vector3(0.21f, 0.20f, 0.18f));
        StaticBox(world, "BarrierNorth", new Vector3(78f, 1.1f, 1f),
            new Vector3(0f, 0.55f, -72f), new Vector3(0.21f, 0.20f, 0.18f));
        StaticBox(world, "BarrierSouth", new Vector3(78f, 1.1f, 1f),
            new Vector3(0f, 0.55f, 46f), new Vector3(0.21f, 0.20f, 0.18f));

        // A painted start line, visual only: no collider, no physics body.
        var startLine = new Element("StartLine");
        startLine.LocalTransform = new TRS(new Vector3(0f, 0.015f, 2.5f));
        startLine.AddMesh(MeshShape.Box, 16f, 0.02f, 0.36f);
        startLine.AddMaterial(0.82f, 0.78f, 0.64f, 1f, metallic: 0f, roughness: 0.82f);
        world.AddElement(startLine);
    }

    private static void BuildProps(World world)
    {
        // Slalom cones: dynamic, light, and easy to knock flat.
        for (int i = 0; i < 9; i++)
        {
            float x = i % 2 == 0 ? -5.5f : 5.5f;
            float z = -2f - i * 2f;
            var cone = world.SpawnCylinder(
                new Vector3(x, 0.32f, z),
                radius: 0.18f,
                height: 0.62f,
                dynamic: true,
                name: $"Cone{i}");
            cone.AddMaterial(0.62f, 0.38f, 0.10f, 1f, metallic: 0f, roughness: 0.7f);
            cone.AddComponent(new RigidBodyComponent { Mass = 2.5f, CanSleep = true });
        }

        // A few crates scattered on the ice so the low-grip strip has something
        // to slide into.
        for (int i = 0; i < 4; i++)
        {
            var crate = world.SpawnBox(
                new Vector3(20f, 0.55f + i * 0.02f, -2f - i * 3.5f),
                width: 0.9f,
                height: 0.9f,
                depth: 0.9f,
                dynamic: true,
                name: $"IceCrate{i}");
            crate.AddMaterial(0.30f, 0.31f, 0.30f, 1f, metallic: 0f, roughness: 0.9f);
            crate.AddComponent(new RigidBodyComponent { Mass = 8f, CanSleep = true });
        }

        // Two marker poles at the start line.
        for (int side = -1; side <= 1; side += 2)
        {
            var pole = world.SpawnCylinder(
                new Vector3(side * 14f, 1.6f, 6f),
                radius: 0.09f,
                height: 3.2f,
                dynamic: false,
                name: side < 0 ? "PoleWest" : "PoleEast");
            pole.AddMaterial(0.55f, 0.48f, 0.30f, 1f, metallic: 0.3f, roughness: 0.5f);
        }
    }

    private static Element BuildPlayer(World world, Vector3 at)
    {
        var player = new Element("Player");
        player.LocalTransform = new TRS(at, Quaternion.Identity, Vector3.One);
        player.AddComponent(new PlayerViewRigComponent
        {
            BodyElementName = "PlayerBody",
            DesktopCameraName = "DesktopCamera",
            EyeHeight = 1.6f,
            FloorOffset = 0.9f,
            CaptureToggle = true,
        });

        var camera = new Element("DesktopCamera");
        camera.LocalTransform = new TRS(new Vector3(0f, 1.6f, 0f));
        camera.AddComponent(new CameraComponent
        {
            IsCurrent = true,
            Projection = CameraProjection.Perspective,
            Fov = 78f,
            NearClip = 0.05f,
            FarClip = 420f,
        });
        player.AddChild(camera);
        world.AddElement(player);

        var body = new Element("PlayerBody");
        body.LocalTransform = new TRS(at + new Vector3(0f, 0.9f, 0f));
        body.AddComponent(new RigidBodyComponent
        {
            Mass = 78f,
            GravityScale = 1f,
            CanSleep = false,
            AngularDamping = 0f,
        });
        body.AddComponent(new ColliderComponent(MeshShape.Capsule, 0.7f, 1.8f, 0.7f));
        body.AddComponent(new PhysicsBodyComponent
        {
            BodyType = V12.Core.Interfaces.Physics.PhysicsBodyType.Dynamic,
            GravityScale = 1f,
            LockRotation = true,
            GroundProbeDistance = 1f,
        });
        body.AddComponent(new PlayerRigComponent
        {
            PhysicsBody = true,
            AutoInput = true,
            Walk = true,
            MoveSpeed = 4.6f,
            JumpSpeed = 5.2f,
            LookSpeed = 2.4f,
            MouseSensitivity = 0.0034f,
        });
        world.AddElement(body);

        return player;
    }

    private static List<VehicleInstance> BuildCars(World world)
    {
        var cars = new List<VehicleInstance>
        {
            world.SpawnVehicle(VehiclePreset.Sedan, new Vector3(-8f, 0f, 8f), name: "Sedan"),
            world.SpawnVehicle(VehiclePreset.Sport, new Vector3(-2.7f, 0f, 8f), name: "Sport"),
            world.SpawnVehicle(VehiclePreset.Drift, new Vector3(2.7f, 0f, 8f), name: "Drift"),
            world.SpawnVehicle(VehiclePreset.Buggy, new Vector3(8f, 0f, 8f), name: "Buggy"),
        };

        return cars;
    }

    private static void BuildHud(World world)
    {
        var hud = new Element("Hud");
        hud.AddComponent(new CanvasComponent
        {
            ScreenSpace = true,
            AnchorX = 0f,
            AnchorY = 1f,
            Priority = 10,
            Interactive = false,
            Overlay = true,
        });

        var panel = new Element("HudPanel");
        panel.AddComponent(new RectComponent
        {
            Width = 452f,
            Height = 330f,
            BackgroundColor = "#0a0f0df0",
            CornerRadius = 0f,
        });

        var layout = new Element("HudLayout");
        layout.AddComponent(new VLayoutComponent { Spacing = 6f, Padding = 20f });

        HudLabel(layout, "HudTitle", "VEHICLE TEST YARD", 18f, "title");
        HudLabel(layout, "HudMode", "ON FOOT", 13f, "muted");
        HudLabel(layout, "HudSpeed", "SPEED  000 KM/H", 31f);
        HudLabel(layout, "HudGear", "GEAR  N   0 RPM", 15f, "muted");
        HudLabel(layout, "HudSurface", "SURFACE  ASPHALT    WHEELS  4/4", 13f, "muted");
        HudLabel(layout, "HudSkid", "", 13f, "danger");
        HudLabel(layout, "HudPrompt", "WALK TO A CAR", 16f, "accent");
        HudLabel(layout, "HudControls",
            "W/S throttle   A/D steer   Space handbrake   F seat   T reset cars",
            12f, "muted");
        HudLabel(layout, "HudEvent", "", 12f, "muted");

        panel.AddChild(layout);
        hud.AddChild(panel);
        world.AddElement(hud);
    }

    private static void HudLabel(Element parent, string name, string text, float size, string? hint = null)
    {
        var label = new Element(name);
        label.AddComponent(new LabelComponent(text) { FontSize = size });

        if (hint is not null)
        {
            label.AddComponent(new UIStyleComponent { Flat = true, StyleHint = hint });
        }

        parent.AddChild(label);
    }

    private static Element SurfacePatch(
        World world,
        string name,
        Vector3 size,
        Vector3 position,
        string surface,
        Vector3 color,
        float roughness,
        float metallic = 0f,
        Vector3? rotation = null)
    {
        var element = world.SpawnPrimitive(
            MeshShape.Box,
            size,
            position,
            dynamic: false,
            name: name,
            rotationDegrees: rotation);

        element.AddComponent(new SurfaceZoneComponent { SurfacePreset = surface });
        element.AddMaterial(color.X, color.Y, color.Z, 1f, metallic, roughness);
        return element;
    }

    private static Element StaticBox(World world, string name, Vector3 size, Vector3 position, Vector3 color)
    {
        var element = world.SpawnBox(position, size.X, size.Y, size.Z, dynamic: false, name: name);
        element.AddMaterial(color.X, color.Y, color.Z, 1f, metallic: 0f, roughness: 0.95f);
        return element;
    }
}
