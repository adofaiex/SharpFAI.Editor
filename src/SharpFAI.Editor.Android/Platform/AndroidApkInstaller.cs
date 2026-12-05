using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using SharpFAI.Player.Updates;
using Uri = Android.Net.Uri;

namespace SharpFAI.Editor.Android.Platform;

internal sealed class AndroidApkInstaller(Activity activity) : IDisposable
{
    private static int nextRequestCode;
    private ApplicationUpdater.Staged? _pending;
    private bool _waitingForPermission;

    public string DownloadDirectory { get; } =
        Path.Combine(activity.CacheDir?.AbsolutePath ?? activity.FilesDir?.AbsolutePath ?? ".", "updates");

    public void Configure()
    {
        if (Directory.Exists(DownloadDirectory))
            Directory.Delete(DownloadDirectory, recursive: true);
        Directory.CreateDirectory(DownloadDirectory);
        ApplicationUpdater.UpdateDownloadDirectory = DownloadDirectory;
        ApplicationUpdater.PlatformInstaller = Install;
    }

    public void OnResume()
    {
        if (!_waitingForPermission || _pending is null)
            return;

        _waitingForPermission = false;
        if (!CanRequestPackageInstalls())
        {
            Toast.MakeText(activity, "需要允许 SharpFAI Editor 安装应用，才能完成更新。", ToastLength.Long)?.Show();
            DiscardPending();
            return;
        }

        TryInstallPending();
    }

    private void Install(ApplicationUpdater.Staged staged, string[] restartArguments)
    {
        DiscardPending();
        _pending = staged;
        if (!CanRequestPackageInstalls())
        {
            _waitingForPermission = true;
            if (!OperatingSystem.IsAndroidVersionAtLeast(26))
                throw new PlatformNotSupportedException("Android does not expose the app installation permission settings.");
            Intent settings = new(global::Android.Provider.Settings.ActionManageUnknownAppSources);
            settings.SetData(Uri.Parse($"package:{activity.PackageName}"));
            activity.StartActivity(settings);
            return;
        }

        TryInstallPending(throwOnError: true);
    }

    private void TryInstallPending(bool throwOnError = false)
    {
        if (_pending is not { } staged)
            return;

        try
        {
            StartPackageInstaller(staged);
            staged.Delete();
            _pending = null;
        }
        catch
        {
            if (throwOnError)
                throw;
            Toast.MakeText(activity, "无法启动 APK 安装程序。", ToastLength.Long)?.Show();
            DiscardPending();
        }
    }

    private void StartPackageInstaller(ApplicationUpdater.Staged staged)
    {
        PackageInstaller packageInstaller = activity.PackageManager?.PackageInstaller ??
            throw new InvalidOperationException("Android PackageInstaller is unavailable.");
        long apkSize = new FileInfo(staged.PayloadPath).Length;
        var parameters = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        parameters.SetAppPackageName(activity.PackageName);
        parameters.SetSize(apkSize);
        int sessionId = packageInstaller.CreateSession(parameters);
        PackageInstaller.Session? session = null;
        try
        {
            session = packageInstaller.OpenSession(sessionId);
            using (FileStream source = File.OpenRead(staged.PayloadPath))
            {
                using (Stream destination = session.OpenWrite("base.apk", 0, source.Length))
                {
                    source.CopyTo(destination);
                    session.Fsync(destination);
                }
            }

            Intent result = new(activity, typeof(ApkInstallResultReceiver));
            PendingIntentFlags flags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
                flags |= PendingIntentFlags.Mutable;
            PendingIntent pending = PendingIntent.GetBroadcast(
                activity, Interlocked.Increment(ref nextRequestCode), result, flags) ??
                throw new InvalidOperationException("Could not create the package installation callback.");
            session.Commit(pending.IntentSender);
        }
        catch
        {
            packageInstaller.AbandonSession(sessionId);
            throw;
        }
        finally
        {
            session?.Close();
        }
    }

    private bool CanRequestPackageInstalls() =>
        !OperatingSystem.IsAndroidVersionAtLeast(26) ||
        activity.PackageManager?.CanRequestPackageInstalls() != false;

    private void DiscardPending()
    {
        _pending?.Delete();
        _pending = null;
        _waitingForPermission = false;
    }

    public void Dispose()
    {
        DiscardPending();
        ApplicationUpdater.UpdateDownloadDirectory = null;
        ApplicationUpdater.PlatformInstaller = null;
    }
}

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class ApkInstallResultReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null)
            return;

        var status = (PackageInstallStatus)intent.GetIntExtra(
            PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        if (status == PackageInstallStatus.PendingUserAction)
        {
            Intent? confirmation = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent
                : intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;
            if (confirmation is not null)
            {
                confirmation.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(confirmation);
            }
            return;
        }

        if (status == PackageInstallStatus.Success)
            return;

        string message = intent.GetStringExtra(PackageInstaller.ExtraStatusMessage) ??
            "APK 安装失败。";
        Toast.MakeText(context, message, ToastLength.Long)?.Show();
    }
}
