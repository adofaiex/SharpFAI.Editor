using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;

namespace SharpFAI.Editor.Storage;

internal sealed record TrackFavorite(string Name, EditorDocument.TileClipboard Track)
{
    [JsonIgnore] public Guid Id { get; init; } = Guid.NewGuid();
    public bool IncludeEvents { get; init; } = true;

    public TrackFavorite ForStorage() => IncludeEvents ? this :
        this with { Track = Track with { Actions = [], ModEvents = [] } };
}

internal sealed class TrackFavorites(string directory)
{
    private readonly List<TrackFavorite> _items = [];
    public IReadOnlyList<TrackFavorite> Items => _items;

    // Separate files keep edits local to one favorite, including when several editors are open.
    public int Load()
    {
        _items.Clear();
        if (!Directory.Exists(directory)) return 0;
        int skipped = 0;
        var serializer = new JsonSerializer { DateParseHandling = DateParseHandling.None };
        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)) continue;
            try
            {
                using var reader = File.OpenText(file);
                var favorite = serializer.Deserialize<TrackFavorite>(new JsonTextReader(reader));
                if (!Valid(favorite)) { skipped++; continue; }
                _items.Add(favorite!.ForStorage() with { Id = id });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or OverflowException)
            {
                skipped++;
            }
        }
        Sort();
        return skipped;
    }

    public void Save(TrackFavorite favorite)
    {
        if (!Valid(favorite)) throw new InvalidDataException("Invalid track favorite.");
        favorite = favorite.ForStorage() with { Name = favorite.Name.Trim() };
        int index = _items.FindIndex(item => item.Id == favorite.Id);
        Directory.CreateDirectory(directory);
        EditorFileStorage.WriteAtomically(FileName(favorite), writer =>
            new JsonSerializer().Serialize(writer, favorite), overwrite: index >= 0);
        if (index >= 0) _items[index] = favorite;
        else _items.Add(favorite);
        Sort();
    }

    public void Delete(TrackFavorite favorite)
    {
        File.Delete(FileName(favorite));
        _items.RemoveAll(item => item.Id == favorite.Id);
    }

    private static bool Valid(TrackFavorite? favorite) =>
        !string.IsNullOrWhiteSpace(favorite?.Name) &&
        favorite.Track is { Angles.Length: >= 2, Actions: not null, Decorations: not null, ModEvents: not null } track &&
        track.Angles.All(double.IsFinite) && track.SourceFirst >= 0 &&
        track.SourceLastFloor - (long)track.SourceFirst >= track.Angles.Length - 1 &&
        track.Actions.Concat(track.Decorations).All(item => ValidAnchor(item, track.Angles.Length)) &&
        track.ModEvents.All(item => ValidAnchor(item?["anchor"] as JObject, track.Angles.Length));

    private static bool ValidAnchor(JObject? item, int count) =>
        item?["floor"] is JValue { Value: long or int } floor && (long)floor >= 0 && (long)floor < count;

    private void Sort() => _items.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
    private string FileName(TrackFavorite favorite) => Path.Combine(directory, $"{favorite.Id:N}.json");
}
