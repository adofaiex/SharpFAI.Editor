using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SharpFAI.ModApi;
using SharpFAI.Player.Engine.Events;
using Thrust.Graphics;

namespace SharpFAI.Player.Engine;

public sealed unsafe partial class LevelRenderer
{
    private StaticTrack? _staticTrack;
    private bool _staticTrackChecked;
    private bool UsingStaticTrack => _staticTrack is { } track && ReferenceEquals(_activeFloorChunks, track.Chunks);

    private bool StaticTrackReady => _staticTrack is not null && CanUseStaticTrack && _staticTrack.Outlines == ForceFloorIconOutlines;
    private bool CanUseStaticTrack => ModTarget == UiHost.Editor && !_offlineSubSample && !_hidePassedFloors &&
        _sceneRenderView is null && _editorAngleAnchor < 0 && EditorInsertedFloorCount == 0 &&
        _floorRenderColors is null && _floorRenderTransforms is null && _imageDecorations is null &&
        _styleOverride is null && _editorEvents is not null && !OperatingSystem.IsAndroid();

    private bool TryUseStaticTrack(VisibleFloorIndex visibility, TrackStyleInfo? style, string? directory)
    {
        if (!CanUseStaticTrack || style is not null || _floors.Count < 16384 || visibility.Shapes.Available)
            return false;
        if (!_staticTrackChecked)
        {
            _staticTrackChecked = true;
            if (_editorEvents!.Any(item => item is not PauseAngleEvent) ||
                _trackStates.Any(state => !CacheableFloor(state)))
                return false;
            var min = visibility.Bounds.Min.Xy - new Vector2(4);
            var max = visibility.Bounds.Max.Xy + new Vector2(4);
            var size = max - min;
            int limit = GL.GetInteger(GetPName.MaxTextureSize);
            if (!TryStaticTrackSize(size, limit, out var pixels)) return false;
            var track = new StaticTrack((min + max) * .5f, size, pixels, ForceFloorIconOutlines);
            try
            {
                track.Bake(this, directory);
                _staticTrack = track;
            }
            catch (InvalidOperationException error)
            {
                track.Dispose();
                _warnings.Add($"Static track preview: {error.Message}");
                return false;
            }
            catch
            {
                track.Dispose();
                throw;
            }
        }
        if (_staticTrack is null || _staticTrack.Outlines != ForceFloorIconOutlines) return false;
        _activeFloorChunks = _staticTrack.Chunks;
        _activeFloorGroups = [];
        _residentFloors = null;
        _residentTime = FloorTimeRange.All;
        _residentRegion = new FloorRegion(new Vector2(float.NegativeInfinity), new Vector2(float.PositiveInfinity));
        return true;
    }

    internal static bool CacheableFloor(FloorTrackState state) =>
        state.Mode is TrackColorMode.Single or TrackColorMode.Stripes && state.Appear == TrackAnimation.None &&
        state.Disappear == TrackAnimation.None && !state.Hidden && state.Opacity == 1 && state.GlowMultiplier == 0 &&
        state.Color1.W == 1 && state.Color2.W == 1 && state.TextureName is null;

    internal static bool TryStaticTrackSize(Vector2 extent, int limit, out Vector2i pixels)
    {
        pixels = default;
        // RGBA8 with mipmaps, up to 256 MiB. Large, sparse worlds use the regular viewport path.
        const float pixelBudget = 48 * 1024 * 1024;
        if (limit < 1 || !(extent.X > 0 && extent.Y > 0)) return false;
        float scale = MathF.Min(2, MathF.Min(limit / MathF.Max(extent.X, extent.Y),
            MathF.Sqrt(pixelBudget / (extent.X * extent.Y))));
        if (scale < .75f) return false;
        pixels = new(Math.Clamp((int)(extent.X * scale), 1, limit), Math.Clamp((int)(extent.Y * scale), 1, limit));
        return true;
    }

    // Render the entire static layer in painter order. Only a few batches need vertex/index storage
    // at a time. Keep the original local polygons and transforms for picking and selection.
    private sealed class StaticTrack(Vector2 center, Vector2 size, Vector2i pixels, bool outlines) : IDisposable
    {
        private int _texture, _program, _vao, _matrix;
        public bool Outlines => outlines;
        public ResidentFloorChunk[] Chunks { get; private set; } = [];

        public void Bake(LevelRenderer owner, string? directory)
        {
            using var state = new GlRenderStateScope();
            _program = SpriteRenderer.LinkSources("""
                #version 330 core
                uniform mat4 transform;
                out vec2 uv;
                void main() {
                    uv = vec2(gl_VertexID & 1, gl_VertexID >> 1);
                    gl_Position = transform * vec4(uv - 0.5, 0.0, 1.0);
                }
                """, """
                #version 330 core
                uniform sampler2D track;
                in vec2 uv;
                out vec4 color;
                void main() { color = texture(track, uv); }
                """);
            _matrix = GL.GetUniformLocation(_program, "transform");
            _vao = GL.GenVertexArray();
            _texture = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, _texture);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, pixels.X, pixels.Y,
                0, PixelFormat.Rgba, PixelType.UnsignedByte, 0);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
            GL.BindTexture(TextureTarget.Texture2D, 0);
            int target = GL.GenFramebuffer();
            try
            {
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, target);
                GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0,
                    TextureTarget.Texture2D, _texture, 0);
                if (GL.CheckFramebufferStatus(FramebufferTarget.DrawFramebuffer) != FramebufferErrorCode.FramebufferComplete)
                    throw new InvalidOperationException("Track texture allocation failed.");
                GL.Viewport(0, 0, pixels.X, pixels.Y);
                GL.Disable(EnableCap.ScissorTest);
                GL.Disable(EnableCap.DepthTest);
                GL.Disable(EnableCap.CullFace);
                GL.ColorMask(true, true, true, true);
                GL.ClearBuffer(ClearBuffer.Color, 0, new float[4]);
                GL.Enable(EnableCap.Blend);
                GL.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
                var projection = Matrix4.CreateOrthographic(size.X, size.Y, -100, 100);
                var pipeline = owner._officialRenderer ??= new OfficialFloorRenderer(owner._uploader, owner._floorTextureCapacity);
                const int batchSize = 1024;
                Chunks = new ResidentFloorChunk[(owner._floors.Count + batchSize - 1) / batchSize];
                // Bake a bounded number of batches concurrently. Submit them back to front on the GL thread.
                const int parallelism = 4;
                var pending = new FloorGeometry?[parallelism];
                for (int end = Chunks.Length; end > 0; end -= parallelism)
                {
                    int count = Math.Min(end, parallelism);
                    try
                    {
                        Parallel.For(0, count, i =>
                        {
                            int batch = end - 1 - i;
                            int start = batch * batchSize;
                            int[] indices = Enumerable.Range(start, Math.Min(batchSize, owner._floors.Count - start)).ToArray();
                            var renderer = new OfficialFloorRenderer(owner._uploader, owner._floorTextureCapacity, pipeline);
                            Chunks[batch] = new(indices, renderer);
                            pending[i] = OfficialFloorMeshBaker.BakeLevel(owner._floors, owner._trackStates,
                                owner._floorTextureCapacity, levelDirectory: directory, floorIndices: indices, computeBounds: false);
                        });
                        for (int i = 0; i < count; i++)
                        {
                            var chunk = Chunks[end - 1 - i];
                            var renderer = chunk.Renderer;
                            renderer.SetGeometry(pending[i]!, releaseCpuMesh: true);
                            pending[i] = null;
                            float? volume = null;
                            owner.UpdateFloorVisuals(renderer, chunk.Floors, null, owner._trackStates, ref volume);
                            renderer.Draw(projection, center, pixels.X, pixels.Y, outlines);
                            renderer.ReleaseDrawBuffers();
                        }
                    }
                    finally
                    {
                        foreach (var geometry in pending) geometry?.Dispose();
                    }
                }
            }
            finally { GL.DeleteFramebuffer(target); }
            GL.BindTexture(TextureTarget.Texture2D, _texture);
            GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
        }

        public void Draw(Matrix4 viewProjection)
        {
            using var state = new GlRenderStateScope();
            Matrix4 matrix = Matrix4.CreateScale(size.X, size.Y, 1) * Matrix4.CreateTranslation(center.X, center.Y, 0) * viewProjection;
            GL.UseProgram(_program);
            GL.UniformMatrix4(_matrix, false, ref matrix);
            GL.BindVertexArray(_vao);
            GL.BindSampler(0, 0);
            GL.BindTexture(TextureTarget.Texture2D, _texture);
            GL.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        }

        public void Dispose()
        {
            foreach (var chunk in Chunks) chunk?.Renderer.Dispose();
            GL.DeleteTexture(_texture);
            GL.DeleteVertexArray(_vao);
            GL.DeleteProgram(_program);
        }
    }
}
