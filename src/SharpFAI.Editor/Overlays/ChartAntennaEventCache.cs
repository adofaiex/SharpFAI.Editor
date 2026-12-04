using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.ModApi;

namespace SharpFAI.Editor.Overlays;

internal readonly record struct ChartAntennaEventSummary(int Count, int SetSpeed, int Twirl, string? OtherLabels);

internal sealed class ChartAntennaEventCache
{
    private const int MaxCachedFloors = 32_768;
    private readonly Dictionary<int, ChartAntennaEventSummary> _floors = [];
    private readonly List<(string Type, double Duration)> _actions = [];
    private readonly Dictionary<string, int> _grouped = new(StringComparer.Ordinal);
    private readonly List<string> _labels = [];
    private EditorDocument? _document;
    private ChartAntennaFilter? _filter;
    private int _version;
    private string? _language;

    public bool Bind(EditorDocument? document, ChartAntennaFilter? filter, string language)
    {
        int version = document?.ChangeVersion ?? 0;
        if (_document == document && ReferenceEquals(_filter, filter) && _version == version && _language == language)
            return false;
        _document = document;
        _filter = filter;
        _version = version;
        _language = language;
        _floors.Clear();
        return true;
    }

    public ChartAntennaEventSummary Get(int floor)
    {
        if (_document is null || _filter is not { ShowEvents: true } filter || filter.EventTypes?.Count == 0) return default;
        if (_floors.TryGetValue(floor, out var summary)) return summary;
        if (!_document.CopyAntennaTimingActions(floor, _actions)) return default;

        int count = 0, speed = 0, twirl = 0;
        _grouped.Clear();
        _labels.Clear();
        foreach (var (type, duration) in _actions)
        {
            if (filter.EventTypes is { } enabled && !enabled.Contains(type)) continue;
            count++;
            switch (type)
            {
                case "SetSpeed": speed++; break;
                case "Twirl": twirl++; break;
                case "Pause" or "Hold":
                    string unit = type == "Pause" ? L.IsChinese ? "拍" : "beats" : L.IsChinese ? "圈" : "loops";
                    string name = EditorCatalog.Name(type);
                    _labels.Add(double.IsFinite(duration) ? $"{name} {duration:G} {unit}" : name);
                    break;
                default: _grouped[type] = _grouped.GetValueOrDefault(type) + 1; break;
            }
        }

        int shown = 0;
        foreach (var (type, occurrences) in _grouped)
        {
            if (shown++ == 4)
            {
                _labels.Add($"+{_grouped.Count - 4}");
                break;
            }
            string name = EditorCatalog.Name(type);
            _labels.Add(occurrences == 1 ? name : $"{name} ×{occurrences}");
        }
        summary = new(count, speed, twirl, _labels.Count == 0 ? null : string.Join(" · ", _labels));
        if (_floors.Count < MaxCachedFloors) _floors.Add(floor, summary);
        return summary;
    }
}
