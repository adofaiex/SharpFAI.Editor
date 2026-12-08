using SharpFAI.Player.Engine;

namespace SharpFAI.Editor.Chart;

internal static class MissingMusicResolution
{
    internal static bool ShouldPrompt(string? declaredFilename, string? resolvedPath) =>
        !string.IsNullOrWhiteSpace(declaredFilename) && resolvedPath is null;

    internal static string[] FindCandidates(string levelPath, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string directory = Path.GetDirectoryName(Path.GetFullPath(levelPath))!;
        List<string> candidates = [];
        try
        {
            // Stay inside the chart's asset tree, including ZIP extraction folders.
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (string path in Directory.EnumerateFiles(directory, "*", options))
            {
                cancellation.ThrowIfCancellationRequested();
                if (LevelAudioLocator.IsAudioFile(path))
                    candidates.Add(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A disappearing/unreadable folder must still leave the manual picker available.
            Console.Error.WriteLine($"[Audio] Music search: {error.Message}");
        }
        cancellation.ThrowIfCancellationRequested();
        return candidates.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
