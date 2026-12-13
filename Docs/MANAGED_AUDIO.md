# Managed C# Audio

Managed audio is the C# DSP layer on top of the native audio backend. It lets
scene components and project scripts render procedural sources, compose reusable
effect chains, and apply C# effects to bus stems, without changing the native
audio engine or its Rust core.

The native path and the managed path are deliberately separate:

| Path | Sources | Effects | PCM visibility |
| --- | --- | --- | --- |
| Native `AudioSystem` | `AudioSourceComponent`, playlists, voice | Native `AudioEffectComponent` | Native only |
| Managed graph | `ManagedAudioSourceComponent` and subclasses | C# `IManagedEffect` chains | C# access to source PCM |

Managed sources are rendered in C#, summed into managed bus stems, processed by
C# bus chains, and written into one native `Stream` channel per bus. The native
engine still owns the output device, bus gain/mute/solo and the master, so the
existing mixer controls keep working.

```text
ManagedAudioSourceComponent
  -> source C# render
  -> per-source managed effect chain (pre-fader)
  -> source gain and pan
  -> managed bus sum
  -> bus managed effect chain
  -> native Stream channel for that bus
  -> native bus gain / mute / solo
  -> native master and device
```

## Where it lives

| Path | Responsibility |
| --- | --- |
| `V12.Audio/IManagedAudioSource.cs` | Runtime source contract: `Bus`, `Gain`, `Pan`, `IsPlaying`, `Configure`, `Render`, `Reset`. |
| `V12.Audio/IManagedEffect.cs` | Block effect contract: `Initialize`, `Process`, `Reset`, `Dispose`. |
| `V12.Audio/ManagedAudioEffectControl.cs` | Optional named parameter schema and `SetParameter` contract. |
| `V12.Audio/IManagedEffectChain.cs`, `ManagedEffectChain.cs` | A plain ordered chain for standalone use (for example before a stream write); no per-slot mix. |
| `V12.Audio/ManagedEffectChainRuntime.cs` | Ordered runtime chain with per-slot `Enabled` and dry/wet `Mix`. |
| `V12.Audio/ManagedAudioEffectRegistry.cs` | Effect factory registry, parameter schema cache and script discovery. |
| `V12.Audio/ManagedAudioEffectAttribute.cs` | `[ManagedAudioEffect("id")]` opt-in for automatic registration. |
| `V12.Audio/Managed*.cs` | Built-in C# effects: gain, tremolo, low-pass, delay and reverb. |
| `V12-Engine/Core/Audio/ManagedAudioSystem.cs` | The graph service: scan, snapshot, pump thread, bus streams and metering. |
| `V12-Engine/Components/ManagedAudioSourceComponent.cs` | Authoring base for managed sources. |
| `V12-Engine/Components/ManagedOscillatorComponent.cs` | Built-in procedural oscillator and worked source example. |
| `V12-Engine/Components/ManagedAudioEffectComponent.cs` | One effect node definition. |
| `V12-Engine/Components/ManagedAudioEffectChainComponent.cs` | Composite chain; collects child effect and chain elements. |
| `V12Studio-Editor/Editor/Components/MixerComponent.cs` | Mixer strips, C# effect chips and bus-chain markers. |

`GameRoot` registers the service as `"ManagedAudioSystem"`, next to
`"AudioSystem"`. It resolves `"IAudioEngine"` when the game root initializes. If
no real backend is registered, `AudioSystem` creates a `NullAudioEngine`; the
managed graph works against it too, which is how the architecture tests run.

## Runtime behavior

`ManagedAudioSystem` is an `IGameService`. Every game update it:

1. Scans `GameRoot.ActiveWorlds` for `ManagedAudioSourceComponent` instances and
   `ManagedAudioEffectChainComponent` instances whose target is a bus.
2. Builds a signature from source ids, bus names and every chain node
   (`EffectId`, `Enabled`, `Mix`, parameter names and values).
3. If the signature or audio format changed, builds a new runtime snapshot on the
   game thread. New effect instances are created and initialized here; the old
   snapshot's effects are disposed after the pump swaps to the new one.
4. Creates or reuses one native `AudioChannelKind.Stream` channel per bus. The
   channel routes to the native bus returned by `AudioSystem.GetBus`. Master and
   an empty bus route to the master.
5. Starts a background pump thread when there is at least one managed source.
   The pump stops when there are no sources, when the engine stops, or when the
   graph is disposed.

The pump renders fixed blocks at the engine sample rate. It uses the engine's
reported channel count, clamped to mono or stereo, and the engine's reported
latency frames as the block size, clamped between 64 and 1024 frames (256 when
the backend reports no latency). Each block:

- clears the managed bus buffers;
- calls each source's `Render`;
- runs the source chain, then applies source `Gain` and equal-power `Pan`, and
  sums the result into its bus buffer;
- updates the source's public `PeakLeft` / `PeakRight` meters;
- runs each bus chain on the bus sum;
- writes the bus buffer to the native stream channel, retrying the remainder when
  the native ring is momentarily full.

The per-source chain is **pre-fader**. The bus chain is **post source gain/pan**
and **pre native bus gain**. Native bus mute, solo, gain and the master are applied
after the managed write.

In the editor, the scene world is not in `ActiveWorlds` while editing, so the
graph is idle and the mixer strips show authored values with zero meters. Press
Play and the scene world joins the simulated set; the graph starts, the sources
autoplay if configured, and meters become live.

## Authoring components

| Component | Role |
| --- | --- |
| `ManagedAudioSourceComponent` | Abstract source base. Derive and override `OnRender`; provides bus, gain, pan, autoplay and transport. |
| `ManagedOscillatorComponent` | Concrete sine/square/saw/triangle/noise source. Useful as a demo and as the smallest source example. |
| `ManagedAudioEffectChainComponent` | Composite chain. Put it on the source element, or on an element with `Target = Bus`. Child effect and chain elements are the nodes. |
| `ManagedAudioEffectComponent` | One effect definition: effect id, enabled, mix and parameter name/value lists. |
| `ManagedAudioEffectAttribute` | Marks a C# effect class for automatic registration. |

### A managed source

A source is a normal `ComponentBase` that derives from
`ManagedAudioSourceComponent`:

```csharp
using System;
using V12.Components;
using V12.Core.UI;

[ComponentEntry("AUDIO", "Managed Sine", SingleInstance = false, SortOrder = 30, Icon = "waveform")]
public sealed class ManagedSineComponent : ManagedAudioSourceComponent
{
    private double _phase;
    public float Frequency { get; set; } = 220f;

    public override string Name => "Managed Sine";

    public ManagedSineComponent()
    {
        Autoplay = true;
    }

    protected override void OnConfigure(int sampleRate, int channels)
    {
        _phase = 0;
    }

    protected override void OnRender(Span<float> interleaved, int frames)
    {
        int channels = Math.Max(1, Channels);
        double step = Frequency / Math.Max(1, SampleRate);

        for (int frame = 0; frame < frames; frame++)
        {
            float sample = MathF.Sin((float)(_phase * Math.PI * 2.0)) * 0.25f;
            int at = frame * channels;
            for (int c = 0; c < channels && at + c < interleaved.Length; c++)
                interleaved[at + c] = sample;

            _phase += step;
            if (_phase >= 1.0) _phase -= Math.Floor(_phase);
        }
    }

    protected override void OnReset()
    {
        _phase = 0;
    }

    public override void BuildInspector(IInspector inspector)
    {
        base.BuildInspector(inspector);
        inspector.Separator();
        inspector.Float("Frequency", () => Frequency, value => Frequency = value);
    }
}
```

Base properties and behavior:

- `Bus` defaults to `Sfx`. It is the native bus name, case-insensitive:
  `Master`, `Music`, `Sfx`, `Ui`, `Voice` or a custom bus.
- `Gain` is clamped to 0..1 and applied by the graph after the source chain.
- `Pan` is clamped to -1..1 and applied with equal-power stereo.
- `Autoplay` starts the source on its first component update. The built-in
  oscillator defaults it to true.
- `Play`, `Pause` and `Stop` are ordinary runtime controls. `Stop` clears state.
- `Configure(sampleRate, channels)` is called on the game thread when the
  snapshot is built or the engine format changes. `OnConfigure` runs only when
  the format actually changed.
- `Render(interleaved, frames)` is called on the pump thread. If the component or
  element is inactive, or the source is not playing, the base clears the buffer
  before returning. Otherwise it calls `OnRender`.
- `Reset` calls `OnReset`. The graph calls it when a source is stopped by the
  author and whenever a session resets.
- `PeakLeft` and `PeakRight` are runtime meters written by the pump. They are
  marked with `[BsonIgnore]` and are not persisted.

`OnRender` runs on the audio thread. It must not allocate, lock, log, touch the
scene, or call engine and UI APIs. Allocate any buffers in `OnConfigure` or the
constructor. The buffer is interleaved float PCM in the engine's channel layout,
nominally -1..1. The source does not apply its own gain or pan; the graph owns
those so the mixer has one control surface.

Managed sources are non-spatial in this version. The graph does not read the
element transform or listener and does not apply distance attenuation or HRTF.
Use `Pan` and `Gain`, or implement spatial behavior in the source itself.

### The built-in oscillator

`ManagedOscillatorComponent` is a concrete source with:

- `Waveform`: Sine, Square, Saw, Triangle, Noise
- `Frequency`: 1..20000 Hz, default 220
- `Amplitude`: 0..1, default 0.25
- `Autoplay`: true by default

It is the quickest way to hear the managed graph. Add it to an element, press
Play, and its strip appears in the mixer under its bus.

## Chains and reuse

Components do not nest inside components in this ECS. Composition uses the
element hierarchy:

```text
Footsteps
  ManagedAudioSourceComponent
  ManagedAudioEffectChainComponent       Target = Source
  Reverb
    ManagedAudioEffectComponent          EffectId = reverb
  Filter
    ManagedAudioEffectComponent          EffectId = lowpass
```

`ManagedAudioEffectChainComponent.EnumerateEffects` walks the chain element's
child elements in order:

- a child element with a `ManagedAudioEffectComponent` contributes one node;
- a child element with an enabled `ManagedAudioEffectChainComponent` contributes
  its subtree recursively;
- a visited-element guard prevents cycles.

A chain placed on the source element is found by `FindForSource`. A direct child
chain element with `Target = Source` is also found. This makes both of these
valid:

```text
Tone
  ManagedAudioSourceComponent
  ManagedAudioEffectChainComponent
  Reverb
    ManagedAudioEffectComponent
```

or:

```text
Tone
  ManagedAudioSourceComponent
  Fx
    ManagedAudioEffectChainComponent
    Reverb
      ManagedAudioEffectComponent
```

Each source gets its own runtime chain and its own effect instances. This is the
correct behavior for stateful effects: a delay line or reverb tail belongs to
exactly one source timebase.

Reuse the composition by saving the source or chain element as a template and
placing it on another source. The runtime instantiates fresh state per source.

### Shared effects on a bus

A chain on a bus is a shared instance for every managed source on that bus:

```text
Bus Dsp
  ManagedAudioEffectChainComponent       Target = Bus, BusName = Sfx
  Delay
    ManagedAudioEffectComponent          EffectId = delay
```

The graph applies this chain once to the summed SFX stem. This is the intended
way to share one reverb or delay across several managed sources.

Bus chains only process managed sources on that bus. Native
`AudioSourceComponent` file playback on the same native bus keeps its native
effects; it is not part of the managed stem.

## Effect definitions

`ManagedAudioEffectComponent` is a definition. It does not hold a runtime effect
instance. Properties:

- `EffectId`: the registered id, default `reverb`.
- `Enabled`: bypasses the node when false.
- `Mix`: 0..1. The chain blends dry input with the effect's wet output. 1 is fully
  wet, 0 is dry.
- `ParameterNames` and `ParameterValues`: parallel lists applied through
  `IManagedAudioEffectControl` when the runtime chain is built.

Changing the effect id resets the parameter lists to that effect's schema
defaults. The inspector shows the registered ids and has a
`Discover script effects` button.

### Built-in effects

| Id | Display | Parameters | Defaults |
| --- | --- | --- | --- |
| `gain` | Gain | Gain (0..4) | 1 |
| `tremolo` | Tremolo | Rate (0.1..20 Hz), Depth (0..1) | 5, 0.5 |
| `lowpass` | Low-pass | Cutoff (20..20000 Hz), Resonance/Q (0.1..10) | 8000, 0.707 |
| `delay` | Delay | Delay (1..2000 ms), Feedback (0..0.95) | 250, 0.35 |
| `reverb` | Reverb | RoomSize (0..1), Damping (0..1), Wet (0..2) | 0.72, 0.45, 1 |

The delay is wet-only and uses the slot `Mix` for dry/wet. The reverb is also
wet-only; its own `Wet` gain and the slot `Mix` are two separate controls. Set
the slot `Mix` to roughly 0.2 to 0.5 for a normal send.

Effect parameters are case-insensitive. Unknown names are ignored by the
built-ins and by the chain.

### WorldML

```xml
<Element name="DspTone">
  <Component type="ManagedOscillatorComponent"
             Bus="Sfx" Gain="0.45" Autoplay="True"
             Waveform="Sine" Frequency="220" Amplitude="0.3" />

  <Component type="ManagedAudioEffectChainComponent"
             Target="Source" Enabled="True" />

  <Element name="DspReverb">
    <Component type="ManagedAudioEffectComponent"
               EffectId="reverb" Enabled="True" Mix="0.4" />
  </Element>

  <Element name="DspFilter">
    <Component type="ManagedAudioEffectComponent"
               EffectId="lowpass" Enabled="True" Mix="1">
      <ParameterNames>Cutoff,Resonance</ParameterNames>
      <ParameterValues>6000,0.9</ParameterValues>
    </Component>
  </Element>
</Element>

<Element name="DspBusChain">
  <Component type="ManagedAudioEffectChainComponent"
             Target="Bus" BusName="Sfx" Enabled="True" />
  <Element name="DspDelay">
    <Component type="ManagedAudioEffectComponent"
               EffectId="delay" Enabled="True" Mix="0.25">
      <ParameterNames>Delay,Feedback</ParameterNames>
      <ParameterValues>320,0.4</ParameterValues>
    </Component>
  </Element>
</Element>
```

`ParameterNames` and `ParameterValues` are serialized as comma-separated text
lists. The WorldML serializer now writes scalar list properties in this form and
the parser reads them back, so effect parameters survive save/load and template
placement.

## Writing a C# effect

Implement `IManagedEffect`:

```csharp
public interface IManagedEffect : IDisposable
{
    void Initialize(int sampleRate, int channels);
    void Process(Span<float> interleaved, int frames);
    void Reset();
}
```

Optional control surface:

```csharp
public interface IManagedAudioEffectControl
{
    string DisplayName { get; }
    IReadOnlyList<ManagedAudioParameterInfo> Parameters { get; }
    void SetParameter(string name, float value);
    float GetParameter(string name);
}
```

A complete example:

```csharp
using System;
using System.Collections.Generic;
using V12.Audio;

[ManagedAudioEffect("softclip", "Soft Clip")]
public sealed class SoftClipEffect : IManagedEffect, IManagedAudioEffectControl
{
    private static readonly ManagedAudioParameterInfo[] Schema =
    {
        new("Drive", 1f, 8f, 2f),
        new("Output", 0f, 1f, 0.7f),
    };

    private int _channels = 2;
    private float _drive = 2f;
    private float _output = 0.7f;

    public string DisplayName => "Soft Clip";
    public IReadOnlyList<ManagedAudioParameterInfo> Parameters => Schema;

    public void Initialize(int sampleRate, int channels)
    {
        _channels = Math.Max(1, channels);
    }

    public void Process(Span<float> interleaved, int frames)
    {
        int count = Math.Min(interleaved.Length, frames * _channels);
        for (int i = 0; i < count; i++)
        {
            float x = interleaved[i] * _drive;
            interleaved[i] = MathF.Tanh(x) * _output;
        }
    }

    public void Reset() { }

    public void SetParameter(string name, float value)
    {
        if (string.Equals(name, "Drive", StringComparison.OrdinalIgnoreCase))
            _drive = Math.Clamp(value, 1f, 8f);
        else if (string.Equals(name, "Output", StringComparison.OrdinalIgnoreCase))
            _output = Math.Clamp(value, 0f, 1f);
    }

    public float GetParameter(string name) => name switch
    {
        "Drive" => _drive,
        "Output" => _output,
        _ => 0f,
    };

    public void Dispose() { }
}
```

Use it by adding a `Managed Audio Effect`, setting `EffectId` to `softclip`, and
letting the component fill the defaults from the schema.

Effects are also registered explicitly:

```csharp
ManagedAudioEffectRegistry.Register("softclip", () => new SoftClipEffect());
```

Automatic discovery scans loaded assemblies once and registers classes carrying
`[ManagedAudioEffect("id")]` with a public parameterless constructor. The
registry discovers lazily on `TryCreate`, `GetParameters`, `Ids` and `Contains`,
so a project script assembly loaded after start is picked up when an effect id is
resolved or the inspector refreshes. The effect component's
`Discover script effects` button forces a scan.

Real-time rules:

- `Initialize` allocates state. It runs on the game thread when the snapshot is
  built.
- `Process` runs on the pump thread. Do not allocate, lock, log, call the scene,
  or use LINQ. Process `frames * channels` interleaved samples in place.
- `Reset` clears delay lines, filter history and oscillator phase. The graph calls
  it on transport resets.
- `Dispose` releases arrays. The chain owns its effects; `Remove` detaches without
  disposing, `Clear` and disposal dispose.
- `SetParameter` and `GetParameter` are control-rate. They are called on the game
  thread while the runtime chain is built.
- The chain slot owns `Enabled` and `Mix`. An effect should produce its wet
  signal and let the slot blend; `Mix = 1` means fully wet.

## Routing and the mixer

Managed sources are grouped in the mixer by their `Bus` string. Source strips get
the normal fader, pan arrows and stereo meter. The managed source's C# effect
chips are prefixed with `C#`; a bus chain adds `C# FX n` to the group header when
that group contains at least one managed source.

The mixer's `+ Source`, `+ Channel` and `+ Group` buttons create native audio
components. Managed sources and effects are added through the normal Add
Component picker:

1. Select or create an element.
2. Add `Managed Oscillator` or a script source derived from
   `ManagedAudioSourceComponent`.
3. Add `Managed Effect Chain` to the same element.
4. Add child elements and put a `Managed Audio Effect` on each one.
5. Set the effect id and parameters in the inspector.
6. For a shared bus effect, add a chain element with `Target = Bus` and a bus
   name.

Press Play to start the graph and light the managed meters. Editing in the
Inspector is allowed while playing, but a topology or parameter change rebuilds
the runtime chain and resets its state.

## Limits and next steps

- Native `AudioSourceComponent` file playback remains native. Its decoded PCM is
  not exposed to the managed graph, so C# effects cannot attach to those clips in
  this version. Use native effects there, or add a managed stream/decoder source.
- Bus chains process managed sources on that bus only. Native file sources on the
  same bus keep native effects.
- Managed sources are non-spatial. The graph applies gain and equal-power pan but
  not listener distance, attenuation or HRTF. Native sources still use the native
  spatial path.
- Networked voice is still a native stream path. It is not mixed into the managed
  graph.
- Effect instances are per source, or one shared instance for a bus. There is no
  arbitrary shared per-source effect node.
- A runtime chain is rebuilt when topology, enabled state, mix or parameters
  change. Effect state resets at that point. Live parameter smoothing and state
  migration are future work.
- Meters are source peaks after the source chain and gain/pan, before the bus
  chain and native bus gain. The group and master meters aggregate source peaks.
- One native stream channel is created per managed bus. Keep the number of
  managed buses reasonable.
- File decoding, a managed clip source, per-channel managed inserts on native
  file channels, shared chain assets and a managed master strip are all possible
  next steps. None of them require touching the Rust DSP core in this version.

## Tests

`V12.Architecture.Tests/ManagedAudioTests.cs` covers:

- built-in effect registration and parameter schemas;
- chain order, bypass and dry/wet mixing;
- oscillator rendering only while playing;
- an end-to-end graph test that plays the oscillator through a C# reverb and
  routes it to the SFX bus with a live peak;
- WorldML round-trip of the managed source, chain, effect and parameter lists.

The native audio contract tests live in
`V12.Architecture.Tests/AudioContractTests.cs`.
