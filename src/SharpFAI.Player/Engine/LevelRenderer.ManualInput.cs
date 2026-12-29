using System.Runtime.InteropServices;
using SharpFAI.ModApi;

namespace SharpFAI.Player.Engine;

public sealed partial class LevelRenderer
{
    private readonly List<ManualNote> _dueNotes = [];
    private readonly List<ManualKeyEvent> _modKeys = [];
    private string? _inputProvider;

    private void QueueManualModInput(double until, double frameStart)
    {
        if (_manualTrack is not { } track || ModTarget != UiHost.Editor || _offlineSubSample) return;
        var provider = Mods?.Entries<ManualInputProvider>(ModTarget).FirstOrDefault(p => p.IsRegistered);
        if (_inputProvider != provider?.Descriptor.Id)
        {
            if (_inputProvider != null) PlayInput.ReleaseModKeys(frameStart);
            _inputProvider = provider?.Descriptor.Id;
        }
        if (provider == null || PlaySession.TargetFloor < 0 || until <= PlaySession.Time) return;

        // Start from the live session on every tick. Seeking, retrying and changing pitch
        // therefore need no independent mod timer or scheduled events to cancel.
        _dueNotes.Clear();
        int previous = PlaySession.CurrentFloor;
        for (int floor = previous + 1; floor <= track.LastFloor && track.Entry(floor) <= until; floor++)
        {
            int landing = track.PlayableFloor(floor);
            bool automatic = track.IsFreeRoam(floor) || track.RulesAt(floor).Auto ||
                track.IsHold(previous) && (track.RulesAt(previous).Auto ||
                    previous == PlaySession.CurrentFloor && PlaySession.GetResult(previous) == null);
            int taps = automatic ? 0 : track.Taps(floor);
            if (floor == PlaySession.TargetFloor) taps = Math.Max(0, taps - PlaySession.TapsOnTarget);
            _dueNotes.Add(new(floor, Math.Max(PlaySession.Time, track.Entry(floor)), taps, track.IsHold(landing)));
            previous = floor = landing;
        }
        if (_dueNotes.Count == 0) return;
        using var lease = provider.Acquire();
        if (lease == null) return;
        _modKeys.Clear();
        int? held = PlaySession.HoldKey is < 0 ? -PlaySession.HoldKey : null;
        try
        {
            provider.Value(new(CollectionsMarshal.AsSpan(_dueNotes), held, _modKeys));
        }
        catch (Exception error)
        {
            provider.Report(error);
            PlayInput.ReleaseModKeys(frameStart);
            return;
        }
        PlayInput.MergeModKeys(CollectionsMarshal.AsSpan(_modKeys), PlaySession.Time, until, frameStart, _lastFrameTime);
    }
}
