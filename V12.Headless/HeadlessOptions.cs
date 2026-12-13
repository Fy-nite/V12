using System.Globalization;
using V12.Core;

namespace V12.Headless;

/// <summary>
/// Command line for the windowless host. Options that belong to the game
/// (<c>--host</c>, <c>--port</c>, <c>--join</c>, ...) are not interpreted here:
/// they pass through to <see cref="GameRoot.LaunchArguments"/>, exactly as a
/// graphical renderer passes them.
/// </summary>
public sealed class HeadlessOptions
{
    /// <summary>Explicit pak path. A bare <c>*.v12pak</c> positional also lands here.</summary>
    public string? PakPath { get; set; }

    /// <summary>Select a loaded world by name after the pak starts.</summary>
    public string? World { get; set; }

    /// <summary>Simulation ticks per second for the real-time loop.</summary>
    public int TickRate { get; set; } = 60;

    /// <summary>Stop after this many ticks. Running by tick count skips pacing.</summary>
    public long? Ticks { get; set; }

    /// <summary>Stop after this many wall-clock seconds.</summary>
    public double? Seconds { get; set; }

    /// <summary>Start the audio backend. Off by default: a server has no mix.</summary>
    public bool EnableAudio { get; set; }

    /// <summary>Lay out Paper UI. Off by default: nothing presents it.</summary>
    public bool EnableUi { get; set; }

    /// <summary>Suppress the console logger and the banner.</summary>
    public bool Silent { get; set; }

    /// <summary>True when <c>--help</c> was requested.</summary>
    public bool HelpRequested { get; set; }

    /// <summary>Gameplay flags forwarded to the pak.</summary>
    public LaunchArguments LaunchArguments { get; set; } = LaunchArguments.Empty;

    public float FixedDelta => 1f / Math.Max(1, TickRate);

    public static HeadlessOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new HeadlessOptions();
        var forwarded = new List<string>();
        bool positionalOnly = false;

        for (int i = 0; i < args.Count; i++)
        {
            string raw = args[i] ?? string.Empty;
            if (raw.Length == 0) continue;

            if (positionalOnly)
            {
                forwarded.Add(raw);
                continue;
            }

            if (raw == "--")
            {
                positionalOnly = true;
                continue;
            }

            // Match `--fps 30` and `--fps=30` the same way, but keep the raw
            // token for anything that is forwarded.
            string key = raw;
            string? inline = null;
            int equals = raw.IndexOf('=');
            if (equals > 2 && raw.StartsWith("--", StringComparison.Ordinal))
            {
                key = raw[..equals];
                inline = raw[(equals + 1)..];
            }

            switch (key)
            {
                case "--help":
                case "-h":
                case "-?":
                    options.HelpRequested = true;
                    break;

                case "--pak":
                    options.PakPath = inline ?? RequireValue(args, ref i, key);
                    break;

                case "--world":
                    options.World = inline ?? RequireValue(args, ref i, key);
                    break;

                case "--fps":
                case "--tick-rate":
                    options.TickRate = ParseInt(inline ?? RequireValue(args, ref i, key), key);
                    break;

                case "--ticks":
                    options.Ticks = ParseLong(inline ?? RequireValue(args, ref i, key), key);
                    break;

                case "--seconds":
                    options.Seconds = ParseDouble(inline ?? RequireValue(args, ref i, key), key);
                    break;

                case "--audio":
                    options.EnableAudio = true;
                    break;

                case "--no-audio":
                    options.EnableAudio = false;
                    break;

                case "--ui":
                    options.EnableUi = true;
                    break;

                case "--no-ui":
                    options.EnableUi = false;
                    break;

                case "--silent":
                case "--quiet":
                    options.Silent = true;
                    break;

                case "--headless":
                case "--no-renderer":
                    // A launcher may add these; the host is already headless.
                    break;

                case "--xr":
                case "--xr-mode":
                {
                    string value = inline ?? RequireValue(args, ref i, key);
                    if (IsOn(value))
                    {
                        throw new ArgumentException(
                            "V12.Headless is a dedicated server and cannot start XR. " +
                            "Run NovaV2 (or another graphical renderer) for XR.");
                    }

                    break;
                }

                default:
                    // A bare pak path is the common `app.exe MyGame.v12pak`
                    // form. Everything else is the game's business.
                    if (options.PakPath is null &&
                        !raw.StartsWith("-", StringComparison.Ordinal) &&
                        raw.EndsWith(".v12pak", StringComparison.OrdinalIgnoreCase))
                    {
                        options.PakPath = raw;
                    }
                    else
                    {
                        forwarded.Add(raw);
                    }

                    break;
            }
        }

        if (options.TickRate is < 1 or > 1000)
            throw new ArgumentException($"--fps must be between 1 and 1000 (got {options.TickRate}).");

        if (options.Ticks is < 0)
            throw new ArgumentException("--ticks cannot be negative.");

        if (options.Seconds is { } seconds &&
            (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)))
        {
            throw new ArgumentException("--seconds must be a finite number, zero or positive.");
        }

        options.LaunchArguments = LaunchArguments.Parse(forwarded);
        return options;
    }

    public const string Usage = """
        V12.Headless - run a V12 pak without a window or render pipeline.

        Usage:
          V12.Headless [options] [-- game flags]

        Host options:
          --pak <file.v12pak>   Pak to run (default: <exe>.v12pak beside the exe,
                                then game.json, then the dev inbox)
          --world <name>        Select a loaded world by name
          --fps <n>             Simulation ticks per second (default: 60)
          --ticks <n>           Stop after n ticks (runs unpaced)
          --seconds <n>         Stop after n wall-clock seconds
          --audio               Start audio (default: off)
          --ui                  Lay out Paper UI (default: off)
          --silent              Suppress the console logger and banner
          --xr off              Accepted; `--xr on` is rejected
          -h, --help            Show this help

        Everything else is forwarded to the game, for example:
          V12.Headless --host --port 7777
          V12.Headless --join 127.0.0.1 --port 7777

        Exit codes:
          0  stopped normally (tick/second limit or Ctrl+C)
          1  the game or pak failed
          2  invalid command line
        """;

    private static bool IsOn(string value)
        => value.Trim().ToLowerInvariant() is "on" or "true" or "1" or "yes";

    private static string RequireValue(IReadOnlyList<string> args, ref int index, string option)
    {
        if (index + 1 >= args.Count)
            throw new ArgumentException($"{option} needs a value.");

        return args[++index] ?? string.Empty;
    }

    private static int ParseInt(string text, string option)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : throw new ArgumentException($"{option} expects an integer (got '{text}').");

    private static long ParseLong(string text, string option)
        => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? value
            : throw new ArgumentException($"{option} expects an integer (got '{text}').");

    private static double ParseDouble(string text, string option)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : throw new ArgumentException($"{option} expects a number (got '{text}').");
}
