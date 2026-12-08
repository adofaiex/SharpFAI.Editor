namespace SharpFAI.Editor.Storage;

/// <summary>Stores files received from a document provider without depending on its URI grant or cache.</summary>
internal static class IncomingLevelFile
{
    internal static string FileName(string? displayName, string? mimeType)
    {
        string name = Path.GetFileName((displayName ?? "").Replace('\\', '/'));
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension.Length == 0)
        {
            extension = mimeType?.ToLowerInvariant() switch
            {
                "application/zip" or "application/x-zip" or "application/x-zip-compressed" => ".zip",
                "application/adofai" or "application/x-adofai" or "application/json" => ".adofai",
                _ => "",
            };
            name += extension;
        }
        if (extension is not (".adofai" or ".zip"))
            throw new InvalidDataException("请选择 .adofai 谱面或 .zip 谱面包。");
        string stem = Path.GetFileNameWithoutExtension(name);
        stem = new string(stem.Select(c => char.IsControl(c) || "<>:\"|?*".Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (stem.Length == 0) stem = "level";
        if (stem.Length > 120) stem = stem[..120];
        return stem + extension;
    }

    internal static async Task<string> ImportAsync(string importsDirectory, string? displayName, string? mimeType,
        Stream source, CancellationToken token = default)
    {
        string name = FileName(displayName, mimeType);
        string directory = Path.Combine(importsDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        try
        {
            await using (var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await source.CopyToAsync(destination, token);
            return path;
        }
        catch
        {
            File.Delete(path);
            Directory.Delete(directory);
            throw;
        }
    }
}
