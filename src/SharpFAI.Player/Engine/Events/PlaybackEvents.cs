using Newtonsoft.Json;
using SharpFAI.Serialization;

namespace SharpFAI.Player.Engine.Events;

internal sealed class PauseAngleEvent : PreviewEvent
{
    [JsonProperty("countdownTicks")]
    public int? CountdownTicks { get; set; }

    [JsonProperty("angleCorrectionDir")]
    public EventEnums.AngleCorrectionDirection? AngleCorrectionDir { get; set; }
}

internal sealed class ScaleMarginEvent : PreviewEvent
{
    [JsonProperty("scale")]
    public double? Scale { get; set; }
}

internal sealed class AutoPlayTilesEvent : PreviewEvent
{
    [JsonProperty("enabled")]
    public bool? Auto { get; set; }

    [JsonProperty("safetyTiles")]
    public bool? Safe { get; set; }
}

internal sealed class MultitapEvent : PreviewEvent
{
    [JsonProperty("taps")]
    public int? Taps { get; set; }
}

internal sealed class CheckpointEvent : PreviewEvent
{
    [JsonProperty("tileOffset")]
    public int? TileOffset { get; set; }
}

internal sealed class InputEvent : TimedEvent
{
    [JsonProperty("target")] public string? Target { get; set; }
    [JsonProperty("state")] public string? State { get; set; }
    [JsonProperty("ignoreInput")] public bool IgnoreInput { get; set; }
    [JsonProperty("targetEventTag")] public string? TargetEventTag { get; set; }
}

internal sealed class SetHitsoundEvent : PreviewEvent
{
    [JsonProperty("gameSound")] public string? Target { get; set; }
    [JsonProperty("hitsound")] public string? Sound { get; set; }
    [JsonProperty("hitsoundVolume")] public float? Volume { get; set; }
}

internal sealed class PlaySoundEvent : TimedEvent
{
    [JsonProperty("hitsound")] public string? Sound { get; set; }
    [JsonProperty("hitsoundVolume")] public float? Volume { get; set; }
    [JsonProperty("offset")] public double? OffsetMs { get; set; }
    [JsonProperty("playDuration")] public double? DurationMs { get; set; }
    [JsonProperty("pitch")] public double? Pitch { get; set; }
}

internal sealed class HoldSoundEvent : TimedEvent
{
    [JsonProperty("holdStartSound")] public string? Start { get; set; }
    [JsonProperty("holdLoopSound")] public string? Loop { get; set; }
    [JsonProperty("holdEndSound")] public string? End { get; set; }
    [JsonProperty("holdMidSound")] public string? Mid { get; set; }
    [JsonProperty("holdMidSoundType")] public string? MidType { get; set; }
    [JsonProperty("holdMidSoundDelay")] public float? MidDelay { get; set; }
    [JsonProperty("holdMidSoundTimingRelativeTo")] public string? MidTiming { get; set; }
    [JsonProperty("holdSoundVolume")] public float? Volume { get; set; }
}

internal sealed class DefaultTextEvent : TimedEvent
{
    public DefaultTextEvent() => Duration = 1;
    [JsonProperty("defaultTextColor")] public string? Color { get; set; }
    [JsonProperty("defaultTextShadowColor")] public string? Shadow { get; set; }
    [JsonProperty("levelTitlePosition")] public EventVector? Position { get; set; }
    [JsonProperty("levelTitleText")] public Newtonsoft.Json.Linq.JToken? Title { get; set; }
    [JsonProperty("congratsText")] public Newtonsoft.Json.Linq.JToken? Congrats { get; set; }
    [JsonProperty("perfectText")] public Newtonsoft.Json.Linq.JToken? Perfect { get; set; }
}

internal sealed class FreeRoamEvent : PreviewEvent
{
    [JsonProperty("duration")] public int Duration { get; set; } = 16;
    [JsonProperty("size")] public int[]? Size { get; set; }
    [JsonProperty("positionOffset")] public float[]? Offset { get; set; }
    [JsonProperty("position")] public int[]? Position { get; set; }
    [JsonProperty("outTime")] public int OutTime { get; set; } = 4;
    [JsonProperty("outEase")] public EventEnums.Ease OutEase { get; set; } = EventEnums.Ease.InOutSine;
    [JsonProperty("outCam")] public bool OutCamera { get; set; } = true;
    [JsonProperty("countdownTicks")] public int CountdownTicks { get; set; } = 4;
    [JsonProperty("hitsoundOnBeats")] public EventEnums.HitSound? OnBeat { get; set; }
    [JsonProperty("hitsoundOffBeats")] public EventEnums.HitSound? OffBeat { get; set; }
}

internal sealed class MoveCameraEvent : TimedEvent
{
    [JsonProperty("relativeTo")]
    public EventEnums.CamMovementType? RelativeTo { get; set; }

    [JsonProperty("position")]
    public EventVector? Position { get; set; }

    [JsonProperty("rotation")]
    public float? Rotation { get; set; }

    [JsonProperty("zoom")]
    public float? Zoom { get; set; }

    [JsonProperty("minVfxOnly")]
    public bool? MinVfxOnly { get; set; }
}
