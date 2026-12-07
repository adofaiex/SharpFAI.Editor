using SharpFAI.Player.Engine;
using Thrust.Graphics;

namespace SharpFAI.Player.Tests;

public sealed class TestBuiltInFloorTextureCache
{
    [TestCase(false), TestCase(true)]
    public void PreparedPixelsMatchAnUncachedDecodeAndAreReusedAcrossSamplingModes(bool flip)
    {
        var texture = new FloorTexture("particle.png", FlipVertically: flip);
        byte[] source = EmbeddedAssets.Read(texture.Resource)!;
        Assert.That(source, Is.Not.Null);
        var expected = ImageDecoder.Decode(source);
        if (flip) ImageDecoder.FlipVertically(expected.Pixels, expected.Width, expected.Height);
        var prepared = OfficialFloorRenderer.PrepareBuiltInTexture(texture);
        Assert.Multiple(() =>
        {
            Assert.That((prepared.Width, prepared.Height), Is.EqualTo((expected.Width, expected.Height)));
            Assert.That(prepared.Pixels, Is.EqualTo(expected.Pixels));
        });
        var repeated = new ImageDecoder.RgbaImage[8];
        Parallel.For(0, repeated.Length, i => repeated[i] = OfficialFloorRenderer.PrepareBuiltInTexture(
            texture with { Wrap = FloorTextureWrap.Repeat, Filter = FloorTextureFilter.Point }));
        foreach (var image in repeated)
            Assert.That(image.Pixels, Is.SameAs(prepared.Pixels), "Only the resource and row orientation affect pixels.");
        Assert.That(prepared.Pixels, Is.EqualTo(expected.Pixels), "Repeated uploads must not flip the cached pixels again.");
    }

    [Test]
    public void ExternalAssetsCannotEnterTheImmutableEmbeddedTextureCache()
    {
        Assert.Throws<ArgumentException>(() => OfficialFloorRenderer.PrepareBuiltInTexture(
            new FloorTexture("external.png", External: true)));
    }
}
