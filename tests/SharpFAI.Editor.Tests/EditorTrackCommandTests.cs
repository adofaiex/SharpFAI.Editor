using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Storage;

namespace SharpFAI.Editor.Tests;

public sealed class EditorTrackCommandTests
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Set(EditorWindow editor, string field, object? value) =>
        typeof(EditorWindow).GetField(field, Fields)!.SetValue(editor, value);
    private static object? Get(EditorWindow editor, string field) => typeof(EditorWindow).GetField(field, Fields)!.GetValue(editor);
    private static void Call(EditorWindow editor, string method, params object?[] arguments) =>
        typeof(EditorWindow).GetMethod(method, Fields)!.Invoke(editor, arguments);

    [Test]
    public void EditCommandsOperateOnlyOnTheActiveBranch()
    {
        var main = EditorDocument.FromRoot(null, BranchCompositionTests.MainChart());
        var branch = EditorDocument.CreateBranchDocument(null, BranchCompositionTests.Branch("branch", 1, [0, 90, 45]).Source);
        Assert.That(branch.Add(new JObject { ["floor"] = 2, ["eventType"] = "SetSpeed", ["beatsPerMinute"] = 180 }, false), Is.True);
        var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
        Set(editor, "_document", main);
        Set(editor, "_hasFloorSelection", true);
        Set(editor, "_floor", 1);
        Set(editor, "_branchEditor", branch);
        Set(editor, "_branchFloor", 2);
        Set(editor, "_branchHasFloorSelection", true);
        Set(editor, "_showBranchCanvas", true);
        Set(editor, "_catalog", new EditorCatalog(null));
        var pane = typeof(EditorWindow).GetField("_activeCanvasPane", Fields)!;
        pane.SetValue(editor, Enum.Parse(pane.FieldType, "Branch"));
        var command = typeof(EditorWindow).GetNestedType("TrackEditCommand", BindingFlags.NonPublic)!;
        void Edit(string name) => Call(editor, "ExecuteTrackEdit", Enum.Parse(command, name));

        Edit("Copy");
        Assert.That(((EditorDocument.TileClipboard)Get(editor, "_tileClipboard")!).SourceFirst, Is.EqualTo(2));
        Edit("Cut");
        Assert.That(branch.LastFloor, Is.EqualTo(2));
        Edit("Undo");
        Assert.That(branch.LastFloor, Is.EqualTo(3));
        Edit("Redo");
        Assert.That(branch.LastFloor, Is.EqualTo(2));
        Edit("Paste");
        Assert.That(branch.Events(1).Single().Value<int>("beatsPerMinute"), Is.EqualTo(180));
        Edit("Delete");
        Assert.Multiple(() =>
        {
            Assert.That(branch.LastFloor, Is.EqualTo(1));
            Assert.That(main.LastFloor, Is.EqualTo(4));
            Assert.That(main.Modified, Is.False);
        });
    }

    [TestCase("saved")]
    [TestCase("cancelled")]
    [TestCase("failed")]
    [TestCase("picker-unavailable")]
    public void ConfirmationWithAnAsyncSavePickerOnlyContinuesAfterSuccessfulWrite(string outcome)
    {
        using var folder = new TemporaryFolder();
        var editor = (EditorWindow)RuntimeHelpers.GetUninitializedObject(typeof(EditorWindow));
        var document = EditorDocument.FromRoot(null, BranchCompositionTests.MainChart());
        document.Set(document.Settings, "song", "Unsaved chart");
        Set(editor, "_document", document);
        Set(editor, "_recentChart", new LastOpenedChart(Path.Combine(folder.Path, "last-chart.txt")));
        string path = Path.Combine(folder.Path, "written.adofai");
        int continued = 0;
        Call(editor, "Confirm", (Action)(() =>
        {
            Assert.That(File.Exists(path), Is.True, "The file must be present before continuing");
            continued++;
        }));

        Action<string?>? answer = null;
        bool Pick(string? _, Action<string?> callback, bool overwrite)
        {
            if (outcome == "picker-unavailable") return false;
            answer = callback;
            return true;
        }
        Call(editor, "SaveWithPathPicker", (Func<string?, Action<string?>, bool, bool>)Pick,
            (Action<bool>)(saved => Call(editor, "FinishConfirmation", saved)));
        Assert.That(continued, Is.Zero);
        Assert.That(document.Modified, Is.True);
        Assert.That(File.Exists(path), Is.False);
        if (answer is not null)
        {
            Assert.That(Get(editor, "_pending"), Is.Not.Null);
            Call(editor, "Confirm", (Action)(() => Assert.Fail("The in-progress confirmation was replaced")));
            answer(outcome switch
            {
                "saved" => path,
                "failed" => Path.Combine(folder.Path, "missing", "cannot-write.adofai"),
                _ => null,
            });
        }
        bool saved = outcome == "saved";
        Assert.Multiple(() =>
        {
            Assert.That(continued, Is.EqualTo(saved ? 1 : 0));
            Assert.That(document.Modified, Is.EqualTo(!saved));
            Assert.That(Get(editor, "_pending"), Is.Null);
            Assert.That(File.Exists(path), Is.EqualTo(saved));
            if (outcome == "failed") Assert.That(Get(editor, "_error"), Is.Not.Null);
        });
    }

    private sealed class TemporaryFolder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("sharpfai-confirmation-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
