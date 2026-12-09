# Contract, clocks and in-universe calendars

> Last updated: 2026-11-29
>
> What the Contract script side can and cannot read for time, why the bindings
> it ships with are wall-clock, and how to build a Gregorian (or any) in-universe
> date-time that stays deterministic and replay-safe.
>
> Engine-side rules live in [`BUILDING_GAMES.md`](BUILDING_GAMES.md#2-determinism-rules)
> and [`../V12-Engine/Docs/SIMULATION_TIMING.md`](../V12-Engine/Docs/SIMULATION_TIMING.md).
> This file is the script-facing half of that story.

## 1. The short version

There is no simulated-clock binding for Contract today. The bindings that exist
are real world time:

| Binding | Call | Returns |
|---|---|---|
| `DateTime` | `DateTime.Now()` | `System.DateTime.UtcNow`, boxed as an opaque handle |
| `Time` | `Time.Now()` | Unix milliseconds from `DateTimeOffset.UtcNow` |

Both are wall clock, so both break determinism rule 2 the moment a script uses
them for simulation. `DateTime` also looks like the obvious answer to "make a
calendar", which is exactly why this page exists.

The full V12 script surface is six modules (`V12.World`, `V12.Components`,
`V12.Assets`, `V12.Registry`, `V12.Script`, `V12.Log`). None of them exposes
`SimulationTick` or `SimulationTime`. See section 4 for the two ways to fix
that.

## 2. Why a Gregorian calendar is fine (and wall clock is not)

A calendar is not the problem. Calendar arithmetic is a pure function of a
starting instant plus a duration, so it is as deterministic as the instant you
feed it. `System.DateTime.AddDays(n)` handles leap years, month lengths and
day-of-week for free, and it is identical on every machine and .NET version.

What breaks determinism is the *source* of "now":

- `DateTime.Now()` / `UtcNow` change between runs.
- `Time.Now()` changes between runs.
- Anything derived from a stopwatch.

So the rule is not "do not use `DateTime`". It is:

> Never call `Now`. Feed the calendar an integer derived from
> `GameRoot.SimulationTick`.

## 3. Deriving a date from the simulation clock

`SimulationTick` is a `long` fixed-step counter, advanced only by fixed steps.
At the default 60 Hz it advances 5,184,000 times per simulated day, exactly
(`86_400 * 60`). Using ticks instead of seconds keeps day boundaries exact and
free of floating-point drift, which matters once a save is a year old or a
time-warp jumps a century.

```csharp
using System;

public static class GameCalendar
{
    // In-universe day zero. A constant, never DateTime.Now.
    // Kind.Unspecified keeps the player's time zone out of an in-universe clock.
    private static readonly DateTime Epoch =
        new(2201, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

    /// <summary>Fixed steps per in-universe day at the given step size.</summary>
    public static long TicksPerDay(double fixedDeltaTime)
        => (long)Math.Round(86_400.0 / fixedDeltaTime);

    /// <summary>The in-universe date for a simulation tick.</summary>
    public static DateTime FromTick(long tick, double fixedDeltaTime)
    {
        if (fixedDeltaTime <= 0) return Epoch;

        long perDay = TicksPerDay(fixedDeltaTime);
        long days = tick / perDay;
        long remainder = tick % perDay;
        long seconds = remainder * 86_400L / perDay;

        return Epoch.AddDays(days).AddSeconds(seconds);
    }
}
```

Call it where you display or use the date, not once per frame into a cached
field:

```csharp
DateTime now = GameCalendar.FromTick(
    gameRoot.SimulationTick, gameRoot.FixedDeltaTime);

string label = now.ToString("yyyy-MM-dd HH:mm:ss");
```

Properties of that shape:

- **Replay-safe.** Same tick gives the same date, always. Nothing to save beyond
  the tick, which replays already capture.
- **Warp-safe.** `TimeScale` scales real time before it reaches the clock, so
  `SimulationTick` simply advances faster. The calendar follows the warp with no
  special case, unlike anything driven from `RealTime`.
- **Pause-safe.** `SimulationPaused` stops ticks, so the clock freezes.
- **No drift.** Integer division, not accumulated `+= deltaTime`.
- **No time-zone leak.** `DateTimeKind.Unspecified` means a stray
  `ToLocalTime()` cannot shift an in-universe clock by the player's offset.

Limits worth knowing before you commit:

- `DateTime` stops at year 9999 and its resolution is 100 ns. Fine for a normal
  setting; a six-figure-year history needs your own `(year, day, second)` record.
- `DateTime` is the proleptic Gregorian calendar. A non-Gregorian in-universe
  system (a 10-month world, a 400-day year) needs your own day math; the tick
  derivation above is unchanged, only the formatting step differs.
- Changing `FixedDeltaTime` mid-session changes `TicksPerDay`. Set it once at
  session start, or store your own `secondsPerDay` constant and convert from
  `SimulationTime` instead.
- If the game must not expose "the game says 18:40" as the world's only clock,
  treat the calendar as display-only and drive mechanics from ticks. It keeps
  the two clocks from disagreeing.

## 4. Getting the tick into a script

Two options, both modest.

### 4.1 No new code: `V12.Registry`

`V12.Registry` already carries named numeric and string values, so a small
gameplay component can publish the instant and scripts read it:

```csharp
// C#, once per fixed step or on a slower cadence.
var root = GameRoot.Instance;
if (root != null)
{
    root.Registry.RegisterOrReplace("clock/tick", root.SimulationTick);
    root.Registry.RegisterOrReplace("clock/secondOfDay", root.SimulationTime % 86_400d);
}
```

```ct
// Contract
long tick = V12.Registry.GetInt("clock/tick");
```

`GetInt` reads a `long`, `int`, `double` or `float` entry and truncates, so a
`double` entry is safe to read as an integer. `GetString` reads the string form
of any entry.

The cost is a string lookup per read and a value that can be stale if nothing
writes it. Fine for a HUD, less good for gameplay logic.

### 4.2 A real binding: `V12.Time`

The binding layer is a static class with `[ClassBinding]` and `[MethodBinding]`,
registered by the host from `V12.Bindings.dll`. Adding a clock module is the
same shape as `V12.Log`:

```csharp
using Contract.Compiler.StandardLibrary;
using ObjektRT.Core.Attributes;
using V12.Core;

namespace V12.Bindings
{
    /// <summary>
    /// Simulation clock bridge. Callable from Contract as
    /// <c>V12.Time.Tick()</c> / <c>V12.Time.Seconds()</c>.
    /// These are the fixed-step clock, never wall clock.
    /// </summary>
    [ClassBinding("V12.Time")]
    public static class V12Time
    {
        [MethodBinding]
        public static long Tick() => GameRoot.Instance?.SimulationTick ?? 0;

        [MethodBinding]
        public static double Seconds() => GameRoot.Instance?.SimulationTime ?? 0d;

        [MethodBinding]
        public static double FixedDelta() => GameRoot.Instance?.FixedDeltaTime ?? 0d;
    }
}
```

That is the whole change: register it like the other modules (the host already
does `RegisterBindingAssembly(typeof(V12Log).Assembly)`), ship it in the same
bindings package (`tools/pack-v12-contract-bindings.ps1`), and scripts get a
deterministic clock with no registry indirection.

Do **not** add `Now()` or `RealNow()` to it. A wall-clock method on a sim-clock
module is an invitation to use it.

## 5. Multiplayer

`SimulationTime` and `SimulationTick` are local per peer. Nothing on the wire
carries a clock: `WorldSync`, `SyncValue` and `WorldSession` have no tick or time
field. Two clients can therefore be at different ticks and disagree by minutes
of in-universe time.

For co-op, sync the *starting instant*, then derive locally:

```csharp
// One scene-level element, simulated by the host.
[Sync] public long EpochTick;        // tick of in-universe day zero
[Sync] public long EpochSimTimeMs;   // SimulationTime at that tick, in ms
```

Each peer then computes `localTick - EpochTick` and formats the same date. Sync
one number pair, not the formatted string, and not a date per frame.

## 6. Checklist

Before shipping anything that prints a date:

- [ ] No `DateTime.Now`, `DateTime.UtcNow`, `Time.Now`, `Stopwatch`, or
      `Environment.TickCount` in simulation code or in a `.ct` script.
- [ ] The calendar takes `SimulationTick` (or a synced epoch plus a tick delta),
      not seconds accumulated per frame.
- [ ] The epoch is a constant in source, not a value captured at startup from
      the OS.
- [ ] `DateTimeKind.Unspecified` unless the design genuinely wants a real zone.
- [ ] Formatting lives in the HUD/render path, so a paused or warped clock shows
      the same instant it simulates.
- [ ] A replay from `SimulationTick` + `Random.State` reproduces the same date.
- [ ] In co-op, the epoch is synced explicitly (section 5).

## 7. Related docs

- [`BUILDING_GAMES.md`](BUILDING_GAMES.md): determinism rules, the clock table,
  replay checkpoints
- [`../V12-Engine/Docs/SIMULATION_TIMING.md`](../V12-Engine/Docs/SIMULATION_TIMING.md):
  fixed-step behaviour, catch-up, pause and time scale
- [`../Contract/docs/COI_FORMAT.md`](../Contract/docs/COI_FORMAT.md) and
  [`../Contract/docs/BINDGEN.md`](../Contract/docs/BINDGEN.md): how binding
  assemblies are packaged and installed
- [`CONTRACT_BINDINGS_PACKAGE.md`](CONTRACT_BINDINGS_PACKAGE.md): building and
  installing the V12 bindings package
