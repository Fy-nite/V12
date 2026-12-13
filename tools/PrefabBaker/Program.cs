using V12.Prefabs.Baking;
using V12.Vehicle.Building;

string recipe = "sedan";
string? name = null;
string? output = null;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--recipe" or "-r" when i + 1 < args.Length:
            recipe = args[++i];
            break;
        case "--name" or "-n" when i + 1 < args.Length:
            name = args[++i];
            break;
        case "--out" or "-o" when i + 1 < args.Length:
            output = args[++i];
            break;
        case "--help" or "-h":
            PrintUsage();
            return 0;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            PrintUsage();
            return 1;
    }
}

if (!VehiclePreset.All.TryGetValue(recipe, out var preset))
{
    Console.Error.WriteLine($"Unknown vehicle preset '{recipe}'.");
    Console.Error.WriteLine($"Available: {string.Join(", ", VehiclePreset.All.Keys.Order())}");
    return 1;
}

// The pack convention is <packid>.<prefab>, so two packs cannot collide in the
// editor's flat template dictionary.
name ??= $"acme.{preset.Id}";
output ??= name + ".xml";

PrefabBaker.BakeVehicleToFile(preset, name, output);

Console.WriteLine($"[PrefabBaker] baked {preset.DisplayName} -> {Path.GetFullPath(output)}");
Console.WriteLine($"[PrefabBaker] template name '{name}'");
return 0;

static void PrintUsage()
{
    Console.WriteLine("""
        PrefabBaker - bake a code-built object into a WorldML prefab.

        Usage:
          PrefabBaker [--recipe <preset>] [--name <template>] [--out <file>]

        Options:
          -r, --recipe   sedan | sport | drift | buggy | kart | van   (default: sedan)
          -n, --name     template name                              (default: acme.<recipe>)
          -o, --out      output file                                (default: <name>.xml)
          -h, --help
        """);
}
