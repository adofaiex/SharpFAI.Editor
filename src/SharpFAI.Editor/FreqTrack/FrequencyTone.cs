using System.Globalization;

namespace SharpFAI.Editor.FreqTrack;

internal readonly record struct FrequencyTone(int MidiNote, string Name, double Hertz)
{
    private static readonly string[] PitchNames =
        ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    internal static IReadOnlyList<FrequencyTone> All { get; } = CreateAll();

    internal string Label => string.Create(CultureInfo.InvariantCulture,
        $"{Name} ({Hertz:0.000})");

    private static FrequencyTone[] CreateAll()
    {
        var tones = new FrequencyTone[108];
        for (int index = 0; index < tones.Length; index++)
        {
            int midiNote = 12 + index;
            string name = PitchNames[midiNote % 12] + (midiNote / 12 - 1).ToString(CultureInfo.InvariantCulture);
            double hertz = 440 * Math.Pow(2, (midiNote - 69) / 12.0);
            tones[index] = new(midiNote, name, hertz);
        }
        return tones;
    }
}
