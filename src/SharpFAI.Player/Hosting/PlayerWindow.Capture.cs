using System.Globalization;
using System.Text.Json;
using SharpFAI.Player.Capture;

namespace SharpFAI.Player;

internal sealed unsafe partial class PlayerWindow
{
    internal string? CaptureDirectory { get; init; }
    internal IReadOnlyList<double> CaptureTimes { get; init; } = [];
    internal double CapturePreroll { get; init; } = 2;
    private bool IsCommandLineCapture => CapturePath is not null || CaptureDirectory is not null;
    private readonly List<object> _batchCaptureFrames = [];
    private int _batchCaptureIndex;
    private bool _batchCaptureStarted, _batchCaptureAtTarget;
    private double _batchCaptureClock, _batchCaptureStartedAt;

    private void TickBatchCapture(double frameSeconds)
    {
        double now = _clock.Elapsed.TotalSeconds;
        if (_renderer.LoadError is { } error)
        {
            FailBatchCapture(error);
            return;
        }
        if (now - _batchCaptureStartedAt > 180)
        {
            FailBatchCapture("Timed out waiting for the chart or target frame.");
            return;
        }
        if (!_batchCaptureStarted)
        {
            _renderer.Tick(now);
            if (_renderer.IsLoading || _renderer.Level is null)
                return;
            double target = CaptureTimes[_batchCaptureIndex];
            if (target > _renderer.Duration)
            {
                FailBatchCapture($"Requested {target:F6}s exceeds the chart duration {_renderer.Duration:F6}s.");
                return;
            }
            _renderer.Pause();
            _renderer.Seek(Math.Max(0, target - CapturePreroll));
            _renderer.Play();
            _batchCaptureClock = now;
            _batchCaptureStartedAt = now;
            _batchCaptureStarted = true;
        }
        else if (!_batchCaptureAtTarget)
        {
            // Use the normal preview clock, capping only the final live frame at the requested time.
            double remaining = Math.Max(0, CaptureTimes[_batchCaptureIndex] - _renderer.PlayTime);
            _batchCaptureClock += Math.Min(frameSeconds, remaining / _renderer.PlaybackRate);
            _renderer.Tick(_batchCaptureClock);
            if (_renderer.PlayTime >= CaptureTimes[_batchCaptureIndex] - 1e-8)
            {
                _renderer.Pause();
                _batchCaptureAtTarget = true;
            }
        }
    }

    private void SaveBatchCapture()
    {
        double requested = CaptureTimes[_batchCaptureIndex];
        string filename = string.Create(CultureInfo.InvariantCulture, $"frame-{_batchCaptureIndex:D3}-{requested:000.000000}.png");
        string path = Path.Combine(CaptureDirectory!, filename);
        try
        {
            FrameCapture.Save(path, FramebufferSize.X, FramebufferSize.Y);
            _batchCaptureFrames.Add(new
            {
                filename, requestedSeconds = requested, actualSeconds = _renderer.PlayTime,
                floor = _renderer.CurrentIndex, width = FramebufferSize.X, height = FramebufferSize.Y,
            });
            Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"captured preview {_renderer.PlayTime:F6}s ({FramebufferSize.X}x{FramebufferSize.Y}) -> {path}"));
            if (++_batchCaptureIndex == CaptureTimes.Count)
            {
                string manifest = JsonSerializer.Serialize(new
                {
                    chart = _renderer.LevelPath, mode = "live-preview", originalTrail = OriginalTrailFromCommandLine,
                    prerollSeconds = CapturePreroll, frames = _batchCaptureFrames,
                }, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(Path.Combine(CaptureDirectory!, "manifest.json"), manifest);
                Close();
            }
            else
            {
                _batchCaptureStarted = _batchCaptureAtTarget = false;
                _batchCaptureStartedAt = _clock.Elapsed.TotalSeconds;
            }
        }
        catch (Exception error)
        {
            FailBatchCapture(error.Message);
        }
    }

    private void FailBatchCapture(string error)
    {
        Console.Error.WriteLine($"capture failed: {error}");
        CommandExitCode = 1;
        Close();
    }
}
