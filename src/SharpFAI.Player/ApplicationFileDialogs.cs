using NativeFileDialog;

namespace SharpFAI.Player;

internal sealed record FileDialogRequest(string Title, string[] Extensions, bool Save = false,
    string? InitialDirectory = null, string? SuggestedName = null, bool IncludeAllFiles = false,
    bool AllowOverwrite = true)
{
    public bool MatchesFile(string path, bool allFiles = false) =>
        IncludeAllFiles && allFiles || Extensions.Length == 0 || Extensions.Any(extension =>
            string.Equals(Path.GetExtension(path).TrimStart('.'), extension.TrimStart('*', '.'),
                StringComparison.OrdinalIgnoreCase));

    public string GetSavePath(string directory, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.IsPathRooted(name))
            throw new ArgumentException("请输入有效的文件名，不要包含目录。 / Enter a valid file name without a directory.");
        if (!MatchesFile(name) && Extensions.Length > 0)
            name += "." + Extensions[0].TrimStart('*', '.');
        return Path.GetFullPath(Path.Combine(directory, name));
    }
}

// Android supplies a non-blocking ImGui picker; desktop hosts keep their native dialogs.
internal static class ApplicationFileDialogs
{
    internal static Func<FileDialogRequest, Action<string?>, CancellationToken, bool>? Opener { get; set; }
    internal static Action? DrawOverlay { get; set; }

    public static bool Show(FileDialogRequest request, Action<string?> completed, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Opener is { } opener) return opener(request, completed, token);
        if (OperatingSystem.IsAndroid())
            throw new InvalidOperationException("Android file dialog is unavailable.");
        var dialog = NativeFileDialog.NativeFileDialog.GetFileDialog();
        if (dialog is null) return false;
        string? path = request.Save
            ? dialog.SaveFile(request.Title, request.InitialDirectory ?? "", request.SuggestedName ?? "",
                new SaveFileFilter { Filter = new() { [request.Title] = request.Extensions.FirstOrDefault() ?? "" } })
            : dialog.OpenFile(request.Title, request.InitialDirectory ?? "", new OpenFileFilter
            {
                Filter = new() { [request.Title] = [.. request.Extensions] },
                IncludeAllFiles = request.IncludeAllFiles,
            })?.FirstOrDefault();
        token.ThrowIfCancellationRequested();
        completed(path);
        return true;
    }
}
