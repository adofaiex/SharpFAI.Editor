using Newtonsoft.Json.Linq;

namespace SharpFAI.ChartComposition;

public enum BranchTimeMode
{
    ByTime,
    ByFloor,
}

public enum CompositionSeverity
{
    Information,
    Warning,
    Error,
}

public sealed record BranchMergeSettings(
    BranchTimeMode TimeMode = BranchTimeMode.ByTime,
    bool KeepBpm = true,
    bool HidePlayableTrack = true,
    bool FadeOnPass = false,
    bool CameraFollow = false,
    double Opacity = 100);

public sealed record BranchCompositionSource(
    string Id,
    string Name,
    int AnchorFloor,
    bool AnchorValid,
    JObject Source,
    BranchMergeSettings Merge,
    int HitsoundVolume = 100);

public sealed record BranchCompositionOptions(
    BranchTimeMode TimeMode = BranchTimeMode.ByTime,
    bool KeepBpm = true,
    bool HidePlayableTrack = true,
    bool FadeOnPass = false,
    bool CameraFollow = false,
    int EarliestStartFloor = 1);

public sealed record CompositionStatistics(
    int MainFloorCountBefore,
    int MainFloorCountAfter,
    int BranchFloorCount,
    int InsertedMidspins,
    int InsertedContinuations,
    int AddedGameplayInputs,
    int SharedCollisionAnchors,
    int RemappedActions,
    int RemappedDecorations,
    int RemappedModEvents,
    int GeneratedDecorations,
    int GeneratedMovementEvents);

public sealed record CompositionDiagnostic(
    CompositionSeverity Severity,
    string Code,
    string Message,
    string? BranchId = null,
    int? MainFloor = null,
    int? SourceFloor = null);

public sealed record BranchCompositionResult(
    JObject Chart,
    int[] MainFloorMap,
    IReadOnlyDictionary<double, int> TimeAnchors,
    CompositionStatistics Statistics,
    IReadOnlyList<CompositionDiagnostic> Diagnostics);
