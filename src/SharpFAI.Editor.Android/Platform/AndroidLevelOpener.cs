using Android.Provider;
using SharpFAI.Editor.Storage;
using Uri = Android.Net.Uri;

namespace SharpFAI.Editor.Android.Platform;

internal sealed class AndroidLevelOpener(AndroidStorage storage)
{
    internal async Task<string> OpenAsync(Uri uri, string? mimeType, CancellationToken token)
    {
        if (uri.Scheme == "file")
        {
            string path = uri.Path ?? throw new IOException("无法读取文件路径。");
            _ = IncomingLevelFile.FileName(path, mimeType);
            // Local paths retain the chart's neighbouring music and textures.
            using var readable = File.OpenRead(path);
            return path;
        }
        if (uri.Scheme != "content") throw new IOException("不支持此文件地址。");
        var resolver = storage.Activity.ContentResolver ?? throw new IOException("文件服务不可用。");
        string? name = null;
        using (var cursor = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null))
        {
            int column = cursor?.GetColumnIndex(IOpenableColumns.DisplayName) ?? -1;
            if (column >= 0 && cursor!.MoveToFirst()) name = cursor.GetString(column);
        }
        name ??= uri.LastPathSegment;
        _ = IncomingLevelFile.FileName(name, mimeType);
        using var source = resolver.OpenInputStream(uri) ?? throw new IOException("无法读取所选文件。");
        return await IncomingLevelFile.ImportAsync(storage.ImportsDirectory, name, mimeType, source, token);
    }
}
