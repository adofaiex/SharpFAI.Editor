using System.Diagnostics;
using SharpFAI.Editor.Chart;

namespace SharpFAI.Editor.Storage;

internal sealed class EditorAutoBackup(string fallbackDirectory, TimeProvider clock)
{
    internal const string FileName = "backup2.adofai";
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CaptureBudget = TimeSpan.FromMilliseconds(2);
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private sealed record Target(EditorDocument Document, string? OriginalPath);
    private readonly record struct Revision(int Main, EditorDocument.BranchDraft? Draft, int Branch)
    {
        public static Revision Read(EditorDocument document, EditorDocument.BranchDraft? draft) =>
            new(document.ChangeVersion, draft, draft?.Document.ChangeVersion ?? 0);
    }
    private sealed record Result(Target Target, Revision Version);
    private sealed record Capture(Revision Version, IEnumerator<(string Text, bool Last)> Chunks) : IDisposable
    {
        public List<string> Data { get; } = [];
        public void Dispose() => Chunks.Dispose();
    }

    private Target? _target;
    private long _lastCheck;
    private Revision? _backedUpVersion;
    private Task<Result?>? _write;
    private Capture? _capture;

    public void Update(EditorDocument document, EditorDocument.BranchDraft? draft = null)
    {
        CompleteWrite(wait: false);
        long now = clock.GetTimestamp();
        Target? target = _target;
        if (target is null || target.Document != document || target.OriginalPath != document.Path)
        {
            DiscardCapture();
            _target = target = new Target(document, document.Path);
            _lastCheck = now;
            _backedUpVersion = null;
        }

        if (_write is not null)
            return;
        var version = Revision.Read(document, draft);
        if (_capture is { } capture && capture.Version != version)
            DiscardCapture();
        if (_capture is null)
        {
            if (clock.GetElapsedTime(_lastCheck, now) < Interval) return;
            if (version == _backedUpVersion ||
                !(document.HasChangesToBackUp() || draft?.Document.HasChangesToBackUp() == true))
            {
                _lastCheck = now;
                return;
            }
            _capture = new(version, document.BackupChunks(draft).GetEnumerator());
        }
        CaptureSnapshot(target, CaptureBudget);
    }

    internal void CompleteWrite(bool wait)
    {
        if (wait && _capture is { } capture && _target is { } target)
        {
            if (Revision.Read(target.Document, capture.Version.Draft) == capture.Version && target.Document.Path == target.OriginalPath)
                CaptureSnapshot(target, TimeSpan.MaxValue);
            else DiscardCapture();
        }
        if (_write is null || !wait && !_write.IsCompleted)
            return;
        var result = _write.GetAwaiter().GetResult();
        _write = null;
        if (result is not null && ReferenceEquals(result.Target, _target))
            _backedUpVersion = result.Version;
    }

    private void CaptureSnapshot(Target target, TimeSpan budget)
    {
        var capture = _capture!;
        long started = Stopwatch.GetTimestamp();
        while (capture.Chunks.MoveNext())
        {
            var (text, last) = capture.Chunks.Current;
            capture.Data.Add(text);
            if (last) break;
            if (Stopwatch.GetElapsedTime(started) >= budget) return;
        }

        DiscardCapture();
        _lastCheck = clock.GetTimestamp();
        _write = Task.Run(() => Write(target, capture.Version, capture.Data));
    }

    private void DiscardCapture()
    {
        _capture?.Dispose();
        _capture = null;
    }

    private Result? Write(Target target, Revision version, IReadOnlyList<string> snapshot)
    {
        string fallback = Path.GetFullPath(Path.Combine(fallbackDirectory, FileName));
        if (fallback.Equals(target.OriginalPath, PathComparison))
            fallback = Path.Combine(Path.GetDirectoryName(fallback)!, "Recovery", FileName);
        if (target.OriginalPath is { } original)
        {
            string destination = Path.Combine(Path.GetDirectoryName(original)!, FileName);
            if (!destination.Equals(original, PathComparison) && !destination.Equals(fallback, PathComparison))
            {
                try
                {
                    Save(destination);
                    return new Result(target, version);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"[Editor] Could not write the backup beside the chart: {error.Message}");
                }
            }
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
            Save(fallback);
            return new Result(target, version);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[Editor] Could not write an automatic backup: {error.Message}");
            return null;
        }

        void Save(string path) => EditorFileStorage.WriteAtomically(path, writer =>
        {
            foreach (string chunk in snapshot) writer.Write(chunk);
        }, overwrite: true);
    }
}
