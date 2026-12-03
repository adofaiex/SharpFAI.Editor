namespace SharpFAI.Player.Tests;

public sealed class TestPlayerLauncher
{
    [Test]
    public void TimeAndOriginalTrailDoNotRequestOfflineCapture()
    {
        var options = new PlayerLauncher.LaunchOptions();

        string? error = PlayerLauncher.Parse(
            ["--open", "level.adofai", "--time", "132.80375", "--original-trail"], options);

        Assert.That(error, Is.Null);
        Assert.That(options.Time, Is.EqualTo(132.80375));
        Assert.That(options.OriginalTrail, Is.True);
        Assert.That(options.CapturePath, Is.Null);
        Assert.That(options.VideoPath, Is.Null);
    }

    [Test]
    public void TimeNeedsALevelPath()
    {
        var options = new PlayerLauncher.LaunchOptions();

        Assert.That(PlayerLauncher.Parse(["--time", "30"], options), Is.EqualTo("--time requires a level path."));
    }

    [Test]
    public void MultipleTimestampsKeepInputOrderAndUseLivePreviewCapture()
    {
        var options = new PlayerLauncher.LaunchOptions();

        Assert.That(PlayerLauncher.Parse(["level.adofai", "--shots", "frames", "--times", "132.80375,27.80375",
            "--preroll", "1.5", "--original-trail"], options), Is.Null);
        Assert.That(options.Times, Is.EqualTo(new[] { 132.80375, 27.80375 }));
        Assert.That(options.Preroll, Is.EqualTo(1.5));
        Assert.That(options.CapturePath, Is.Null);
        Assert.That(options.VideoPath, Is.Null);
    }

    [TestCase("NaN")]
    [TestCase("Infinity")]
    [TestCase("-1")]
    [TestCase("1,,2")]
    public void InvalidBatchTimestampsAreRejected(string times)
    {
        Assert.That(PlayerLauncher.Parse(["level.adofai", "--shots", "frames", "--times", times], new()),
            Is.EqualTo("--times needs comma-separated nonnegative seconds."));
    }

    [TestCase("--shots", "frames")]
    [TestCase("--times", "1,2")]
    public void BatchOutputAndTimestampsMustBePaired(string flag, string value)
    {
        Assert.That(PlayerLauncher.Parse(["level.adofai", flag, value], new()),
            Is.EqualTo("--shots and --times must be provided together."));
    }
}
