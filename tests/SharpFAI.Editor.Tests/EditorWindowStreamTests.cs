using NUnit.Framework;
using SharpFAI.Editor.Remote;
using SharpFAI.ModApi;

namespace SharpFAI.Editor.Tests;

public sealed class EditorWindowStreamTests
{
    [Test]
    public async Task ActiveSessionDeliversUnicodeInputAndRejectsASecondSession()
    {
        using var stream = new EditorWindowStream();
        using var session = stream.TryOpen()!;
        Assert.That(stream.TryOpen(), Is.Null);
        var input = new EditorWindowInput(EditorWindowInputKind.Text, Text: "节奏");
        await session.SendInputAsync(input, default);
        Assert.That(stream.Current!.TryRead(out var received), Is.True);
        Assert.That(received, Is.EqualTo(input));
    }

    [Test]
    public async Task WindowFrameRequestsCanBeCancelledAndDoNotSurviveDisconnect()
    {
        using var stream = new EditorWindowStream();
        using var session = stream.TryOpen()!;
        using var cancel = new CancellationTokenSource();
        var pending = session.CaptureAsync(cancel.Token).AsTask();
        await cancel.CancelAsync();
        Assert.CatchAsync<OperationCanceledException>(async () => await pending);
        var next = session.CaptureAsync(default).AsTask();
        session.Dispose();
        Assert.CatchAsync<OperationCanceledException>(async () => await next);
        using var replacement = stream.TryOpen();
        Assert.That(replacement, Is.Not.Null);
    }
}
