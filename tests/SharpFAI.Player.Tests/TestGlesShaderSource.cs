using Thrust.Graphics;

namespace SharpFAI.Player.Tests;

public sealed class TestGlesShaderSource
{
    [Test]
    public void DesktopSourceIsUnchanged()
    {
        const string source = "#version 330 core\nout vec4 color;\n";
        Assert.That(ShaderSourceCompatibility.Prepare(source, fragmentStage: true, useOpenGlEs: false),
            Is.EqualTo(source));
    }

    [Test]
    public void FragmentShaderGetsEsVersionAndHighPrecision()
    {
        const string source = """
            #version 330 core
            #extension GL_ARB_explicit_attrib_location : enable
            out vec4 color;
            void main() { color = vec4(1.0); }
            """;

        string result = ShaderSourceCompatibility.Prepare(source, fragmentStage: true, useOpenGlEs: true);

        Assert.That(result, Does.StartWith(
            "#version 300 es\n#extension GL_ARB_explicit_attrib_location : enable\n" +
            "precision highp float;\nprecision highp int;\nprecision highp sampler2D;"));
    }

    [Test]
    public void ExistingPrecisionIsUpgradedAndNotDuplicated()
    {
        const string source = """
            #version 300 es
            precision mediump float;
            precision mediump int;
            out vec4 color;
            """;

        string result = ShaderSourceCompatibility.Prepare(source, fragmentStage: false, useOpenGlEs: true);

        Assert.That(result, Does.Contain("precision highp float;"));
        Assert.That(result, Does.Contain("precision highp int;"));
        Assert.That(result, Does.Not.Contain("mediump"));
        Assert.That(result, Does.Contain("precision highp sampler2D;"));
        Assert.That(result.Split("precision highp float;", StringSplitOptions.None), Has.Length.EqualTo(2));
    }

    [Test]
    public void VertexShaderGetsHighPrecisionForSampledFloorData()
    {
        const string source = "#version 330 core\nuniform sampler2D floorData;\n";

        string result = ShaderSourceCompatibility.Prepare(source, fragmentStage: false, useOpenGlEs: true);

        Assert.That(result, Does.Contain("precision highp sampler2D;"));
    }

    [Test]
    public void Desktop410ShaderUsesEs310AndRemovesBindingQualifier()
    {
        const string source = """
            #version 410 core
            layout(std140, binding = 2) uniform Camera {
                mat4 viewProjection;
            };
            layout(binding = 3) uniform sampler2D image;
            out vec4 color;
            """;
        int previous = ShaderSourceCompatibility.OpenGlEsVersion;
        ShaderSourceCompatibility.OpenGlEsVersion = 310;
        try
        {
            string result = ShaderSourceCompatibility.Prepare(source, fragmentStage: true, useOpenGlEs: true);
            Assert.That(result, Does.StartWith("#version 310 es"));
            Assert.That(result, Does.Contain("layout(std140) uniform Camera"));
            Assert.That(result, Does.Not.Contain("binding"));
            Assert.That(result, Does.Contain("precision highp float;"));
        }
        finally
        {
            ShaderSourceCompatibility.OpenGlEsVersion = previous;
        }
    }
}
