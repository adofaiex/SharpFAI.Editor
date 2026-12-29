using ImGui4NET;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SharpFAI.Framework;
using SharpFAI.Player.Engine;
using Thrust.Graphics;
using Thrust.Scene;
using static SharpFAI.Editor.Widgets.WidgetDraw;

namespace SharpFAI.Editor.Presentation;

// Share the chart's floor mesh, texture and shader implementation. Composite the whole preview
// once so overlapping turns don't become opaque when used as a ghost on the canvas.
internal sealed unsafe class TrackPreviewRenderer : IDisposable
{
    private readonly GlMeshUploader _uploader = new();
    private readonly OfficialFloorMeshBaker.BakeCache _cache = new(shapeCacheLimit: 512);
    private OfficialFloorRenderer? _pipeline;
    private int _framebuffer;

    internal sealed class Image : IDisposable
    {
        internal int Texture, Width, Height;
        internal TrackPreviewPath? Path;
        internal Matrix4 Projection;
        internal Vector2 Origin;
        internal int Selection;
        internal OfficialFloorRenderer? Mesh;

        public void Dispose()
        {
            Mesh?.Dispose();
            Mesh = null;
            Path = null;
            if (Texture != 0) GL.DeleteTexture(Texture);
            Texture = Width = Height = 0;
        }
    }

    public void Draw(Image image, TrackPreviewPath path, Camera2D camera, Vector2 offset,
        ImVec2 min, ImVec2 max, int selected = -1, bool ghost = false)
    {
        int width = (int)camera.ViewportWidth, height = (int)camera.ViewportHeight;
        Vector2 origin = camera.Position - offset;
        if (image.Path != path || image.Width != width || image.Height != height ||
            image.Origin != origin || image.Projection != camera.ViewProjection || image.Selection != selected)
        {
            Render(image, path, camera.ViewProjection, origin, width, height, selected, ghost);
        }
        ImDrawList.AddImage(ImGui.GetWindowDrawList(), new ImTextureRef { _TexID = (uint)image.Texture },
            min, max, V2(0, 1), V2(1, 0), ghost ? U32(255, 255, 255, 92) : uint.MaxValue);
    }

    private void Render(Image image, TrackPreviewPath path, Matrix4 projection, Vector2 origin,
        int width, int height, int selected, bool ghost)
    {
        int previous = GL.GetInteger(GetPName.DrawFramebufferBinding);
        int* viewport = stackalloc int[4];
        GL.GetInteger(GetPName.Viewport, viewport);
        try
        {
            if (_framebuffer == 0) _framebuffer = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _framebuffer);
            if (image.Texture == 0) image.Texture = GL.GenTexture();
            if (image.Width != width || image.Height != height)
            {
                GL.BindTexture(TextureTarget.Texture2D, image.Texture);
                GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, width, height,
                    0, PixelFormat.Rgba, PixelType.UnsignedByte, 0);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            }
            GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D, image.Texture, 0);
            if (GL.CheckFramebufferStatus(FramebufferTarget.DrawFramebuffer) != FramebufferErrorCode.FramebufferComplete)
                throw new InvalidOperationException(L.T("PreviewBufferError"));
            GL.Viewport(0, 0, width, height);
            GL.Disable(EnableCap.CullFace);
            GL.Disable(EnableCap.DepthTest);
            GL.Disable(EnableCap.ScissorTest);
            GL.ClearColor(0, 0, 0, 0);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);

            _pipeline ??= new OfficialFloorRenderer(_uploader, OfficialFloorRenderer.GetTextureCapacity());
            image.Mesh ??= new OfficialFloorRenderer(_uploader, _pipeline.TextureSlots, _pipeline);
            var mesh = image.Mesh;
            // Keep the GPU mesh while navigating a Mod preview. Large collections are drawn
            // in reverse batches to bound upload size and retain the editor's overlap order.
            const int batchSize = 4096;
            for (int end = path.Count; end > 0;)
            {
                int start = Math.Max(0, end - batchSize);
                if (image.Path != path || !mesh.HasGeometry || path.Count > batchSize)
                {
                    Floor[] floors = new Floor[end - start];
                    FloorTrackState[] states = new FloorTrackState[floors.Length];
                    var state = new FloorTrackState(TrackStyleInfo.Standard, Vector4.One, Vector4.One,
                        TrackColorMode.Single, 0, 0, 0, -1, 0, 0) { HideIcon = true };
                    for (int i = 0; i < floors.Length; i++)
                    {
                        floors[i] = path.Tile(start + i);
                        states[i] = state;
                    }
                    var geometry = OfficialFloorMeshBaker.BakeLevel(floors, states, _pipeline.TextureSlots,
                        cache: _cache, computeBounds: false);
                    try { mesh.SetGeometry(geometry, releaseCpuMesh: true); }
                    catch { geometry.Dispose(); throw; }
                }
                if (image.Path != path || image.Selection != selected || path.Count > batchSize)
                {
                    var transform = new FloorRenderTransform(Vector2.Zero, new Vector2(path.Scale), 0);
                    var tint = ghost ? new Vector4(.52f, .66f, .76f, 1f) : new Vector4(.91f, .76f, .48f, 1f);
                    for (int i = 0; i < end - start; i++)
                        mesh.SetFloorVisual(i, transform, new(start + i == selected ? new Vector4(.32f, .74f, 1, 1) : tint, 1));
                }
                mesh.Draw(projection, origin, width, height, false);
                end = start;
            }
            if (path.Count > batchSize) mesh.ClearGeometry();
            image.Path = path;
            image.Width = width;
            image.Height = height;
            image.Origin = origin;
            image.Projection = projection;
            image.Selection = selected;
        }
        finally
        {
            GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D, 0, 0);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, previous);
            GL.Viewport(viewport[0], viewport[1], viewport[2], viewport[3]);
        }
    }

    public void Dispose()
    {
        _pipeline?.Dispose();
        _uploader.Dispose();
        if (_framebuffer != 0) GL.DeleteFramebuffer(_framebuffer);
    }
}

internal sealed class TrackPreviewPath
{
    private readonly Vector2[] _centers;
    private readonly double[] _headings;
    private readonly bool[] _midspins;
    public int Count => _centers.Length;
    public float Spacing { get; }
    public float Scale { get; }
    public Vector2 Min { get; }
    public Vector2 Max { get; }
    public Vector2 Center(int index) => _centers[index];

    public TrackPreviewPath(IReadOnlyList<double> angles, double incoming = 0, float spacing = 150,
        bool includeAnchor = false, double? following = null)
    {
        Spacing = spacing;
        Scale = spacing / (Floor.length * 2);
        int count = angles.Count + (includeAnchor ? 1 : 0);
        _centers = new Vector2[count];
        _headings = new double[count + 1];
        _midspins = new bool[count];
        Vector2 position = default;
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int i = 0; i < count; i++)
        {
            int index = includeAnchor ? i - 1 : i;
            if (index >= 0)
            {
                double angle = angles[index];
                incoming = angle == 999 ? (incoming + 180) % 360 : angle % 360;
                var (sin, cos) = Math.SinCos(incoming * Math.PI / 180);
                position += new Vector2((float)cos, (float)sin) * spacing;
            }
            _headings[i] = incoming;
            _centers[i] = position;
            _midspins[i] = (index + 1 < angles.Count ? angles[index + 1] : following) == 999;
            min = Vector2.ComponentMin(min, position);
            max = Vector2.ComponentMax(max, position);
        }
        _headings[count] = following switch { 999 => incoming + 180, null => incoming, _ => following.Value };
        Min = min - new Vector2(spacing * .65f);
        Max = max + new Vector2(spacing * .65f);
    }

    public Floor Tile(int index) => new(_headings[index + 1], _headings[index] - 180,
        new(_centers[index].X, _centers[index].Y))
    {
        index = index, renderOrder = -index, isMidspin = _midspins[index], angle = (float)_headings[index + 1]
    };
}
