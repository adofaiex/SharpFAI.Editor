using System.Runtime.InteropServices;
using SharpFAI.Player.Capture;
using SharpFAI.Player.Engine.Audio;
using SharpFAI.Player.ModSupport;
using Thrust.Audio;

namespace SharpFAI.Player.Tests;

public sealed class TestMasterMix
{
    [Test]
    public void LinkedSidechainReducesBothChannelsAndReleasesInWallTime()
    {
        const int rate = 48000;
        var master = new MasterMix(rate);
        float[] onset = [2, .5f];
        master.Process(onset, 2, MasterMix.DefaultListenerGain);
        float gainDb = -(20 * MathF.Log10(2) + 1.2f) * (1 - 1 / 9.5f);
        float gain = .5f * MathF.Pow(10, gainDb / 20);
        Assert.That(onset, Is.EqualTo(new[] { 2 * gain, .5f * gain }).Within(1e-6));

        float[] recovery = Enumerable.Repeat(.25f, rate * 2).ToArray();
        master.Process(recovery, 2, MasterMix.DefaultListenerGain);
        Assert.That(recovery[0], Is.EqualTo(.25f * gain).Within(.0001));
        float halfway = .125f * MathF.Pow(10, gainDb / MathF.E / 20);
        Assert.That(recovery[(5760 - 1) * 2], Is.EqualTo(halfway).Within(.0001));
        Assert.That(recovery[^1], Is.EqualTo(.125f).Within(.0001));
        Assert.That(MasterMix.BusGain(50), Is.EqualTo(.31622776f).Within(.00001));
        Assert.That(MasterMix.ListenerGain(50), Is.EqualTo(.125f));
    }

    [Test]
    public void FullExportAndRangeMatchLiveMasterWithHeadroomAbovePcm()
    {
        const int rate = 48000;
        const int frames = 4800;
        var peak = Clip(Enumerable.Repeat((short)30000, 480).ToArray(), rate);
        var quiet = Clip(Enumerable.Repeat((short)4000, frames).ToArray(), rate);
        var attack = EventSoundMix.Voice.At(peak, 0, 1)!.Value;
        var hits = EventSoundMix.Create(new([attack, attack]))!;
        using (var raw = (FloatAudioReader)hits.OpenReader())
        {
            Span<float> unsaturated = stackalloc float[2];
            raw.ReadFloat(unsaturated);
            Assert.That(unsaturated[0], Is.GreaterThan(1.8f));
        }

        using var live = new RealtimeModMixer([], new(quiet, hits, 1, 1, 0, 0), 0, offline: false);
        var expected = new short[frames * 2];
        for (int first = 0; first < frames; first += RealtimeModMixer.BlockFrames)
            live.Render(first, expected.AsSpan(first * 2, RealtimeModMixer.BlockFrames * 2), new(1, 1));
        Assert.That(expected[0], Is.GreaterThan(14000));
        Assert.That(expected[480 * 2], Is.LessThan(1600), "The release must affect music after the hit ends.");

        string path = Path.GetTempFileName();
        try
        {
            VideoExporter.WriteMixedWav(quiet, hits, 1, 1, frames / (double)rate, path);
            Assert.That(ReadWav(), Is.EqualTo(expected));
            const int start = 960;
            VideoExporter.WriteMixedWav(quiet, hits, 1, 1, (frames - start) / (double)rate, path,
                musicStart: start / (double)rate, hitsoundStart: start / (double)rate);
            Assert.That(ReadWav(), Is.EqualTo(expected[(start * 2)..]));
        }
        finally { File.Delete(path); }

        short[] ReadWav() => MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(path).AsSpan(44)).ToArray();
    }

    [Test]
    public void StandaloneSynthesisMatchesTheMasteredChartStem()
    {
        const double hit = .1;
        var standalone = HitsoundSynth.Synthesize(Guid.NewGuid().ToString(), [hit, hit, hit], hit + .5);
        var stem = HitsoundSynth.SynthesizeTimeline([0, hit, hit, hit], 1, floatStem: true)!;
        using var reader = (FloatAudioReader)stem.OpenReader();
        short[] output = new short[4096 * stem.Channels];
        var expected = MemoryMarshal.Cast<byte, short>(standalone.Pcm.AsSpan());
        int first = stem.SampleRate / 10 - 1;
        reader.Seek(first);
        float[] frames = new float[output.Length];
        Assert.That(reader.ReadFloat(frames), Is.EqualTo(4096));
        new MasterMix(stem.SampleRate).Process(frames, stem.Channels, MasterMix.DefaultListenerGain);
        for (int i = 0; i < output.Length; i++)
            output[i] = (short)MathF.Round(Math.Clamp(frames[i], -1, 32767f / 32768) * 32768);
        Assert.That(output, Is.EqualTo(expected.Slice(first * stem.Channels, output.Length).ToArray()));
    }

    private static DecodedAudio Clip(short[] samples, int rate) => new()
    {
        Channels = 1, SampleRate = rate, Pcm = MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(),
    };
}
