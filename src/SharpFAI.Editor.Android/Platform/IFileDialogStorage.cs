namespace SharpFAI.Editor.Android.Platform;

internal sealed record StorageRoot(string Name, string Path);

internal interface IFileDialogStorage
{
    IReadOnlyList<StorageRoot> Roots { get; }
    StorageRoot DefaultRoot { get; }
    bool HasExternalStoragePermission { get; }
    void RequestExternalStoragePermission();
}
