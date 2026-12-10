using Android.Content;
using Android.Widget;
using ImGui4NET;
using SharpFAI.Editor.Android.Platform;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Player;
using SharpFAI.Player.AudioOutput;

namespace SharpFAI.Editor.Android.Ui;

internal sealed class EditorAndroidApplication(AndroidStorage storage, float density) : IApplication
{
    private readonly EditorWindow _editor = new(
        new EditorCatalog(null),
        new EditorDocument(),
        "zh-Hans");
    private readonly ImGuiFileDialog _fileDialog = new(storage, density);
    private readonly AndroidApkInstaller _apkInstaller = new(storage.Activity);
    private readonly Queue<string> _pendingLevels = new();
    private bool _started;
    private int _width = 1;
    private int _height = 1;
    private long _lastBackPressed;

    public void Create()
    {
        _apkInstaller.Configure();
        _editor.RestartArguments = _ => [];
        ExternalUrl.Opener = OpenExternalUrl;
        ApplicationFileDialogs.Opener = _fileDialog.TryOpen;
        ApplicationFileDialogs.DrawOverlay = _fileDialog.Draw;
        PlaybackAudio.Configure(typeof(EditorWindow).Assembly);
        _editor.ConfigureAndroidFileDialogs(
            (directory, completed) => _fileDialog.TryOpen(new("打开谱面", ["adofai", "json", "zip"], InitialDirectory: directory), path =>
            {
                if (path is not null) completed(path);
            }),
            (suggested, completed, overwrite) => _fileDialog.TryOpen(new("保存谱面",
                overwrite ? ["adofai", "json"] : ["adofai"], Save: true, SuggestedName: suggested,
                AllowOverwrite: overwrite), completed),
            storage.Activity.FinishAndRemoveTask);
    }

    public void Resize(int width, int height)
    {
        _width = width;
        _height = height;
        if (_started)
            _editor.ResizeAndroid(width, height);
    }

    public void OnResume() => _apkInstaller.OnResume();

    internal void OpenLevel(string path) => _pendingLevels.Enqueue(path);

    public void GraphicsCreated(in GraphicsContext context)
    {
        if (_started)
            return;
        _started = true;
        _editor.InitializeAndroid(_width, _height, density);
        _fileDialog.RestorePopup();
    }

    public void GraphicsDisposing(in GraphicsContext context)
    {
        if (_started)
            _editor.CloseAndroid();
        _started = false;
    }

    public RenderOptions BeginRender()
    {
        return new RenderOptions(ClearColor: true);
    }

    public void Render(double deltaSeconds)
    {
        // Let an active open/save picker finish before processing another document.
        if (!_fileDialog.IsOpen && _pendingLevels.TryDequeue(out string? path))
            _editor.QueueOpenLevel(path);
        _editor.RenderAndroid(deltaSeconds);
        _fileDialog.Draw();
    }

    public unsafe ImDrawData* EndRender()
    {
        ImGui.Render();
        return ImGui.GetDrawData();
    }

    public bool KeyDown(ImGuiKey key) => !_fileDialog.IsOpen && _editor.AndroidKeyDown(key);
    public void KeyUp(ImGuiKey key) => _editor.AndroidKeyUp(key);
    internal void CancelGameplayInput() => _editor.CancelAndroidGameplayInput();
    public void TextInput(uint codepoint)
    {
        if (!_fileDialog.IsOpen) _editor.AndroidTextInput(codepoint);
    }
    public bool TryManualTouchDown(int pointerId, float x, float y) =>
        !_fileDialog.IsOpen && _editor.TryAndroidManualTouchDown(pointerId, x, y);
    public void ManualTouchUp(int pointerId) => _editor.AndroidManualTouchUp(pointerId);
    public void CancelManualTouches() => _editor.CancelAndroidManualTouches();
    public void Scroll(float x, float y) { }
    public bool WantsSoftKeyboard => _editor.AndroidWantsSoftKeyboard;

    public bool BackPressed()
    {
        if (_fileDialog.IsOpen)
        {
            _fileDialog.Cancel();
            _lastBackPressed = 0;
            return true;
        }
        if (_editor.HandleAndroidBack())
        {
            _lastBackPressed = 0;
            return true;
        }

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastBackPressed != 0 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(_lastBackPressed, now).TotalSeconds <= 2)
        {
            _lastBackPressed = 0;
            _editor.CloseAndroidAfterConfirmation(storage.Activity.FinishAndRemoveTask);
            return true;
        }

        _lastBackPressed = now;
        Toast.MakeText(storage.Activity, "再按一次返回键退出应用", ToastLength.Short)?.Show();
        return true;
    }

    public void Dispose()
    {
        _fileDialog.CancelAll();
        if (_started)
            _editor.CloseAndroid();
        _started = false;
        ExternalUrl.Opener = null;
        ApplicationFileDialogs.Opener = null;
        ApplicationFileDialogs.DrawOverlay = null;
        _apkInstaller.Dispose();
    }

    private void OpenExternalUrl(string url)
    {
        Intent intent = new(Intent.ActionView);
        intent.SetData(global::Android.Net.Uri.Parse(url));
        intent.AddFlags(ActivityFlags.NewTask);
        storage.Activity.StartActivity(intent);
    }
}
