using System.Diagnostics;
using System.Runtime;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Storage;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Desktop;
using SharpFAI.Player.Updates;

namespace SharpFAI.Editor;

internal static class Program
{
    private const string Usage = EditorLaunchOptions.Usage;

    [STAThread]
    private static int Main(string[] args)
    {
        // Keep the workspace from the former standalone Glass build when present.
        // Explicit profile overrides and existing main-editor data remain untouched.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY")))
        {
            string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SharpFAI", "Glass");
            if (File.Exists(Path.Combine(legacy, "glass-workspace.json")))
                Environment.SetEnvironmentVariable("SHARPFAI_DATA_DIRECTORY", legacy);
        }
        if (ApplicationUpdater.HandleLaunch(ref args, out int updaterExit))
            return updaterExit;
        if (args is [PlaybackAudio.ProbeArgument])
            return PlaybackAudio.RunProbe();
        if (args is ["--help" or "-h"])
        {
            Console.WriteLine(Usage);
            Console.WriteLine(SharpFAI.Player.PlayerLauncher.Usage);
            return 0;
        }

        try
        {
            if (args is ["--player", .. var playerArgs])
                return SharpFAI.Player.PlayerLauncher.Run(playerArgs, typeof(Program).Assembly,
                    disabled => new Mods.ModHost(SharpFAI.ModApi.UiHost.Player, safeMode: disabled));

            // The editor reads window positions, which GLFW's Wayland backend does not support.
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland")
                Environment.SetEnvironmentVariable("OPENTK_4_USE_WAYLAND", "0");

            return RunEditor(args);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static int RunEditor(string[] args)
    {
        EditorLaunchOptions options;
        try { options = EditorLaunchOptions.Parse(args); }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine(error.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
        var (levelPath, propertiesPath, language, noAudio, noMods) = options;

        PlaybackAudio.Configure(typeof(Program).Assembly, noAudio);
        // Favor background collections when large charts keep many objects live.
        GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
        if (language is not null)
            L.Language = System.Globalization.CultureInfo.GetCultureInfo(language);
        EditorCatalog catalog = new(propertiesPath);
        long chartLoadStarted = Stopwatch.GetTimestamp();
        LevelArchive? archiveChoices = null;
        if (levelPath is not null && LevelArchive.IsZip(levelPath))
        {
            LevelArchive archive = LevelArchive.Extract(levelPath);
            if (archive.Levels.Count == 1)
                levelPath = Path.Combine(archive.DirectoryPath, archive.Levels[0]);
            else
            {
                archiveChoices = archive;
                levelPath = null;
            }
        }
        EditorDocument document = new(levelPath);
        using EditorWindow window = new(new NativeWindowSettings
        {
            ClientSize = new Vector2i(1440, 860),
            MinimumClientSize = new Vector2i(960, 620),
            Title = "SharpFAI Editor",
            Icon = ApplicationIcon.Load(),
            APIVersion = new Version(4, 1),
            Profile = ContextProfile.Core,
            Vsync = VSyncMode.On,
        }, catalog, document, language)
        {
            DisableMods = noMods,
            InitialDocumentLoadStarted = chartLoadStarted,
            RestartArguments = path =>
            [
                .. path is null ? Array.Empty<string>() : [path],
                .. propertiesPath is null ? Array.Empty<string>() : ["--properties", Path.GetFullPath(propertiesPath)],
                .. language is null ? Array.Empty<string>() : ["--language", language],
                .. noAudio ? new[] { "--no-audio" } : [],
                .. noMods ? new[] { "--no-mods" } : [],
            ],
        };
        if (archiveChoices is not null)
            window.ChooseArchiveLevel(archiveChoices);
        window.Run();
        return 0;
    }
}
