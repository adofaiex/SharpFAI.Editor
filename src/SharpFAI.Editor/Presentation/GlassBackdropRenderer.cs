using OpenTK.Graphics.OpenGL4;
using Thrust.Graphics;

namespace SharpFAI.Editor.Presentation;

/// <summary>A downsampled separable blur of the real chart, shared by all glass panels.</summary>
internal sealed class GlassBackdropRenderer : IDisposable
{
    private const string VertexSource = """
        #version 330 core
        out vec2 uv;
        void main() {
            uv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
            gl_Position = vec4(uv * 2.0 - 1.0, 0.0, 1.0);
        }
        """;
    private const string FragmentSource = """
        #version 330 core
        in vec2 uv;
        out vec4 color;
        uniform sampler2D Source;
        uniform vec2 Step;
        void main() {
            vec3 c = texture(Source, uv).rgb * 0.227027;
            c += texture(Source, uv + Step * 1.384615).rgb * 0.316216;
            c += texture(Source, uv - Step * 1.384615).rgb * 0.316216;
            c += texture(Source, uv + Step * 3.230769).rgb * 0.070270;
            c += texture(Source, uv - Step * 3.230769).rgb * 0.070270;
            color = vec4(c, 1.0);
        }
        """;

    private readonly int[] _textures = new int[2];
    private readonly int[] _framebuffers = new int[2];
    private int _program, _vao, _stepUniform, _width, _height;
    private bool _failed;
    public int Texture { get; private set; }

    public void Update(int source, int width, int height, float radius)
    {
        Texture = source;
        if (_failed || source == 0 || radius <= 0) return;
        using var state = new GlRenderStateScope();
        try
        {
            EnsureProgram();
            EnsureTargets(Math.Max(1, width / 4), Math.Max(1, height / 4));
            GL.Disable(EnableCap.Blend);
            GL.Disable(EnableCap.DepthTest);
            GL.Disable(EnableCap.CullFace);
            GL.Disable(EnableCap.ScissorTest);
            GL.ColorMask(true, true, true, true);
            GL.UseProgram(_program);
            GL.BindVertexArray(_vao);
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindSampler(0, 0);
            GL.Viewport(0, 0, _width, _height);
            for (int pass = 0; pass < 2; pass++)
            {
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _framebuffers[pass]);
                GL.BindTexture(TextureTarget.Texture2D, pass == 0 ? source : _textures[0]);
                GL.Uniform2(_stepUniform, pass == 0 ? radius / Math.Max(1, width) : 0,
                    pass == 1 ? radius / Math.Max(1, height) : 0);
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
            }
            Texture = _textures[1];
        }
        catch (Exception error)
        {
            _failed = true;
            Texture = source;
            Console.Error.WriteLine($"[Glass] Blur disabled: {error.Message}");
        }
    }

    private void EnsureProgram()
    {
        if (_program != 0) return;
        int vertex = Compile(ShaderType.VertexShader, VertexSource);
        int fragment = 0;
        try
        {
            fragment = Compile(ShaderType.FragmentShader, FragmentSource);
            _program = GL.CreateProgram();
            GL.AttachShader(_program, vertex);
            GL.AttachShader(_program, fragment);
            GL.LinkProgram(_program);
            GL.GetProgram(_program, GetProgramParameterName.LinkStatus, out int linked);
            if (linked == 0) throw new InvalidOperationException(GL.GetProgramInfoLog(_program));
            _stepUniform = GL.GetUniformLocation(_program, "Step");
            GL.UseProgram(_program);
            GL.Uniform1(GL.GetUniformLocation(_program, "Source"), 0);
            _vao = GL.GenVertexArray();
        }
        finally
        {
            GL.DeleteShader(vertex);
            if (fragment != 0) GL.DeleteShader(fragment);
        }
    }

    private static int Compile(ShaderType type, string source)
    {
        source = ShaderSourceCompatibility.Prepare(source, type == ShaderType.FragmentShader);
        int shader = GL.CreateShader(type);
        GL.ShaderSource(shader, source);
        GL.CompileShader(shader);
        GL.GetShader(shader, ShaderParameter.CompileStatus, out int compiled);
        if (compiled != 0) return shader;
        string error = GL.GetShaderInfoLog(shader);
        GL.DeleteShader(shader);
        throw new InvalidOperationException(error);
    }

    private void EnsureTargets(int width, int height)
    {
        if (_width == width && _height == height) return;
        for (int i = 0; i < 2; i++)
        {
            if (_textures[i] == 0) _textures[i] = GL.GenTexture();
            if (_framebuffers[i] == 0) _framebuffers[i] = GL.GenFramebuffer();
            GL.BindTexture(TextureTarget.Texture2D, _textures[i]);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgb8, width, height,
                0, PixelFormat.Rgb, PixelType.UnsignedByte, 0);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _framebuffers[i]);
            GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D, _textures[i], 0);
            if (GL.CheckFramebufferStatus(FramebufferTarget.DrawFramebuffer) != FramebufferErrorCode.FramebufferComplete)
                throw new InvalidOperationException("Incomplete glass framebuffer.");
        }
        _width = width;
        _height = height;
    }

    public void Dispose()
    {
        foreach (int texture in _textures) if (texture != 0) GL.DeleteTexture(texture);
        foreach (int framebuffer in _framebuffers) if (framebuffer != 0) GL.DeleteFramebuffer(framebuffer);
        Array.Clear(_textures);
        Array.Clear(_framebuffers);
        if (_program != 0) GL.DeleteProgram(_program);
        if (_vao != 0) GL.DeleteVertexArray(_vao);
        _program = _vao = _width = _height = Texture = 0;
    }
}
