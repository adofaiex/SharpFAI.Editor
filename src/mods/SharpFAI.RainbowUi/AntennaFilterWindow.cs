using System.Collections.Frozen;
using System.Text.Json;
using SharpFAI.ModApi;

namespace SharpFAI.RainbowUi;

internal sealed class AntennaFilterWindow(IModContext mod, IChartAntennaRegistry registry,
    Func<ChartAntennaFilter> getFilter, Action<bool, IReadOnlySet<string>?> saveTypes) : IToolWindow
{
    private const string Events = "events/";
    private const string Decorations = "decorations/";
    private const string Type = "type/";
    private const string Search = "search";

    private string _query = "";
    private bool _saveFailed;
    private ChartAntennaCatalog? _catalog;
    private ChartAntennaFilter? _filter;
    private string? _localizedTitle;
    private IReadOnlyList<UiNode>? _nodes;

    public IReadOnlyList<UiNode> Build(in ToolWindowContext context)
    {
        var catalog = registry.GetTypes();
        var filter = getFilter();
        string title = mod.Text("Chart Antennas");
        if (_nodes is not null && ReferenceEquals(catalog, _catalog) && ReferenceEquals(filter, _filter) &&
            title == _localizedTitle)
            return _nodes;

        _catalog = catalog;
        _filter = filter;
        _localizedTitle = title;
        var nodes = new List<UiNode>
        {
            new UiText(mod.Text("Choose which types appear on chart antennas."), Muted: true),
            new UiTextInput(Search, mod.Text("Search types"), _query),
        };
        if (_saveFailed) nodes.Add(new UiText(mod.Text("Could not save antenna filters. No changes were applied.")));
        string query = _query.Trim();
        nodes.Add(BuildGroup(Events, "Timing Events", catalog.Events, filter.EventTypes, query));
        nodes.Add(BuildGroup(Decorations, "Decorations", catalog.Decorations, filter.DecorationTypes, query));
        return _nodes = nodes;
    }

    private UiGroup BuildGroup(string group, string title, IReadOnlyList<ChartAntennaType> types,
        IReadOnlySet<string>? selected, string query)
    {
        int checkedCount = 0;
        var nodes = new List<UiNode>
        {
            new UiButton(group + "all", mod.Text("Select all types"), Enabled: selected is not null),
            new UiButton(group + "none", mod.Text("Clear group"), Enabled: selected is null || selected.Count != 0),
        };
        foreach (var type in types)
        {
            bool enabled = selected?.Contains(type.Id) ?? true;
            if (enabled) checkedCount++;
            if (!type.Id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !type.Label.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            string label = type.Label == type.Id ? type.Label : $"{type.Label} ({type.Id})";
            nodes.Add(new UiToggle(group + Type + type.Id, label, enabled));
        }
        if (nodes.Count == 2) nodes.Add(new UiText(mod.Text("No matching types."), Muted: true));
        return new(group, $"{mod.Text(title)} ({checkedCount}/{types.Count})", nodes);
    }

    public ValueTask HandleAsync(UiAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (action.Id == Search)
        {
            if (action.Value is JsonElement { ValueKind: JsonValueKind.String } text)
            {
                _query = text.GetString() ?? "";
                _nodes = null;
            }
            return ValueTask.CompletedTask;
        }

        bool decorations = action.Id.StartsWith(Decorations, StringComparison.Ordinal);
        if (!decorations && !action.Id.StartsWith(Events, StringComparison.Ordinal)) return ValueTask.CompletedTask;
        string command = action.Id[(decorations ? Decorations.Length : Events.Length)..];
        var filter = getFilter();
        var selected = decorations ? filter.DecorationTypes : filter.EventTypes;
        IReadOnlySet<string>? next;
        switch (command)
        {
            case "all" when selected is not null:
                next = null;
                break;
            case "none" when selected is null || selected.Count != 0:
                next = Array.Empty<string>().ToFrozenSet(StringComparer.Ordinal);
                break;
            default:
                if (!command.StartsWith(Type, StringComparison.Ordinal) || action.Value is not JsonElement value ||
                    value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return ValueTask.CompletedTask;
                string id = command[Type.Length..];
                bool enable = value.GetBoolean();
                var catalog = registry.GetTypes();
                var types = decorations ? catalog.Decorations : catalog.Events;
                if ((selected?.Contains(id) ?? true) == enable || !types.Any(type => type.Id == id))
                    return ValueTask.CompletedTask;
                var ids = new HashSet<string>(selected ?? types.Select(type => type.Id), StringComparer.Ordinal);
                if (enable) ids.Add(id);
                else ids.Remove(id);
                next = ids.ToFrozenSet(StringComparer.Ordinal);
                break;
        }

        try
        {
            saveTypes(decorations, next);
            _saveFailed = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _saveFailed = true;
        }
        _nodes = null;
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
