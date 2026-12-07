using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Storage;
#if !ANDROID
using NativeFileDialog;
#endif

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private string? _branchFileStatus;

    private void ImportBranchChart()
    {
        if (!CanCreateBranch()) return;
        EditorDocument main = _branchMain ?? _document;
        int anchor = _floor;
        try
        {
#if ANDROID
            if (_androidOpenDialog?.Invoke(null, path => ImportBranchPath(main, anchor, path)) != true)
                throw new InvalidOperationException("Android file dialog is unavailable.");
#else
            string[]? paths = NativeFileDialog.NativeFileDialog.GetFileDialog()?.OpenFile(
                L.IsChinese ? "导入谱面为分轨" : "Import chart as branch",
                Path.GetDirectoryName(main.PlaybackPath)!,
                new OpenFileFilter { Filter = new() { ["ADOFAI / JSON"] = ["adofai", "json"] } });
            if (paths is { Length: > 0 }) ImportBranchPath(main, anchor, paths[0]);
#endif
        }
        catch (Exception error) { ShowError(error); }
    }

    private void ImportBranchPath(EditorDocument main, int anchor, string path)
    {
        if (main != (_branchMain ?? _document)) return;
        try
        {
            FinishNumericEdit();
            if (!CommitActiveBranch()) return;
            BranchTrack branch = BranchChartStorage.Import(main, path, anchor);
            _branchFileStatus = L.IsChinese ? $"已导入：{branch.Name}" : $"Imported: {branch.Name}";
            _showBranches = true;
            OpenBranch(branch.Id);
        }
        catch (Exception error) { ShowError(error); }
    }

    private void ExportBranchChart()
    {
        EditorDocument main = _branchMain ?? _document;
        if (ActiveBranch is not { } branch) return;
        try
        {
            FinishNumericEdit();
            // Freeze the current draft before opening a platform file picker. Exporting
            // a copy must not commit the draft or mark the working document as saved.
            JObject chart = main.BuildBranchRootForExport(branch.Id, GetBranchDraft(main));
            string source = main.PlaybackPath;
            string name = string.Concat(branch.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            string suggested = (string.IsNullOrWhiteSpace(name) ? "branch" : name) + "-export.adofai";
#if ANDROID
            if (_androidSaveDialog?.Invoke(suggested, path =>
                {
                    if (!string.IsNullOrWhiteSpace(path)) WriteBranchExport(chart, source, path);
                }, false) != true)
                throw new InvalidOperationException("Android file dialog is unavailable.");
#else
            string? file = NativeFileDialog.NativeFileDialog.GetFileDialog()?.SaveFile(
                L.IsChinese ? "导出当前分轨谱面" : "Export current branch chart",
                Path.GetDirectoryName(source)!, suggested,
                new SaveFileFilter { Filter = new() { ["ADOFAI"] = "adofai" } });
            if (!string.IsNullOrWhiteSpace(file)) WriteBranchExport(chart, source, file);
#endif
        }
        catch (Exception error) { ShowError(error); }
    }

    private void WriteBranchExport(JObject chart, string source, string path)
    {
        try
        {
            string destination = EditorFileStorage.SaveBranchOutput(path, chart, source);
            _branchFileStatus = L.IsChinese ? $"已导出分轨：{destination}" : $"Exported branch: {destination}";
            _showBranches = true;
        }
        catch (Exception error) { ShowError(error); }
    }
}
