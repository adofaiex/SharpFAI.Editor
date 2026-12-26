namespace SharpFAI.Player.Engine.Audio;

/// <summary>MasterPrivate feeds the Master Duck Volume sidechain at unity gain.</summary>
internal sealed class MasterMix(int sampleRate)
{
    internal const float DefaultListenerGain = .5f;
    internal const double WarmupSeconds = 1;
    private const float ThresholdDb = -1.2f;
    private const float Ratio = 9.5f;
    private const float KneeDb = 3;
    private static readonly float KneeStart = MathF.Pow(10, (ThresholdDb - KneeDb * .5f) / 20);
    private readonly float _release = MathF.Exp(-1f / (sampleRate * .120f));
    private float _reductionDb;

    internal static float ListenerGain(int percent)
    {
        float volume = Math.Clamp(percent, 0, 100) / 100f;
        return DefaultListenerGain * volume * volume;
    }

    internal static float BusGain(int percent) => percent <= 0 ? 0 :
        MathF.Pow(10, Math.Min(percent, 100) / 100f - 1);

    // Both channels share one detector so compression preserves the stereo image.
    internal void Process(Span<float> samples, int channels, float listenerGain, float fullScale = 1)
    {
        for (int first = 0; first < samples.Length; first += channels)
        {
            var frame = samples.Slice(first, channels);
            float peak = 0;
            foreach (ref float sample in frame)
            {
                if (!float.IsFinite(sample)) sample = 0;
                peak = Math.Max(peak, Math.Abs(sample));
            }
            float reduction = 0;
            if (peak > KneeStart * fullScale)
            {
                float above = 20 * MathF.Log10(peak / fullScale) - ThresholdDb;
                float knee = above + KneeDb * .5f;
                reduction = (1 - 1 / Ratio) * (above >= KneeDb * .5f ? above : knee * knee / (2 * KneeDb));
            }
            // Attack is 0 ms. Release decays the gain reduction over 120 ms.
            _reductionDb = Math.Max(reduction, _reductionDb * _release);
            if (_reductionDb < .00001f) _reductionDb = 0;
            float gain = _reductionDb == 0 ? listenerGain : listenerGain * MathF.Pow(10, -_reductionDb / 20);
            foreach (ref float sample in frame) sample *= gain;
        }
    }
}
