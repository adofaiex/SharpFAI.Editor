using System.Collections;
using System.Reflection;
using ImGui4NET;
using NUnit.Framework;
using SharpFAI.Editor.Android.Platform;
using SharpFAI.Editor.Android.Ui;
using SharpFAI.Player;

namespace SharpFAI.Editor.Tests;

[NonParallelizable]
public sealed class AndroidFileDialogTests
{
    private nint _context;
    private DirectoryInfo _directory = null!;
    private Func<FileDialogRequest, Action<string?>, CancellationToken, bool>? _opener;
    private Action? _drawOverlay;

    [SetUp]
    public unsafe void SetUp()
    {
        _directory = Directory.CreateTempSubdirectory("sharpfai-file-dialog-");
        _context = (nint)ImGui.CreateContext();
        var io = ImGui.GetIO();
        io->IniFilename = null;
        io->DisplaySize = Point(2400, 1080);
        io->DeltaTime = 1f / 60;
        io->BackendFlags |= (int)ImGuiBackendFlags.ImGuiBackendFlags_RendererHasTextures;
        io->ConfigFlags |= (int)ImGuiConfigFlags.ImGuiConfigFlags_IsTouchScreen;
        ImGui.NewFrame();
        io->FontDefault = ImGui.GetFont();
        ImGui.EndFrame();
        _opener = ApplicationFileDialogs.Opener;
        _drawOverlay = ApplicationFileDialogs.DrawOverlay;
    }

    [TearDown]
    public unsafe void TearDown()
    {
        ApplicationFileDialogs.Opener = _opener;
        ApplicationFileDialogs.DrawOverlay = _drawOverlay;
        ImGui.DestroyContext((ImGuiContext*)_context);
        _directory.Delete(recursive: true);
    }

    [TestCase("sharpfaimod", "mod.sharpfaimod", "UPPER.SHARPFAIMOD")]
    [TestCase("json", "manifest.json", "UPPER.JSON")]
    [TestCase("png", "image.png", "UPPER.PNG")]
    [TestCase("ogg", "music.ogg", "UPPER.OGG")]
    [TestCase("mp4", "movie.mp4", "UPPER.MP4")]
    public void PickerFiltersEachFileKindAndAlwaysKeepsFolders(string extension, string first, string second)
    {
        File.WriteAllText(Path.Combine(_directory.FullName, first), "first");
        File.WriteAllText(Path.Combine(_directory.FullName, second), "second");
        File.WriteAllText(Path.Combine(_directory.FullName, "unrelated.txt"), "other");
        Directory.CreateDirectory(Path.Combine(_directory.FullName, "folder"));
        var picker = CreatePicker();
        picker.TryOpen(new("Select file", [extension]), _ => { });
        Frame(picker);
        Assert.That(Entries(picker), Is.EquivalentTo(new[] { first, second, "folder" }));
        picker.Cancel();
        Frame(picker);
        Assert.That(picker.IsOpen, Is.False);
    }

    [Test]
    public void AllFilesOptionDoesNotAffectOtherRequests()
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "image.png"), "image");
        File.WriteAllText(Path.Combine(_directory.FullName, "other.txt"), "other");
        var picker = CreatePicker();
        picker.TryOpen(new("Image", ["png"], IncludeAllFiles: true), _ => { });
        Frame(picker);
        Set(picker, "_allFiles", true);
        Invoke(picker, "Refresh");
        Assert.That(Entries(picker), Has.Length.EqualTo(2));
        picker.Cancel();
        Frame(picker);
        picker.TryOpen(new("Mod", ["sharpfaimod"]), _ => { });
        Frame(picker);
        Assert.That(Entries(picker), Is.Empty);
    }

    [TestCase(960, 540, 1f), TestCase(2400, 1080, 3f)]
    public unsafe void PickerFitsTheViewportAndLeavesTheFooterOutsideTheFileList(int width, int height, float density)
    {
        ImGui.GetIO()->DisplaySize = Point(width, height);
        var picker = CreatePicker(density);
        picker.TryOpen(new("Save report", ["csv"], Save: true, SuggestedName: "report.csv"), _ => { });
        for (int i = 0; i < 3; i++) Frame(picker, fontSize: 13 * density);
        var window = ImGui.FindWindowByName("Save report###sharpfai-file-dialog");
        Assert.That(window == null, Is.False);
        Assert.Multiple(() =>
        {
            Assert.That(window->Size.x, Is.EqualTo(width * .94f).Within(1));
            Assert.That(window->Size.y, Is.EqualTo(height * .92f).Within(1));
            Assert.That(window->Pos.x, Is.GreaterThanOrEqualTo(0));
            Assert.That(window->Pos.y, Is.GreaterThanOrEqualTo(0));
            Assert.That(window->Pos.x + window->Size.x, Is.LessThanOrEqualTo(width));
            Assert.That(window->Pos.y + window->Size.y, Is.LessThanOrEqualTo(height));
            Assert.That(window->ScrollMax.y, Is.Zero, "The footer must stay outside the scrolling file list.");
        });
    }

    [Test]
    public void SaveUsesTheRequestedExtensionAndConfirmsOverwriteWithoutWritingTheFile()
    {
        string existing = Path.Combine(_directory.FullName, "report.csv");
        File.WriteAllText(existing, "keep");
        string? selected = null;
        var picker = CreatePicker();
        picker.TryOpen(new("Save report", ["csv"], Save: true, SuggestedName: "report"), path => selected = path);
        Frame(picker);
        Invoke(picker, "Accept");
        Assert.That(Get<bool>(picker, "_confirmOverwrite"), Is.True);
        Assert.That(selected, Is.Null);
        Invoke(picker, "CompleteSave", true);
        Frame(picker);
        Assert.That(selected, Is.EqualTo(existing));
        Assert.That(File.ReadAllText(existing), Is.EqualTo("keep"));
    }

    [Test]
    public void ExportCannotOverwriteAndCancellationAdvancesTheQueue()
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "branch.adofai"), "keep");
        var results = new List<string?>();
        var picker = CreatePicker();
        picker.TryOpen(new("Export branch", ["adofai"], Save: true, SuggestedName: "branch.adofai",
            AllowOverwrite: false), results.Add);
        picker.TryOpen(new("Next", ["json"]), results.Add);
        Frame(picker);
        Invoke(picker, "Accept");
        Assert.That(Get<bool>(picker, "_confirmOverwrite"), Is.False);
        Assert.That(Get<string>(picker, "_error"), Is.Not.Empty);
        Assert.That(results, Is.Empty);
        picker.Cancel();
        Frame(picker);
        Frame(picker);
        Assert.That(Get<FileDialogRequest>(picker, "_request").Title, Is.EqualTo("Next"));
        picker.Cancel();
        Frame(picker);
        Assert.That(results, Is.EqualTo(new string?[] { null, null }));
        Assert.That(picker.IsOpen, Is.False);
    }

    [Test]
    public void CancelledRequestsNeverReturnASelectedFile()
    {
        var picker = CreatePicker();
        using var cancellation = new CancellationTokenSource();
        var results = new List<string?>();
        picker.TryOpen(new("Cancelled", ["json"]), results.Add, cancellation.Token);
        Frame(picker);
        cancellation.Cancel();
        Frame(picker);
        Assert.That(results, Is.EqualTo(new string?[] { null }));
        Assert.That(picker.IsOpen, Is.False);
    }

    [Test]
    public unsafe void SettingsRemainOpenWhenTheNestedPickerIsCancelled()
    {
        var picker = CreatePicker(3);
        ApplicationFileDialogs.Opener = picker.TryOpen;
        ApplicationFileDialogs.DrawOverlay = picker.Draw;
        var settings = new ApplicationSettingsWindow();
        typeof(ApplicationSettingsWindow).GetField("_page", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(settings, Enum.Parse(typeof(ApplicationSettingsWindow).GetNestedType("Page", BindingFlags.NonPublic)!, "Mods"));
        settings.Open(ApplicationSettings.EditorDefaults);
        bool requested = false;
        int completions = 0;
        for (int i = 0; i < 3; i++) DrawSettingsFrame();
        Assert.That(ImGui.GetCurrentContext()->OpenPopupStack.Size, Is.EqualTo(2));
        picker.Cancel();
        DrawSettingsFrame();
        Assert.That(completions, Is.EqualTo(1));
        Assert.That(settings.IsOpen, Is.True);
        Assert.That(ImGui.GetCurrentContext()->OpenPopupStack.Size, Is.EqualTo(1));

        void DrawSettingsFrame()
        {
            ImGui.NewFrame();
            settings.Draw(true, true, ApplicationSettings.EditorDefaults, _ => true, () =>
            {
                if (requested) return;
                requested = true;
                ApplicationFileDialogs.Show(new("Install Mod", ["sharpfaimod"]), _ => completions++);
            });
            picker.Draw(); // The root overlay must not draw the same popup a second time.
            ImGui.EndFrame();
        }
    }

    [TestCase(""), TestCase(".."), TestCase("../escape"), TestCase("folder/name"), TestCase("folder\\name")]
    public void SaveRejectsDirectoryNames(string name)
    {
        var request = new FileDialogRequest("Save", ["json"], Save: true);
        Assert.Throws<ArgumentException>(() => request.GetSavePath(_directory.FullName, name));
    }

    private ImGuiFileDialog CreatePicker(float density = 1) => new(new TestStorage(_directory.FullName), density);

    private static unsafe void Frame(ImGuiFileDialog picker, float fontSize = 13)
    {
        ImGui.NewFrame();
        ImGui.PushFont(ImGui.GetFont(), fontSize);
        picker.Draw();
        ImGui.PopFont();
        ImGui.EndFrame();
    }

    private static string[] Entries(ImGuiFileDialog picker) => ((IEnumerable)Get<object>(picker, "_entries"))
        .Cast<object>().Select(entry => (string)entry.GetType().GetProperty("Name")!.GetValue(entry)!).ToArray();
    private static T Get<T>(object target, string field) =>
        (T)target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void Set(object target, string field, object value) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static void Invoke(object target, string method, params object[] args) =>
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static ImVec2 Point(float x, float y) => new() { x = x, y = y };

    private sealed class TestStorage(string path) : IFileDialogStorage
    {
        public IReadOnlyList<StorageRoot> Roots { get; } = [new("App", path)];
        public StorageRoot DefaultRoot => Roots[0];
        public bool HasExternalStoragePermission => true;
        public void RequestExternalStoragePermission() { }
    }
}
