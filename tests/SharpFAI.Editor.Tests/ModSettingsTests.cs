using System.IO.Compression;
using System.Text.Json;
using NUnit.Framework;
using SharpFAI.Editor.Mods;
using SharpFAI.Editor.Tests.Fixtures;
using SharpFAI.ModApi;
using SharpFAI.Player.ModSupport;

namespace SharpFAI.Editor.Tests;

public sealed class ModSettingsTests
{
    private const string ModId = SettingsFixtureMod.Id;
    private const string PackageName = "SettingsFixture.sharpfaimod";
    private const string SettingsName = "SettingsFixture.Settings.json";

    [Test]
    public async Task PanelLoadsAndSavesOnlyMarkedMembersAndClampsRanges()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mods-").AsScope();
        await using var host = new ModHost(UiHost.Editor, root.Path);
        string folder = Path.Combine(root.Path, "fixture");
        ZipFile.ExtractToDirectory(CreatePackage(root.Path), folder);
        var owner = new ModActivation(host, ModPackage.Read(folder, development: false), Path.Combine(root.Path, "shadow"));
        try
        {
            string path = Path.Combine(root.Path, SettingsName);
            File.WriteAllText(path, """{"_speed":99,"Mode":"Off","Ignored":"discard","Session":false,"OtherVersion":8}""");
            var mod = new FixtureSettings();
            var panel = new ModSettingsPanel(mod, path, owner.Scope);
            panel.Load();
            Assert.That(mod.Speed, Is.EqualTo(8));
            Assert.That(mod.Mode, Is.EqualTo(FixtureSettings.PlayMode.Off));
            Assert.That(mod.Session, Is.True);
            Assert.That(mod.Ignored, Is.EqualTo("initial"));
            Assert.That(mod.Calls, Is.Zero);
            panel.Apply(new Dictionary<string, object?>
            {
                ["_speed"] = 5,
                ["Mode"] = FixtureSettings.PlayMode.On,
                ["Session"] = false,
            });
            Assert.That(mod.Calls, Is.EqualTo(1));
            Assert.That(mod.Session, Is.False);
            using var written = JsonDocument.Parse(File.ReadAllText(path));
            Assert.That(written.RootElement.GetProperty("_speed").GetInt32(), Is.EqualTo(5));
            Assert.That(written.RootElement.GetProperty("Mode").GetString(), Is.EqualTo("On"));
            Assert.That(written.RootElement.GetProperty("OtherVersion").GetInt32(), Is.EqualTo(8));
            Assert.That(written.RootElement.TryGetProperty("Session", out _), Is.False);
            Assert.That(written.RootElement.TryGetProperty("Ignored", out _), Is.False);
        }
        finally { await owner.StopAsync(); }
    }

    [Test]
    public async Task DropInLoadsSidecarBeforeActivationWithoutChangingTrust()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mods-").AsScope();
        string folder = Path.Combine(root.Path, "drop-in", PackageName);
        string search = Path.GetDirectoryName(folder)!;
        Directory.CreateDirectory(search);
        string settings = Path.Combine(search, SettingsName);
        ZipFile.ExtractToDirectory(CreatePackage(root.Path), folder);
        File.WriteAllText(settings, """{"Value":10}""");
        var package = ModPackage.Read(folder, development: false, isDropIn: true);
        Assert.That(package.SettingsPath, Is.EqualTo(settings));
        await using (var host = new ModHost(UiHost.Editor, search))
        {
            await host.InitializeAsync();
            await AssertActivationValue(host, 10);
        }

        File.WriteAllText(settings, """{"Value":15}""");
        await using var restarted = new ModHost(UiHost.Editor, search);
        await restarted.InitializeAsync();
        await AssertActivationValue(restarted, 15);
    }

    [Test]
    public async Task RemovingInstalledPackagePreservesSettingsInModsDirectory()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mods-").AsScope();
        string archive = CreatePackage(root.Path);
        await using var host = new ModHost(UiHost.Editor, root.Path);
        await host.InstallAsync(archive);
        string parent = Path.Combine(root.Path, "packages", ModId);
        string version = Directory.GetDirectories(parent).Single();
        string config = Path.Combine(root.Path, SettingsName);
        File.WriteAllText(config, """{"Value":23}""");
        Assert.That(ModPackage.Read(version, development: false, settingsDirectory: root.Path).SettingsPath, Is.EqualTo(config));
        await host.EnableAsync(ModId);
        await AssertActivationValue(host, 23);
        await host.RemoveAsync(ModId);
        Assert.That(Directory.Exists(version), Is.False);
        Assert.That(File.Exists(config), Is.True);
        await host.InstallAsync(archive);
        await host.EnableAsync(ModId);
        await AssertActivationValue(host, 23);
    }

    internal static string CreatePackage(string directory)
    {
        string path = Path.Combine(directory, PackageName);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entryType = typeof(SettingsFixtureMod);
        archive.CreateEntryFromFile(entryType.Assembly.Location, "SettingsFixture.dll");
        using var manifest = archive.CreateEntry("SettingsFixture.json").Open();
        JsonSerializer.Serialize(manifest, new
        {
            manifestVersion = 1, id = ModId, name = "Settings fixture", version = "1.0.0",
            api = "[1.0.0,2.0.0)", entryType = entryType.FullName,
        });
        return path;
    }

    private static async Task AssertActivationValue(ModHost host, int expected)
    {
        Assert.That(host.Notices.Select(notice => notice.Message), Is.Empty);
        Assert.That(host.Entries<RegisteredSettings>(UiHost.Editor).Single().IsRegistered, Is.True);
        var endpoint = host.Entries<MessageEndpoint>(UiHost.Editor).Single();
        var value = await endpoint.Value.Invoke(default, default);
        Assert.That(value.GetInt32(), Is.EqualTo(expected));
    }

    private sealed class FixtureSettings : IModSettings
    {
        public enum PlayMode { Off, On }

        [ModSettingLabel("Speed"), ModSettingRange(1, 8)]
        private int _speed = 3;
        public int Speed => _speed;
        [ModSetting]
        public PlayMode Mode { get; private set; } = PlayMode.On;
        [ModSettingNoSave]
        public bool Session { get; private set; } = true;
        [ModSetting, ModSettingIgnore]
        public string Ignored { get; private set; } = "initial";
        public int Calls { get; private set; }
        public void OnSettingsChanged() => Calls++;
    }
}
