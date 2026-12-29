using SharpFAI.Player.ModSupport;
using Thrust.Audio;

namespace SharpFAI.Player.Engine;

public sealed partial class LevelRenderer
{
    private RealtimeModAudioStream? _modAudio;
    private int _modAudioGeneration = -1;
    private int _modAudioFailureGeneration = -1;
    private bool _refillingMixedEvents;
    private MetronomeSamples? _editorMetronome;

    internal void SetEditorMetronome(MetronomeSamples? metronome)
    {
        if (_editorMetronome == metronome) return;
        _editorMetronome = metronome;
        if (metronome is not null) _modAudioFailureGeneration = -1;
        _audioNeedsResync = true;
        StopModAudio();
    }

    // Null leaves output to the native tracks; otherwise the result says whether the chart can advance.
    private bool? SyncModAudio(double audioStartTime, bool eventChanged)
    {
        var mods = Mods;
        var effects = mods?.Entries<RealtimeAudioHook>(ModTarget) ?? [];
        var metronome = _editorMetronome;
        int generation = mods?.Generation ?? 0;
        if (_modAudioGeneration != generation || _audioNeedsResync || _progressScrubbing || !_isPlaying)
            StopModAudio();
        _modAudioGeneration = generation;
        bool hasStems = _audioMusic is not null || _audioHitsound is not null;
        if (!_audioBackendReady || _settings.SkipAudio || (!hasStems && effects.Count == 0 && metronome is null) ||
            generation == _modAudioFailureGeneration)
            return null;
        if (!_isPlaying || _progressScrubbing) return true;

        if (eventChanged && _modAudio is not null)
        {
            StopModAudio();
            _refillingMixedEvents = true;
        }
        _music?.Pause();
        _hitsound?.Pause();
        var gains = new ModMixGains(_musicEnabled ? MusicBusGain : 0,
            _hitsoundEnabled ? _hitsoundVolume * _hitsoundOutputGain : 0, _playbackOutputGain, _listenerGain);
        try
        {
            _modAudio ??= new(effects, new(_audioMusic, _audioHitsound, _pitch, 1,
                AudioClockShift, HitsoundClockShift / _pitch, metronome), audioStartTime / _pitch, gains,
                warmup: hasStems && !_refillingMixedEvents && effects.Count == 0, keepPlaying: ManualAttemptActive);
            if (_modAudio.Failed)
                throw new InvalidOperationException("The realtime audio worker stopped.");
            _modAudio.SetGains(gains);
            bool alreadyPlaying = _modAudio.Pump();
            _audioNeedsResync = false;
            bool mayAdvance = alreadyPlaying || _refillingMixedEvents ||
                ManualAttemptActive && _modAudio.UnderrunPosition.HasValue;
            if (alreadyPlaying) _refillingMixedEvents = false;
            return mayAdvance;
        }
        catch (Exception error)
        {
            string message = error.GetBaseException().Message;
            if (mods is null) Console.Error.WriteLine($"[Audio] {message}");
            else mods.Report("audio.process", message);
            _modAudioFailureGeneration = generation;
            StopModAudio();
            _audioNeedsResync = true;
            return null;
        }
    }

    private void StopModAudio()
    {
        _modAudio?.Dispose();
        _modAudio = null;
        _refillingMixedEvents = false;
    }
}
