using ImGui4NET;
using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Chart.Branches;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Widgets;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private EditorDocument? _branchMain;
    private EditorDocument? _branchEditor;
    private string? _activeBranchId;
    private string? _renameBranchId;
    private string? _deleteBranchId;
    private readonly object _branchHitsoundEditGroup = new();

    private BranchTrack? ActiveBranch =>
        ((_branchMain ?? _document).FindBranch(_activeBranchId ?? ""));

    private bool CanCreateBranch() =>
        _playbackView == PlaybackView.Edit && !_inspectDecoration &&
        _hasFloorSelection && _rangeAnchor is null && _floor > 0 &&
        _floor <= _document.LastFloor;

    private void CreateBranchFromSelection()
    {
        if (!CanCreateBranch())
        {
            _showBranches = true;
            return;
        }

        _document.EnableBranchAuthoring();
        BranchTrack branch = BranchTrack.Create(Guid.NewGuid().ToString("N"),
            _document.NextBranchName(L.IsChinese ? "分轨 " : "Branch "),
            _floor, (JObject)_document.SnapshotForPlayback().root);
        _document.AddBranch(branch);
        _showBranches = true;
        OpenBranch(branch.Id);
    }

    private void OpenBranch(string id)
    {
        if (_activeBranchId == id && _branchEditor is not null)
            return;
        EditorDocument main = _branchMain ?? _document;
        if (_branchMain is not null && !CommitActiveBranch())
            return;
        main = _branchMain ?? main;
        BranchTrack? branch = main.FindBranch(id);
        if (branch is null)
            return;
        if (!branch.AnchorValid)
        {
            ShowError(new InvalidOperationException(L.IsChinese
                ? "该分轨的锚点已失效，请先重新绑定锚点。"
                : "This branch anchor is invalid. Rebind it before editing."));
            return;
        }

        EditorDocument? previous = _branchEditor;
        var editor = EditorDocument.CreateBranchDocument(main.PlaybackPath, branch.Source);
        _branchMain = main;
        _branchEditor = editor;
        _activeBranchId = id;
        _activeCanvasPane = CanvasPane.Branch;
        _branchLoadedVersion = -1;
        _branchFloor = 0;
        _branchHasFloorSelection = true;
        _branchRangeAnchor = null;
        _showBranches = true;
        _showBranchCanvas = true;
        if (previous is not null)
            DisposeBranchPlayback();
    }

    private bool CommitActiveBranch()
    {
        if (_branchMain is null || _branchEditor is null || _activeBranchId is null)
            return true;
        if (!_branchEditor.Modified)
            return true;
        JObject source = (JObject)_branchEditor.SnapshotForPlayback().root;
        if (!_branchMain.CommitBranchSource(_activeBranchId, source))
            return false;
        _branchEditor.MarkSaved();
        return true;
    }

    private bool ReturnToMainTrack()
    {
        if (!CommitActiveBranch())
            return false;
        _activeCanvasPane = CanvasPane.Main;
        return true;
    }

    private void ClearBranchSession()
    {
        DisposeBranchPlayback();
        _branchMain = null;
        _branchEditor = null;
        _activeBranchId = null;
        _activeCanvasPane = CanvasPane.Main;
        _renameBranchId = null;
        _deleteBranchId = null;
        _showBranchCanvas = false;
    }

    private void CloseBranchSession()
    {
        if (!CommitActiveBranch())
            return;
        ClearBranchSession();
    }

    private void DeleteBranch(string id)
    {
        EditorDocument main = _branchMain ?? _document;
        if (_activeBranchId == id)
        {
            if (!CommitActiveBranch())
                return;
            ClearBranchSession();
        }
        main.RemoveBranch(id);
        if (_renameBranchId == id)
            _renameBranchId = null;
        if (_deleteBranchId == id)
            _deleteBranchId = null;
    }

    private void DrawBranches()
    {
        if (!_showBranches)
            return;
        if (!BeginFramedSidePanel(BranchWindow, ref _showBranches))
            return;

        EditorDocument main = _branchMain ?? _document;
        if (_branchMain is not null)
        {
            WidgetDraw.TextDisabled(L.IsChinese
                ? "主轨和分轨同时显示；点击画布切换键盘编辑目标。"
                : "Main and branch are shown together. Click a canvas to choose the keyboard target.");
            if (ImGui.Button(L.IsChinese ? "关闭分轨视图" : "Close branch view", default) != 0)
                CloseBranchSession();
            ImGui.SameLine();
            ImGui.BeginDisabled((byte)(CanCreateBranch() ? 0 : 1));
            if (ImGui.Button(L.IsChinese ? "从主轨选区新建" : "New from main selection", default) != 0)
                CreateBranchFromSelection();
            ImGui.EndDisabled();
        }
        else
        {
            ImGui.BeginDisabled((byte)(CanCreateBranch() ? 0 : 1));
            if (ImGui.Button(L.IsChinese ? "创建分轨" : "Create branch", default) != 0)
                CreateBranchFromSelection();
            ImGui.EndDisabled();
            if (!CanCreateBranch())
                WidgetDraw.TextDisabled(L.IsChinese
                    ? "在主轨单选一个非首砖后才能创建分轨。"
                    : "Select one non-first main tile to create a branch.");
        }

        foreach (string diagnostic in main.BranchDiagnostics)
            ImGui.TextWrapped(diagnostic);
        ImGui.Separator();
        string? renameId = null;
        string? deleteId = null;
        string? openId = null;
        string? rebindId = null;
        const ImGuiTableFlags branchTableFlags = ImGuiTableFlags.ImGuiTableFlags_BordersInnerH |
            ImGuiTableFlags.ImGuiTableFlags_RowBg | ImGuiTableFlags.ImGuiTableFlags_SizingStretchProp |
            ImGuiTableFlags.ImGuiTableFlags_NoSavedSettings;
        if (ImGui.BeginTable("##branch-list", 3, (int)branchTableFlags, default, 0) != 0)
        {
            ImGui.TableSetupColumn("##actions", (int)ImGuiTableColumnFlags.ImGuiTableColumnFlags_WidthFixed,
                126 * _uiScale);
            ImGui.TableSetupColumn("##branch", (int)ImGuiTableColumnFlags.ImGuiTableColumnFlags_WidthStretch);
            ImGui.TableSetupColumn("##repair", (int)ImGuiTableColumnFlags.ImGuiTableColumnFlags_WidthFixed,
                98 * _uiScale);
            foreach (BranchTrack branch in main.Branches)
            {
                bool isActive = branch.Id == _activeBranchId;
                string label = $"{branch.Name} · F{branch.AnchorFloor} · {branch.FloorCount}" +
                    (branch.AnchorValid ? "" : L.IsChinese ? " · 失效" : " · invalid");
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.SmallButton((L.IsChinese ? "重命名##" : "Rename##") + branch.Id) != 0)
                    renameId = branch.Id;
                ImGui.SameLine();
                if (ImGui.SmallButton((L.IsChinese ? "删除##" : "Delete##") + branch.Id) != 0)
                    deleteId = branch.Id;

                ImGui.TableSetColumnIndex(1);
                if (ImGui.Selectable(label, (byte)(isActive ? 1 : 0), 0, default) != 0)
                    openId = branch.Id;
                if (_renameBranchId == branch.Id)
                {
                    ImGui.SetNextItemWidth(-1);
                    if (EditText("##branch-name-" + branch.Id, L.IsChinese ? "名称" : "Name",
                            branch.Name, live: false, (int)ImGuiInputTextFlags.ImGuiInputTextFlags_AutoSelectAll) is { } name)
                    {
                        if (!string.IsNullOrWhiteSpace(name))
                            main.UpdateBranch(branch with { Name = name.Trim() });
                        _renameBranchId = null;
                    }
                }

                ImGui.TableSetColumnIndex(2);
                if (!branch.AnchorValid)
                {
                    ImGui.BeginDisabled((byte)(CanCreateBranch() ? 0 : 1));
                    if (ImGui.SmallButton((L.IsChinese ? "重新绑定##" : "Rebind##") + branch.Id) != 0)
                        rebindId = branch.Id;
                    ImGui.EndDisabled();
                }
            }
            ImGui.EndTable();
        }

        if (main.Branches.Count == 0)
            WidgetDraw.TextDisabled(L.IsChinese ? "尚未创建分轨。" : "No branches have been created.");

        if (renameId is not null)
            _renameBranchId = renameId;
        if (deleteId is not null)
        {
            _deleteBranchId = deleteId;
            ImGui.OpenPopup(L.IsChinese ? "删除分轨###delete-branch" : "Delete branch###delete-branch");
        }
        if (rebindId is not null)
            main.UpdateBranch(main.FindBranch(rebindId)! with { AnchorFloor = _floor, AnchorValid = true });
        if (openId is not null)
            OpenBranch(openId);

        ImGui.Separator();
        if (ActiveBranch is { } activeBranch)
        {
            ImGui.TextUnformatted(activeBranch.Name);
            WidgetDraw.TextDisabled($"Floor {activeBranch.AnchorFloor} · {activeBranch.FloorCount} tiles · {activeBranch.Merge.TimeMode}");
            ImGui.TextUnformatted(L.IsChinese
                ? "分轨窗口使用独立编辑历史；Ctrl+Z 只作用于当前分轨。"
                : "This branch has an independent edit history. Ctrl+Z affects only this branch.");
        }

        string deleteTitle = L.IsChinese ? "删除分轨###delete-branch" : "Delete branch###delete-branch";
        if (ImGui.BeginPopupModal(deleteTitle) != 0)
        {
            BranchTrack? pending = _deleteBranchId is null ? null : main.FindBranch(_deleteBranchId);
            ImGui.TextUnformatted(pending is null ? "" : L.IsChinese
                ? $"确定删除“{pending.Name}”？"
                : $"Delete “{pending.Name}”?");
            if (ImGui.Button(L.IsChinese ? "删除" : "Delete", default) != 0)
            {
                if (_deleteBranchId is { } id)
                    DeleteBranch(id);
                _deleteBranchId = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button(L.T("Cancel"), default) != 0 || Pressed(ImGuiKey.ImGuiKey_Escape))
            {
                _deleteBranchId = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        EndFramedSidePanel();
    }
}
