using System.Reflection;
using System.Text;
using Android.Content;
using Android.OS;
using Android.Runtime;
using Android.Util;

namespace SharpFAI.Editor.Android.Platform;

internal static class CrashReporter
{
    private const string LogTag = "SharpFAIAndroid";
    private const string ReportFileName = "last-crash.txt";
    private static Context? context;
    private static int installed;
    private static int handling;

    internal static string ReportPath =>
        Path.Combine(context?.FilesDir?.AbsolutePath ?? context?.CacheDir?.AbsolutePath ?? ".",
            "CrashReports", ReportFileName);

    internal static void Install(Context applicationContext)
    {
        if (Interlocked.Exchange(ref installed, 1) != 0)
            return;

        context = applicationContext.ApplicationContext ?? applicationContext;
        AndroidEnvironment.UnhandledExceptionRaiser += OnUnhandledException;
    }

    private static void OnUnhandledException(object? sender, RaiseThrowableEventArgs args)
    {
        try
        {
            ReportAndStart(args.Exception);
            args.Handled = true;
        }
        catch (Exception failure)
        {
            Log.Error(LogTag, $"Could not start the crash screen: {failure}");
        }
    }

    private static void ReportAndStart(Exception exception)
    {
        if (context is null || Interlocked.Exchange(ref handling, 1) != 0)
            return;

        string report = BuildReport(exception);
        string path = ReportPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Intent intent = new(context, typeof(CrashActivity));
        intent.PutExtra(CrashActivity.ReportPathExtra, path);
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ClearTask | ActivityFlags.ClearTop);
        new Handler(Looper.MainLooper!).Post(() =>
        {
            try
            {
                context.StartActivity(intent);
            }
            catch (Exception failure)
            {
                Log.Error(LogTag, $"Could not open the crash screen: {failure}");
            }
        });
    }

    private static string BuildReport(Exception exception)
    {
        string version = (Assembly.GetEntryAssembly() ?? typeof(CrashReporter).Assembly)
            .GetName().Version?.ToString(3) ?? "unknown";
        var report = new StringBuilder()
            .AppendLine($"SharpFAI Editor {version}")
            .AppendLine($"Time: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}")
            .AppendLine($"Android: {Build.VERSION.Release} (API {Build.VERSION.SdkInt})")
            .AppendLine($"Device: {Build.Manufacturer} {Build.Model}")
            .AppendLine($"Exception: {exception.GetType().FullName}: {exception.Message}")
            .AppendLine()
            .Append(exception);
        return report.ToString();
    }
}
