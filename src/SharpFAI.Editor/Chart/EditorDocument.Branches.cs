using Newtonsoft.Json.Linq;
using SharpFAI.Editor.Chart.Branches;

namespace SharpFAI.Editor.Chart;

internal sealed partial class EditorDocument
{
    internal bool HasBranchAuthoring => _branchWorkspace is not null;
    internal bool IsBranchDocument => _branchDocument;
    internal IReadOnlyList<BranchTrack> Branches =>
        _branchWorkspace is null ? [] : _branchWorkspace.Branches.ToArray();
    internal IReadOnlyList<string> BranchDiagnostics => _branchWorkspace?.Diagnostics ?? [];

    internal BranchTrack? FindBranch(string id) =>
        _branchWorkspace?.Branches.FirstOrDefault(branch => branch.Id == id);

    internal int BranchCountAt(int floor) =>
        _branchWorkspace?.Branches.Count(branch => branch.AnchorFloor == floor) ?? 0;

    internal bool HasInvalidBranchAnchorAt(int floor) =>
        _branchWorkspace?.Branches.Any(branch => branch.AnchorFloor == floor && !branch.AnchorValid) == true;

    internal void EnableBranchAuthoring()
    {
        if (_branchDocument)
            throw new InvalidOperationException("A branch document cannot create nested branches.");
        if (_branchWorkspace is not null)
            return;
        _branchWorkspace = BranchWorkspaceData.Create(_level.root);
        SyncBranchAuthoring();
    }

    internal void AddBranch(BranchTrack branch)
    {
        if (_branchDocument)
            throw new InvalidOperationException("A branch document cannot create nested branches.");
        EnsureBranchAuthoring();
        int index = _branchWorkspace!.Branches.Count;
        Apply(new(
            () =>
            {
                if (index == _branchWorkspace.Branches.Count)
                    _branchWorkspace.Branches.Add(branch);
                else
                    _branchWorkspace.Branches.Insert(index, branch);
                SyncBranchAuthoring();
            },
            () =>
            {
                _branchWorkspace.Branches.RemoveAll(item => item.Id == branch.Id);
                SyncBranchAuthoring();
            },
            false, EditorOnly: true));
    }

    internal void RemoveBranch(string id)
    {
        if (_branchWorkspace?.Branches.FindIndex(branch => branch.Id == id) is not int index || index < 0)
            return;
        BranchTrack removed = _branchWorkspace.Branches[index];
        Apply(new(
            () =>
            {
                _branchWorkspace.Branches.RemoveAt(index);
                SyncBranchAuthoring();
            },
            () =>
            {
                _branchWorkspace.Branches.Insert(index, removed);
                SyncBranchAuthoring();
            },
            false, EditorOnly: true));
    }

    internal bool UpdateBranch(BranchTrack branch)
    {
        if (_branchWorkspace?.Branches.FindIndex(item => item.Id == branch.Id) is not int index || index < 0)
            return false;
        BranchTrack previous = _branchWorkspace.Branches[index];
        if (previous == branch)
            return true;
        Apply(new(
            () =>
            {
                _branchWorkspace.Branches[index] = branch;
                SyncBranchAuthoring();
            },
            () =>
            {
                _branchWorkspace.Branches[index] = previous;
                SyncBranchAuthoring();
            },
            false, EditorOnly: true));
        return true;
    }

    internal void SetBranchHitsoundVolume(string id, int volume, object group)
    {
        if (_branchWorkspace?.Branches.FindIndex(branch => branch.Id == id) is not int index || index < 0)
            return;
        BranchTrack before = _branchWorkspace.Branches[index];
        int next = Math.Clamp(volume, 0, 100);
        if (before.HitsoundVolume == next)
            return;
        BranchTrack after = before with { HitsoundVolume = next };
        Apply(new(
            () =>
            {
                _branchWorkspace.Branches[index] = after;
                SyncBranchAuthoring();
            },
            () =>
            {
                _branchWorkspace.Branches[index] = before;
                SyncBranchAuthoring();
            },
            false, EditorOnly: true, Group: group));
    }

    internal bool CommitBranchSource(string id, JObject source)
    {
        BranchTrack? branch = FindBranch(id);
        if (branch is null)
            return false;
        var clean = (JObject)source.DeepClone();
        clean.Remove(BranchWorkspaceData.RootKey);
        clean.Remove("sharpFaiBranches");
        return UpdateBranch(branch with { Revision = branch.Revision + 1, Source = clean });
    }

    internal JObject BuildRootForWrite()
    {
        if (_branchWorkspace is null)
            return _level.root;
        SyncBranchAuthoring();
        return _branchWorkspace.BuildCompositionRoot();
    }

    internal JObject BuildRootForBackup()
    {
        if (_branchWorkspace is not null)
            SyncBranchAuthoring();
        return (JObject)_level.root.DeepClone();
    }

    internal string NextBranchName(string prefix = "分轨 ")
    {
        int number = 1;
        while (_branchWorkspace?.Branches.Any(branch =>
                   string.Equals(branch.Name, prefix + number, StringComparison.Ordinal)) == true)
            number++;
        return prefix + number;
    }

    private void EnsureBranchAuthoring()
    {
        if (_branchWorkspace is null)
            _branchWorkspace = BranchWorkspaceData.Create(_level.root);
    }

    private void SyncBranchAuthoring()
    {
        if (_branchWorkspace is null)
            return;
        _branchWorkspace.UpdateMainSource(_level.root);
        _level.root[BranchWorkspaceData.RootKey] = _branchWorkspace.CreateJson();
    }

    private BranchTrack[]? CaptureBranches() =>
        _branchWorkspace is null ? null : _branchWorkspace.Branches.ToArray();

    private void RestoreBranches(IReadOnlyList<BranchTrack>? branches)
    {
        if (branches is null)
            return;
        EnsureBranchAuthoring();
        List<BranchTrack> current = _branchWorkspace!.Branches;
        current.Clear();
        current.AddRange(branches);
        SyncBranchAuthoring();
    }
}
