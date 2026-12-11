using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Widgets;
using SharpFAI.Player.Engine;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private (EditorDocument Document, int Version, LevelRenderer.PlaybackTimeline Timing, LevelRenderer Renderer)? _cameraCurveSnapshotKey;

    private void UpdateCameraCurveSnapshot(LevelRenderer? renderer)
    {
        _chartTimeline.CurveScale = _uiScale;
        _chartTimeline.CurveDocument = _document;
        _chartTimeline.CameraCurvesReady = renderer is not null && _playbackView != PlaybackView.Manual;
        if (!_applicationSettings.ShowTimelineEffectEvents || !HasTimelineSnapshot)
            _chartTimeline.CloseCameraCurves();
        if (!_chartTimeline.CameraCurvesExpanded)
        {
            _cameraCurveSnapshotKey = null;
            return;
        }
        if (renderer?.EditorTiming is not { } timing) return;

        var key = (_document, _document.PlaybackVersion, timing, renderer);
        if (_chartTimeline.CurveModel is not null && _cameraCurveSnapshotKey == key) return;
        _chartTimeline.CurveModel = new(renderer.CaptureEditorCameraCurves(), _document.ActionTokens, timing.FloorBpms);
        _cameraCurveSnapshotKey = key;
    }

    private void FitCameraCurveHeight(float room)
    {
        float preferred = _chartTimeline.PreferredCameraCurveHeight;
        float minimumRow = Math.Max(32f * _uiScale, ImGui4NET.ImGui.GetTextLineHeight() * 2 + 3f);
        float header = 18f * _uiScale;
        _chartTimeline.CurveRowHeight = preferred <= room ? Math.Max(40f * _uiScale, minimumRow)
            : Math.Clamp((room - header) * .25f, minimumRow, Math.Max(minimumRow, 40f * _uiScale));
        _chartTimeline.CurveHeightLimit = Math.Max(room, header + minimumRow);
    }

    private void HandleTimelineCameraCurveSelection(LevelRenderer? renderer, bool editing)
    {
        if (renderer is not null && _chartTimeline.AddCameraKey is { } add)
            AddTimelineCameraEvent(renderer, add.Time, add.Channel, editing);
        if (_chartTimeline.PickedCameraEvent is { } source)
        {
            if (!editing) SwitchPlaybackView(PlaybackView.Edit);
            if (renderer is not null && _chartTimeline.PickedCameraTrigger is double trigger)
            {
                SeekTimeline(renderer, Math.Clamp(trigger, 0, _timelineDuration), true, -1);
                _chartTimeline.Playhead = renderer.PlayTime;
            }
            SelectTimelineEvent(EditorDocument.Floor(source), "MoveCamera", source);
        }
        if (renderer is null || _chartTimeline.StartedCameraDrag is not { } key) return;
        SwitchPlaybackView(PlaybackView.Preview);
        PauseToPreview();
        if (renderer.PlayTime < key.Timing.Start || renderer.PlayTime > key.End)
        {
            renderer.Seek(Math.Clamp(key.End, 0, _timelineDuration));
            _chartTimeline.Playhead = renderer.PlayTime;
        }
    }

    private void AddTimelineCameraEvent(LevelRenderer renderer, double time, CameraCurveChannel channel, bool editing)
    {
        if (_chartTimeline.CurveModel is not { } curves || renderer.EditorTiming is not { } timing) return;
        int floor = TimelineFloorTimes.Nearest(timing.EntryTimes, time, double.PositiveInfinity, -1);
        if (floor < 0) return;
        bool legacy = LevelPlaybackSettings.Read(_document.Settings).LegacyCameraRelativeTo;
        var source = curves.CreateEvent(floor, timing.EntryTimes[floor], channel, renderer.EditorCameraTileAnchor(floor), legacy);
        if (source is null || !_document.Add(source, decoration: false)) return;
        if (!editing) SwitchPlaybackView(PlaybackView.Edit);
        SelectTimelineEvent(floor, "MoveCamera", source);
        _chartTimeline.SelectCameraKey(source, channel);
    }
}
