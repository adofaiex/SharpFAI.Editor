using System.IO.Compression;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Storage;

namespace SharpFAI.Editor.Tests;

public sealed class IncomingLevelFileTests
{
    [TestCase("../谱面.ADOFAI", "application/octet-stream", "谱面.adofai")]
    [TestCase("..\\pack.zip", null, "pack.zip")]
    [TestCase(null, "application/zip", "level.zip")]
    [TestCase("chart", "application/x-adofai", "chart.adofai")]
    [TestCase("cloud:chart.adofai", null, "cloud_chart.adofai")]
    public void ProviderNamesAreConfinedToTheImportDirectory(string? name, string? mime, string expected) =>
        Assert.That(IncomingLevelFile.FileName(name, mime), Is.EqualTo(expected));

    [TestCase("app.apk"), TestCase("document.txt"), TestCase("file.sharpfaimod")]
    public void UnsupportedFilesDoNotBecomeCharts(string name) =>
        Assert.Throws<InvalidDataException>(() => IncomingLevelFile.FileName(name, "application/octet-stream"));

    [Test]
    public async Task ImportKeepsSameNamedChartsSeparateAndPersistsReadableDocuments()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-incoming-").AsScope();
        string source = Path.Combine(root.Path, "source.adofai");
        new EditorDocument().Save(source);
        string imports = Path.Combine(root.Path, "Imports");
        await using var stream = File.OpenRead(source);
        string first = await IncomingLevelFile.ImportAsync(imports, "关卡.adofai", null, stream);
        stream.Position = 0;
        string second = await IncomingLevelFile.ImportAsync(imports, "关卡.adofai", null, stream);
        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(File.ReadAllBytes(first), Is.EqualTo(File.ReadAllBytes(source)));
        Assert.That(new EditorDocument(second).Path, Is.EqualTo(second));
    }

    [Test]
    public async Task ImportedZipUsesExistingArchiveSelectionAndPreservesResources()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-incoming-zip-").AsScope();
        string chart = Path.Combine(root.Path, "source.adofai");
        new EditorDocument().Save(chart);
        using var source = new MemoryStream();
        using (var zip = new ZipArchive(source, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntryFromFile(chart, "charts/one.adofai");
            zip.CreateEntryFromFile(chart, "charts/two.adofai");
            using var writer = new StreamWriter(zip.CreateEntry("charts/music.ogg").Open());
            writer.Write("music fixture");
        }
        source.Position = 0;
        string imported = await IncomingLevelFile.ImportAsync(Path.Combine(root.Path, "Imports"), "pack.zip", null, source);
        var archive = LevelArchive.Extract(imported);
        Assert.That(archive.Levels, Is.EqualTo(new[] { "charts/one.adofai", "charts/two.adofai" }
            .Select(path => path.Replace('/', Path.DirectorySeparatorChar))));
        Assert.That(File.ReadAllText(Path.Combine(archive.DirectoryPath, "charts/music.ogg")), Is.EqualTo("music fixture"));
    }

    [Test]
    public void CancelledImportLeavesNoPartialFile()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-incoming-cancel-").AsScope();
        using var source = new MemoryStream(new byte[32]);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.CatchAsync<OperationCanceledException>(() => IncomingLevelFile.ImportAsync(root.Path, "chart.adofai", null,
            source, cancelled.Token));
        Assert.That(Directory.EnumerateFileSystemEntries(root.Path), Is.Empty);
    }
}
