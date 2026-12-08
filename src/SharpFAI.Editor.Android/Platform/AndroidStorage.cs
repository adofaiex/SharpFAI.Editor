using Android.App;
using Android.Content.PM;
using Android.OS;

namespace SharpFAI.Editor.Android.Platform;

internal sealed class AndroidStorage : IFileDialogStorage
{
    private const int StoragePermissionRequest = 7001;

    public const int PermissionRequestCode = StoragePermissionRequest;
    public Activity Activity { get; }

    public AndroidStorage(Activity activity)
    {
        Activity = activity;
    }

    public string SharedDirectory =>
        Path.Combine(
            global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath ??
            Activity.FilesDir?.AbsolutePath ??
            Activity.CacheDir?.AbsolutePath ??
            ".",
            "SharpFAI");

    public void EnsureSharedDirectories()
    {
        Directory.CreateDirectory(SharedDirectory);
        Directory.CreateDirectory(Path.Combine(SharedDirectory, "Mods"));
    }

    // Document-provider imports must remain writable even without shared-storage permission.
    internal string ImportsDirectory => Path.Combine(Activity.GetExternalFilesDir(null)?.AbsolutePath ??
        Activity.FilesDir?.AbsolutePath ?? throw new IOException("应用文件目录不可用。"), "Imports");

    public IReadOnlyList<StorageRoot> Roots
    {
        get
        {
            List<StorageRoot> roots = [];
            string shared = SharedDirectory;
            roots.Add(new("SharpFAI", shared));

            string? appPath = Activity.GetExternalFilesDir(null)?.AbsolutePath;
            if (string.IsNullOrWhiteSpace(appPath))
                appPath = Activity.FilesDir?.AbsolutePath;
            if (!string.IsNullOrWhiteSpace(appPath) &&
                !string.Equals(appPath, shared, StringComparison.OrdinalIgnoreCase))
                roots.Add(new("App", appPath));

            string? external = global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath;
            if (!string.IsNullOrWhiteSpace(external))
                roots.Add(new("Device", external));

            string? documents = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                global::Android.OS.Environment.DirectoryDocuments)?.AbsolutePath;
            if (!string.IsNullOrWhiteSpace(documents) && !roots.Any(root =>
                    string.Equals(root.Path, documents, StringComparison.OrdinalIgnoreCase)))
                roots.Add(new("Documents", documents));
            return roots;
        }
    }

    public StorageRoot DefaultRoot =>
        Roots.FirstOrDefault(root => root.Name == "SharpFAI") ??
        Roots.FirstOrDefault(root => root.Name == "App") ??
        Roots.FirstOrDefault() ??
        new("App", Activity.FilesDir?.AbsolutePath ?? Activity.CacheDir?.AbsolutePath ?? "/");

    public bool HasExternalStoragePermission =>
        Activity.CheckSelfPermission(global::Android.Manifest.Permission.ReadExternalStorage) == Permission.Granted &&
        Activity.CheckSelfPermission(global::Android.Manifest.Permission.WriteExternalStorage) == Permission.Granted;

    public void RequestExternalStoragePermission()
    {
        Activity.RequestPermissions(
        [
            global::Android.Manifest.Permission.ReadExternalStorage,
            global::Android.Manifest.Permission.WriteExternalStorage
        ], StoragePermissionRequest);
    }

}
