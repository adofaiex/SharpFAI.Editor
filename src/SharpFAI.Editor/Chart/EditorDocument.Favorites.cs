using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Presentation;
using SharpFAI.Serialization;

namespace SharpFAI.Editor.Chart;

internal sealed partial class EditorDocument
{
    // The editor needs a starting pivot. Tile 1 holds the first editable angle, including
    // when the original selection included tile 0 or started in the middle of a chart.
    internal static EditorDocument OpenFavorite(TileClipboard track)
    {
        var level = Level.CreateNewLevel();
        level.ReplaceAngleData(new JArray(track.Angles));
        var actions = (JArray)level.root["actions"]!;
        var decorations = (JArray)level.root["decorations"]!;
        foreach (var item in track.Actions) actions.Add(AtEditorFloor(item));
        foreach (var item in track.Decorations) decorations.Add(AtEditorFloor(item));
        if (track.ModEvents.Length > 0)
        {
            var events = new JArray();
            foreach (var item in track.ModEvents)
            {
                var copy = (JObject)item.DeepClone();
                var anchor = (JObject)copy["anchor"]!;
                anchor["floor"] = Floor(anchor) + 1;
                events.Add(copy);
            }
            level.root["sharpFaiMods"] = new JObject { ["formatVersion"] = 1, ["events"] = events };
        }
        WriteReferences(ReferenceChanges(ReadTileReferences(actions.Concat(decorations).OfType<JObject>()),
            track.SourceLastFloor, track.Angles.Length, floor => floor - track.SourceFirst + 1), true);
        return new EditorDocument(null, level);

        static JObject AtEditorFloor(JObject item)
        {
            var copy = (JObject)item.DeepClone();
            copy["floor"] = Floor(item) + 1;
            return copy;
        }
    }

    internal TileClipboard EditedFavorite(TileClipboard original)
    {
        if (LastFloor < 2)
            throw new InvalidDataException(L.IsChinese ? "收藏至少需要两块砖（不含起点 #0）。" :
                "A favorite needs at least two tiles after the starting pivot (#0).");
        var track = CopyFavoriteTiles(1, LastFloor);
        if (track.Actions.Length != _actions.Count || track.ModEvents.Length != (ModEvents?.Count ?? 0) ||
            track.Decorations.Length != _decorations.Count)
            throw new InvalidDataException(L.IsChinese
                ? "请将事件和装饰移到第 1 块砖或之后，并将装饰设为相对砖块。起点 #0 不属于收藏。"
                : "Place events and tile-relative decorations on tile 1 or later. Pivot #0 is outside the favorite.");

        // Restore the original chart's coordinate system for references outside the selection.
        int last = checked(original.SourceLastFloor - original.Angles.Length + LastFloor);
        WriteReferences(ReferenceChanges(ReadTileReferences(track.Actions.Concat(track.Decorations)),
            LastFloor, last, floor => floor + original.SourceFirst - 1), true);
        return track with { SourceFirst = original.SourceFirst, SourceLastFloor = last };
    }
}
