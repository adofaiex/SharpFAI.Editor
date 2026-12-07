using NUnit.Framework;
using SharpFAI.Editor.Presentation;

namespace SharpFAI.Editor.Tests;

public sealed class UiMotionTests
{
    [Test]
    public void TransitionsUseElapsedTimeAndNeverOvershootWhenReversing()
    {
        float slow = 0, fast = 0;
        for (int i = 0; i < 6; i++) slow = UiMotion.Approach(slow, 1, 1f / 30);
        for (int i = 0; i < 24; i++) fast = UiMotion.Approach(fast, 1, 1f / 120);
        Assert.That(fast, Is.EqualTo(slow).Within(.0001));
        Assert.That(fast, Is.InRange(.9f, 1f));
        Assert.That(UiMotion.Approach(fast, 0, 1f / 60), Is.InRange(0, fast));
        Assert.That(UiMotion.Approach(fast, 0, float.NaN), Is.EqualTo(fast));
    }

    [Test]
    public void SurfaceReopeningRestartsTheFadeAndDuplicateDrawsDoNotAdvanceIt()
    {
        var motion = new GlassSurfaceMotion();
        motion.Update(10, true, 1f / 60);
        float initial = motion.Visibility;
        motion.Update(10, true, 1f / 60);
        Assert.That(motion.Visibility, Is.EqualTo(initial));
        motion.Update(11, true, 1f / 60);
        Assert.That(motion.Visibility, Is.GreaterThan(initial));
        float hover = motion.Hover;
        motion.Update(12, false, 1f / 60);
        Assert.That(motion.Hover, Is.InRange(0, hover));
        motion.Update(20, false, 1f / 60);
        Assert.That(motion.Visibility, Is.EqualTo(initial));
    }
}
