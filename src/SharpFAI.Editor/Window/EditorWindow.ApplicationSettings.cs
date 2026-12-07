using System.Globalization;
using ImGui4NET;
using SharpFAI.Editor.Presentation;
using SharpFAI.Player;
using SharpFAI.Player.AudioOutput;
using SharpFAI.Player.Desktop;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private readonly ApplicationSettingsStore _settingsStore = ApplicationSettingsStore.ForApplication(editor: true);
    private readonly ApplicationSettingsWindow _settingsWindow = new();
    private readonly ApplicationThemeRuntime _uiTheme = new();
    private readonly AudioCalibrationWindow _audioCalibration = new();
    private readonly ApplicationWindowModeController _windowMode = new();
    private readonly DisplayFrameLimit _displayFrameLimit = new();
    private ApplicationSettings _applicationSettings = ApplicationSettings.EditorDefaults;
    private ApplicationSettings? _pendingApplicationSettings;
    private readonly string? _commandLineLanguage;

    private void LoadApplicationSettings()
    {
        _applicationSettings = _settingsStore.Load();
        _audioMonitor.PeakCount = _applicationSettings.AudioMonitorPeakCount;
        if (_commandLineLanguage is not null)
            _applicationSettings = _applicationSettings with { Language = L.IsChinese ? "zh-Hans" : "en" };
        ApplyApplicationSettings();
    }

    private void ApplyApplicationSettings()
    {
#if !ANDROID
        _windowMode.Apply(this, _applicationSettings.WindowMode);
        _applicationSettings.ApplyFramePacing(this);
#endif
        L.Language = _applicationSettings.Language is { } language
            ? CultureInfo.GetCultureInfo(language)
            : CultureInfo.CurrentUICulture;
        ApplyUiScale(_applicationSettings.UiScale);
        _audioCalibration.SetOutputVolume(_applicationSettings.MasterVolume);
        if (_playback is { } renderer)
            ApplyPreviewSettings(renderer);
    }

    private void ApplyPendingApplicationSettings()
    {
        bool settingsChanged = _pendingApplicationSettings is not null;
        if (_pendingApplicationSettings is { } settings)
        {
            _pendingApplicationSettings = null;
            _applicationSettings = settings;
            ApplyApplicationSettings();
        }
#if !ANDROID
        var mode = _windowMode.ApplyPending(this);
        if (mode is { } current)
        {
            _applicationSettings = _applicationSettings with { WindowMode = current };
            _settingsStore.TrySave(_applicationSettings);
        }
        _displayFrameLimit.Update(this, _applicationSettings, settingsChanged || mode.HasValue);
#endif
    }

    private void ApplyPreviewSettings(Player.Engine.LevelRenderer renderer)
    {
        renderer.ApplyVisualSettings(_applicationSettings);
        renderer.SkipAudio = _applicationSettings.SkipAudio;
        ApplyPreviewAudioVolumes(renderer);
    }

    private void ApplyPreviewAudioVolumes(Player.Engine.LevelRenderer renderer)
    {
        int master = (_applicationSettings.MasterVolume * _auditionVolume + 50) / 100;
        renderer.SetPlaybackOutputVolumes(master,
            _auditionMode == AuditionMode.HitsoundsOnly ? 0 : _applicationSettings.MusicVolume,
            _auditionMode == AuditionMode.MusicOnly ? 0 : _applicationSettings.HitsoundVolume);
    }

    private void DrawApplicationSettingsMenuItem()
    {
        bool enabled = _videoExport?.Request is null;
        if (ImGui.MenuItem(L.IsChinese ? "设置" : "Settings", null, 0, (byte)(enabled ? 1 : 0)) == 0)
            return;

        if (_playbackView == PlaybackView.Manual)
        {
            ReleasePlaybackInput();
            PauseToPreview();
        }
        _settingsWindow.Open(_applicationSettings);
    }

    private bool TryApplyApplicationSettings(ApplicationSettings settings)
    {
        settings = settings with { AudioMonitorPeakCount = _audioMonitor.PeakCount };
        if (!_settingsStore.TrySave(settings))
            return false;

        // Apply localization between frames so all labels refer to the same windows during docking.
        _pendingApplicationSettings = settings;
        return true;
    }
}
