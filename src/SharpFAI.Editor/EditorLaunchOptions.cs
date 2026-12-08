namespace SharpFAI.Editor;

internal sealed record EditorLaunchOptions(string? LevelPath, string? PropertiesPath, string? Language,
    bool NoAudio, bool NoMods)
{
    internal const string Usage =
        "SharpFAI.Editor [level.adofai | levels.zip | --open <path>] [--properties <path>] [--language en|zh-Hans] [--no-audio] [--no-mods]";

    internal static EditorLaunchOptions Parse(string[] args)
    {
        string? level = null, properties = null, language = null;
        bool noAudio = false, noMods = false, positional = false;
        for (int i = 0; i < args.Length; i++)
        {
            string argument = args[i];
            if (!positional && argument == "--") { positional = true; continue; }
            if (!positional && argument == "--no-audio") { noAudio = true; continue; }
            if (!positional && argument == "--no-mods") { noMods = true; continue; }
            if (!positional && argument is "--open" or "--properties" or "--language")
            {
                if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--"))
                    throw new ArgumentException($"Missing value for {argument}.");
                if (argument == "--properties") properties = args[i];
                else if (argument == "--language") language = args[i];
                else SetLevel(args[i]);
            }
            else if (positional || !argument.StartsWith('-')) SetLevel(argument);
            else throw new ArgumentException($"Unknown option: {argument}");
        }
        return new(level, properties, language, noAudio, noMods);

        void SetLevel(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("The level path is empty.");
            if (level is not null) throw new ArgumentException("Specify only one level path.");
            level = path;
        }
    }
}
