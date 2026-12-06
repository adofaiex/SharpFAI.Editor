using System.Text;
using ImGui4NET;
using SharpFAI.Editor.Android.Platform;

namespace SharpFAI.Editor.Android.Ui;

internal enum FileDialogMode
{
    Open,
    Save
}

internal sealed class ImGuiFileDialog(AndroidStorage storage, float density)
{
    private const string WindowId = "文件###sharpfai-file-dialog";
    private readonly byte[] _fileNameBuffer = new byte[512];
    private Action<string?>? _completed;
    private bool _openRequested;
    private bool _finishRequested;
    private string? _resultPath;
    private FileDialogMode _mode;
    private string _rootPath = "";
    private string _currentDirectory = "";
    private string _selectedPath = "";
    private string? _error;
    private bool _confirmOverwrite;
    private bool _allowOverwrite;
    private List<FileEntry> _entries = [];

    public bool IsOpen => _completed is not null;

    public bool TryOpen(FileDialogMode mode, string? suggestedName, Action<string?> completed, bool allowOverwrite = true)
    {
        if (IsOpen) return false;
        StorageRoot root = storage.DefaultRoot;
        _mode = mode;
        _completed = completed;
        _rootPath = _currentDirectory = root.Path;
        _selectedPath = "";
        _error = null;
        _openRequested = true;
        _finishRequested = false;
        _resultPath = null;
        _confirmOverwrite = false;
        _allowOverwrite = allowOverwrite;
        SetFileName(suggestedName ?? (mode == FileDialogMode.Save ? "untitled.adofai" : ""));
        Refresh();
        return true;
    }

    public void Cancel() => Complete(null);
    public void RestorePopup() => _openRequested = IsOpen;

    public unsafe void Draw()
    {
        if (_completed is null)
            return;
        if (_openRequested)
        {
            ImGui.OpenPopup(WindowId);
            _openRequested = false;
        }
        ImGuiIO* io = ImGui.GetIO();
        ImGui.SetNextWindowPos(
            V2(io->DisplaySize.x * .5f, io->DisplaySize.y * .5f),
            (int)ImGuiCond.ImGuiCond_Always,
            V2(.5f, .5f));
        ImGui.SetNextWindowSize(V2(
            Math.Max(600, Math.Min(2100, io->DisplaySize.x * .88f)),
            Math.Max(420, Math.Min(940, io->DisplaySize.y * .86f))),
            (int)ImGuiCond.ImGuiCond_Appearing);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.ImGuiWindowFlags_NoResize |
            ImGuiWindowFlags.ImGuiWindowFlags_NoMove |
            ImGuiWindowFlags.ImGuiWindowFlags_NoCollapse |
            ImGuiWindowFlags.ImGuiWindowFlags_NoSavedSettings |
            ImGuiWindowFlags.ImGuiWindowFlags_NoDocking;
        bool open = true;
        if (ImGui.BeginPopupModal(WindowId, ref open, (int)flags) == 0)
        {
            if (!open)
                Finish(null);
            return;
        }
        if (_finishRequested)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            Finish(_resultPath);
            return;
        }

        ImGui.TextUnformatted(_mode == FileDialogMode.Open ? "打开谱面" : "保存谱面");
        ImGui.SameLine();
        ImGui.TextDisabled(_mode == FileDialogMode.Open ? "选择 .adofai 或 .json" :
            _allowOverwrite ? "创建或覆盖 .adofai" : "创建新的 .adofai");
        ImGui.Separator();

        DrawRoots();
        ImGui.SameLine();
        if (ImGui.Button("刷新", V2(72 * density, 0)) != 0)
            Refresh();
        if (!storage.HasExternalStoragePermission)
        {
            ImGui.SameLine();
            if (ImGui.Button("允许访问存储", V2(148 * density, 0)) != 0)
                storage.RequestExternalStoragePermission();
        }

        DrawPathBar();
        if (_error is { Length: > 0 })
            ImGui.TextWrapped(_error);

        DrawEntries();

        if (_mode == FileDialogMode.Save)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("文件名");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(220, ImGui.GetContentRegionAvail().x - 160 * density));
            if (EditText("##file-name", _fileNameBuffer) != 0)
                _error = null;
        }

        if (_confirmOverwrite)
        {
            ImGui.TextColored(V4(1f, .72f, .28f, 1f), "文件已经存在，确认覆盖吗？");
            if (ImGui.Button("覆盖", V2(96 * density, 0)) != 0)
                CompleteSave(overwrite: true);
            ImGui.SameLine();
            if (ImGui.Button("返回", V2(96 * density, 0)) != 0)
                _confirmOverwrite = false;
        }
        else
        {
            string action = _mode == FileDialogMode.Open ? "打开" : "保存";
            bool enabled = _mode == FileDialogMode.Save
                ? GetFileName().Length > 0
                : _selectedPath.Length > 0 && File.Exists(_selectedPath);
            if (!enabled)
                ImGui.BeginDisabled();
            if (ImGui.Button(action, V2(112 * density, 0)) != 0)
                Accept();
            if (!enabled)
                ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("取消", V2(112 * density, 0)) != 0)
                Cancel();
        }

        if (!open)
            Cancel();
        if (_finishRequested)
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        if (_finishRequested)
            Finish(_resultPath);
    }

    private void DrawRoots()
    {
        IReadOnlyList<StorageRoot> roots = storage.Roots;
        for (int index = 0; index < roots.Count; index++)
        {
            StorageRoot root = roots[index];
            if (index > 0)
                ImGui.SameLine();
            bool current = string.Equals(_rootPath, root.Path, StringComparison.OrdinalIgnoreCase);
            string label = root.Name switch
            {
                "SharpFAI" => "SharpFAI",
                "App" => "App",
                "Device" => "设备",
                "Documents" => "文档",
                _ => root.Name
            };
            if (ImGui.Button(current ? $"[{label}]" : label, V2(84 * density, 0)) != 0)
                Navigate(root, root.Path);
        }
    }

    private void DrawPathBar()
    {
        if (ImGui.Button("上级", V2(72 * density, 0)) != 0)
            NavigateToParent();
        ImGui.SameLine();
        ImGui.TextWrapped(_currentDirectory);
        ImGui.Separator();
    }

    private void DrawEntries()
    {
        float footer = (_mode == FileDialogMode.Save ? 76 : 42) * density;
        if (ImGui.BeginChild("##entries", V2(0, -footer), 1) == 0)
            return;

        foreach (FileEntry entry in _entries)
        {
            string label = entry.IsDirectory ? $"[目录] {entry.Name}" : entry.Name;
            bool selected = !entry.IsDirectory &&
                string.Equals(entry.FullPath, _selectedPath, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable(label, (byte)(selected ? 1 : 0), 0, default) == 0)
                continue;
            if (entry.IsDirectory)
            {
                NavigateTo(entry.FullPath);
                break;
            }

            _selectedPath = entry.FullPath;
            _error = null;
            if (_mode == FileDialogMode.Open && ImGui.IsMouseDoubleClicked(0) != 0)
                Accept();
        }

        if (_entries.Count == 0)
            ImGui.TextDisabled("此目录中没有可显示的谱面或文件夹");
        ImGui.EndChild();
    }

    private void Navigate(StorageRoot root, string path)
    {
        _rootPath = root.Path;
        NavigateTo(path);
    }

    private void NavigateTo(string path)
    {
        try
        {
            _currentDirectory = Path.GetFullPath(path);
            _selectedPath = "";
            _error = null;
            Refresh();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _error = error.Message;
        }
    }

    private void NavigateToParent()
    {
        string? parent = Directory.GetParent(_currentDirectory)?.FullName;
        if (parent is null)
        {
            _error = "已经到达可浏览目录的顶端。";
            return;
        }

        StorageRoot? containingRoot = storage.Roots
            .Where(root => IsAtOrInside(parent, root.Path))
            .OrderByDescending(root => Path.GetFullPath(root.Path).Length)
            .Cast<StorageRoot?>()
            .FirstOrDefault();
        if (containingRoot is null)
        {
            _error = "上级目录不在可访问的存储范围内。";
            return;
        }

        _rootPath = containingRoot.Path;
        NavigateTo(parent);
    }

    private static bool IsAtOrInside(string path, string root)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string normalizedPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (normalizedPath.Equals(normalizedRoot, comparison))
            return true;
        if (normalizedRoot.Length == 0)
            return normalizedPath.StartsWith(Path.DirectorySeparatorChar);
        return normalizedPath.StartsWith(
            normalizedRoot + Path.DirectorySeparatorChar,
            comparison);
    }

    private void Refresh()
    {
        try
        {
            DirectoryInfo directory = new(_currentDirectory);
            if (!directory.Exists)
                directory.Create();
            _entries = directory.EnumerateFileSystemInfos()
                .Where(item => item is DirectoryInfo ||
                    item is FileInfo file && AndroidStorage.IsSupportedFile(file.FullName))
                .Select(item => new FileEntry(item.Name, item.FullName, item is DirectoryInfo))
                .OrderByDescending(item => item.IsDirectory)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _entries = [];
            _error = error.Message;
        }
    }

    private void Accept()
    {
        if (_mode == FileDialogMode.Open)
        {
            if (!File.Exists(_selectedPath))
            {
                _error = "请选择一个谱面文件。";
                return;
            }
            Complete(_selectedPath);
            return;
        }

        CompleteSave(overwrite: false);
    }

    private void CompleteSave(bool overwrite)
    {
        string path = Path.Combine(_currentDirectory, GetFileName());
        if (!Path.GetExtension(path).Equals(".adofai", StringComparison.OrdinalIgnoreCase) &&
            !(_allowOverwrite && Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)))
            path += ".adofai";
        if (File.Exists(path) && !overwrite)
        {
            if (_allowOverwrite)
                _confirmOverwrite = true;
            else
                _error = "文件已经存在，请输入一个新文件名。";
            return;
        }
        Complete(path);
    }

    private void Complete(string? path)
    {
        _resultPath = path is null ? null : Path.GetFullPath(path);
        _finishRequested = true;
    }

    private void Finish(string? path)
    {
        // Invoke after the popup has been closed: a successful save may now open another picker.
        Action<string?>? callback = _completed;
        _completed = null;
        callback?.Invoke(path);
    }

    private string GetFileName()
    {
        int end = Array.IndexOf(_fileNameBuffer, (byte)0);
        if (end < 0) end = _fileNameBuffer.Length;
        return Encoding.UTF8.GetString(_fileNameBuffer, 0, end).Trim();
    }

    private void SetFileName(string value)
    {
        Array.Clear(_fileNameBuffer);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Array.Copy(bytes, _fileNameBuffer, Math.Min(bytes.Length, _fileNameBuffer.Length - 1));
    }

    private unsafe static int EditText(string id, byte[] buffer)
    {
        fixed (byte* pointer = buffer)
            return ImGui.InputText(id, (sbyte*)pointer, (nuint)buffer.Length);
    }

    private static ImVec2 V2(float x, float y) => new() { x = x, y = y };
    private static ImVec4 V4(float r, float g, float b, float a) => new() { x = r, y = g, z = b, w = a };
    private readonly record struct FileEntry(string Name, string FullPath, bool IsDirectory);
}
