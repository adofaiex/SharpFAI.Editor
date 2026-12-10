using System.Runtime.InteropServices;
using Thrust.Audio;

namespace SharpFAI.Player.Engine.Audio;

/// <summary>A seekable stereo bus. Long silent gaps and hold loops cost no PCM storage.</summary>
internal static class EventSoundMix
{
    internal const int Rate = DecodedAudio.TargetSampleRate;
    internal readonly record struct Voice(DecodedAudio Clip, long Start, long End, double Step, float Gain, bool Loop, bool ProtectAttack)
    {
        internal static Voice? At(DecodedAudio? clip, double start, float gain, double pitch = 1,
            double duration = 0, bool loop = false, bool protectAttack = false)
        {
            if (clip is not { Channels: > 0, SampleRate: > 0, FrameCount: > 0 } ||
                !double.IsFinite(start) || !(gain > 0) || !float.IsFinite(gain) || !(pitch > 0) || !double.IsFinite(pitch))
                return null;
            double seconds = clip.Duration / pitch;
            if (duration > 0) seconds = loop ? duration : Math.Min(duration, seconds);
            // Keep frame arithmetic representable, including for malformed chart offsets.
            double position = Math.Floor(start * Rate), length = Math.Ceiling(seconds * Rate);
            if (!(Math.Abs(position) < long.MaxValue / 4 && length is > 0 and < long.MaxValue / 4)) return null;
            long first = (long)position, end = first + (long)length;
            return end <= 0 ? null : new(clip, first, end, clip.SampleRate * pitch / Rate, gain, loop, protectAttack);
        }
    }

    // Subtree end times let a seek skip expired one-shots even when a long loop spans them.
    internal sealed class Index
    {
        internal readonly Voice[] Voices;
        internal readonly long[] Ends;
        internal readonly long End;
        internal Index(IEnumerable<Voice> voices)
        {
            Voices = voices.OrderBy(v => v.Start).ToArray();
            Ends = new long[Voices.Length];
            End = Fill(0, Voices.Length);
        }
        private long Fill(int lo, int hi)
        {
            if (hi <= lo) return 0;
            int mid = lo + (hi - lo) / 2;
            return Ends[mid] = Math.Max(Voices[mid].End, Math.Max(Fill(lo, mid), Fill(mid + 1, hi)));
        }
    }

    internal static DecodedAudio? Create(Index fixedSounds, Func<Index>? triggered = null, long minimumFrames = 0)
    {
        long frames = Math.Max(fixedSounds.End, minimumFrames);
        return frames == 0 ? null : new(2, Rate, frames, () => new Reader(fixedSounds, triggered, frames));
    }

    private sealed class Reader(Index sounds, Func<Index>? triggered, long length) : AudioFrameReader
    {
        private readonly Dictionary<Voice, AudioSampleWindow> _windows = [];
        private HashSet<DecodedAudio>? _unreadable;
        private long _position;
        private float[] _mix = [];
        public override long Position => _position;
        public override void Seek(long frame)
        {
            _position = Math.Clamp(frame, 0, length);
            Dispose();
        }
        public override void Dispose()
        {
            foreach (var window in _windows.Values) window.Dispose();
            _windows.Clear();
            _unreadable?.Clear();
        }
        public override int Read(Span<short> samples)
        {
            int count = (int)Math.Min(samples.Length / 2, length - _position);
            if (count <= 0) return 0;
            int size = count * 2;
            if (_mix.Length < size) _mix = new float[size]; else Array.Clear(_mix, 0, size);
            long end = _position + count;
            Mix(sounds, 0, sounds.Voices.Length, end);
            if (triggered?.Invoke() is { } live) Mix(live, 0, live.Voices.Length, end);
            for (int i = 0; i < size; i++)
                samples[i] = (short)MathF.Round(Math.Clamp(_mix[i], short.MinValue, short.MaxValue));
            _position = end;
            return count;
        }

        private void Mix(Index index, int lo, int hi, long end)
        {
            if (lo >= hi || index.Voices[lo].Start >= end) return;
            int mid = lo + (hi - lo) / 2;
            if (index.Ends[mid] <= _position) return;
            Mix(index, lo, mid, end);
            var v = index.Voices[mid];
            if (v.End > _position && v.Start < end && _unreadable?.Contains(v.Clip) != true)
            {
                try { Add(v, end); }
                catch (Exception ex) when (v.Clip.IsStreamed && ex is (IOException or UnauthorizedAccessException or InvalidDataException))
                {
                    // A chart asset can disappear after probing but before its first sample is requested.
                    // Keep the remaining voices audible and try the file again on the next seek.
                    (_unreadable ??= []).Add(v.Clip);
                    if (_windows.Remove(v, out var window)) window.Dispose();
                }
            }
            Mix(index, mid + 1, hi, end);
        }

        private void Add(Voice v, long end)
        {
            long first = Math.Max(_position, v.Start), last = Math.Min(end, v.End);
            int channels = v.Clip.Channels;
            long frames = v.Clip.FrameCount;
            AudioSampleWindow? window = null;
            if (v.Clip.IsStreamed && !_windows.TryGetValue(v, out window))
                _windows.Add(v, window = new(v.Clip));
            ReadOnlySpan<short> data = window is null ? MemoryMarshal.Cast<byte, short>(v.Clip.Pcm) : default;
            long baseFrame = 0;
            int dest = (int)(first - _position) * 2;
            for (long i = first; i < last; i++, dest += 2)
            {
                double position = (i - v.Start) * v.Step;
                if (v.Loop) position %= frames;
                long a = (long)position;
                if (a >= frames) break;
                long b = v.Loop && window is null && a + 1 == frames ? 0 : Math.Min(a + 1, frames - 1);
                if (window is not null && (a < baseFrame || b >= baseFrame + data.Length / channels))
                {
                    baseFrame = a;
                    data = window.Read(a, 8192);
                    if (data.Length / channels <= b - a) break;
                }
                int left = (int)(a - baseFrame) * channels, next = (int)(b - baseFrame) * channels;
                float mix = (float)(position - a);
                float l = data[left] + (data[next] - data[left]) * mix;
                float r = channels == 1 ? l : data[left + 1] + (data[next + 1] - data[left + 1]) * mix;
                float gl = v.Gain, gr = v.Gain;
                if (v.ProtectAttack)
                {
                    gl *= Math.Max(0, 1 - Math.Abs(_mix[dest]) / 32768);
                    gr *= Math.Max(0, 1 - Math.Abs(_mix[dest + 1]) / 32768);
                }
                _mix[dest] += l * gl;
                _mix[dest + 1] += r * gr;
            }
            if (window is not null && last == v.End)
            {
                _windows.Remove(v);
                window.Dispose();
            }
        }
    }
}
