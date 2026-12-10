using Newtonsoft.Json.Linq;
using SharpFAI.Serialization;

namespace SharpFAI.ChartComposition;

public static partial class ChartComposer
{
    private sealed class BranchVisual(Level main, BranchCompositionSource branch, Point anchor,
        Point origin, int floor, string planetTag, bool follow)
    {
        private double LengthRatio => main.root["settings"]?.Value<string>("tileShape") == "Short" ? 2d / 3 : 1;
        public double MeshScale => branch.Scale / 100 * LengthRatio;
        public double TileSpacing => SharpFAI.Framework.Floor.length * 2 * LengthRatio;
        public bool Screen => branch.RelativeTo is "Camera" or "CameraAspect";
        public bool Scroll => Screen && follow;
        public Point Offset => new Point(branch.PositionX, branch.PositionY) + (branch.RelativeTo is null ? anchor : default);
        public int Floor { get; } = floor;
        public string PlanetTag { get; } = planetTag;
        public string TileTag => PlanetTag + "_tiles";

        public Point LocalPosition(Point position) => Rotate(position - origin, branch.Rotation) * (branch.Scale / 100);
    }

    private static int AddBranchPlanets(BranchVisual visual, BranchCompositionSource branch, Tile[] tiles,
        Timeline source, double[] times, Timeline merged, JArray actions, JArray decorations)
    {
        int count = source.Floors.Any(floor => floor.NumPlanets == 3) ? 3 : 2;
        // A composed chart uses native red/blue decoration presets; bake their RGB midpoint for the third.
        (string Type, string Rgb)[] colors = [("DefaultRed", "ff0000"), ("DefaultBlue", "0000ff"), ("Custom", "800080")];
        int[] liveFloors = Enumerable.Range(0, times.Length)
            .Where(i => i == times.Length - 1 || times[i + 1] > times[i]).ToArray();
        var roles = new (int Pivot, int Orbit, int Third)[tiles.Length];
        roles[0] = (0, 1, 2);
        for (int i = 1; i < roles.Length; i++)
        {
            var (pivot, orbit, third) = roles[i - 1];
            roles[i] = source.Floors[i].NumPlanets == 3
                ? (source.Floors[i].MidSpin && source.Floors[i - 1].NumPlanets == 3
                    ? (third, pivot, orbit) : (orbit, third, pivot))
                : (orbit, pivot, third);
        }

        Point[] initial = new Point[count], last = new Point[count];
        bool[] visible = new bool[count];
        Span<Point> sample = stackalloc Point[3];
        int moveCount = 0;
        for (int k = 0; k < liveFloors.Length; k++)
        {
            int floor = liveFloors[k];
            int nextFloor = floor + 1;
            bool hasLanding = nextFloor < tiles.Length;
            double start = times[floor];
            double end = hasLanding ? times[nextFloor] : BranchEndTime(start, source.Bpms[floor]);
            Point pivot = tiles[floor].Position;
            Point outgoing = hasLanding ? tiles[nextFloor].Position - pivot : default;
            Point incoming = floor == 0 ? outgoing * -1 : tiles[floor - 1].Position - pivot;
            if (Length(incoming) < 1e-8)
                incoming = Length(outgoing) < 1e-8 ? new Point(-1, 0) : outgoing * -1;
            double direction = source.Floors[floor].IsCCW ? 1 : -1;
            double angle = hasLanding ? Wrap((Bearing(outgoing) - Bearing(incoming)) * direction) : 180;
            if (hasLanding)
            {
                double authoredSweep = (source.Times[nextFloor] - source.Times[floor]) * source.Bpms[floor] * 3;
                if (!source.Floors[floor].MidSpin)
                    angle += 360 * Math.Max(0, Math.Round((authoredSweep - angle) / 360));
            }
            angle *= direction;
            Point landingCorrection = hasLanding ? outgoing - Rotate(incoming, angle) : default;
            var (pivotId, orbitId, thirdId) = roles[floor];
            bool three = source.Floors[floor].NumPlanets == 3;

            PointsAt(0, sample);
            for (int color = 0; color < count; color++)
            {
                string tag = Tag(color);
                if (k == 0)
                {
                    initial[color] = last[color] = sample[color];
                    Point position = visual.Screen ? visual.Offset : visual.Offset + initial[color];
                    double scale = visual.MeshScale * 100;
                    var planet = new JObject
                    {
                        ["floor"] = visual.Floor, ["eventType"] = "AddObject", ["objectType"] = "Planet",
                        ["relativeTo"] = branch.RelativeTo ?? "Global", ["position"] = Vector(position),
                        // An omitted parallax is interpreted as the legacy depth-based value.
                        // World-relative planets must use the same zero parallax as the branch tiles.
                        ["parallax"] = visual.Screen ? new JArray(100, 100) : new JArray(0, 0),
                        ["scale"] = new JArray(scale, scale), ["lockScale"] = visual.Screen, ["depth"] = 49,
                        ["visible"] = false, ["opacity"] = branch.Opacity * branch.Merge.Opacity / 100,
                        ["planetColorType"] = colors[color].Type, ["planetColor"] = colors[color].Rgb,
                        ["planetTailColor"] = colors[color].Rgb,
                        ["tag"] = $"{visual.PlanetTag} {tag}",
                    };
                    if (visual.Screen)
                        planet["parallaxOffset"] = Vector(initial[color]);
                    decorations.Add(planet);
                }

                bool show = three || color != thirdId;
                if (show && Different(last[color], sample[color]))
                    MovePlanet(color, start, start, sample[color]);
                if (visible[color] != show)
                {
                    // Show the stationary pair just before the branch begins moving from its starting pivot.
                    var at = LocateEvent(merged, k == 0 ? start - .01 : start);
                    actions.Add(VisibilityEvent(at.Floor, tag, at.Angle, show));
                    visible[color] = show;
                    moveCount++;
                }
            }

            if (visual.Scroll && hasLanding)
                Move(visual.TileTag, start, end, visual.LocalPosition(pivot + outgoing) * -1, "parallaxOffset");

            int segments = (int)Math.Clamp(Math.Ceiling(Math.Abs(angle) / 30), 1, 96);
            for (int segment = 1; segment <= segments; segment++)
            {
                double progress = (double)segment / segments;
                double from = start + (end - start) * (segment - 1) / segments;
                double to = segment == segments ? end : start + (end - start) * progress;
                PointsAt(progress, sample);
                for (int color = 0; color < count; color++)
                    if (visible[color] && Different(last[color], sample[color]))
                        MovePlanet(color, from, to, sample[color]);
            }

            void PointsAt(double progress, Span<Point> positions)
            {
                Point orbit = Rotate(incoming, angle * progress) + landingCorrection * progress;
                Point scroll = visual.Scroll ? visual.LocalPosition(pivot + outgoing * progress) : default;
                positions[pivotId] = visual.LocalPosition(pivot) - scroll;
                positions[orbitId] = visual.LocalPosition(pivot + orbit) - scroll;
                positions[thirdId] = visual.LocalPosition(pivot + Rotate(orbit, -direction * 60)) - scroll;
            }
        }

        double exit = BranchEndTime(times[^1], source.Bpms[^1]);
        var location = LocateEvent(merged, exit);
        actions.Add(VisibilityEvent(location.Floor, visual.PlanetTag, location.Angle, false));
        return moveCount + 1;

        string Tag(int color) => $"{visual.PlanetTag}_{color}";

        void MovePlanet(int color, double from, double to, Point position)
        {
            Move(Tag(color), from, to, visual.Screen ? position : position - initial[color],
                visual.Screen ? "parallaxOffset" : "positionOffset");
            last[color] = position;
        }

        void Move(string tag, double from, double to, Point value, string field)
        {
            var at = LocateEvent(merged, from);
            JObject move = VisibilityEvent(at.Floor, tag, at.Angle, true);
            move.Remove("visible");
            move["duration"] = (to - from) * merged.Bpms[at.Floor] / 60;
            move[field] = Vector(value);
            actions.Add(move);
            moveCount++;
        }

        static double Bearing(Point point) => Math.Atan2(point.Y, point.X) * 180 / Math.PI;
        static double Length(Point point) => Math.Sqrt(point.X * point.X + point.Y * point.Y);
        static bool Different(Point first, Point second) => Math.Abs(first.X - second.X) > 1e-8 ||
            Math.Abs(first.Y - second.Y) > 1e-8;
    }

    private static double BranchEndTime(double lastHit, double bpm) => lastHit + Math.Min(.5, 60 / bpm);

    private static JArray Vector(Point point) => new(Math.Round(point.X, 6), Math.Round(point.Y, 6));
}
