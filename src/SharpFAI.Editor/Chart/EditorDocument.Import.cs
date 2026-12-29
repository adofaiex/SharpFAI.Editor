using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Editor.Storage;
using SharpFAI.Serialization;
using FilePath = System.IO.Path;

namespace SharpFAI.Editor.Chart;

internal sealed partial class EditorDocument
{
    internal int ImportChart(string path, int anchor)
    {
        if (anchor < 0 || anchor > LastFloor) throw new ArgumentOutOfRangeException(nameof(anchor));

        // Use the playable outer chart even when the file contains a separate branch workspace.
        var source = new Level(path, compactTwirls: false);
        var root = source.root;
        if (source.angles is null || source.angles.Any(angle => !double.IsFinite(angle)))
            throw new InvalidDataException("Invalid or missing angleData / pathData.");
        double[] angles = source.angles.ToArray();
        if (anchor == 0 && angles.FirstOrDefault() == 999)
            throw new InvalidDataException("Cannot start a chart with a midspin.");

        DeduplicateTwirls(source.actions);
        var actions = ReadItems(root["actions"]);
        var decorations = ReadItems(root["decorations"]);
        var custom = ReadItems(root["sharpFaiMods"]?["events"]);
        if (IsBranchDocument)
        {
            actions = actions.Where(item => BranchEventRules.AllowsEventType(true, Type(item))).ToArray();
            decorations = [];
            custom = [];
        }
        if (angles.Length == 0 && actions.Length == 0 && decorations.Length == 0 && custom.Length == 0)
            throw new InvalidDataException("The chart has no tiles or events to import.");
        int newLast = checked(LastFloor + angles.Length);

        int DestinationFloor(JObject item)
        {
            int floor = Floor(item);
            if ((uint)floor > (uint)angles.Length)
                throw new InvalidDataException("An event anchor lies outside the chart.");
            return anchor + floor;
        }

        foreach (var item in actions.Concat(decorations))
            item["floor"] = DestinationFloor(item);
        var references = ReadTileReferences(actions.Concat(decorations));
        WriteReferences(ReferenceChanges(references, angles.Length, newLast, floor =>
        {
            if (floor < 0) throw new InvalidDataException("An event refers to a tile before the chart start.");
            return checked(anchor + floor);
        }), true);

        Edit insertion = WithModEvents(CreateTileInsertion(anchor, angles, actions, decorations),
            custom, anchor, angles.Length);
        string sourceDirectory = FilePath.GetDirectoryName(FilePath.GetFullPath(path))!;
        string targetDirectory = FilePath.GetDirectoryName(PlaybackPath)!;
        if (!IsBranchDocument && FilePath.GetRelativePath(targetDirectory, sourceDirectory) != ".")
        {
            // The destination keeps its own music and settings. Copy only event and decoration assets.
            root.Remove("settings");
            EditorFileStorage.CopyImportedAssets(root, sourceDirectory, targetDirectory,
                FilePath.Combine("import-assets", Guid.NewGuid().ToString("N")));
        }

        // Detach before adding: Newtonsoft would otherwise clone the objects and undo would
        // remove them from the source instead of from the destination.
        (root["actions"] as JArray)?.Clear();
        (root["decorations"] as JArray)?.Clear();
        (root["sharpFaiMods"]?["events"] as JArray)?.Clear();
        Apply(insertion);
        return anchor + angles.Length;
    }

    private static JObject[] ReadItems(JToken? token)
    {
        if (token is null or { Type: JTokenType.Null }) return [];
        if (token is not JArray items || items.Any(item => item is not JObject))
            throw new InvalidDataException("Invalid chart event list.");
        return items.Cast<JObject>().ToArray();
    }
}
