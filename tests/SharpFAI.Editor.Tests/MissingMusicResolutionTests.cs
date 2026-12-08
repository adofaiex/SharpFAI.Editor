using NUnit.Framework;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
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
}
