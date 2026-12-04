using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImGui4NET;
using ImGui4NET.Backend.OpenGL3;
using OpenTK.Graphics.OpenGL4;
using SharpFAI.Player.ModSupport;
using Vector4 = System.Numerics.Vector4;

namespace SharpFAI.Editor.Presentation;

internal sealed record EditorUiShader(string Source, Func<Vector4>? Parameters);

internal sealed unsafe class EditorUiShaderRenderer : IDisposable
{
    private const string VertexSource = """
        #version 330 core
        in vec2 Position;
        in vec2 UV;
        in vec4 Color;
        uniform vec4 View;
        out vec2 uv;
        out vec2 screenUv;
        out vec4 tint;
        void main() {
            screenUv = (Position - View.xy) * View.zw;
            gl_Position = vec4(screenUv * vec2(2.0, -2.0) + vec2(-1.0, 1.0), 0.0, 1.0);
            uv = UV;
            tint = Color;
        }
        """;

    [ThreadStatic] private static EditorUiShaderRenderer? _current;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private ModRegistration<EditorUiShader>? _selected;
    private ImDrawCmd[] _commands = [];
    private ImVector<ImDrawCmd>[] _originals = [];
    private int _program, _nativeProgram, _viewUniform, _viewSizeUniform, _timeUniform, _parametersUniform, _cornerBoundsUniform;
    private Vector4 _view, _parameters, _cornerBounds;
    private ImVec2 _viewSize;
    private bool _failed, _uniformsPending;
    private Exception? _shaderError;

    public void Render(ImDrawData* data, IReadOnlyList<ModRegistration<EditorUiShader>>? entries)
    {
        var selected = entries?.FirstOrDefault(entry => entry.IsRegistered);
        if (!ReferenceEquals(selected, _selected))
        {
            Dispose();
            _selected = selected;
        }
        using var lease = selected?.Acquire();
        if (lease is null || _failed || data->DisplaySize.x <= 0 || data->DisplaySize.y <= 0)
        {
            ImGui_ImplOpenGL3.RenderDrawData(data);
            return;
        }

        try { _parameters = selected!.Value.Parameters?.Invoke() ?? default; }
        catch (Exception error)
        {
            selected!.Report(error);
            _failed = true;
            ImGui_ImplOpenGL3.RenderDrawData(data);
            return;
        }

        _viewSize = data->DisplaySize;
        _view = new(data->DisplayPos.x, data->DisplayPos.y, 1 / _viewSize.x, 1 / _viewSize.y);
        var lists = data->CmdLists.AsSpan();
        if (_originals.Length < lists.Length) _originals = new ImVector<ImDrawCmd>[lists.Length];
        int capacity = lists.Length;
        foreach (nint list in lists) capacity += ((ImDrawList*)list)->CmdBuffer.Size * 2;
        if (_commands.Length < capacity) _commands = new ImDrawCmd[capacity];
        var atlas = ImGui.GetIO()->Fonts;
        var atlasTextures = atlas->TexList.AsSpan();
        ImFontAtlasRect corners;
        _cornerBounds = atlas->Builder != null &&
            ImFontAtlas.GetCustomRect(atlas, atlas->Builder->PackIdCornersTexData, &corners) != 0
            ? new(corners.x, corners.y, corners.x + corners.w, corners.y + corners.h)
            : new(1, 1, 0, 0);
        _uniformsPending = true;

        // The native backend still owns texture uploads, clipping and blending. Insert program
        // switches only around atlas draws and restore the original command buffers before NewFrame.
        int replaced = 0;
        fixed (ImDrawCmd* buffer = _commands)
        {
            try
            {
                int offset = 0;
                foreach (nint address in lists)
                {
                    var list = (ImDrawList*)address;
                    var original = list->CmdBuffer;
                    int start = offset;
                    bool shading = false;
                    foreach (var command in original.AsSpan())
                    {
                        bool shade = command.UserCallback == null && command.ElemCount != 0 &&
                            command.TexRef._TexData != null && atlasTextures.Contains((nint)command.TexRef._TexData);
                        if (shade != shading)
                        {
                            buffer[offset++] = Switch(shade);
                            shading = shade;
                        }
                        buffer[offset++] = command;
                    }
                    if (shading) buffer[offset++] = Switch(false);
                    _originals[replaced++] = original;
                    list->CmdBuffer = new() { Data = buffer + start, Size = offset - start, Capacity = offset - start };
                }
                _current = this;
                ImGui_ImplOpenGL3.RenderDrawData(data);
            }
            finally
            {
                _current = null;
                for (int i = 0; i < replaced; i++) ((ImDrawList*)lists[i])->CmdBuffer = _originals[i];
            }
        }
        if (_shaderError is { } shaderError)
        {
            _shaderError = null;
            selected!.Report(shaderError);
        }
    }

    private static ImDrawCmd Switch(bool shade) => new()
    {
        UserCallback = &SwitchProgram,
        UserCallbackData = shade ? (void*)1 : null,
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SwitchProgram(ImDrawList* list, ImDrawCmd* command)
    {
        if (_current is not { } renderer || renderer._failed) return;
        try
        {
            if (command->UserCallbackData == null)
            {
                GL.UseProgram(renderer._nativeProgram);
                return;
            }
            renderer._nativeProgram = GL.GetInteger(GetPName.CurrentProgram);
            if (renderer._program == 0) renderer.Compile();
            GL.UseProgram(renderer._program);
            if (!renderer._uniformsPending) return;
            renderer._uniformsPending = false;
            GL.Uniform4(renderer._viewUniform, renderer._view.X, renderer._view.Y, renderer._view.Z, renderer._view.W);
            GL.Uniform2(renderer._viewSizeUniform, renderer._viewSize.x, renderer._viewSize.y);
            GL.Uniform1(renderer._timeUniform, (float)renderer._clock.Elapsed.TotalSeconds);
            GL.Uniform4(renderer._cornerBoundsUniform, renderer._cornerBounds.X, renderer._cornerBounds.Y,
                renderer._cornerBounds.Z, renderer._cornerBounds.W);
            GL.Uniform4(renderer._parametersUniform, renderer._parameters.X, renderer._parameters.Y,
                renderer._parameters.Z, renderer._parameters.W);
        }
        catch (Exception error)
        {
            GL.UseProgram(renderer._nativeProgram);
            renderer._failed = true;
            renderer._shaderError = error;
        }
    }

    private void Compile()
    {
        string fragment = """
            #version 330 core
            uniform sampler2D Texture;
            uniform float _ModTime;
            uniform vec4 _ModParams;
            uniform vec2 _ModViewSize;
            uniform vec4 UiCornerTexelBounds;
            bool _ModIsText;
            in vec2 uv;
            in vec2 screenUv;
            in vec4 tint;
            out vec4 result;
            """ + "\n#line 1\n" + _selected!.Value.Source + "\n" + """
            void main() {
                // Baked AA corners also sample a 2D atlas region, but belong to UI geometry.
                vec2 texel = uv * vec2(textureSize(Texture, 0));
                vec2 dx = dFdx(texel), dy = dFdy(texel);
                bool corner = all(greaterThanEqual(texel, UiCornerTexelBounds.xy)) &&
                    all(lessThan(texel, UiCornerTexelBounds.zw));
                _ModIsText = !corner && abs(dx.x * dy.y - dx.y * dy.x) > 0.00001;
                vec4 original = tint * texture(Texture, uv);
                result = vec4(modUiEffect(screenUv, original).rgb, original.a);
            }
            """;
        int program = GL.CreateProgram(), vertex = 0, pixel = 0;
        try
        {
            vertex = CompileStage(ShaderType.VertexShader, VertexSource);
            pixel = CompileStage(ShaderType.FragmentShader, fragment);
            GL.AttachShader(program, vertex);
            GL.AttachShader(program, pixel);
            foreach (string attribute in new[] { "Position", "UV", "Color" })
            {
                int location = GL.GetAttribLocation(_nativeProgram, attribute);
                if (location < 0) throw new InvalidOperationException($"Missing ImGui vertex attribute {attribute}.");
                GL.BindAttribLocation(program, location, attribute);
            }
            GL.LinkProgram(program);
            GL.GetProgram(program, GetProgramParameterName.LinkStatus, out int linked);
            if (linked == 0) throw new InvalidOperationException(GL.GetProgramInfoLog(program));
            _viewUniform = GL.GetUniformLocation(program, "View");
            _viewSizeUniform = GL.GetUniformLocation(program, "_ModViewSize");
            _timeUniform = GL.GetUniformLocation(program, "_ModTime");
            _cornerBoundsUniform = GL.GetUniformLocation(program, "UiCornerTexelBounds");
            _parametersUniform = GL.GetUniformLocation(program, "_ModParams");
            _program = program;
        }
        finally
        {
            if (vertex != 0) GL.DeleteShader(vertex);
            if (pixel != 0) GL.DeleteShader(pixel);
            if (_program != program) GL.DeleteProgram(program);
        }
    }

    private static int CompileStage(ShaderType type, string source)
    {
        int shader = GL.CreateShader(type);
        try
        {
            GL.ShaderSource(shader, source);
            GL.CompileShader(shader);
            GL.GetShader(shader, ShaderParameter.CompileStatus, out int compiled);
            if (compiled != 0) return shader;
            throw new InvalidOperationException(GL.GetShaderInfoLog(shader));
        }
        catch
        {
            GL.DeleteShader(shader);
            throw;
        }
    }

    public void Dispose()
    {
        if (_program != 0) GL.DeleteProgram(_program);
        _program = 0;
        _selected = null;
        _failed = false;
    }
}
