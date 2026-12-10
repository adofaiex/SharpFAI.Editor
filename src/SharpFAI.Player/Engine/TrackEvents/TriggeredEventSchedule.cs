using SharpFAI.Player.Engine.Events;

namespace SharpFAI.Player.Engine;

internal sealed class TriggeredEventSchedule<T>(ScheduledEvent<T>[] authored) where T : TimedEvent
{
    private ScheduledEvent<T>[]? _automatic;
    private List<ScheduledEvent<T>>? _triggered;

    internal ScheduledEvent<T>[] Authored { get; } = authored;
    internal IReadOnlyList<ScheduledEvent<T>> Active =>
        _triggered is { } triggered ? triggered : _automatic ?? Authored;
    internal bool HasBindings => _automatic is not null;
    internal int Revision { get; private set; }
    internal event Action<int, double>? Changed;

    internal void SetAutomatic(ScheduledEvent<T>[]? automatic)
    {
        if (_automatic is null && automatic is null && _triggered is null)
            return;
        _automatic = automatic;
        _triggered = null;
        Invalidate(0, double.NegativeInfinity);
    }

    internal void Insert(ScheduledEvent<T> entry)
    {
        var active = _triggered ??= new List<ScheduledEvent<T>>(_automatic ?? Authored);
        int low = 0, high = active.Count;
        while (low < high)
        {
            int middle = (low + high) >> 1;
            if (active[middle].Timing.Start <= entry.Timing.Start)
                low = middle + 1;
            else
                high = middle;
        }
        active.Insert(low, entry);
        Invalidate(low, entry.Timing.Start);
    }

    internal void Reset()
    {
        if (_triggered is null)
            return;
        _triggered = null;
        Invalidate(0, double.NegativeInfinity);
    }

    private void Invalidate(int firstChanged, double time)
    {
        Revision++;
        Changed?.Invoke(firstChanged, time);
    }
}

// Each state includes the changes from the preceding events. A triggered insertion only
// invalidates the suffix, and seeking backwards can reuse the already folded prefix.
internal sealed class EventStateHistory<TEvent, TState> where TEvent : TimedEvent
{
    private readonly TriggeredEventSchedule<TEvent> _schedule;
    private readonly TState _initial;
    private readonly Func<TState, ScheduledEvent<TEvent>, TState> _apply;
    private readonly List<TState> _states = [];

    internal EventStateHistory(TriggeredEventSchedule<TEvent> schedule, TState initial,
        Func<TState, ScheduledEvent<TEvent>, TState> apply)
    {
        (_schedule, _initial, _apply) = (schedule, initial, apply);
        schedule.Changed += (first, _) =>
        {
            if (first < _states.Count) _states.RemoveRange(first, _states.Count - first);
        };
    }

    internal TState At(double time)
    {
        var active = _schedule.Active;
        int lo = 0, hi = active.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (active[mid].Timing.Start <= time) lo = mid + 1; else hi = mid;
        }
        for (int i = _states.Count; i < lo; i++)
            _states.Add(_apply(i == 0 ? _initial : _states[i - 1], active[i]));
        return lo == 0 ? _initial : _states[lo - 1];
    }
}
