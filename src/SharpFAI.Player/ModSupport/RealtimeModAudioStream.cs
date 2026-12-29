using System.Collections.Concurrent;
using System.Threading.Channels;
using OpenTK.Audio.OpenAL;
using SharpFAI.Player.Engine.Audio;

namespace SharpFAI.Player.ModSupport;

/// <summary>Produces bounded PCM blocks on a worker and serializes access to the shared OpenAL source.</summary>
internal sealed class RealtimeModAudioStream : IDisposable
{
    private const int BufferCount = 6;
    private const int Frames = RealtimeModMixer.BlockFrames;
    private sealed record GainSnapshot(ModMixGains Value);
    private readonly int _source;
    private readonly int[] _buffers = new int[BufferCount];
    private readonly Queue<int> _available = new(BufferCount);
    private readonly ConcurrentQueue<short[]> _ready = new();
    private readonly Channel<short[]> _free = Channel.CreateBounded<short[]>(BufferCount);
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _producer;
    private readonly Lock _queueLock = new();
    private readonly Timer? _refill;
    private long _lastPump;
    private GainSnapshot _gains;
    private long _endFrame;
    private bool _started;
    private bool _disposed;

    public RealtimeModAudioStream(IReadOnlyList<ModRegistration<RealtimeAudioHook>> effects,
        ModMixSources sources, double seconds, ModMixGains gains, bool warmup = false, bool keepPlaying = false)
    {
        _endFrame = (long)Math.Round(seconds * RealtimeModMixer.Format.SampleRate);
        _gains = new(gains);
        _source = AL.GenSource();
        try
        {
            if (_source == 0) throw new InvalidOperationException("OpenAL could not allocate a DSP source.");
            AL.Source(_source, ALSourceb.Looping, false);
            for (int i = 0; i < BufferCount; i++)
            {
                _buffers[i] = AL.GenBuffer();
                if (_buffers[i] == 0) throw new InvalidOperationException("OpenAL could not allocate a DSP buffer.");
                _available.Enqueue(_buffers[i]);
                _free.Writer.TryWrite(new short[Frames * 2]);
            }
        }
        catch
        {
            DeleteBuffers();
            _cancellation.Dispose();
            throw;
        }
        long first = _endFrame;
        _producer = Task.Run(() => Produce(effects, sources, first, warmup, _cancellation.Token));
        if (keepPlaying && OperatingSystem.IsWindows())
            _refill = new Timer(RefillDuringStall, ALC.GetCurrentContext(), 15, 15);
    }

    public bool Failed => _producer.IsFaulted;
    internal double? UnderrunPosition { get; private set; }

    public void SetGains(ModMixGains gains)
    {
        if (_gains.Value != gains) Volatile.Write(ref _gains, new(gains));
    }

    private async Task Produce(IReadOnlyList<ModRegistration<RealtimeAudioHook>> effects,
        ModMixSources sources, long firstFrame, bool warmup, CancellationToken token)
    {
        long start = warmup && firstFrame > 0
            ? Math.Max(0, firstFrame - (long)(MasterMix.WarmupSeconds * RealtimeModMixer.Format.SampleRate)) : firstFrame;
        using var mixer = new RealtimeModMixer(effects, sources, start, offline: false);
        try
        {
            mixer.Warmup(start, firstFrame, Volatile.Read(ref _gains).Value with { Metronome = 0 }, token);
            while (!token.IsCancellationRequested)
            {
                short[] samples = await _free.Reader.ReadAsync(token).ConfigureAwait(false);
                mixer.Render(firstFrame, samples, Volatile.Read(ref _gains).Value);
                _ready.Enqueue(samples);
                firstFrame += Frames;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // Thrust uses a process-wide context. Keep the six 20 ms blocks supplied even when
    // the window thread is inside GLFW. Only the window thread starts/restarts the source.
    private void RefillDuringStall(object? context)
    {
        lock (_queueLock)
        {
            if (_disposed || !_started || Environment.TickCount64 - _lastPump < 25 ||
                context is not ALContext owner || ALC.GetCurrentContext().Handle != owner.Handle) return;
            Refill(allowRestart: false);
        }
    }

    public bool Pump()
    {
        lock (_queueLock)
        {
            _lastPump = Environment.TickCount64;
            UnderrunPosition = null;
            return Refill(allowRestart: true);
        }
    }

    private unsafe bool Refill(bool allowRestart)
    {
        AL.GetSource(_source, ALGetSourcei.BuffersProcessed, out int processed);
        while (processed-- > 0)
        {
            int buffer = AL.SourceUnqueueBuffer(_source);
            if (buffer != 0) _available.Enqueue(buffer);
        }
        AL.GetSource(_source, ALGetSourcei.SourceState, out int state);
        bool wasPlaying = (ALSourceState)state == ALSourceState.Playing;
        if (!wasPlaying && !allowRestart) return false;
        // A stopped source treats newly queued buffers as processed until it is rewound or started.
        if ((ALSourceState)state == ALSourceState.Stopped && _available.Count == BufferCount)
        {
            // Account for samples that actually played since the previous frame, before
            // refilling changes _endFrame. The silent part of a stall is not chart time.
            if (_started) UnderrunPosition = _endFrame / (double)RealtimeModMixer.Format.SampleRate;
            _started = false;
            AL.SourceRewind(_source);
        }
        while (_available.Count > 0 && _ready.TryDequeue(out var samples))
        {
            int buffer = _available.Dequeue();
            fixed (short* samplesPointer = samples)
                AL.BufferData(buffer, ALFormat.Stereo16, (nint)samplesPointer,
                    samples.Length * sizeof(short), RealtimeModMixer.Format.SampleRate);
            AL.SourceQueueBuffer(_source, buffer);
            _free.Writer.TryWrite(samples);
            _endFrame += Frames;
        }
        if (!wasPlaying && _available.Count <= BufferCount - 2)
        {
            AL.SourcePlay(_source);
            _started = true;
        }
        return wasPlaying;
    }

    public bool TryGetPosition(out double seconds)
    {
        lock (_queueLock) return ReadPosition(out seconds);
    }

    private bool ReadPosition(out double seconds)
    {
        seconds = 0;
        if (_disposed || !_started || _available.Count == BufferCount) return false;
        AL.GetSource(_source, ALGetSourcei.SourceState, out int state);
        if ((ALSourceState)state != ALSourceState.Playing) return false;
        AL.GetSource(_source, ALGetSourcei.SampleOffset, out int offset);
        seconds = (_endFrame - (BufferCount - _available.Count) * Frames + offset) /
                  (double)RealtimeModMixer.Format.SampleRate;
        return true;
    }

    public void Dispose()
    {
        lock (_queueLock)
        {
            if (_disposed) return;
            _disposed = true;
            _refill?.Dispose();
        }
        _cancellation.Cancel();
        DeleteBuffers();
        _ = _producer.ContinueWith(task =>
        {
            _ = task.Exception;
            _cancellation.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void DeleteBuffers()
    {
        if (_source != 0)
        {
            AL.SourceStop(_source);
            AL.DeleteSource(_source);
        }
        foreach (int buffer in _buffers)
            if (buffer != 0) AL.DeleteBuffer(buffer);
    }
}
