using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Editor.Presentation;
using SharpFAI.Player.Engine;
using SharpFAI.Serialization;
using System.Security.Cryptography;

namespace SharpFAI.Editor.Storage;

internal static class EditorFileStorage
{
    public static string DataDirectory =>
        Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharpFAI");

    public static void WriteChart(string destination, JObject chart, bool overwrite) =>
        WriteAtomically(destination, writer =>
        {
            using JsonTextWriter json = new(writer) { Formatting = Formatting.Indented };
            chart.WriteTo(json);
        }, overwrite);

    internal static void SaveChartWithAssets(string destination, Level level, string sourceDirectory, bool overwrite = true)
        => SaveChartWithAssets(destination, level.root, sourceDirectory, overwrite);

    internal static string SaveMultiTrackOutput(string path, JObject chart, string sourcePath)
        => SaveNewChartOutput(path, chart, sourcePath);

    internal static string SaveBranchOutput(string path, JObject chart, string sourcePath)
        => SaveNewChartOutput(path, chart, sourcePath);

    private static string SaveNewChartOutput(string path, JObject chart, string sourcePath)
    {
        if (!string.Equals(Path.GetExtension(path), ".adofai", StringComparison.OrdinalIgnoreCase))
            path += ".adofai";
        string destination = Path.GetFullPath(path);
        string source = Path.GetFullPath(sourcePath);
        if (string.Equals(source, destination, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || File.Exists(destination))
            throw new IOException(L.IsChinese ? "请选择一个尚未存在的 .adofai 导出文件名。"
                : "Choose an unused .adofai filename for the exported output.");
        SaveChartWithAssets(destination, chart, Path.GetDirectoryName(source)!, overwrite: false);
        return destination;
    }

    internal static void SaveChartWithAssets(string destination, JObject chart, string sourceDirectory,
        bool overwrite = true)
    {
        string destinationDirectory = Path.GetDirectoryName(destination)!;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var copied = new List<string>();
        try
        {
            foreach (string path in ReferencedAssets(chart, sourceDirectory).Distinct(comparer))
            {
                string relative = Path.GetRelativePath(sourceDirectory, path);
                string target = Path.GetFullPath(relative, destinationDirectory);
                if (comparer.Equals(path, target)) continue;
                if (comparer.Equals(target, destination))
                    throw new IOException($"The chart would overwrite its asset: {target}");
                if (File.Exists(target))
                {
                    if (SameFileContents(path, target)) continue;
                    throw new IOException($"The destination contains a different asset with the same name: {target}");
                }
                // A relative link outside the old chart directory can still be resolved from the
                // new directory when it points to the same file. Never create files outside it.
                if (!EditorDocument.IsLocalAsset(relative))
                    throw new IOException($"The relative asset would no longer resolve from the new directory: {relative}");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = File.OpenRead(path);
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                copied.Add(target);
                input.CopyTo(output);
            }
            WriteChart(destination, chart, overwrite);
        }
        catch
        {
            foreach (string path in copied)
            {
                try { File.Delete(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static IEnumerable<string> ReferencedAssets(JObject root, string directory)
    {
        foreach (JObject chart in AssetChartRoots(root))
        {
            foreach (JValue reference in AssetReferences(chart))
                if (Resolve(reference) is { } path) yield return path;
            if (chart["settings"]?["songFilename"] is JValue { Value: string song } && !Path.IsPathRooted(song) &&
                LevelAudioLocator.Find(new Level(chart.ToObject<Dictionary<string, object>>()!),
                    Path.Combine(directory, "level.adofai")) is { } actual)
                yield return Path.GetFullPath(actual);
        }

        string? Resolve(JToken? value)
        {
            if (value is not JValue { Value: string name } || string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name))
                return null;
            try
            {
                string path = Path.GetFullPath(name, directory);
                return File.Exists(path) ? path : null;
            }
            catch (ArgumentException) { return null; }
        }
    }

    private static IEnumerable<JObject> AssetChartRoots(JObject root)
    {
        yield return root;
        if (root[BranchWorkspaceData.RootKey] is not JObject authoring) yield break;
        if (authoring["main"] is JObject main) yield return main;
        if (authoring["branches"] is JArray branches)
            foreach (JObject branch in branches.OfType<JObject>())
                if (branch["source"] is JObject source) yield return source;
    }

    internal static IEnumerable<JValue> AssetReferences(JObject root)
    {
        foreach (string key in new[] { "songFilename", "bgImage", "bgVideo", "previewImage", "trackTexture" })
            if (root["settings"]?[key] is JValue value) yield return value;

        foreach (var list in new[] { root["actions"] as JArray, root["decorations"] as JArray })
        {
            if (list is null) continue;
            foreach (JObject item in list.OfType<JObject>())
            {
                JToken? image = EditorDocument.Type(item) switch
                {
                    "AddDecoration" => item["decorationImage"] ?? item["decText"],
                    "MoveDecorations" or "AddParticle" or "SetParticle" => item["decorationImage"],
                    "CustomBackground" => item["bgImage"],
                    _ => null,
                };
                if (image is JValue value) yield return value;
                if (item["trackTexture"] is JValue texture) yield return texture;
            }
        }
    }

    private static bool SameFileContents(string first, string second)
    {
        using var original = File.OpenRead(first);
        using var existing = File.OpenRead(second);
        return original.Length == existing.Length && SHA256.HashData(original).AsSpan().SequenceEqual(SHA256.HashData(existing));
    }

    public static void WriteAtomically(string destination, Action<TextWriter> write, bool overwrite)
    {
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, $".sharpfai-{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            using (FileStream file = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                using StreamWriter writer = new(file);
                write(writer);
            }
            File.Move(temp, destination, overwrite);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
            {
                try { File.Delete(temp); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

internal sealed class LastOpenedChart(string recordPath)
{
    public string? Read()
    {
        try
        {
            string chart = File.ReadAllText(recordPath);
            return Path.IsPathFullyQualified(chart) ? Path.GetFullPath(chart) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public void Remember(string chart)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(recordPath)!);
            EditorFileStorage.WriteAtomically(recordPath, writer => writer.Write(chart), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[Editor] Could not remember the last chart: {error.Message}");
        }
    }
}
