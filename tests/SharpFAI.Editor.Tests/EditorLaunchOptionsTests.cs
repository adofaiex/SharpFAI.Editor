using NUnit.Framework;

namespace SharpFAI.Editor.Tests;

public sealed class EditorLaunchOptionsTests
{
    [TestCase("my chart.adofai"), TestCase("谱面包.zip")]
    public void PathAndFlagsCanBeCombinedInEitherOrder(string path)
    {
        var expected = new EditorLaunchOptions(path, "properties file.txt", "zh-Hans", true, true);
        Assert.That(EditorLaunchOptions.Parse([path, "--no-audio", "--language", "zh-Hans",
            "--properties", "properties file.txt", "--no-mods"]), Is.EqualTo(expected));
        Assert.That(EditorLaunchOptions.Parse(["--language", "zh-Hans", "--open", path,
            "--no-mods", "--properties", "properties file.txt", "--no-audio"]), Is.EqualTo(expected));
    }

    [Test]
    public void SeparatorAllowsAPathStartingWithADash() =>
        Assert.That(EditorLaunchOptions.Parse(["--no-audio", "--", "-chart.adofai"]).LevelPath, Is.EqualTo("-chart.adofai"));

    [TestCase("--open"), TestCase("--language"), TestCase("--properties"), TestCase("--unknown")]
    public void InvalidArgumentsDoNotStartTheEditor(string argument) =>
        Assert.Throws<ArgumentException>(() => EditorLaunchOptions.Parse([argument]));

    [Test]
    public void MultiplePathsAndMissingValuesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => EditorLaunchOptions.Parse(["one.adofai", "--open", "two.adofai"]));
        Assert.Throws<ArgumentException>(() => EditorLaunchOptions.Parse(["--open", "--no-audio"]));
        Assert.Throws<ArgumentException>(() => EditorLaunchOptions.Parse([""]));
    }
}
