using System;
using System.Linq;
using System.Threading.Tasks;
using V12.Audio;
using V12.Components;
using V12.Core;
using V12.Core.Audio;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class ManagedAudioTests
{
    [Fact]
    public void BuiltInManagedEffectsAreRegistered()
    {
        Assert.True(ManagedAudioEffectRegistry.Contains("gain"));
        Assert.True(ManagedAudioEffectRegistry.Contains("reverb"));
        Assert.True(ManagedAudioEffectRegistry.Contains("delay"));

        var schema = ManagedAudioEffectRegistry.GetParameters("reverb");
        Assert.Contains(schema, p => p.Name == "RoomSize");
    }

    [Fact]
    public void ManagedChainRunsInOrderAndMixes()
    {
        var chain = new ManagedEffectChainRuntime();
        chain.Configure(48_000, 2, 64);
        chain.Add(new ManagedEffectSlot(new MultiplyEffect(0.5f), enabled: true, mix: 1f));
        chain.Add(new ManagedEffectSlot(new MultiplyEffect(0.5f), enabled: true, mix: 1f));

        var samples = new float[4] { 1f, 1f, 1f, 1f };
        chain.Process(samples, 2);
        Assert.Equal(0.25f, samples[0], 3);
        Assert.Equal(0.25f, samples[3], 3);

        chain.Dispose();
    }

    [Fact]
    public void ManagedOscillatorRendersOnlyWhilePlaying()
    {
        var oscillator = new ManagedOscillatorComponent
        {
            Frequency = 440f,
            Amplitude = 0.5f,
        };

        oscillator.Configure(48_000, 2);
        var buffer = new float[256 * 2];

        oscillator.Play();
        oscillator.Render(buffer, 256);
        Assert.Contains(buffer, sample => MathF.Abs(sample) > 0.1f);

        oscillator.Stop();
        Array.Clear(buffer);
        oscillator.Render(buffer, 256);
        Assert.All(buffer, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void ManagedAudioComponentsRoundTripThroughWorldML()
    {
        var world = new World("Scene");
        var element = new Element("DspTone");
        element.AddComponent(new ManagedOscillatorComponent
        {
            Bus = "Sfx",
            Gain = 0.35f,
            Frequency = 330f,
            Amplitude = 0.4f,
            Autoplay = true,
        });
        element.AddComponent(new ManagedAudioEffectChainComponent
        {
            Target = ManagedAudioChainTarget.Source,
            Enabled = true,
        });

        var effectElement = new Element("Delay");
        var effectComponent = new ManagedAudioEffectComponent
        {
            EffectId = "reverb",
            Enabled = false,
            Mix = 0.3f,
            ParameterNames = new List<string> { "RoomSize", "Damping" },
            ParameterValues = new List<float> { 0.2f, 0.9f },
        };
        effectElement.AddComponent(effectComponent);
        element.AddChild(effectElement);
        world.AddElement(element);

        string xml = V12.WorldML.WorldMLSerializer.Serialize(world.Root, "Scene");
        var parsed = new V12.WorldML.WorldMLParser().Parse(xml);
        var tone = parsed.FindChildByNameRecursive("DspTone");
        Assert.NotNull(tone);

        var oscillator = tone!.GetComponent<ManagedOscillatorComponent>();
        Assert.NotNull(oscillator);
        Assert.Equal(0.35f, oscillator!.Gain, 3);
        Assert.Equal(330f, oscillator.Frequency, 3);
        Assert.True(oscillator.Autoplay);

        var chain = tone.GetComponent<ManagedAudioEffectChainComponent>();
        Assert.NotNull(chain);
        Assert.Equal(ManagedAudioChainTarget.Source, chain!.Target);

        var delayElement = tone.FindChildByName("Delay");
        var effect = delayElement?.GetComponent<ManagedAudioEffectComponent>();
        Assert.NotNull(effect);
        Assert.Equal("reverb", effect!.EffectId);
        Assert.False(effect.Enabled);
        Assert.Equal(0.3f, effect.Mix, 3);
        Assert.Equal(new[] { "RoomSize", "Damping" }, effect.ParameterNames);
        Assert.Equal(new[] { 0.2f, 0.9f }, effect.ParameterValues);
    }

    [Fact]
    public async Task ManagedGraphRendersOscillatorThroughChain()
    {
        var root = new GameRoot();
        await using var engine = new NullAudioEngine(new AudioEngineOptions
        {
            SampleRate = 48_000,
            Channels = 2,
        });
        await engine.StartAsync();
        root.Registry.Register("IAudioEngine", engine);

        var audio = root.Registry.Get<AudioSystem>("AudioSystem");
        audio.Initialize(root);

        var graph = root.Registry.Get<ManagedAudioSystem>("ManagedAudioSystem");
        graph.Initialize(root);

        root.CreateWorld("Scene");

        var element = new Element("DspTone");
        var oscillator = new ManagedOscillatorComponent
        {
            Bus = "Sfx",
            Gain = 0.5f,
            Frequency = 220f,
            Amplitude = 0.5f,
        };
        element.AddComponent(oscillator);
        element.AddComponent(new ManagedAudioEffectChainComponent
        {
            Target = ManagedAudioChainTarget.Source,
            Enabled = true,
        });

        var reverb = new Element("Reverb");
        reverb.AddComponent(new ManagedAudioEffectComponent
        {
            EffectId = "reverb",
            Enabled = true,
            Mix = 0.25f,
        });
        element.AddChild(reverb);

        var world = root.ActiveWorlds.First();
        world.AddElement(element);

        oscillator.Play();
        graph.Update(root);

        for (int i = 0; i < 100 && oscillator.PeakLeft <= 0.001f; i++)
            await Task.Delay(10);

        Assert.True(oscillator.PeakLeft > 0.001f,
            "the managed graph should render the oscillator through its reverb and route it to the SFX bus");

        graph.Dispose();
        await engine.StopAsync();
    }

    private sealed class MultiplyEffect : IManagedEffect
    {
        private readonly float _gain;

        public MultiplyEffect(float gain) => _gain = gain;

        public void Initialize(int sampleRate, int channels) { }

        public void Process(Span<float> interleaved, int frames)
        {
            for (int i = 0; i < frames * 2; i++)
                interleaved[i] *= _gain;
        }

        public void Reset() { }

        public void Dispose() { }
    }
}
