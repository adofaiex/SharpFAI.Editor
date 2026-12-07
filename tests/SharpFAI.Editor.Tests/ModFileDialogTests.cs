using NUnit.Framework;
using SharpFAI.Editor.Mods;
using SharpFAI.ModApi;
using SharpFAI.Player;
using SharpFAI.Player.ModSupport;

namespace SharpFAI.Editor.Tests;

[NonParallelizable]
public sealed class ModFileDialogTests
{
    [TestCase(false), TestCase(true)]
    public async Task ModFileRequestsAwaitThePickerAndRespectCancellation(bool cancel)
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mod-file-").AsScope();
        var host = new ModHost(UiHost.Editor, root.Path);
        var ui = new ModUi(host, () => new(null, new(PlaybackMode.Edit, 0, 0, 0, false)), _ => { }, (_, _) => false);
        var previous = ApplicationFileDialogs.Opener;
        try
        {
            Action<string?>? complete = null;
            CancellationToken pickerToken = default;
            ApplicationFileDialogs.Opener = (request, callback, token) =>
            {
                Assert.That(request.Extensions, Is.EqualTo(new[] { "png", "jpg" }));
                complete = callback;
                pickerToken = token;
                return true;
            };
            using var cancellation = new CancellationTokenSource();
            Task<string?> result = ui.OpenFileAsync("Image", "png, jpg", cancellation.Token).AsTask();
            ui.Tick(new(default, default, 1, false, false), false);
            Assert.That(complete, Is.Not.Null);
            Assert.That(result.IsCompleted, Is.False, "The UI thread must remain free while the picker is open.");
            if (cancel)
            {
                cancellation.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () => await result);
                Assert.That(pickerToken.IsCancellationRequested, Is.True);
                complete!("late.png");
            }
            else
            {
                complete!("selected.png");
                Assert.That(await result.WaitAsync(TimeSpan.FromSeconds(3)), Is.EqualTo("selected.png"));
            }
        }
        finally
        {
            ui.Shutdown();
            ApplicationFileDialogs.Opener = previous;
        }
    }

    [Test]
    public async Task ShutdownCancelsAnUnansweredModFileRequest()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-mod-file-").AsScope();
        var host = new ModHost(UiHost.Editor, root.Path);
        var ui = new ModUi(host, () => new(null, new(PlaybackMode.Edit, 0, 0, 0, false)), _ => { }, (_, _) => false);
        var previous = ApplicationFileDialogs.Opener;
        try
        {
            ApplicationFileDialogs.Opener = (_, _, _) => true;
            Task<string?> result = ui.OpenFileAsync("Image", "png", default).AsTask();
            ui.Tick(new(default, default, 1, false, false), false);
            ui.Shutdown();
            try { await result.WaitAsync(TimeSpan.FromSeconds(3)); Assert.Fail("Shutdown must cancel the pending dialog."); }
            catch (OperationCanceledException) { }
        }
        finally { ApplicationFileDialogs.Opener = previous; }
    }
}
