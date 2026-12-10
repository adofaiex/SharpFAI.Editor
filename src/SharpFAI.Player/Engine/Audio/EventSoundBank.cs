using SharpFAI.Serialization;
using Thrust.Audio;

namespace SharpFAI.Player.Engine.Audio;

/// <summary>The prepared game clips are shared; external PlaySound files belong to one chart revision.</summary>
internal sealed class EventSoundBank(string levelPath, CancellationToken token, Action<string>? warn = null)
{
    private const string Prefix = "Resources.Audio.snd";
    private static readonly Dictionary<string, Lazy<DecodedAudio?>> Sounds = ReadManifest();
    // Extra game cues aren't members of ADOFAI's HitSound enum. Offer them as portable
    // external file references and materialize their original bytes when a chart is saved.
    private const string ChartFolder = "SharpFAI-sounds/";
    private static readonly Dictionary<string, string> Bundled = typeof(EventSoundBank).Assembly.GetManifestResourceNames()
        .Where(r => r.StartsWith(Prefix, StringComparison.Ordinal) &&
            !Enum.TryParse<EventEnums.HitSound>(Path.GetFileNameWithoutExtension(r[Prefix.Length..]), out _))
        .ToDictionary(r => ChartFolder + r["Resources.Audio.".Length..], StringComparer.Ordinal);
    internal static readonly string[] AdditionalChoices = Bundled.Keys.Order(StringComparer.Ordinal).ToArray();
    internal static Stream? OpenBundled(string name) => Bundled.TryGetValue(name, out string? resource)
        ? typeof(EventSoundBank).Assembly.GetManifestResourceStream(resource) : null;

    private readonly Dictionary<string, DecodedAudio?> _chart = new(StringComparer.Ordinal);

    private static Dictionary<string, Lazy<DecodedAudio?>> ReadManifest()
    {
        var clips = new Dictionary<string, Lazy<DecodedAudio?>>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(EventSoundBank).Assembly;
        foreach (string name in assembly.GetManifestResourceNames())
            if (name.StartsWith(Prefix, StringComparison.Ordinal))
                clips.Add(Path.GetFileNameWithoutExtension(name[Prefix.Length..]), new(() => Decode(name)));
        clips.TryAdd("Kick", new(() => Decode("SharpFAI.Player.Resources.kick.wav")));
        return clips;

        DecodedAudio? Decode(string resource)
        {
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null) return null;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var clip = AudioDecoder.Decode(buffer.ToArray(), "embedded:" + resource, Path.GetExtension(resource));
            // Keep the kick synthesizer on its original 48 kHz stereo grid (including branch overlays).
            if (resource == Prefix + "Kick.wav" && clip is not null &&
                (clip.SampleRate != EventSoundMix.Rate || clip.Channels != 2) &&
                EventSoundMix.Voice.At(clip, 0, 1) is { } voice)
                return new() { Pcm = EventSoundMix.Create(new([voice]))!.ReadPcm(), SampleRate = EventSoundMix.Rate, Channels = 2 };
            return clip;
        }
    }

    internal static string Name(string value) =>
        Enum.TryParse<EventEnums.HitSound>(value, true, out var sound) && Enum.IsDefined(sound) ? sound.ToString() : value;
    internal static DecodedAudio? BuiltIn(string name) => Sounds.GetValueOrDefault(name)?.Value;

    internal DecodedAudio? Resolve(string name, bool external = false)
    {
        if (name is "" or "None") return null;
        if (BuiltIn(name) is { } builtIn) return builtIn;
        if (_chart.TryGetValue(name, out var cached)) return cached;
        DecodedAudio? audio = null;
        if (external && AudioDecoder.IsSupported(name))
        {
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(levelPath))!;
                string path = Path.GetFullPath(name.Replace('\\', '/'), directory);
                if (File.Exists(path)) audio = AudioDecoder.OpenStream(path, token);
                else if (Bundled.TryGetValue(name, out string? resource))
                    audio = BuiltIn(Path.GetFileNameWithoutExtension(resource[Prefix.Length..]));
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { }
        }
        if (audio is null)
            warn?.Invoke(external && Path.HasExtension(name)
                ? $"无法读取事件音效 / Cannot read event sound: {name}"
                : $"缺少事件音效，请重新准备游戏资源 / Missing prepared sound: {name}");
        return _chart[name] = audio;
    }

    // Attack markers from the game's RDConstants.hitSoundOffsetsArray, in real seconds.
    internal static double Lead(string name) => name switch
    {
        "Shaker" or "ShakerLoud" => .015, "Hammer" => .030, "Stick" => .021, "Squareshot" => .050,
        "ClapHit" => .036, "ClapHitEcho" => .116, "ReverbClap" => .026,
        "HeldbeatMidFuse" => .107, "HeldbeatMidSingSing" => .212, "HeldbeatEndFuse" => .099,
        _ => 0,
    };
}
