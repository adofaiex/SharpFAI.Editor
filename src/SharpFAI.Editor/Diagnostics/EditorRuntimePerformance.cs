using System.Diagnostics;

namespace SharpFAI.Editor.Diagnostics;

internal sealed class EditorRuntimePerformance : IDisposable
{
    internal readonly record struct Counters(TimeSpan Cpu, TimeSpan GcPauses, long AllocatedBytes);
    internal readonly record struct Rates(double CpuPercent, double GcPauseMilliseconds, double AllocatedMiBPerSecond);

    private const double BytesPerMiB = 1024d * 1024;
    private readonly string[] _lines = new string[5];
    private Process? _process;
    private long _lastSample;
    private Counters _previous;
    private Rates? _rates;
    private bool _chinese;
    public double? CpuFrameMilliseconds { get; set; }

    public IReadOnlyList<string> Sample(bool chinese, double? gpuMilliseconds, string? gpuRenderer, bool gpuSupported)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastSample != 0 && _chinese == chinese && Stopwatch.GetElapsedTime(_lastSample, now).TotalSeconds < .5)
            return _lines;

        var process = _process ??= Process.GetCurrentProcess();
        process.Refresh();
        var counters = new Counters(process.TotalProcessorTime, GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes(precise: false));
        if (_lastSample != 0)
            _rates = CalculateRates(_previous, counters, Stopwatch.GetElapsedTime(_lastSample, now), Environment.ProcessorCount);
        _previous = counters;
        _lastSample = now;
        _chinese = chinese;

        long workingSet = process.WorkingSet64, privateBytes = process.PrivateMemorySize64;
        long managedBytes = GC.GetTotalMemory(forceFullCollection: false);
        var gc = GC.GetGCMemoryInfo();
        TimeSpan lastPause = TimeSpan.Zero;
        foreach (var pause in gc.PauseDurations) lastPause += pause;
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        string cpu = _rates is { } rates ? $"{rates.CpuPercent:0.0}%" : "—";
        string cpuFrame = Milliseconds(CpuFrameMilliseconds);
        string gpuFrame = gpuMilliseconds.HasValue ? Milliseconds(gpuMilliseconds) :
            gpuSupported ? "—" : chinese ? "不支持计时" : "Timing unavailable";
        string allocRate = _rates is { } allocation ? $"{allocation.AllocatedMiBPerSecond:0.0} MiB/s" : "—";
        string gcInInterval = Milliseconds(_rates?.GcPauseMilliseconds);
        string gcLast = Milliseconds(gc.Index != 0 ? lastPause.TotalMilliseconds : null);
        _lines[0] = chinese ? $"CPU 进程：{cpu}　帧耗时（不含交换缓冲区）：{cpuFrame}"
            : $"Process CPU: {cpu}    CPU frame time (excluding swap): {cpuFrame}";
        _lines[1] = chinese ? $"GPU 渲染：{gpuFrame}　{gpuRenderer}" : $"GPU render time: {gpuFrame}    {gpuRenderer}";
        _lines[2] = chinese ? $"内存：工作集 {MiB(workingSet)}　私有 {MiB(privateBytes)}　托管 {MiB(managedBytes)}"
            : $"Memory: working set {MiB(workingSet)}    private {MiB(privateBytes)}    managed {MiB(managedBytes)}";
        _lines[3] = chinese ? $"GC 暂停：采样间隔内 {gcInInterval}　最近一次 {gcLast}　累计 {counters.GcPauses.TotalMilliseconds:0.0} ms"
            : $"GC pauses: sample {gcInInterval}    last GC {gcLast}    total {counters.GcPauses.TotalMilliseconds:0.0} ms";
        _lines[4] = chinese ? $"GC 次数 Gen 0/1/2：{gen0:N0} / {gen1:N0} / {gen2:N0}　托管分配：{allocRate}"
            : $"GC collections Gen 0/1/2: {gen0:N0} / {gen1:N0} / {gen2:N0}    Managed allocation: {allocRate}";
        return _lines;
    }

    internal static Rates CalculateRates(Counters previous, Counters current, TimeSpan elapsed, int processors)
    {
        double seconds = elapsed.TotalSeconds;
        if (seconds <= 0) return default;
        return new(Math.Clamp((current.Cpu - previous.Cpu).TotalSeconds / seconds / Math.Max(1, processors) * 100, 0, 100),
            Math.Max(0, (current.GcPauses - previous.GcPauses).TotalMilliseconds),
            Math.Max(0, current.AllocatedBytes - previous.AllocatedBytes) / BytesPerMiB / seconds);
    }

    public void Suspend()
    {
        _lastSample = 0;
        _rates = null;
        CpuFrameMilliseconds = null;
    }

    public void Dispose() => _process?.Dispose();

    private static string MiB(long bytes) => $"{bytes / BytesPerMiB:0.0} MiB";
    private static string Milliseconds(double? value) => value is double ms ? $"{ms:0.00} ms" : "—";
}
