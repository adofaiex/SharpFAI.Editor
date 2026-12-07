using ImGui4NET;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Widgets;
using static SharpFAI.Editor.Widgets.EditorControls;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private void DrawGlassPlaybackColumn(float contentBottom)
    {
        // The timeline has controls with the same labels in the same parent window.
        ImGui.PushID("glass-transport");
        try { DrawGlassPlaybackColumnContents(contentBottom); }
        finally { ImGui.PopID(); }
    }

    private void DrawGlassPlaybackColumnContents(float contentBottom)
    {
        float width = Math.Max(1, ImGui.GetContentRegionAvail().x);
        float gap = ImGui.GetStyle()->ItemSpacing.x;
        float half = Math.Max(1, (width - gap) * .5f);
        ImVec2 origin = ImGui.GetCursorScreenPos();
        float top = origin.y;
        float rowHeight = Math.Max(ImGui.GetFrameHeightWithSpacing(),
            Math.Min(36 * _uiScale, (contentBottom - top - PlaybackTempoHeight) / PlaybackColumnRows));
        int row = 0;
        void NextRow() => ImGui.SetCursorScreenPos(WidgetDraw.V2(origin.x, top + ++row * rowHeight));
        if (Action("restart", ControlIcon.Restart)) SelectFloor(0, true);
        WidgetDraw.ItemTooltip(L.T("GoToStart"));
        ImGui.SameLine();
        if (Action("transport-play", PlaybackCanPause ? ControlIcon.Pause : ControlIcon.Play,
                L.T(PlaybackCanPause ? "Pause" : "Play"), emphasized: true, stretch: true))
            TogglePlaybackTransport(HeldPlaybackRate);
        WidgetDraw.ItemTooltip(L.T("PlayTooltip"));
        NextRow();
        ImGui.BeginGroup();
        ImGui.PushItemWidth(half);
        bool manual = _manualPlay;
        if (GlassHalfToggle(L.T("Manual"), ref manual, half)) SetManualPlayMode(manual);
        WidgetDraw.ItemTooltip(L.T("ManualTooltip"));
        ImGui.SameLine();
        bool noFail = _noFail;
        if (GlassHalfToggle(L.T("NoFail"), ref noFail, half)) SetNoFail(noFail);
        ImGui.PopItemWidth();
        ImGui.EndGroup();
        NextRow();
        ImGui.SetNextItemWidth(Math.Max(1, width - IconButtonWidth - gap));
        DrawPlaybackSpeed();
        ImGui.SameLine();
        DrawQuickAudition();
        if (_showTimeline)
        {
            NextRow();
            if (Action("timeline-metronome", ControlIcon.Metronome, L.T("Metronome"), emphasized: _metronomeEnabled, stretch: true))
            {
                _metronomeEnabled = !_metronomeEnabled;
                if (_playback is { } renderer && (HasCurrentPlayback || !_metronomeEnabled)) UpdateEditorMetronome(renderer);
            }
            NextRow();
            ImGui.BeginDisabled((byte)(HasTimelineSnapshot ? 0 : 1));
            if (GlassHalfButton(L.IsChinese ? "全曲" : "Fit", half))
            {
                _chartTimeline.ViewStart = 0;
                _chartTimeline.ViewLength = Math.Max(Timeline.MinimumViewLength, _timelineDuration);
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            bool canLoop = HasTimelineSnapshot && _chartTimeline.PlaybackRange is { IsValid: true } &&
                HasCurrentPlayback && _playbackView != PlaybackView.Manual;
            ImGui.BeginDisabled((byte)(canLoop ? 0 : 1));
            if (_loopingSelection is not null) PushSelected();
            bool loop = GlassHalfButton("A–B", half);
            if (_loopingSelection is not null) ImGui.PopStyleColor();
            if (loop && _chartTimeline.PlaybackRange is { } range) ToggleTimelineLoop(range);
            ImGui.EndDisabled();
            WidgetDraw.ItemTooltip(L.T("TimelineRangeHelp"));
        }
        ImGui.SetCursorScreenPos(WidgetDraw.V2(origin.x,
            Math.Max(top + PlaybackColumnRows * rowHeight, contentBottom - PlaybackTempoHeight)));
        DrawPlaybackTempo();
    }

    private (string Current, string Effective) PlaybackTempoLabels()
    {
        var tempo = HasCurrentPlayback ? _playback?.CurrentFloorTempo : null;
        return (L.F("PlaybackCurrentBpm", tempo is { } current ? current.Authored : "—"),
            L.F("PlaybackEffectiveBpm", tempo?.Effective is double effective ? effective : "—"));
    }

    private void DrawPlaybackTempo()
    {
        var (current, effective) = PlaybackTempoLabels();
        Readout(current);
        WidgetDraw.ItemTooltip(L.T("PlaybackTileBpmHelp"));
        Readout(effective, accent: true);
        WidgetDraw.ItemTooltip(L.T("PlaybackTileBpmHelp"));
    }

    private static bool GlassHalfButton(string label, float width)
        => AnimatedButton(label, WidgetDraw.V2(width, 0));

    private static bool GlassHalfToggle(string label, ref bool value, float width)
    {
        if (value) PushSelected();
        bool clicked = GlassHalfButton(label, width);
        if (value) ImGui.PopStyleColor();
        if (clicked) value = !value;
        return clicked;
    }
}
