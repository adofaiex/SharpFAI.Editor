using OpenTK.Mathematics;
using SharpFAI.Framework;
using SharpFAI.Player.Engine.Events;
using SharpFAI.Serialization;

namespace SharpFAI.Player.Engine;

internal sealed class FreeRoamTimeline
{
    [Flags]
    internal enum Cell { Normal = 0, Removed = 1, Twirl = 2, Warning = 4 }

    internal readonly record struct Cues(int CountdownTicks, double ExtraBeats, EventEnums.HitSound OnBeat, EventEnums.HitSound OffBeat)
    {
        internal static Cues From(FreeRoamEvent e, double extraBeats) => new(
            Math.Clamp(e.Enabled<int?>("countdownTicks", e.CountdownTicks) ?? 0, 0, 12), extraBeats,
            e.Enabled("hitsoundOnBeats", e.OnBeat) ?? EventEnums.HitSound.None,
            e.Enabled("hitsoundOffBeats", e.OffBeat) ?? EventEnums.HitSound.None);
    }

    internal static readonly string[] CountdownLabels = ["GO!", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11"];

    internal sealed class Region
    {
        internal int Floor { get; }
        internal double Start { get; }
        internal double End { get; }
        internal double Beat { get; }
        internal double ExitStart { get; }
        internal bool ExitCamera { get; }
        internal int CountdownTicks { get; }
        internal bool Playing { get; set; }
        internal int Width { get; }
        internal int Height { get; }
        internal float Radius { get; }
        internal Vector2 Offset { get; }
        private readonly EventEnums.Ease _exitEase;
        private readonly Cell[] _cells;
        private readonly double _entryAngle;
        private readonly bool _clockwise;

        internal Vector2i? Current { get; private set; }
        internal Vector2 LocalPosition => Current is { } cell ? PositionOf(cell) : Vector2.Zero;
        internal bool Clockwise { get; private set; }
        private double _landedAt, _landedAngle;

        internal Region(FreeRoamEvent source, LevelRenderer.PlaybackTimeline timing, bool clockwise, Cues cues)
        {
            Floor = source.Floor;
            Start = timing.EntryTimes[Floor];
            End = timing.EntryTimes[Floor + 1];
            Beat = 60 / timing.FloorBpms[Floor];
            CountdownTicks = Floor > 0 ? cues.CountdownTicks : 0;
            Radius = timing.PlanetTrack[Floor].Radius;
            _clockwise = clockwise;
            _entryAngle = timing.SweepStart[Floor];
            if (Floor == 0) _entryAngle += Start / Beat * 180 * (clockwise ? -1 : 1);
            int[]? size = source.Enabled("size", source.Size);
            Width = Math.Clamp(size is { Length: >= 1 } ? size[0] : 4, 1, 50);
            Height = Math.Clamp(size is { Length: >= 2 } ? size[1] : 4, 1, 50);
            var offset = source.Enabled("positionOffset", source.Offset);
            Offset = new(offset is { Length: >= 1 } && float.IsFinite(offset[0]) ? offset[0] : 0,
                offset is { Length: >= 2 } && float.IsFinite(offset[1]) ? offset[1] : 0);
            int outBeats = source.Enabled<int?>("outTime", source.OutTime) ?? 4;
            ExitStart = Math.Max(Start, End - Math.Clamp(outBeats, 0, source.Duration - 1) * Beat);
            _exitEase = source.Enabled<EventEnums.Ease?>("outEase", source.OutEase) ?? EventEnums.Ease.InOutSine;
            ExitCamera = source.Enabled<bool?>("outCam", source.OutCamera) ?? true;
            _cells = new Cell[Width * Height];
            Reset();
        }

        internal Cell CellAt(int x, int y) => _cells[y * Width + x];
        internal Vector2 PositionOf(Vector2i cell) => (Offset + (Vector2)cell) * Radius;

        internal void ApplyModifier(FreeRoamEvent modifier)
        {
            var flag = modifier.EventType switch
            {
                EventType.FreeRoamRemove => Cell.Removed,
                EventType.FreeRoamTwirl => Cell.Twirl,
                EventType.FreeRoamWarning => Cell.Warning,
                _ => Cell.Normal,
            };
            if (flag == Cell.Normal) return;
            int[]? position = modifier.Enabled("position", modifier.Position);
            int x = position is { Length: >= 1 } ? position[0] : 1;
            int y = position is { Length: >= 2 } ? position[1] : 0;
            int[]? size = flag == Cell.Removed ? modifier.Enabled("size", modifier.Size) : null;
            long right = (long)x + (size is { Length: >= 1 } ? size[0] : 1);
            long top = (long)y + (size is { Length: >= 2 } ? size[1] : 1);
            for (int row = Math.Max(y, 0); row < Math.Min(top, Height); row++)
                for (int column = Math.Max(x, 0); column < Math.Min(right, Width); column++)
                    _cells[row * Width + column] |= flag;
        }

        internal float ExitProgress(double time) => time < ExitStart ? 0f : End <= ExitStart ? 1f :
            TrackEase.Evaluate(_exitEase, (float)Math.Clamp(2 * (time - ExitStart) / (End - ExitStart), 0, 1));

        internal string? CountdownAt(double time)
        {
            double beatsLeft = (End - time) / Beat;
            if (time < Start || beatsLeft <= 0 || beatsLeft > CountdownTicks + 1e-9) return null;
            int tick = Math.Max(0, (int)Math.Ceiling(beatsLeft - 1e-9) - 1);
            return tick < CountdownTicks ? CountdownLabels[tick] : null;
        }

        internal double AngleAt(double time) => _landedAngle + (time - _landedAt) / Beat * 180 * (Clockwise ? -1 : 1);

        internal bool TryLand(double time)
        {
            int quarter = (int)Math.Round(Math.IEEERemainder(AngleAt(time), 360) / 90, MidpointRounding.AwayFromZero);
            Vector2i step = ((quarter + 4) % 4) switch
            {
                0 => new(1, 0), 1 => new(0, 1), 2 => new(-1, 0), _ => new(0, -1),
            };
            // Before the first input the pivot is on the entry tile, even for an offset grid.
            Vector2 gridPosition = Current is { } previous ? (Vector2)previous : -Offset;
            Vector2 target = gridPosition + (Vector2)step;
            int x = (int)MathF.Round(target.X), y = (int)MathF.Round(target.Y);
            if ((uint)x >= Width || (uint)y >= Height || MathF.Abs(target.X - x) > .41f || MathF.Abs(target.Y - y) > .41f)
                return false;
            Cell cell = CellAt(x, y);
            if ((cell & Cell.Removed) != 0) return false;
            Current = new(x, y);
            _landedAt = time;
            _landedAngle = quarter * 90 + 180;
            if ((cell & Cell.Twirl) != 0) Clockwise = !Clockwise;
            return true;
        }

        internal void Reset()
        {
            Current = null;
            Clockwise = _clockwise;
            _landedAt = Start;
            _landedAngle = _entryAngle;
        }
    }

    private readonly Dictionary<int, Region> _byFloor = [];
    internal IEnumerable<Region> Regions => _byFloor.Values;
    private readonly int[] _roles = [0, 1, 2];

    internal FreeRoamTimeline(IReadOnlyList<PlaybackEvent> events, IReadOnlyList<Floor> floors,
        LevelRenderer.PlaybackTimeline timing)
    {
        foreach (var group in events.OfType<FreeRoamEvent>()
            .Where(e => e.IsActive && e.Floor >= 0 && e.Floor + 1L < floors.Count).GroupBy(e => e.Floor))
        {
            if (timing.FreeRoamCues is not { } cues || !cues.TryGetValue(group.Key, out var cue) ||
                group.LastOrDefault(e => e.EventType == EventType.FreeRoam && e.Duration >= 2) is not { } source) continue;
            var region = new Region(source, timing, floors[group.Key].isCW, cue);
            foreach (var modifier in group) region.ApplyModifier(modifier);
            _byFloor.Add(region.Floor, region);
        }
    }

    internal Region? AtFloor(int floor) => _byFloor.GetValueOrDefault(floor);
    internal Region? At(int floor, double time) => AtFloor(floor) is { } r && time >= r.Start && time < r.End ? r : null;

    internal void SwapPlanets(PlanetTrackFloor track)
    {
        if (track.Count == 3)
            (_roles[track.Pivot], _roles[track.Orbit], _roles[track.Third]) =
                (_roles[track.Orbit], _roles[track.Third], _roles[track.Pivot]);
        else
            (_roles[track.Pivot], _roles[track.Orbit]) = (_roles[track.Orbit], _roles[track.Pivot]);
    }

    internal PlanetTrackFloor Roles(PlanetTrackFloor track) => track with
    { Pivot = _roles[track.Pivot], Orbit = _roles[track.Orbit], Third = _roles[track.Third] };

    internal void Reset()
    {
        foreach (var region in Regions) region.Reset();
        for (int i = 0; i < _roles.Length; i++) _roles[i] = i;
    }
}
