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
using V12.Vehicle.Rail;

namespace TrainDemo;

/// <summary>
/// A dusk station beside a big, elevated, wavy loop. The loop is a closed
/// smooth rail track generated from 32 control points: the radius breathes
/// in and out while the height rolls through three broad hills and a smaller
/// swell, and every few metres a pillar carries it above the ground.
/// <para>
/// One drivable train (locomotive plus two coaches) is parked at the station.
/// Everything the train does on the rails comes from <c>V12.Vehicle.Rail</c>;
/// this scene only builds the place, hands out the seat and reads telemetry
/// for the HUD.
/// </para>
/// </summary>
public static class TrainDemoScene
{
    public const int PointCount = 32;
    public const float LoopRadius = 190f;
    public const float RadialWaveAmplitude = 28f;
    public const float BaseHeight = 11f;
    public const float HillAmplitude = 5f;
    public const float SwellAmplitude = 1f;

    /// <summary>Distance along the loop where the train is parked and the station sits.</summary>
    public const float TrainStartDistance = 60f;

    private const float PlatformOffset = 6.6f;
    private const float PlatformWidth = 8f;
    private const float PlatformDepth = 26f;
    private const float PlatformHeight = 1.2f;
    private const float PlayerLateral = 3.7f;
    private const float CabForward = 6.4f;

    public static void Build(GameRoot root)
    {
        var world = root.CreateWorld("TrainDemo");
        BuildInto(world);
        root.SelectWorld(world);
    }

    /// <summary>
    /// Builds the scene into an existing world. The NovaV2 `--game` host loads
    /// <c>Scenes/Main.worldml</c> first; its bootstrap element calls this once
    /// the world is unlocked, so the C# scene does not race the parse.
    /// </summary>
    public static void BuildInto(World world)
    {
        if (world.Root.Any(e => e.Name == "Player"))
        {
            Console.WriteLine("[TrainDemo] scene already built; skipping hot-reload rebuild");
            return;
        }

        world.TickingEnabled = true;
        BuildEnvironment(world);
        BuildGround(world);
        RailTrackComponent track = BuildTrack(world);
        BuildSupports(world, track);
        RailTrainInstance train = world.SpawnTrain(track, TrainStartDistance, name: "Express");
        BuildStation(world, track, out Vector3 playerSpawn);
        ReleaseHostFallbackCameras(world);
        Element player = BuildPlayer(world, playerSpawn);
        BuildHud(world);

        // Seat entry is the reusable vehicle component; the demo controller
        // only keeps the HUD, the reset key and the palette.
        player.AddComponent(new VehicleSeatController());
        player.AddComponent(new TrainDemoController { Train = train, Track = track });

        Console.WriteLine(
            "[TrainDemo] controls: F enter/leave the locomotive seat, W/S throttle and brake, " +
            "Space handbrake, T return the train to the station, mouse look, right click capture.");
    }

    private static void BuildEnvironment(World world)
    {
        var environment = new Element("Environment");
        environment.AddComponent(new EnvironmentComponent(
            BackgroundMode.SolidColor, 0.11f, 0.19f, 0.23f)
        {
            AmbientR = 0.42f,
            AmbientG = 0.54f,
            AmbientB = 0.58f,
            AmbientEnergy = 1.25f,
            ShadowsEnabled = true,
            ShadowDistance = 260f,
            ShadowBias = 2f,
            ShadowNormalBias = 1f,
        });
        world.AddElement(environment);

        // Low amber key from behind the station; a weak cool fill from the far side.
        var sun = new Element("Sun");
        sun.SetRotation(-20f, 35f, 0f);
        sun.AddComponent(new GenericLightComponent
        {
            Type = LightType.Directional,
            Energy = 2.3f,
            ColorR = 1f,
            ColorG = 0.83f,
            ColorB = 0.59f,
            ShadowEnabled = true,
        });
        world.AddElement(sun);

        var fill = new Element("Fill");
        fill.SetRotation(-14f, 212f, 0f);
        fill.AddComponent(new GenericLightComponent
        {
            Type = LightType.Directional,
            Energy = 0.55f,
            ColorR = 0.38f,
            ColorG = 0.52f,
            ColorB = 0.68f,
            ShadowEnabled = false,
        });
        world.AddElement(fill);
    }

    private static void BuildGround(World world)
    {
        // One very large static slab; the loop is 400-odd metres across.
        Element ground = world.SpawnBox(new Vector3(0f, -0.5f, 0f), 1400f, 1f, 1400f, dynamic: false, name: "Ground");
        ground.AddMaterial(0.15f, 0.20f, 0.14f, 1f, metallic: 0f, roughness: 1f);

        // A few broad, low pillowy hills in the middle distance so the horizon
        // is not a hard rectangle where the ground meets the sky.
        (Vector3 at, float sx, float sy, float sz)[] mounds =
        {
            (new Vector3(-260f, 0f, -230f), 160f, 22f, 120f),
            (new Vector3(280f, 0f, 240f), 180f, 18f, 140f),
            (new Vector3(-120f, 0f, 290f), 140f, 26f, 120f),
            (new Vector3(210f, 0f, -280f), 150f, 20f, 150f),
        };
        for (int i = 0; i < mounds.Length; i++)
        {
            var mound = new Element($"Hill{i}");
            mound.LocalTransform = new TRS(mounds[i].at + new Vector3(0f, -6f, 0f), Quaternion.Identity, Vector3.One);
            mound.AddMesh(MeshShape.Sphere, mounds[i].sx, mounds[i].sy, mounds[i].sz);
            mound.AddMaterial(0.17f, 0.23f, 0.16f, 1f, metallic: 0f, roughness: 1f);
            world.AddElement(mound);
        }
    }

    private static RailTrackComponent BuildTrack(World world)
    {
        var points = new List<Vector3>(PointCount);
        for (int i = 0; i < PointCount; i++)
        {
            float angle = 2f * MathF.PI * i / PointCount;
            float radius = LoopRadius + RadialWaveAmplitude * MathF.Sin(2f * angle + 0.35f);
            float height = BaseHeight
                           + HillAmplitude * MathF.Sin(3f * angle + 0.6f)
                           + SwellAmplitude * MathF.Sin(2f * angle + 1.1f);
            points.Add(new Vector3(radius * MathF.Cos(angle), height, radius * MathF.Sin(angle)));
        }

        RailTrackComponent track = world.SpawnRailTrack(
            "WavyLoop", points, closed: true, smooth: true, gauge: 1.435f, sleeperSpacing: 1.0f);

        // Scale the generated rail profile up a little: this loop is ~400 m
        // across and needs to read from the platform and from the cab.
        if (track.Owner!.GetComponent<RailTrackRenderComponent>() is { } render)
        {
            render.RailWidth = 0.16f;
            render.RailHeight = 0.26f;
            render.SleeperDepth = 0.30f;
            render.SleeperHeight = 0.11f;
            render.SleeperOverhang = 0.28f;
            render.SampleSpacing = 0.8f;
        }

        return track;
    }

    private static void BuildSupports(World world, RailTrackComponent track)
    {
        RailPath path = track.Path;
        int count = Math.Max(8, (int)MathF.Round(path.Length / 34f));
        for (int i = 0; i < count; i++)
        {
            float s = path.Length * i / count;
            RailFrame frame = path.Sample(s);
            float top = frame.Position.Y - 0.26f;
            if (top < 0.6f)
                continue;

            Element pillar = world.SpawnBox(
                new Vector3(frame.Position.X, top * 0.5f, frame.Position.Z),
                1.15f, top, 1.15f, dynamic: false, name: $"Pillar{i}");
            pillar.AddMaterial(0.21f, 0.18f, 0.16f, 1f, metallic: 0.15f, roughness: 0.9f);

            // A small headstock under the rail so the pillar reads as a trestle.
            Element cap = new Element($"PillarCap{i}");
            cap.LocalTransform = new TRS(new Vector3(frame.Position.X, top - 0.08f, frame.Position.Z), Quaternion.Identity, Vector3.One);
            cap.AddMesh(MeshShape.Box, 2.5f, 0.24f, 1.25f);
            cap.AddMaterial(0.17f, 0.15f, 0.14f, 1f, metallic: 0.2f, roughness: 0.85f);
            world.AddElement(cap);
        }
    }

    private static void BuildStation(World world, RailTrackComponent track, out Vector3 playerSpawn)
    {
        RailFrame frame = track.Path.Sample(TrainStartDistance);
        Vector3 tangent = Vector3.Normalize(new Vector3(frame.Tangent.X, 0f, frame.Tangent.Z));
        Vector3 right = Vector3.Normalize(new Vector3(frame.Right.X, 0f, frame.Right.Z));

        // Yaw so local -Z runs along the track and local +X points away from it
        // (toward the middle of the loop).
        float yaw = MathF.Atan2(-tangent.X, -tangent.Z);
        Quaternion yawRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

        Vector3 trackBase = new(frame.Position.X, 0f, frame.Position.Z);
        Vector3 stationBase = trackBase + right * PlatformOffset;
        float railY = frame.Position.Y;
        float top = railY - 0.05f;

        Vector3 Local(float x, float y, float z)
            => stationBase + Vector3.Transform(new Vector3(x, 0f, z), yawRotation) + new Vector3(0f, y, 0f);

        // Platform: walkable static box, top just below the rail head.
        Vector3 platformCenter = Local(0f, top - PlatformHeight * 0.5f, 0f);
        Element platform = world.SpawnPrimitive(
            MeshShape.Box,
            new Vector3(PlatformWidth, PlatformHeight, PlatformDepth),
            platformCenter,
            dynamic: false,
            name: "StationPlatform");
        platform.LocalTransform = new TRS(platformCenter, yawRotation, Vector3.One);
        platform.AddMaterial(0.35f, 0.30f, 0.24f, 1f, metallic: 0.05f, roughness: 0.86f);

        // Safety stripe along the platform edge nearest the train.
        AddVisualBox(
            world, "PlatformEdge", new Vector3(0.28f, 0.05f, PlatformDepth - 0.4f),
            Local(-PlatformWidth * 0.5f + 0.35f, top + 0.025f, 0f), yawRotation,
            new Vector3(0.86f, 0.66f, 0.28f), metallic: 0f, roughness: 0.6f);

        // Canopy: roof and four posts, visual only so they cannot snag the player.
        float roofY = top + 3.9f;
        AddVisualBox(
            world, "StationRoof", new Vector3(9.0f, 0.22f, 22f),
            Local(0f, roofY, 0f), yawRotation,
            new Vector3(0.13f, 0.20f, 0.21f), metallic: 0.35f, roughness: 0.6f);
        for (int i = 0; i < 4; i++)
        {
            float x = i < 2 ? -3.9f : 3.9f;
            float z = i % 2 == 0 ? -9.8f : 9.8f;
            AddVisualBox(
                world, $"StationPost{i}", new Vector3(0.22f, roofY - top, 0.22f),
                Local(x, (roofY + top) * 0.5f, z), yawRotation,
                new Vector3(0.24f, 0.20f, 0.17f), metallic: 0.1f, roughness: 0.85f);
        }

        // Two warm lamp strips under the canopy for the dusk platform.
        for (int i = 0; i < 2; i++)
        {
            float z = i == 0 ? -6.5f : 6.5f;
            var lamp = new Element($"StationLamp{i}");
            lamp.LocalTransform = new TRS(Local(0f, roofY - 0.14f, z), yawRotation, Vector3.One);
            lamp.AddMesh(MeshShape.Box, 0.55f, 0.06f, 4.2f);
            lamp.AddComponent(new MaterialComponent
            {
                R = 1f,
                G = 0.84f,
                B = 0.58f,
                A = 1f,
                Unlit = true,
                EmissionR = 1f,
                EmissionG = 0.78f,
                EmissionB = 0.46f,
                EmissionEnergy = 2.6f,
            });
            world.AddElement(lamp);
        }

        // Player spawns on the platform beside the locomotive cab, inside the
        // seat controller's reach so F works immediately.
        Vector3 spawn = trackBase + right * PlayerLateral + tangent * CabForward;
        playerSpawn = new Vector3(spawn.X, top + 0.02f, spawn.Z);
    }

    private static Element AddVisualBox(
        World world,
        string name,
        Vector3 size,
        Vector3 position,
        Quaternion rotation,
        Vector3 color,
        float metallic,
        float roughness)
    {
        var element = new Element(name);
        element.LocalTransform = new TRS(position, rotation, Vector3.One);
        element.AddMesh(MeshShape.Box, size.X, size.Y, size.Z);
        element.AddMaterial(color.X, color.Y, color.Z, 1f, metallic, roughness);
        world.AddElement(element);
        return element;
    }

    /// <summary>
    /// The NovaV2 host adds a fallback <c>GameCamera</c> (<c>IsCurrent = true</c>)
    /// when the loaded world has no camera yet. This scene is built by the
    /// bootstrap on the first fixed tick - after that check - so the fallback
    /// would still be current when the player's own camera appears, the view
    /// rig would (correctly) yield to it, and the fallback's static framing at
    /// the origin would win the screen. Release any host fallback camera before
    /// building the player so exactly one current camera remains. Newer hosts
    /// withdraw the fallback themselves; this keeps the demo correct against
    /// older host binaries too.
    /// </summary>
    private static void ReleaseHostFallbackCameras(World world)
    {
        foreach (IWorldElement root in world.Root.ToArray())
            ReleaseHostFallbackCamera(root);
    }

    private static void ReleaseHostFallbackCamera(IWorldElement element)
    {
        if (element.Name == "GameCamera"
            && element.GetComponent<CameraComponent>() is { IsCurrent: true } camera)
        {
            camera.IsCurrent = false;
            Console.WriteLine(
                "[TrainDemo] Released the host fallback GameCamera; the player rig owns the view.");
        }

        foreach (IWorldElement child in element.Children.ToArray())
            ReleaseHostFallbackCamera(child);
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
            FarClip = 950f,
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
            Width = 486f,
            Height = 372f,
            BackgroundColor = "#0c1416f0",
            CornerRadius = 0f,
        });

        var layout = new Element("HudLayout");
        layout.AddComponent(new VLayoutComponent { Spacing = 6f, Padding = 20f });

        HudLabel(layout, "HudTitle", "WAVY LOOP EXPRESS", 18f, "title");
        HudLabel(layout, "HudMode", "ON FOOT", 13f, "muted");
        HudLabel(layout, "HudSpeed", "SPEED    0 KM/H", 31f);
        HudLabel(layout, "HudDrive", "THROTTLE   0%   BRAKE   0%", 15f, "muted");
        HudLabel(layout, "HudRail", "CARS 3/3 ON RAIL   ADHESION  0%   LOAD   0 kN", 13f, "muted");
        HudLabel(layout, "HudAlert", "", 13f, "danger");
        HudLabel(layout, "HudPrompt", "WALK TO THE LOCOMOTIVE", 16f, "accent");
        HudLabel(layout, "HudControls",
            "W/S throttle & brake   Space handbrake   F seat   T return train to station",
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
            label.AddComponent(new UIStyleComponent { Flat = true, StyleHint = hint });

        parent.AddChild(label);
    }
}
