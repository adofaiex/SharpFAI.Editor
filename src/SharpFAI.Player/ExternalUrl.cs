using System.Diagnostics;

namespace SharpFAI.Player;

internal static class ExternalUrl
{
    internal static Action<string>? Opener { get; set; }

    public static void Open(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"Unsupported external URL: {url}");

        if (Opener is { } opener)
        {
            opener(uri.AbsoluteUri);
            return;
        }

        using Process? process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        if (process is null)
            throw new InvalidOperationException($"Could not open external URL: {uri.AbsoluteUri}");
    }
}
