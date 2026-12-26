using System.Buffers;
using Thrust.Audio;

namespace SharpFAI.Player.Engine.Audio;

/// <summary>A synth stem can carry overlapping voices above full scale until the master bus.</summary>
internal abstract class FloatAudioReader : AudioFrameReader
{
    public abstract int ReadFloat(Span<float> samples);

    public override int Read(Span<short> samples)
    {
        float[] buffer = ArrayPool<float>.Shared.Rent(samples.Length);
        try
        {
            var values = buffer.AsSpan(0, samples.Length);
            int frames = ReadFloat(values);
            // The final incomplete frame, if any, is ignored by the destination.
            for (int i = 0; i < frames * Channels; i++)
                samples[i] = (short)MathF.Round(Math.Clamp(values[i], -1, 32767f / 32768) * 32768);
            return frames;
        }
        finally { ArrayPool<float>.Shared.Return(buffer); }
    }

    protected abstract int Channels { get; }
}

internal sealed class MixSampleWindow(DecodedAudio audio, int capacity = 8192) : IDisposable
{
    private readonly float[] _samples = new float[capacity * audio.Channels];
    private AudioFrameReader? _reader;
    private short[]? _pcm;
    private long _first;
    private int _count;

    internal ReadOnlySpan<float> Read(long frame, int frames)
    {
        frames = (int)Math.Min(frames, audio.FrameCount - frame);
        if (frames <= 0) return [];
        if (frame < _first || frame + frames > _first + _count)
        {
            var reader = _reader ??= audio.OpenReader();
            int overlap = frame >= _first && reader.Position == _first + _count
                ? (int)Math.Clamp(_first + _count - frame, 0, _count) : 0;
            int stride = audio.Channels;
            if (overlap > 0) _samples.AsSpan((int)(frame - _first) * stride, overlap * stride).CopyTo(_samples);
            if (reader.Position != frame + overlap) reader.Seek(frame + overlap);
            _first = frame;
            var destination = _samples.AsSpan(overlap * stride);
            int read;
            if (reader is FloatAudioReader stem)
                read = stem.ReadFloat(destination);
            else
            {
                _pcm ??= new short[_samples.Length];
                read = reader.Read(_pcm.AsSpan(0, destination.Length));
                for (int i = 0; i < read * stride; i++) destination[i] = _pcm[i] / 32768f;
            }
            _count = overlap + read;
        }
        int count = (int)Math.Clamp(_first + _count - frame, 0, frames);
        return count == 0 ? [] : _samples.AsSpan((int)(frame - _first) * audio.Channels, count * audio.Channels);
    }

    public void Dispose() => _reader?.Dispose();
}
