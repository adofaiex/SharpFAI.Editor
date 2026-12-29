using System.Text.Json;
using SharpFAI.ModApi;

namespace SharpFAI.MagicShapeMultiply;

internal enum Operation { Beat, Multiply, Reshape, Create }
internal enum Direction { Keep, Inner, Outer, Clear }

internal sealed record ShapeOptions(Operation Mode, double Value, Direction Direction = Direction.Keep,
    bool Relative = false, bool TwirlFirst = false, string? Correction = null, bool Reverse = false);

internal static class ShapePlanner
{
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { });

    internal static ChartEditRequest Plan(ChartView chart, int first, int last, ShapeOptions options)
    {
        if (first < 0 || last < first || last > chart.LastFloor)
            throw new InvalidDataException("砖块范围超出谱面");
        if (!double.IsFinite(options.Value) || options.Value <= 0)
            throw new InvalidDataException("请输入正数");
        if (options.Mode == Operation.Create)
            return new("创建魔法阵", [Create(chart, first, last, options)]);
        if (first == last) throw new InvalidDataException("请至少选择两个砖块");

        bool reshape = options.Mode == Operation.Reshape;
        bool ccw = false, three = false;
        double original = Number(chart.ReadSetting("bpm"), 120);
        double current = original, rotation = 0;
        List<ChartOperation> edits = [];
        List<AddChartEvent> speeds = [], twirls = [];
        List<double> angles = [];
        int anchor = first;
        for (int floor = 0; floor <= last; floor++)
        {
            var events = chart.ReadEvents(floor);
            bool selected = floor >= first;
            bool replace = selected && !reshape && floor < chart.LastFloor;
            for (int i = events.Count - 1; i >= 0; i--)
            {
                var item = events[i];
                if (!Active(item)) continue;
                string type = Field(item, "eventType");
                switch (type)
                {
                    case "Pause" or "Hold" or "FreeRoam" when selected:
                        throw new InvalidDataException($"#{floor} 含有 {type}，无法安全调速");
                    case "MultiPlanet":
                        three = Field(item, "planets") is "ThreePlanets" or "3";
                        break;
                    case "Twirl":
                        if (!replace || options.Direction == Direction.Keep)
                        {
                            ccw = !ccw;
                            if (replace) twirls.Add(new(floor, type, item));
                        }
                        if (replace) edits.Add(new RemoveChartEvent(floor, i));
                        break;
                    case "SetSpeed" when replace:
                        edits.Add(new RemoveChartEvent(floor, i));
                        break;
                }
            }

            // Resolve simultaneous changes in file order, then advance through offset groups.
            bool scale = replace && options.Mode == Operation.Multiply;
            if (!reshape && (!selected || scale))
            {
                var changes = events.Where(e => Active(e) && Field(e, "eventType") == "SetSpeed")
                    .GroupBy(e => Numeric(e, "angleOffset", 0)).OrderBy(g => g.Key);
                if (scale && floor == first && !changes.Any(g => g.Key == 0))
                    SetTempo(floor, original * options.Value, 0);
                foreach (var group in changes)
                {
                    foreach (var change in group)
                        original = Field(change, "speedType") is "Multiplier" or "1"
                            ? original * Numeric(change, "bpmMultiplier", 1)
                            : Numeric(change, "beatsPerMinute", 100);
                    if (scale) SetTempo(floor, original * options.Value, group.Key);
                }
                if (!selected) current = original;
            }

            if (!selected || floor == chart.LastFloor || reshape && floor == last) continue;
            double next = chart.ReadRawAngle(floor + 1)!.Value;
            if (next == 999)
            {
                if (reshape) angles.Add(next);
                continue;
            }
            double incoming = chart.ReadAngle(floor) ?? 0;
            double basis = three && floor > 0 && chart.ReadRawAngle(floor) != 999 ? 120 : 180;
            double Travel(bool reverse) => FullTurn(basis + (reverse ? next - incoming : incoming - next));
            double travel = Travel(ccw);
            if (reshape)
            {
                if (floor > 0)
                {
                    double target = travel / options.Value;
                    if (target > 360)
                    {
                        if (options.Correction is null)
                            throw new InvalidDataException($"#{floor} 超过 360°，请启用角度校正");
                        // A complete extra revolution is two beats. An exact 360° turn already takes two.
                        double duration = 2 * (Math.Ceiling(target / 360) - 1);
                        edits.Add(new AddChartEvent(floor, "Pause", JsonSerializer.SerializeToElement(
                            new { duration, angleCorrectionDir = options.Correction, countdownTicks = 0 })));
                    }
                    rotation = Wrap(rotation + (ccw ? 1 : -1) * (target - travel));
                }
                angles.Add(Wrap(next + rotation));
            }
            else
            {
                if (options.Direction == Direction.Inner && travel > Travel(!ccw) ||
                    options.Direction == Direction.Outer && travel < Travel(!ccw))
                {
                    twirls.Add(new(anchor, "Twirl", Empty));
                    ccw = !ccw;
                    travel = Travel(ccw);
                }
                if (options.Mode == Operation.Beat) SetTempo(anchor, options.Value * travel / 180, 0);
            }
            anchor = floor + 1;
        }
        if (reshape)
            edits.Add(new ReplaceAngles(first + 1, angles));
        else
        {
            edits.AddRange(options.TwirlFirst ? twirls : speeds);
            edits.AddRange(options.TwirlFirst ? speeds : twirls);
        }
        return new(reshape ? "魔法阵改形" : "魔法阵调速", edits);

        void SetTempo(int floor, double bpm, double offset)
        {
            if (!double.IsFinite(bpm) || bpm <= 0 || !double.IsFinite(current) || current <= 0)
                throw new InvalidDataException($"#{floor} BPM 无效");
            if (Math.Abs(bpm - current) <= 1e-10 * current) return;
            double factor = bpm / current;
            if (options.Relative ? !double.IsFinite(factor) || factor < 1e-7 : bpm < .001)
                throw new InvalidDataException($"#{floor} 速度超出可写范围");
            var fields = options.Relative
                ? JsonSerializer.SerializeToElement(new { speedType = "Multiplier", bpmMultiplier = factor, angleOffset = offset })
                : JsonSerializer.SerializeToElement(new { speedType = "Bpm", beatsPerMinute = bpm, angleOffset = offset });
            speeds.Add(new(floor, "SetSpeed", fields));
            current = bpm;
        }
    }

    private static InsertAngles Create(ChartView chart, int first, int last, ShapeOptions options)
    {
        if (options.Value < 2 || options.Value != Math.Truncate(options.Value))
            throw new InvalidDataException("顶点数必须是至少 2 的整数");
        int length = last - first + 1;
        if (length * (options.Value - 1) > 1_000_000)
            throw new InvalidDataException("单次新增砖块不能超过 100 万");
        int vertices = (int)options.Value;
        var angles = new double[length * (vertices - 1)];
        for (int floor = first; floor <= last; floor++)
        {
            double source = floor == 0 ? 0 : chart.ReadRawAngle(floor)!.Value;
            for (int i = 1; i < vertices; i++)
                angles[(i - 1) * length + floor - first] = source == 999 ? 999
                    : Wrap(source + (options.Reverse ? 360d : -360d) * i / vertices);
        }
        return new(last, angles);
    }

    private static bool Active(JsonElement e) =>
        Field(e, "active").Trim().ToLowerInvariant() is not ("false" or "disabled" or "0");
    private static string Field(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) ? v.ToString() : "";
    private static double Numeric(JsonElement e, string key, double fallback) =>
        e.TryGetProperty(key, out var v) ? Number(v, fallback) : fallback;
    private static double Number(JsonElement? v, double fallback) =>
        v is { ValueKind: JsonValueKind.Number } number ? number.GetDouble() : fallback;
    private static double Wrap(double angle) => (angle % 360 + 360) % 360;
    private static double FullTurn(double angle) {
        double turn = Wrap(angle);
        return turn < 1e-9 ? 360 : turn;
    }
}
