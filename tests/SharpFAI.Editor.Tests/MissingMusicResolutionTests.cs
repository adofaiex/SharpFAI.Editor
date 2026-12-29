using NUnit.Framework;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Storage;
using SharpFAI.Player.Engine;

namespace SharpFAI.Editor.Tests;

[TestFixture]
public sealed class MissingMusicResolutionTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void EmptySongFilenameDoesNotPrompt(string? declaredFilename)
    {
        Assert.That(MissingMusicResolution.ShouldPrompt(declaredFilename, null), Is.False);
    }

    [Test]
    public void MissingDeclaredSongPromptsForReplacement()
    {
        Assert.That(MissingMusicResolution.ShouldPrompt("missing.wav", null), Is.True);
    }

    [Test]
    public void ResolvedSongDoesNotPrompt()
    {
        Assert.That(MissingMusicResolution.ShouldPrompt("song.wav", "C:/chart/song.wav"), Is.False);
    }

    [Test]
    public void SearchIncludesNestedMusicWithLiteralNamesAndExcludesVideosAndOtherFolders()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-missing-music-").AsScope();
        string chartDirectory = Path.Combine(root.Path, "chart");
        string assets = Path.Combine(chartDirectory, "assets");
        Directory.CreateDirectory(assets);
        string chart = Path.Combine(chartDirectory, "level.adofai");
        string first = Path.Combine(chartDirectory, "Hello BPM 2026.WAV");
        string nested = Path.Combine(assets, "音乐##2026.ogg");
        foreach (string path in new[] { chart, first, nested, Path.Combine(assets, "background.mp4"),
                     Path.Combine(assets, "cover.png"), Path.Combine(root.Path, "another-song.wav") })
            File.WriteAllBytes(path, []);

        Assert.That(MissingMusicResolution.FindCandidates(chart), Is.EquivalentTo(new[] { first, nested }));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => MissingMusicResolution.FindCandidates(chart, cancelled.Token));
    }

    [Test]
    public void SelectedMusicReferenceResolvesImmediatelySupportsUndoAndPersistsOnSave()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-music-replacement-").AsScope();
        string directory = Path.Combine(root.Path, "chart");
        Directory.CreateDirectory(directory);
        string chart = Path.Combine(directory, "level.adofai");
        var document = EditorDocument.FromRoot(chart, new JObject
        {
            ["settings"] = new JObject { ["songFilename"] = "missing.wav" },
            ["angleData"] = new JArray(0, 90),
        });
        string source = Path.Combine(root.Path, "chosen.wav");
        File.WriteAllBytes(source, [1, 2, 3]);
        string occupied = Path.Combine(directory, "chosen.wav");
        File.WriteAllBytes(occupied, [9]);
        int version = document.PlaybackVersion;
        string asset = document.ImportAsset(source);
        document.Set(document.Settings, "songFilename", asset);
        string? resolved = LevelAudioLocator.Find(document.SnapshotForPlayback(), document.PlaybackPath);
        Assert.Multiple(() =>
        {
            Assert.That(resolved, Is.EqualTo(Path.Combine(directory, "chosen-2.wav")));
            Assert.That(File.ReadAllBytes(resolved!), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(File.ReadAllBytes(occupied), Is.EqualTo(new byte[] { 9 }));
            Assert.That(document.Modified, Is.True);
            Assert.That(document.PlaybackVersion, Is.GreaterThan(version));
        });
        document.Undo();
        Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo("missing.wav"));
        document.Redo();
        document.Save(chart);
        Assert.That(new EditorDocument(chart).Settings.Value<string>("songFilename"), Is.EqualTo("chosen-2.wav"));
    }

    [Test]
    public void SelectingMusicForSavedChartCopiesItBesideTheChartWithoutOverwriting()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-music-selection-").AsScope();
        string directory = Path.Combine(root.Path, "chart");
        Directory.CreateDirectory(directory);
        string chart = Path.Combine(directory, "level.adofai");
        var document = EditorDocument.FromRoot(chart, new JObject
        {
            ["settings"] = new JObject { ["songFilename"] = "missing.wav" },
            ["angleData"] = new JArray(0, 90),
        });
        string source = Path.Combine(root.Path, "theme.wav");
        File.WriteAllBytes(source, [1, 2, 3]);
        string occupied = Path.Combine(directory, "theme.wav");
        File.WriteAllBytes(occupied, [9]);

        string asset = document.ImportSong(source);
        document.Set(document.Settings, "songFilename", asset);

        string? resolved = LevelAudioLocator.Find(document.SnapshotForPlayback(), document.PlaybackPath);
        Assert.Multiple(() =>
        {
            Assert.That(asset, Is.EqualTo("theme-2.wav"));
            Assert.That(resolved, Is.EqualTo(Path.Combine(directory, "theme-2.wav")));
            Assert.That(File.ReadAllBytes(resolved!), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(File.ReadAllBytes(occupied), Is.EqualTo(new byte[] { 9 }));
        });

        document.Undo();
        Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo("missing.wav"));
        document.Redo();
        document.Save(chart);
        Assert.That(new EditorDocument(chart).Settings.Value<string>("songFilename"), Is.EqualTo("theme-2.wav"));
    }

    [Test]
    public void SelectingMusicAlreadyInsideChartFolderKeepsOneCopy()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-local-music-").AsScope();
        string directory = Path.Combine(root.Path, "chart");
        string audio = Path.Combine(directory, "audio");
        Directory.CreateDirectory(audio);
        string chart = Path.Combine(directory, "level.adofai");
        string chosen = Path.Combine(audio, "theme.wav");
        File.WriteAllBytes(chosen, [1, 2, 3]);
        var document = EditorDocument.FromRoot(chart, new JObject
        {
            ["settings"] = new JObject { ["songFilename"] = "missing.wav" },
            ["angleData"] = new JArray(0, 90),
        });

        string asset = document.ImportSong(chosen);
        document.Set(document.Settings, "songFilename", asset);

        Assert.Multiple(() =>
        {
            Assert.That(asset, Is.EqualTo(Path.Combine("audio", "theme.wav")));
            Assert.That(Directory.GetFiles(directory, "*", SearchOption.AllDirectories),
                Is.EquivalentTo(new[] { chosen }));
            Assert.That(File.ReadAllBytes(chosen), Is.EqualTo(new byte[] { 1, 2, 3 }));
        });
    }

    [Test]
    public void FirstSaveCopiesMusicSelectedForAnUnsavedChart()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-new-music-").AsScope();
        string source = Path.Combine(root.Path, "selected.wav");
        File.WriteAllBytes(source, [1, 2, 3]);
        string destinationDirectory = Path.Combine(root.Path, "chart");
        Directory.CreateDirectory(destinationDirectory);
        string occupied = Path.Combine(destinationDirectory, "selected.wav");
        File.WriteAllBytes(occupied, [9]);
        string chart = Path.Combine(destinationDirectory, "level.adofai");
        var document = new EditorDocument();

        string selected = document.ImportSong(source);
        document.Set(document.Settings, "songFilename", selected);
        Assert.That(Path.IsPathRooted(selected), Is.True);
        Assert.That(File.Exists(chart), Is.False);

        document.Save(chart);

        string expected = Path.Combine(destinationDirectory, "selected-2.wav");
        Assert.Multiple(() =>
        {
            Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo("selected-2.wav"));
            Assert.That(File.ReadAllBytes(expected), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(File.ReadAllBytes(occupied), Is.EqualTo(new byte[] { 9 }));
            Assert.That(document.Modified, Is.False);
            Assert.That(new EditorDocument(chart).Settings.Value<string>("songFilename"), Is.EqualTo("selected-2.wav"));
        });

        document.Undo();
        Assert.Multiple(() =>
        {
            Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo(selected));
            Assert.That(document.Modified, Is.True);
        });
        document.Redo();
        Assert.Multiple(() =>
        {
            Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo("selected-2.wav"));
            Assert.That(document.Modified, Is.False);
        });
    }

    [Test]
    public void FirstSaveReusesMusicAlreadyInTheDestinationFolder()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-new-local-music-").AsScope();
        string destinationDirectory = Path.Combine(root.Path, "chart");
        Directory.CreateDirectory(destinationDirectory);
        string source = Path.Combine(destinationDirectory, "selected.wav");
        File.WriteAllBytes(source, [1, 2, 3]);
        string chart = Path.Combine(destinationDirectory, "level.adofai");
        var document = new EditorDocument();

        string selected = document.ImportSong(source);
        document.Set(document.Settings, "songFilename", selected);
        document.Save(chart);

        Assert.Multiple(() =>
        {
            Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo("selected.wav"));
            Assert.That(File.ReadAllBytes(source), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(Directory.GetFiles(destinationDirectory, "selected*.wav").Single(), Is.EqualTo(source));
            Assert.That(new EditorDocument(chart).Settings.Value<string>("songFilename"), Is.EqualTo("selected.wav"));
        });
    }

    [Test]
    public void FailedFirstSaveDoesNotLeaveANewMusicCopyBehind()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-new-music-rollback-").AsScope();
        string source = Path.Combine(root.Path, "selected.wav");
        File.WriteAllBytes(source, [1, 2, 3]);
        string destinationDirectory = Path.Combine(root.Path, "chart");
        Directory.CreateDirectory(destinationDirectory);
        string chart = Path.Combine(destinationDirectory, "level.adofai");
        File.WriteAllText(chart, "existing chart");
        var document = new EditorDocument();
        string selected = document.ImportSong(source);
        document.Set(document.Settings, "songFilename", selected);

        Assert.Throws<IOException>(() => document.Save(chart, overwrite: false));

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(Path.Combine(destinationDirectory, "selected.wav")), Is.False);
            Assert.That(File.ReadAllText(chart), Is.EqualTo("existing chart"));
            Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo(selected));
            Assert.That(document.Path, Is.Null);
            Assert.That(document.Modified, Is.True);
        });
    }

    [Test]
    public void FirstSaveIgnoresAConflictingSongInTheWorkingDirectory()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-new-music-working-").AsScope();
        string sourceDirectory = Path.Combine(root.Path, "working");
        string destinationDirectory = Path.Combine(root.Path, "chart");
        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(destinationDirectory);
        string stale = Path.Combine(sourceDirectory, "selected.wav");
        string imported = Path.Combine(destinationDirectory, "selected.wav");
        File.WriteAllBytes(stale, [9]);
        File.WriteAllBytes(imported, [1, 2, 3]);
        var rootNode = new JObject
        {
            ["settings"] = new JObject { ["songFilename"] = "selected.wav" },
            ["angleData"] = new JArray(0, 90),
        };
        string chart = Path.Combine(destinationDirectory, "level.adofai");

        EditorFileStorage.SaveChartWithAssets(chart, rootNode, sourceDirectory, overwrite: true,
            rootNode["settings"]!["songFilename"]);

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllBytes(imported), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(new EditorDocument(chart).Settings.Value<string>("songFilename"), Is.EqualTo("selected.wav"));
        });
    }
}
