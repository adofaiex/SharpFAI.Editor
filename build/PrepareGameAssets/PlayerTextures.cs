using System.Security.Cryptography;

namespace SharpFAI.Build;

internal static class PlayerTextures
{
    private const string CachePrefix = "PlayerTextures/";
    private static readonly (string Target, string Source)[] Files =
    [
        ("DefaultNullDecoration.png", "DefaultNullDecoration.png"),
        ("planet-white.png", "planet-white.png"),
        .. Same("Floor", ["basic_edge", "gem_floorMesh", "minimal_edge", "neonLight_edge", "neon_edge", "perlin", "rs13", "tile_texture_2020_cracks_tiled_2048"]),
        .. Same("PlayerIcons", ["light_white", "outline_diamond", "outline_hold_arrowlong", "outline_hold_arrowshort",
            "outline_hold_release", "outline_multiplanet_three", "outline_multiplanet_two", "outline_samespeed",
            "swirl_blue", "swirl_outline", "swirl_red", "tile_diamond_gray", "tile_hold_arrowlong", "tile_hold_arrowshort",
            "tile_hold_release_long", "tile_hold_release_short", "tile_multiplanet_three_less", "tile_multiplanet_three_more",
            "tile_multiplanet_two", "tile_rabbit_double_light_gray", "tile_rabbit_double_light_new0",
            "tile_rabbit_double_light_new0_outline", "tile_rabbit_double_light_new1", "tile_rabbit_double_light_new1_outline",
            "tile_rabbit_light_gray", "tile_rabbit_light_new0", "tile_rabbit_light_new0_outline", "tile_rabbit_light_new1",
            "tile_rabbit_light_new1_outline", "tile_samespeed", "tile_snail_double_light_gray", "tile_snail_double_light_new0",
            "tile_snail_double_light_new0_outline", "tile_snail_double_light_new1", "tile_snail_double_light_new1_outline",
            "tile_snail_light_gray", "tile_snail_light_new0", "tile_snail_light_new0_outline", "tile_snail_light_new1",
            "tile_snail_light_new1_outlines"]),
        ("PlayerIcons/icon_doublerabbit.png", "tile_rabbit_double_light_new0.png"),
        ("PlayerIcons/icon_doublesnail.png", "tile_snail_double_light_new0.png"),
        ("PlayerIcons/icon_rabbit.png", "tile_rabbit_light_new0.png"),
        ("PlayerIcons/icon_snail.png", "tile_snail_light_new0.png"),
        ("PlayerIcons/portal.png", "portal.png"),
    ];
    private static readonly HashSet<string> CachePaths = Files.Select(file => CachePrefix + file.Target).ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<(string, string)> Same(string directory, string[] names) =>
        names.Select(name => ($"{directory}/{name}.png", $"{name}.png"));

    internal static bool IsCachePath(string path) => CachePaths.Contains(path);

    internal static IEnumerable<string> CachedFiles(string prepared) =>
        CachePaths.Where(path => File.Exists(Path.Combine(prepared, path)));

    internal static void Collect(string exported, string prepared, CancellationToken cancellation)
    {
        string textures = Path.Combine(exported, "Texture2D");
        var missing = new List<string>();
        foreach (var (target, source) in Files)
        {
            cancellation.ThrowIfCancellationRequested();
            string? input = target == "PlayerIcons/portal.png" ? FindPortal(textures) : Path.Combine(textures, source);
            string output = Path.Combine(prepared, CachePrefix + target);
            if (!File.Exists(input))
            {
                missing.Add(target);
                continue;
            }
            Copy(input, output);
        }
        if (missing.Count != 0)
            Console.Error.WriteLine($"This game version did not export {missing.Count} player textures: {string.Join(", ", missing)}");
    }

    internal static void Install(string workspace, string prepared, CancellationToken cancellation)
    {
        string resources = Path.Combine(workspace, "src", "SharpFAI.Player", "Resources");
        foreach (string path in CachedFiles(prepared))
        {
            cancellation.ThrowIfCancellationRequested();
            Copy(Path.Combine(prepared, path), Path.Combine(resources, path[CachePrefix.Length..]));
        }
    }

    private static void Copy(string input, string output)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.Copy(input, output, overwrite: true);
    }

    private static string? FindPortal(string textures)
    {
        // The export numbers duplicate portal names; only the original track icon should be installed.
        const string trackPortalHash = "FFA40EC265E33A8AF92B490AE9BA358C322283158685C90CB7D5A4C4B2C67061";
        foreach (string path in Directory.EnumerateFiles(textures, "portal*.png"))
        {
            using var stream = File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(stream)) == trackPortalHash) return path;
        }
        return null;
    }
}
