using System.Globalization;
using ImGui4NET;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Timing;
using SharpFAI.Editor.Widgets;
using SharpFAI.Player.Engine;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private static readonly EditorField SetSpeedEffectiveBpmField = new("effectiveBpm", "Float", Unit: "bpm", Minimum: double.Epsilon);
    private readonly Dictionary<JObject, TimeSignature> _syncedSetSpeeds = new(ReferenceEqualityComparer.Instance);
    private readonly List<EditorBeatClock.SyncedTempo> _syncedTimelineTempos = [];
    private EditorDocument? _setSpeedSyncDocument;
    private int _setSpeedSyncVersion;

    private void RefreshSetSpeedSyncDocument()
    {
        if (ReferenceEquals(_setSpeedSyncDocument, _document)) return;
        _setSpeedSyncDocument = _document;
        _syncedSetSpeeds.Clear();
        _beatClock = null;
        _setSpeedSyncVersion++;
    }

    private void DrawSetSpeedTimelineSync(JObject target)
    {
        RefreshSetSpeedSyncDocument();
        ImGui.PushID("set-speed-timeline-sync");
        bool sync = _syncedSetSpeeds.TryGetValue(target, out var signature);
        if (ImGui.Checkbox(L.T("SetSpeedSyncTimeline"), ref sync) != 0)
        {
            if (sync) _syncedSetSpeeds[target] = signature = TimeSignature.Common;
            else _syncedSetSpeeds.Remove(target);
            _beatClock = null;
            _setSpeedSyncVersion++;
        }
        WidgetDraw.ItemTooltip(L.T("SetSpeedSyncTimelineHelp"));
        if (sync)
        {
            int numerator = signature.Numerator;
            ImGui.TextUnformatted(L.T("TimelineNumerator"));
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderInt("##numerator", ref numerator, 1, TimeSignature.MaxNumerator, "%d", 0) != 0)
                signature = signature with { Numerator = Math.Clamp(numerator, 1, TimeSignature.MaxNumerator) };

            ImGui.TextUnformatted(L.T("TimelineDenominator"));
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##denominator", signature.Denominator.ToString()) != 0)
            {
                for (int denominator = 1; denominator <= TimeSignature.MaxDenominator; denominator *= 2)
                    if (ImGui.Selectable(denominator.ToString(), (byte)(denominator == signature.Denominator ? 1 : 0), 0, default) != 0)
                        signature = signature with { Denominator = denominator };
                ImGui.EndCombo();
            }
            if (_syncedSetSpeeds[target] != signature)
            {
                _syncedSetSpeeds[target] = signature;
                _beatClock = null;
                _setSpeedSyncVersion++;
            }
        }
        ImGui.PopID();
    }

    private (EditorBeatClock Clock, EditorTimeSignatures Meters) BuildSyncedTimeline(LevelRenderer.PlaybackTimeline timing,
        EditorTimeSignatures meters)
    {
        _syncedTimelineTempos.Clear();
        if (_syncedSetSpeeds.Count != 0 && timing.EntryTimes.Length > 0)
        {
            double firstBeat = timing.EntryTimes[Math.Min(1, timing.EntryTimes.Length - 1)];
            foreach (var (action, signature) in _syncedSetSpeeds)
            {
                int floor = EditorDocument.Floor(action);
                if (action.Parent is null || (uint)floor >= (uint)timing.EntryTimes.Length ||
                    !EditorDocument.IsActiveFloorEvent(action)) continue;
                var events = _document.Events(floor);
                int index = 0;
                while (index < events.Count && !ReferenceEquals(events[index], action)) index++;
                double time = Math.Max(firstBeat, timing.EntryTimes[floor]);
                if (index == events.Count || !double.IsFinite(time)) continue;
                var (_, bpm) = SetSpeedTempo.AntennaBpms(timing, floor, events);
                if (bpm is double value && EditorTimeSignatures.IsValidBpm(value))
                    _syncedTimelineTempos.Add(new(time, value, signature, floor, index));
            }
        }
        if (_syncedTimelineTempos.Count == 0)
            return (new EditorBeatClock(timing.EntryTimes, timing.SnapBpm, meters), meters);
        _syncedTimelineTempos.Sort(static (a, b) => (a.Time, a.Floor, a.EventIndex).CompareTo((b.Time, b.Floor, b.EventIndex)));
        return EditorBeatClock.WithSyncedTempos(timing.EntryTimes, timing.SnapBpm, meters, _syncedTimelineTempos);
    }

    private void DrawSetSpeedEffectiveBpm(JObject target)
    {
        ImGui.PushID(SetSpeedEffectiveBpmField.Key);
        string label = L.T("SetSpeedEffectiveBpm");
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        AlignScalarPropertyValue(ImGui.CalcTextSize(label).x);

        int floor = EditorDocument.Floor(target);
        double pitch = LevelRenderer.ReadPlaybackPitch(_document.Settings);
        if (HasCurrentPlayback && _playback?.EditorTiming is { } timing &&
            timing.SpeedContexts?.ContainsKey(floor) == true &&
            timing.TempoAt(floor, pitch) is { Effective: double effective })
        {
            var value = new JValue(effective.ToString("G12", CultureInfo.InvariantCulture));
            DrawNumericInput(target, SetSpeedEffectiveBpmField, value, textOnly: true, tooltip: L.T("SetSpeedEffectiveBpmHelp"));
        }
        else
        {
            WidgetDraw.TextDisabled($"— {NumberUnit(SetSpeedEffectiveBpmField.Unit)}");
            WidgetDraw.ItemTooltip(L.T("SetSpeedEffectiveBpmUnavailable"));
        }
        ImGui.PopID();
    }

    private bool TryCommitSetSpeedEffectiveBpm(JObject target, double goal)
    {
        if (target.Parent is null || !HasCurrentPlayback || _playback?.EditorTiming is not { } timing)
            return false;
        int floor = EditorDocument.Floor(target);
        double pitch = LevelRenderer.ReadPlaybackPitch(_document.Settings);
        if (!SetSpeedTempo.TryConvert(timing, floor, pitch, _document.Events(floor), target, goal, out var conversion))
            return false;
        var value = new JValue(conversion.Value);
        var field = _catalog.Find("SetSpeed")?.Fields.FirstOrDefault(item => item.Key == conversion.Key)
            ?? EditorCatalog.Infer(conversion.Key, value, "SetSpeed");
        if (conversion.Value < field.Minimum || conversion.Value > field.Maximum)
            return false;
        SetProperty(target, conversion.Key, value);
        return true;
    }
}
