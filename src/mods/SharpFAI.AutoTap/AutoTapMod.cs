using SharpFAI.ModApi;

namespace SharpFAI.AutoTap;

public sealed class AutoTapMod : ISharpFaiMod
{
    private IDisposable? _registration;

    public ValueTask ActivateAsync(IModContext context, CancellationToken cancellationToken)
    {
        _registration = context.GetRequiredService<IManualInputRegistry>()
            .Register(new(context.Id + "/notes", UiHost.Editor), QueueNotes);
        return ValueTask.CompletedTask;
    }

    private static void QueueNotes(ManualInputFrame frame)
    {
        int? held = frame.HeldKey;
        foreach (var note in frame.Notes)
        {
            int taps = note.Taps;
            if (held is int previous)
            {
                frame.Push(note.Time, previous, false);
                held = null;
                // Releasing a hold hits its destination, except when another hold begins.
                if (!note.Hold) taps--;
            }
            for (int i = 0; i < taps; i++)
            {
                int key = 1 + ((note.Floor + i) & 1);
                frame.Push(note.Time, key, true);
                if (note.Hold && i == taps - 1) held = key;
                else frame.Push(note.Time, key, false);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _registration?.Dispose();
        return ValueTask.CompletedTask;
    }
}
