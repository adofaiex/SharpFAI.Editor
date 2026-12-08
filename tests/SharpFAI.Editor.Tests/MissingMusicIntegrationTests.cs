using System.Globalization;
using System.Reflection;
using ImGui4NET;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Remote;
using SharpFAI.ModApi;
using SharpFAI.Player;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace SharpFAI.Editor.Tests;

public sealed class MissingMusicIntegrationTests
{
    [TestCase(1100, 720), TestCase(430, 760), Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public unsafe void MissingMusicListsCandidatesRequiresSelectionAndUpdatesTheLiveAudio(int width, int height)
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-missing-music-ui-").AsScope();
        string? previousData = Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY");
        string? previousSettings = Environment.GetEnvironmentVariable("SHARPFAI_SETTINGS_FILE");
        bool checkThread = GLFWProvider.CheckForMainThread;
        var language = L.Language;
        var previousOpener = ApplicationFileDialogs.Opener;
        EditorWindow? window = null;
        bool loaded = false;
        try
        {
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", Path.Combine(root.Path, "profile"));
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", null);
            GLFWProvider.CheckForMainThread = false;
            L.Language = CultureInfo.GetCultureInfo("zh-Hans");
            PlaybackAudio.Configure(typeof(EditorWindow).Assembly, true);
            string chart = Path.Combine(root.Path, "level.adofai");
            string music = Path.Combine(root.Path, "Hello##音乐.wav");
            using (var writer = new BinaryWriter(File.Create(music)))
            {
                writer.Write("RIFF"u8); writer.Write(36 + 48000 * 2);
                writer.Write("WAVEfmt "u8); writer.Write(16);
                writer.Write((ushort)1); writer.Write((ushort)1); writer.Write(48000);
                writer.Write(96000); writer.Write((ushort)2); writer.Write((ushort)16);
                writer.Write("data"u8); writer.Write(48000 * 2); writer.Write(new byte[48000 * 2]);
            }
            var document = new EditorDocument();
            document.InsertTiles(0, [0, 90, 180]);
            document.Set(document.Settings, "songFilename", "missing.wav");
            document.Save(chart);
            window = new(new NativeWindowSettings
            {
                ClientSize = new(width, height), StartVisible = false, StartFocused = false,
                APIVersion = new Version(4, 1), Profile = ContextProfile.Core,
            }, new EditorCatalog(null), document, "zh-Hans") { DisableMods = true };
            window.MakeCurrent();
            Call("OnLoad");
            loaded = true;
            Wait(() => PopupOpen() && Get<string[]>("_missingMusicCandidates").Length == 1);
            Assert.That(document.Modified, Is.False, "Searching must not change the chart or pick a song automatically.");
            Assert.That(Get<int>("_selectedMissingMusic"), Is.EqualTo(-1));
            SaveScreenshot();

            // Select the actual candidate row with pointer input, including a literal ## filename.
            var popup = ImGui.FindWindowByName("###missing-music");
            var list = (ImGuiWindow*)popup->DC.ChildWindows[0];
            Assert.That(list == null, Is.False);
            Click(list->DC.CursorStartPos.x + 70, list->DC.CursorStartPos.y + 15);
            Assert.That(Get<int>("_selectedMissingMusic"), Is.EqualTo(0));
            float buttonY = list->Pos.y + list->Size.y + ImGui.GetStyle()->ItemSpacing.y * 2 + ImGui.GetFrameHeight() * .5f;
            Click(popup->DC.CursorStartPos.x + ImGui.CalcTextSize(L.T("MissingMusicUseSelected")).x * .5f + 8, buttonY);
            Wait(() => document.Settings.Value<string>("songFilename") == Path.GetFileName(music) &&
                Get<LevelRenderer>("_playback").AudioSources.Music is not null && Get<bool>("HasCurrentPlayback") && !PopupOpen());
            Assert.That(PopupOpen(), Is.False);
            Assert.That(document.Modified, Is.True);

            // Clearing the declaration deliberately removes music and never opens a recovery prompt.
            document.Set(document.Settings, "songFilename", "  ");
            Wait(() => Get<bool>("HasCurrentPlayback") && Get<LevelRenderer>("_playback").AudioSources.Music is null);
            for (int i = 0; i < 6; i++) Frame();
            Assert.That(PopupOpen(), Is.False);

            document.Set(document.Settings, "songFilename", "missing-again.wav");
            Wait(PopupOpen);
            SendEscape();
            for (int i = 0; i < 6; i++) Frame();
            Assert.That(PopupOpen(), Is.False, "Cancelling must not reopen the same prompt.");

            document.Set(document.Settings, "songFilename", "browse-missing.wav");
            Wait(PopupOpen);
            Action<string?>? completePicker = null;
            ApplicationFileDialogs.Opener = (_, completed, _) => { completePicker = completed; return true; };
            object reference = typeof(EditorWindow).GetField("_missingMusicReference", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(window)!;
            Call("ChooseMissingMusic", reference);
            Assert.That(completePicker, Is.Not.Null);
            SendEscape();
            Assert.That(PopupOpen(), Is.True, "Escape belongs to the open Android picker, not its parent prompt.");
            completePicker!(null);
            Assert.That(document.Settings.Value<string>("songFilename"), Is.EqualTo("browse-missing.wav"));
            Call("ChooseMissingMusic", reference);
            // A delayed Android picker must not overwrite an edited or switched chart reference.
            document.Set(document.Settings, "songFilename", "");
            completePicker!(music);
            Wait(() => Get<bool>("HasCurrentPlayback") && !PopupOpen());
            Assert.That(document.Settings.Value<string>("songFilename"), Is.Empty);
            Assert.That(PopupOpen(), Is.False);
        }
        finally
        {
            if (loaded) Call("OnUnload");
            window?.Dispose();
            ApplicationFileDialogs.Opener = previousOpener;
            GLFWProvider.CheckForMainThread = checkThread;
            Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", previousData);
            Environment.SetEnvironmentVariable("SHARPFAI_SETTINGS_FILE", previousSettings);
            L.Language = language;
        }

        object? Call(string name, params object[] args) => typeof(EditorWindow)
            .GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, args);
        T Get<T>(string name) => (T)(typeof(EditorWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(window)
            ?? typeof(EditorWindow).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window))!;
        void Frame() => Call("OnRenderFrame", new FrameEventArgs(1d / 60));
        bool PopupOpen()
        {
            var popup = ImGui.FindWindowByName("###missing-music");
            return popup != null && popup->Active != 0;
        }
        void Wait(Func<bool> ready)
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            do { Frame(); if (ready()) return; Thread.Sleep(5); } while (DateTime.UtcNow < deadline);
            Assert.Fail("The music recovery UI did not reach the requested state.");
        }
        void Click(float x, float y)
        {
            using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
            foreach (var input in new[]
                { new EditorWindowInput(EditorWindowInputKind.Move, X: x / window!.ClientSize.X, Y: y / window.ClientSize.Y),
                    new(EditorWindowInputKind.Button, X: x / window.ClientSize.X, Y: y / window.ClientSize.Y, Down: true),
                    new(EditorWindowInputKind.Button, X: x / window.ClientSize.X, Y: y / window.ClientSize.Y, Down: false) })
            {
                stream.SendInputAsync(input, default).AsTask().GetAwaiter().GetResult();
                Frame();
            }
        }
        void SendEscape()
        {
            using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
            foreach (bool down in new[] { true, false })
            {
                stream.SendInputAsync(new(EditorWindowInputKind.Key, KeyCode: "Escape", Down: down), default)
                    .AsTask().GetAwaiter().GetResult();
                Frame();
            }
        }
        void SaveScreenshot()
        {
            using var stream = Get<EditorWindowStream>("_windowStream").TryOpen()!;
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var capture = stream.CaptureAsync(cancel.Token).AsTask();
            Frame();
            var frame = capture.GetAwaiter().GetResult();
            using var image = Image.LoadPixelData<Rgba32>(frame.Data, frame.Width, frame.Height);
            string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"missing-music-dialog-{width}.png");
            image.SaveAsPng(path);
            TestContext.AddTestAttachment(path);
        }
    }
}
