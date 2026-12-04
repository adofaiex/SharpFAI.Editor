using System.Globalization;
using System.Reflection;
using System.Runtime;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Capture;
using SharpFAI.Player.Desktop;
using SharpFAI.Player.Engine;
using Thrust.Graphics;

namespace SharpFAI.Player;

internal static class PlayerLauncher
{
    internal const string Usage = """
        SharpFAI.Editor --player [level.adofai | --open <level>] [--time <seconds>]
          [--original-trail] [--no-filters] [--no-audio] [--no-mods]
          --shot <png> [--time <seconds>] [--select <floor>] [--zoom <scale>]
          --shots <directory> --times <seconds,seconds,...> [--preroll <seconds>] [--size <width>x<height>]
          --video <mp4> [--size <width>x<height>] [--fps <fps>] [--bitrate <kbps>]
                       [--from <seconds>] [--to <seconds>] [--preroll <seconds>]
                       [--keep-frames] [--hide-passed | --keep-passed] [--software-encoding]
          --fire-color <RRGGBB> --ice-color <RRGGBB>
        """;

    internal static int Run(string[] args, Assembly hostAssembly, Func<bool, ModSupport.IModRuntime> createMods)
    {
        if (args is ["--help" or "-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var options = new LaunchOptions();
        if (Parse(args, options) is { } error)
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        PlaybackAudio.Configure(hostAssembly, options.SkipAudio);
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        Shader.SourceResolver = ShaderLibrary.ResolveForEngine;

        using var window = new PlayerWindow(GameWindowSettings.Default, new NativeWindowSettings
        {
            ClientSize = options.CaptureDirectory is null ? new Vector2i(1280, 720) : new(options.Width, options.Height),
            Title = "SharpFAI Player",
            Icon = ApplicationIcon.Load(),
            StartVisible = false,
            APIVersion = new Version(4, 1),
            Profile = ContextProfile.Core,
            Vsync = VSyncMode.Off,
            DepthBits = 24,
            StencilBits = 8,
        })
        {
            PendingLevelPath = options.LevelPath,
            CapturePath = options.CapturePath,
            CaptureZoom = options.Zoom,
            CaptureSelectFloor = options.Floor,
            CaptureTime = options.Time,
            CaptureDirectory = options.CaptureDirectory,
            CaptureTimes = options.Times,
            CapturePreroll = options.Preroll,
            StartupTime = options.CapturePath is null && options.CaptureDirectory is null && options.VideoPath is null ? options.Time : -1,
            OriginalTrailFromCommandLine = options.OriginalTrail,
            NoFiltersFromCommandLine = options.NoFilters,
            SkipAudioFromCommandLine = options.SkipAudio,
            CreateMods = () => createMods(options.DisableMods),
            FireColorFromCommandLine = options.FireColor,
            IceColorFromCommandLine = options.IceColor,
            RestartArguments = options.CapturePath is null && options.CaptureDirectory is null && options.VideoPath is null ? path =>
            [
                "--player",
                .. path is null ? Array.Empty<string>() : ["--open", path],
                .. options.SkipAudio ? new[] { "--no-audio" } : [],
                .. options.DisableMods ? new[] { "--no-mods" } : [],
                .. options.OriginalTrail ? new[] { "--original-trail" } : [],
                .. options.FireColor is null ? Array.Empty<string>() : ["--fire-color", options.FireColor],
                .. options.IceColor is null ? Array.Empty<string>() : ["--ice-color", options.IceColor],
            ] : null,
        };

        if (options.CaptureDirectory is not null)
        {
            window.WindowBorder = WindowBorder.Hidden;
            window.Location = Vector2i.Zero;
            window.ClientSize = new(options.Width, options.Height);
        }

        if (options.VideoPath is { } video)
        {
            PlaybackRange? range = options.From >= 0 || options.To >= 0
                ? new PlaybackRange(Math.Max(0, options.From), options.To >= 0 ? options.To : 1e9)
                : null;
            var export = new VideoExporter.Request(options.LevelPath!, video, options.Width, options.Height,
                options.Fps, options.KeepFrames, options.Bitrate, options.Zoom, options.HidePassed, options.PreferHardware,
                range, range is null ? 0 : options.Preroll);
            window.ExportRequest = export;
        }
        else if (options.CaptureDirectory is null)
        {
            window.IsVisible = true;
        }

        window.Run();
        return window.CommandExitCode;
    }

    internal static string? Parse(string[] args, LaunchOptions options)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            switch (flag)
            {
                case "--no-audio": options.SkipAudio = true; continue;
                case "--no-mods": options.DisableMods = true; continue;
                case "--original-trail": options.OriginalTrail = true; continue;
                case "--no-filters": options.NoFilters = true; continue;
                case "--keep-frames": options.KeepFrames = true; continue;
                case "--hide-passed": options.HidePassed = true; continue;
                case "--keep-passed": options.HidePassed = false; continue;
                case "--software-encoding": options.PreferHardware = false; continue;
            }

            if (!flag.StartsWith('-') && options.LevelPath is null)
            {
                options.LevelPath = flag;
                continue;
            }

            string? value = i + 1 < args.Length ? args[++i] : null;
            switch (flag)
            {
                case "--open" or "-o" when IsPath(value): options.LevelPath = value; break;
                case "--shot" or "-s" when IsPath(value): options.CapturePath = value; break;
                case "--shots" when IsPath(value): options.CaptureDirectory = value; break;
                case "--times":
                    var parts = value?.Split(',');
                    if (parts is not { Length: > 0 }) return "--times needs comma-separated nonnegative seconds.";
                    var times = new double[parts.Length];
                    for (int n = 0; n < parts.Length; n++)
                        if (!double.TryParse(parts[n], NumberStyles.Float, CultureInfo.InvariantCulture, out times[n]) ||
                            !double.IsFinite(times[n]) || times[n] < 0)
                            return "--times needs comma-separated nonnegative seconds.";
                    options.Times = times;
                    break;
                case "--preroll" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double preroll)
                    && double.IsFinite(preroll) && preroll >= 0:
                    options.Preroll = preroll;
                    break;
                case "--from" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double from)
                    && double.IsFinite(from) && from >= 0:
                    options.From = from;
                    break;
                case "--to" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double to)
                    && double.IsFinite(to) && to >= 0:
                    options.To = to;
                    break;
                case "--video" or "-v" when IsPath(value): options.VideoPath = value; break;
                case "--size" when TryParseSize(value, out int width, out int height):
                    options.Width = width;
                    options.Height = height;
                    break;
                case "--fps" when int.TryParse(value, out int fps) && fps > 0: options.Fps = fps; break;
                case "--bitrate" when int.TryParse(value, out int bitrate) && bitrate >= 0: options.Bitrate = bitrate; break;
                case "--select" or "-S" when int.TryParse(value, out int floor): options.Floor = floor; break;
                case "--zoom" or "-z" when float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float zoom)
                    && float.IsFinite(zoom):
                    options.Zoom = zoom;
                    break;
                case "--time" or "-t" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double time)
                    && double.IsFinite(time):
                    options.Time = time;
                    break;
                case "--fire-color" or "--ice-color":
                    if (!ApplicationSettings.TryParsePlanetColor(value, out int rgb))
                        return $"{flag} needs a six-digit RGB color, for example FFFFFF.";
                    if (flag == "--fire-color") options.FireColor = ApplicationSettings.FormatPlanetColor(rgb);
                    else options.IceColor = ApplicationSettings.FormatPlanetColor(rgb);
                    break;
                default:
                    return $"Invalid player argument or value: {flag}";
            }
        }

        if (options.CaptureDirectory is not null && (options.CapturePath is not null || options.VideoPath is not null))
            return "--shots cannot be combined with --shot or --video.";
        if ((options.CaptureDirectory is not null) != (options.Times.Length > 0))
            return "--shots and --times must be provided together.";
        if ((options.CapturePath is not null || options.VideoPath is not null || options.CaptureDirectory is not null) &&
            string.IsNullOrWhiteSpace(options.LevelPath))
            return "--shot, --shots and --video require a level path.";
        if (options.Time >= 0 && string.IsNullOrWhiteSpace(options.LevelPath))
            return "--time requires a level path.";
        if ((options.From >= 0 || options.To >= 0) && options.VideoPath is null)
            return "--from/--to require --video.";
        if (options.From >= 0 && options.To >= 0 && options.To <= options.From)
            return "--to must be greater than --from.";
        return null;
    }

    private static bool IsPath(string? value) => !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-');

    private static bool TryParseSize(string? value, out int width, out int height)
    {
        width = height = 0;
        return value?.Split('x', 'X', '*') is [string x, string y] &&
            int.TryParse(x, out width) && int.TryParse(y, out height) && width > 0 && height > 0;
    }

    internal sealed class LaunchOptions
    {
        public string? LevelPath, CapturePath, CaptureDirectory, VideoPath, FireColor, IceColor;
        public double[] Times = [];
        public double Preroll = 2;
        public double From = -1, To = -1;
        public int Width = 1920, Height = 1080, Fps = 60, Floor = -1, Bitrate;
        public double Time = -1;
        public float Zoom;
        public bool SkipAudio, KeepFrames, HidePassed, DisableMods, OriginalTrail, NoFilters;
        public bool PreferHardware = true;
    }
}
