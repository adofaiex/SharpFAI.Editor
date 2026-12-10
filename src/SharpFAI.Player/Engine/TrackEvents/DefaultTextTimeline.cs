using System.Globalization;
using Newtonsoft.Json.Linq;
using OpenTK.Mathematics;
using SharpFAI.Framework;
using SharpFAI.Player.Engine.Events;

namespace SharpFAI.Player.Engine;

internal sealed class DefaultTextTimeline
{
    internal sealed record State(Vector4 Color, Vector4 Shadow, Vector2 Position, string Title, string Congrats, string Perfect);
    private readonly record struct ColorTween(Vector4 From, Vector4 To, TrackTiming Timing)
    {
        internal Vector4 At(double time) => Vector4.Lerp(From, To, Timing.Progress(time));
    }
    private readonly record struct PositionTween(Vector2 From, Vector2 To, TrackTiming Timing)
    {
        internal Vector2 At(double time) => Vector2.Lerp(From, To, Timing.Progress(time));
    }
    private sealed record Frame(ColorTween Color, ColorTween Shadow, PositionTween Position,
        string Title, string Congrats, string Perfect);

    private readonly EventStateHistory<DefaultTextEvent, Frame> _history;
    private readonly Frame _initial;
    private readonly CultureInfo _language;
    private State? _cached;
    private double _cachedTime = double.NaN;
    private int _cachedRevision = -1;
    internal TriggeredEventSchedule<DefaultTextEvent> Triggers { get; }

    internal DefaultTextTimeline(IReadOnlyList<PlaybackEvent> events, IReadOnlyList<Floor> floors,
        double[] times, double[]? bpms, JObject? settings, string? language)
    {
        _language = language is "zh-Hans" or "en" ? CultureInfo.GetCultureInfo(language) : CultureInfo.CurrentUICulture;
        var color = FloorTrackStateResolver.ParseColor((string?)settings?["defaultTextColor"]) ?? Vector4.One;
        var shadow = FloorTrackStateResolver.ParseColor((string?)settings?["defaultTextShadowColor"]) ?? new(0, 0, 0, 80 / 255f);
        _initial = new(new(color, color, default), new(shadow, shadow, default), default, Read(settings?["song"]),
            Read(new JValue("status.congratulations")), Read(new JValue("status.allPurePerfect")));
        Triggers = new(TimedEventSchedule.Build<DefaultTextEvent>(events, floors, times, bpms));
        _history = new(Triggers, _initial, Apply);
    }

    internal IEnumerable<string> Texts => new[] { _initial.Title, _initial.Congrats, _initial.Perfect }
        .Concat(Triggers.Authored.SelectMany(entry => new[] { Read(entry.Event.Title), Read(entry.Event.Congrats), Read(entry.Event.Perfect) }));

    private Frame Apply(Frame previous, ScheduledEvent<DefaultTextEvent> entry)
    {
        var e = entry.Event;
        var timing = entry.Timing;
        // A replacement tween completes the previous target on that channel only.
        return previous with
        {
            Color = FloorTrackStateResolver.ParseColor(e.Enabled("defaultTextColor", e.Color)) is { } color
                ? new(previous.Color.To, color, timing) : previous.Color,
            Shadow = FloorTrackStateResolver.ParseColor(e.Enabled("defaultTextShadowColor", e.Shadow)) is { } shadow
                ? new(previous.Shadow.To, shadow, timing) : previous.Shadow,
            Position = e.Enabled("levelTitlePosition", e.Position) is { } p
                ? new(previous.Position.To, new(p.X ?? previous.Position.To.X, p.Y ?? previous.Position.To.Y), timing) : previous.Position,
            Title = e.Enabled("levelTitleText", e.Title) is { } title ? Read(title) : previous.Title,
            Congrats = e.Enabled("congratsText", e.Congrats) is { } congrats ? Read(congrats) : previous.Congrats,
            Perfect = e.Enabled("perfectText", e.Perfect) is { } perfect ? Read(perfect) : previous.Perfect,
        };
    }

    internal State At(double time)
    {
        if (_cached is not null && _cachedTime == time && _cachedRevision == Triggers.Revision) return _cached;
        Frame f = _history.At(time);
        _cachedTime = time;
        _cachedRevision = Triggers.Revision;
        return _cached = new(f.Color.At(time), f.Shadow.At(time), f.Position.At(time), f.Title, f.Congrats, f.Perfect);
    }

    private string Read(JToken? text)
    {
        bool chinese = _language.TwoLetterISOLanguageName == "zh";
        if (text is JObject localized)
            text = localized[_language.Name] ?? localized[_language.TwoLetterISOLanguageName] ??
                (chinese ? localized["zh-Hans"] : null) ?? localized;
        string original = TextDecorationImage.ReadText(text);
        string congrats = chinese ? "恭喜通关！" : "Congratulations!";
        string perfect = chinese ? "全完美！" : "All Pure Perfect!";
        return original switch
        {
            "status.congratulations" => congrats,
            "status.allPurePerfect" => perfect,
            _ => original.Replace("[[status.congratulations]]", congrats, StringComparison.Ordinal)
                         .Replace("[[status.allPurePerfect]]", perfect, StringComparison.Ordinal),
        };
    }
}
