using System.IO.Compression;
using ImGui4NET;
using ImGui4NET.Backend.OpenGL3;
using NUnit.Framework;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Editor.Diagnostics;
using SharpFAI.Editor.Mods;
using SharpFAI.Editor.Overlays;
using SharpFAI.Editor.Presentation;
using SharpFAI.ModApi;
using SharpFAI.Player.ModSupport;

namespace SharpFAI.Editor.Tests;

public sealed class EditorPresentationTests
{
    [TestCase(false), TestCase(true), NonParallelizable]
    public unsafe void DraggingCanvasKeepsTheWindowStillAndDraggingBlankSpaceMovesIt(bool child)
    {
        var context = ImGui.CreateContext();
        try
        {
            ImGuiIO* io = ImGui.GetIO();
            io->DisplaySize = Point(600, 400);
            io->DeltaTime = 1f / 60;
            io->BackendFlags |= (int)ImGuiBackendFlags.ImGuiBackendFlags_RendererHasTextures;

            var initial = Frame(initialize: true);
            ImGuiIO.AddMousePosEvent(io, initial.Canvas.x + 10, initial.Canvas.y + 10);
            Frame();
            ImGuiIO.AddMouseButtonEvent(io, 0, 1);
            Assert.That(Frame().CanvasActive, Is.True);
            ImGuiIO.AddMousePosEvent(io, initial.Canvas.x + 60, initial.Canvas.y + 15);
            Assert.That(Frame().Position.x, Is.EqualTo(initial.Position.x));
            ImGuiIO.AddMouseButtonEvent(io, 0, 0);
            Frame();

            float blankX = initial.Position.x + 185;
            float blankY = initial.Canvas.y + 20;
            ImGuiIO.AddMousePosEvent(io, blankX, blankY);
            Frame();
            ImGuiIO.AddMouseButtonEvent(io, 0, 1);
            Assert.That(Frame().CanvasActive, Is.False);
            ImGuiIO.AddMousePosEvent(io, blankX + 40, blankY);
            Assert.That(Frame().Position.x, Is.EqualTo(initial.Position.x + 40));
        }
        finally
        {
            ImGui.DestroyContext(context);
        }

        (ImVec2 Position, ImVec2 Canvas, bool CanvasActive) Frame(bool initialize = false)
        {
            ImGui.NewFrame();
            if (initialize)
            {
                ImGui.SetNextWindowPos(Point(40, 40), (int)ImGuiCond.ImGuiCond_Always, default);
                ImGui.SetNextWindowSize(Point(240, 180), (int)ImGuiCond.ImGuiCond_Always);
            }
            bool open = true;
            ImGui.Begin("Canvas drag test", ref open, (int)ImGuiWindowFlags.ImGuiWindowFlags_NoSavedSettings);
            ImVec2 position = ImGui.GetWindowPos();
            if (child) ImGui.BeginChild("##canvas-panel", Point(140, 90));
            EditorWindow.DrawInteractiveCanvasImage("##canvas", Point(100, 60), 0);
            var state = (position, ImGui.GetItemRectMin(), ImGui.IsItemActive() != 0);
            if (child) ImGui.EndChild();
            ImGui.End();
            ImGui.EndFrame();
            return state;
        }
    }

    [Test]
    public void RuntimeRatesUseIntervalDeltasAndNormalizeProcessCpuByProcessorCount()
    {
        var before = new EditorRuntimePerformance.Counters(TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(20), 1_048_576);
        var after = new EditorRuntimePerformance.Counters(TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(26), 5_242_880);
        var rates = EditorRuntimePerformance.CalculateRates(before, after, TimeSpan.FromSeconds(2), processors: 4);
        Assert.That(rates.CpuPercent, Is.EqualTo(25));
        Assert.That(rates.GcPauseMilliseconds, Is.EqualTo(6));
        Assert.That(rates.AllocatedMiBPerSecond, Is.EqualTo(2));
    }

    [Test, Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public void EditorGpuTimerReturnsReadyFrameSamplesAndSuspends()
    {
        bool checkThread = GLFWProvider.CheckForMainThread;
        GLFWProvider.CheckForMainThread = false;
        try
        {
            using var window = new NativeWindow(new NativeWindowSettings
            {
                ClientSize = new(128, 48), StartVisible = false, StartFocused = false,
                APIVersion = new Version(4, 1), Profile = ContextProfile.Core,
            });
            window.MakeCurrent();
            using var timer = new EditorGpuTiming();
            Assert.That(SpinWait.SpinUntil(() =>
            {
                timer.BeginFrame();
                if (timer.IsSupported == false) Assert.Ignore("GPU timestamp queries are unavailable.");
                GL.Clear(ClearBufferMask.ColorBufferBit);
                timer.EndFrame();
                GL.Flush();
                return timer.Milliseconds.HasValue;
            }, TimeSpan.FromSeconds(3)), Is.True);
            Assert.That(timer.RendererName, Is.Not.Empty);
            Assert.That(timer.Milliseconds, Is.GreaterThanOrEqualTo(0d));
            timer.Suspend();
            Assert.That(timer.Milliseconds, Is.Null);
            Assert.That(GL.GetError(), Is.EqualTo(ErrorCode.NoError));
        }
        finally { GLFWProvider.CheckForMainThread = checkThread; }
    }

    [Test]
    public void AntennaTargetsTheVisiblePartWhenTileCenterIsOffscreen()
    {
        Assert.That(FloorAntennaLayout.TryLocate([new(-40, 40), new(10, 40), new(10, 60), new(-40, 60)],
            new(100, 100), out var target, out float top), Is.True);
        Assert.That(target.X, Is.EqualTo(5));
        Assert.That(target.Y, Is.EqualTo(50));
        Assert.That(top, Is.EqualTo(40));
    }

    [Test]
    public void AntennaSkipsOffscreenOutlineEvenWhenItsBoundsOverlapTheViewport()
    {
        Assert.That(FloorAntennaLayout.TryLocate([new(-10, 2), new(2, -10), new(-10, -10)],
            new(100, 100), out _, out _), Is.False);
    }

    [Test]
    public void DecorationLabelsUseFreeRowsOrYieldWhenTheViewportIsFull()
    {
        var layout = new AntennaLabelLayout();
        layout.Reset(100, 60, 20);
        layout.Reserve(0, 17, 60, 12);

        Assert.That(layout.TryPlace(0, 0, 60, out _, out float below), Is.True);
        Assert.That(below, Is.EqualTo(40));
        Assert.That(layout.TryPlace(5, 0, 41, out _, out _), Is.False);
        Assert.That(layout.TryPlace(65, 0, 30, out float unchanged, out float alongside), Is.True);
        Assert.That((unchanged, alongside), Is.EqualTo((65f, 0f)));

        layout.Reset(120, 20, 20);
        Assert.That(layout.TryPlace(48, 0, 24, out _, out _), Is.True);
        Assert.That(layout.TryPlace(58, 0, 24, out float right, out float first), Is.True);
        Assert.That((right, first), Is.EqualTo((72f, 0f)));
        Assert.That(layout.TryPlace(42, 0, 24, out float left, out float second), Is.True);
        Assert.That((left, second), Is.EqualTo((24f, 0f)));
    }

    [Test, Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public async Task UiShaderDistinguishesGlyphsAndSolidsWithoutChangingSceneTextures()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mods-").AsScope();
        await using var host = new ModHost(UiHost.Editor, root.Path);
        string folder = Path.Combine(root.Path, "fixture");
        ZipFile.ExtractToDirectory(ModSettingsTests.CreatePackage(root.Path), folder);
        var owner = new ModActivation(host, ModPackage.Read(folder, development: false), folder);
        try
        {
            IModContext context = owner.Scope;
            var registry = context.GetRequiredService<IUiShaderRegistry>();
            using var hook = registry.Register(new(owner.Scope.Id + "/tint", UiHost.Editor), """
                vec4 modUiEffect(vec2 uv, vec4 original) {
                    if ((_ModParams.x != 0.0) != _ModIsText) return original;
                    return vec4(1.0, 0.0, 0.0, original.a);
                }
                """);
            DrawAndCompare(owner.Scope.Registrations.OfType<ModRegistration<EditorUiShader>>().Single());
            Assert.That(host.Notices.Select(notice => notice.Message), Is.Empty);
        }
        finally { await owner.StopAsync(); }
    }

    private static unsafe void DrawAndCompare(ModRegistration<EditorUiShader> shader)
    {
        bool checkThread = GLFWProvider.CheckForMainThread;
        GLFWProvider.CheckForMainThread = false;
        try
        {
            using var window = new NativeWindow(new NativeWindowSettings
            {
                ClientSize = new(128, 48), StartVisible = false, StartFocused = false,
                APIVersion = new Version(4, 1), Profile = ContextProfile.Core,
            });
            window.MakeCurrent();
            GL.Disable(EnableCap.Dither);
            var context = ImGui.CreateContext();
            try
            {
                Assert.That(ImGui_ImplOpenGL3.Init("#version 330"), Is.Not.Zero);
                using var renderer = new EditorUiShaderRenderer();
                int texture = GL.GenTexture();
                try
                {
                    GL.BindTexture(TextureTarget.Texture2D, texture);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
                    uint texel = 0xff4268dd;
                    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 1, 1, 0,
                        PixelFormat.Rgba, PixelType.UnsignedByte, (nint)(&texel));
                    var baseline = Snapshot(null);
                    var uiOnly = Snapshot([shader]);
                    var textOnly = Snapshot([new(shader.Owner, shader.Descriptor,
                        shader.Value with { Parameters = () => new(1, 0, 0, 0) })]);
                    Assert.That(Pixel(uiOnly, 12, 12), Is.Not.EqualTo(Pixel(baseline, 12, 12)));
                    Assert.That(Pixel(uiOnly, 58, 12), Is.EqualTo(Pixel(baseline, 58, 12)));
                    Assert.That(Pixel(uiOnly, 106, 12), Is.Not.EqualTo(Pixel(baseline, 106, 12)));
                    Assert.That(uiOnly[(4 * 128)..(24 * 128)], Is.EqualTo(baseline[(4 * 128)..(24 * 128)]),
                        "Tinting solids must preserve glyphs.");
                    Assert.That(textOnly[(24 * 128)..], Is.EqualTo(baseline[(24 * 128)..]),
                        "Tinting glyphs must preserve solid UI, rounded anti-aliased corners, lines, and the scene image.");
                    Assert.That(Enumerable.Range(4 * 128, 20 * 128).Any(i =>
                        baseline[i] == uint.MaxValue && textOnly[i] != baseline[i]), Is.True);
                    Assert.That(Snapshot(null), Is.EqualTo(baseline), "Disabling the hook should restore native rendering.");
                }
                finally
                {
                    GL.DeleteTexture(texture);
                    ImGui_ImplOpenGL3.Shutdown();
                }

                uint[] Snapshot(IReadOnlyList<ModRegistration<EditorUiShader>>? entries)
                {
                    ImGui.GetIO()->DisplaySize = Point(128, 48);
                    ImGui_ImplOpenGL3.NewFrame();
                    ImGui.NewFrame();
                    var draw = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
                    ImDrawList.AddRectFilled(draw, Point(4, 4), Point(24, 20), 0xffaaaaaa, 5f);
                    ImDrawList.AddImage(draw, new() { _TexID = (uint)texture }, Point(48, 4), Point(72, 20),
                        Point(0, 0), Point(1, 1), uint.MaxValue);
                    ImDrawList.AddRectFilled(draw, Point(96, 4), Point(120, 20), 0xffaaaaaa);
                    ImDrawList.AddLine(draw, Point(8, 21), Point(98, 22), uint.MaxValue, 1f);
                    ImDrawList.AddText(draw, Point(4, 24), uint.MaxValue, "MMMMMMMM");
                    ImGui.Render();
                    GL.ClearColor(0, 0, 0, 1);
                    GL.Clear(ClearBufferMask.ColorBufferBit);
                    renderer.Render(ImGui.GetDrawData(), entries);
                    var pixels = new uint[128 * 48];
                    GL.ReadPixels(0, 0, 128, 48, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
                    return pixels;
                }
            }
            finally { ImGui.DestroyContext(context); }
        }
        finally { GLFWProvider.CheckForMainThread = checkThread; }
    }

    private static ImVec2 Point(float x, float y) => new() { x = x, y = y };
    private static uint Pixel(uint[] pixels, int x, int y) => pixels[(47 - y) * 128 + x];
}
