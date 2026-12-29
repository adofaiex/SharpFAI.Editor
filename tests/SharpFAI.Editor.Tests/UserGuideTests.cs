using NUnit.Framework;
using SharpFAI.Editor.Presentation;

namespace SharpFAI.Editor.Tests;

public sealed class UserGuideTests
{
    [Test]
    public void EmbeddedGuideContainsChaptersTablesAndCode()
    {
        var chapters = UserGuide.Chapters;
        Assert.That(chapters.Length, Is.GreaterThanOrEqualTo(13));
        Assert.That(chapters.Select(c => c.Title), Is.Unique);
        Assert.That(chapters.All(c => c.Blocks.Length > 0), Is.True);
        var blocks = chapters.SelectMany(c => c.Blocks).ToArray();
        Assert.That(blocks.OfType<UserGuide.Paragraph>().Any(p => p.Text.Contains("](#")), Is.False);
        var tables = blocks.OfType<UserGuide.Table>().ToArray();
        Assert.That(tables, Is.Not.Empty);
        foreach (var table in tables)
            Assert.That(table.Rows.All(row => row.Length == table.Header.Length), Is.True);
        Assert.That(blocks.OfType<UserGuide.Code>().Single().Text, Does.Contain("# 打开编辑器"));
        Assert.That(chapters.SelectMany(c => c.Links).All(link => link.Url.StartsWith("https://")), Is.True);
    }

    [Test]
    public void SearchIncludesBodyTableRowsAndCommands()
    {
        Assert.That(UserGuide.Search(" magicshapemultiply ").Select(c => c.Title), Does.Contain("应用设置、更新与 Mod"));
        Assert.That(UserGuide.Search("Ctrl+Shift+S").SelectMany(c => c.Blocks).OfType<UserGuide.Table>()
            .SelectMany(t => t.Rows).Any(row => row[0].Contains("另存为")), Is.True);
        Assert.That(UserGuide.Search("latest.exe").SelectMany(c => c.Blocks).OfType<UserGuide.Code>(), Is.Not.Empty);
        Assert.That(UserGuide.Search("nothing-matches-this-phrase"), Is.Empty);
        Assert.That(UserGuide.Search(" "), Is.SameAs(UserGuide.Chapters));
    }
}
