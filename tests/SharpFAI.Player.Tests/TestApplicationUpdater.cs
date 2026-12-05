using System.Security.Cryptography;
using System.Text.Json;
using SharpFAI.Player.Updates;

namespace SharpFAI.Player.Tests;

public sealed class TestApplicationUpdater
{
    [Test]
    public void ReportsTheUpdaterAssemblyVersionWhenThereIsNoEntryAssembly()
    {
        Assert.That(ApplicationUpdater.ResolveCurrentVersion(null), Is.Not.EqualTo(new Version(0, 0, 0)));
    }

    private static JsonDocument Release(string asset, string digest, bool prerelease = false, string? notes = null) => JsonDocument.Parse(
        JsonSerializer.Serialize(new
        {
            draft = false, prerelease, tag_name = "v1.0.5", body = notes,
            assets = new[] { new { name = asset, size = 123, digest,
                browser_download_url = "https://github.com/adofaiex/SharpFAI.Editor/releases/download/v1.0.5/" + asset } },
        }));

    [Test]
    public void PicksOnlyACompatibleNewerStableExecutable()
    {
        using var json = Release("SharpFAI.Editor-win-x64-1.0.5.exe", "sha256:" + new string('a', 64));
        var update = ApplicationUpdater.SelectRelease(json.RootElement, new(1, 0, 4), "win-x64");
        Assert.That(update?.Version, Is.EqualTo(new Version(1, 0, 5)));
        Assert.That(update?.Notes, Is.Empty);
        Assert.That(ApplicationUpdater.SelectRelease(json.RootElement, new(1, 0, 5), "win-x64"), Is.Null);
        Assert.Throws<InvalidDataException>(() => ApplicationUpdater.SelectRelease(json.RootElement, new(1, 0, 4), "osx-arm64"));

        using var preview = Release("SharpFAI.Editor-win-x64-1.0.5.exe", "sha256:" + new string('a', 64), prerelease: true);
        Assert.That(ApplicationUpdater.SelectRelease(preview.RootElement, new(1, 0, 4), "win-x64"), Is.Null);
    }

    [Test]
    public void PicksAndroidApkForAndroidRuntime()
    {
        using var json = Release("SharpFAI.Editor-android-arm64-1.0.5.apk", "sha256:" + new string('a', 64));
        var update = ApplicationUpdater.SelectRelease(json.RootElement, new(1, 0, 4), "android-arm64");
        Assert.That(update?.Version, Is.EqualTo(new Version(1, 0, 5)));
        Assert.That(update?.Download.AbsolutePath, Does.EndWith(".apk"));
    }

    [Test]
    public void IncludesReleaseNotesAndVersionSpecificPage()
    {
        const string notes = "- 新功能\n- Bug fixes";
        using var json = Release("SharpFAI.Editor-win-x64-1.0.5.exe", "sha256:" + new string('a', 64), notes: notes);
        var update = ApplicationUpdater.SelectRelease(json.RootElement, new(1, 0, 4), "win-x64");
        Assert.That(update?.Notes, Is.EqualTo(notes));
        Assert.That(update?.Page.AbsoluteUri, Is.EqualTo("https://github.com/adofaiex/SharpFAI.Editor/releases/tag/v1.0.5"));
    }

    [Test]
    public async Task DownloadRequiresExpectedSizeAndHash()
    {
        byte[] payload = [42, 58, 91];
        var update = new ApplicationUpdater.Release(new(1, 0, 5), new("https://github.com"), payload.Length,
            Convert.ToHexString(SHA256.HashData(payload)), new("https://github.com"), "");
        using var output = new MemoryStream();
        await ApplicationUpdater.CopyVerifiedAsync(new MemoryStream(payload), output, update, _ => { }, default);
        Assert.That(output.ToArray(), Is.EqualTo(payload));

        Assert.ThrowsAsync<InvalidDataException>(() => ApplicationUpdater.CopyVerifiedAsync(
            new MemoryStream([42, 58, 90]), Stream.Null, update, _ => { }, default));
        Assert.ThrowsAsync<InvalidDataException>(() => ApplicationUpdater.CopyVerifiedAsync(
            new MemoryStream([42]), Stream.Null, update, _ => { }, default));
    }
}
