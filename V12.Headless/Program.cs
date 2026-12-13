using V12.Pak;

namespace V12.Headless;

public static class Program
{
    public static int Main(string[] args)
    {
        HeadlessOptions options;
        try
        {
            options = HeadlessOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"[V12.Headless] {ex.Message}");
            Console.Error.WriteLine();
            Console.Error.WriteLine(HeadlessOptions.Usage);
            return 2;
        }

        if (options.HelpRequested)
        {
            Console.WriteLine(HeadlessOptions.Usage);
            return 0;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Give the loop a clean tick to unwind instead of killing it mid-step.
            e.Cancel = true;
            stop.Cancel();
        };

        try
        {
            using var game = new HeadlessGame(options).Start();

            if (!options.Silent)
            {
                string pak = game.Host?.Source is { } source
                    ? Path.GetFileName(source.Path)
                    : "(no pak)";
                string world = game.Root.SelectedWorld?.WorldName ?? "(none)";
                Console.WriteLine(
                    $"[V12.Headless] pak='{pak}' world='{world}' " +
                    $"tickRate={options.TickRate} renderer=none");

                if (options.Ticks is null && options.Seconds is null)
                    Console.WriteLine("[V12.Headless] Running until Ctrl+C.");
            }

            return game.Run(stop.Token);
        }
        catch (V12PakLoadException ex)
        {
            Console.Error.WriteLine($"[V12.Headless] {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[V12.Headless] {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
        finally
        {
            stop.Cancel();
        }
    }
}
