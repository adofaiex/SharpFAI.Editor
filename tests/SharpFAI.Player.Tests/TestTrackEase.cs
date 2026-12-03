using SharpFAI.Player.Engine;
using SharpFAI.Serialization;

namespace SharpFAI.Player.Tests;

public class TestTrackEase
{
    [TestCase(EventEnums.Ease.Flash, .25f, .5f, .75f)]
    [TestCase(EventEnums.Ease.InFlash, .0625f, .25f, .5625f)]
    [TestCase(EventEnums.Ease.OutFlash, .4375f, .75f, .9375f)]
    [TestCase(EventEnums.Ease.InOutFlash, .125f, .5f, .875f)]
    public void FlashEasesUseOneStepWithTheGameDefaults(EventEnums.Ease ease, float first, float middle, float last)
    {
        var timing = new TrackTiming(2, 4, ease);
        Assert.Multiple(() =>
        {
            Assert.That(timing.Progress(3), Is.EqualTo(first));
            Assert.That(timing.Progress(4), Is.EqualTo(middle));
            Assert.That(timing.Progress(5), Is.EqualTo(last));
        });
    }
}
