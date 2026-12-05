using Newtonsoft.Json.Linq;
using SharpFAI.ChartComposition;

namespace SharpFAI.Editor.Chart.Branches;

internal sealed class BranchWorkspaceData
{
    public const string RootKey = "sharpFaiAuthoring";
    public const string Kind = "branchComposition";

    private BranchWorkspaceData(JObject mainSource, IReadOnlyList<BranchTrack> branches,
        IReadOnlyList<string> diagnostics)
    {
        MainSource = mainSource;
        Branches = branches.ToList();
        Diagnostics = diagnostics;
    }

    public JObject MainSource { get; private set; }
    public List<BranchTrack> Branches { get; }
    public IReadOnlyList<string> Diagnostics { get; }
    public static BranchWorkspaceData Create(JObject root) => new(CopyMainSource(root), [], []);

    public static BranchWorkspaceData? TryRead(JObject root)
    {
        if (root[RootKey] is not JObject authoring || authoring.Value<string>("kind") != Kind)
            return null;
        if (authoring.Value<int?>("formatVersion") is not 1)
            return null;
        if (authoring["main"] is not JObject main)
            return null;

        var diagnostics = new List<string>();
        var branches = new List<BranchTrack>();
        if (authoring["branches"] is JArray entries)
        {
            foreach (JToken entry in entries)
            {
                BranchTrack? branch = BranchTrack.TryParse(entry, out string? error);
                if (branch is null)
                {
                    if (error is not null) diagnostics.Add(error);
                    continue;
                }
                branches.Add(branch);
            }
        }
        return new(CopyMainSource(main), branches, diagnostics);
    }

    public JObject BuildCompositionRoot()
    {
        BranchMergeSettings settings = Branches.FirstOrDefault()?.Merge ?? new();
        BranchCompositionOptions options = new(
            settings.TimeMode,
            settings.KeepBpm,
            settings.HidePlayableTrack,
            settings.FadeOnPass,
            settings.CameraFollow,
            Math.Max(1, Branches.Count == 0 ? 1 : Branches.Min(branch => branch.AnchorFloor)));
        BranchCompositionResult result = ChartComposer.Compose(MainSource,
            Branches.Select(branch => branch.ToCompositionSource()).ToArray(), options);
        result.Chart[RootKey] = CreateJson();
        return result.Chart;
    }

    public JObject CreateJson() => new()
    {
        ["formatVersion"] = 1,
        ["kind"] = Kind,
        ["main"] = MainSource.DeepClone(),
        ["branches"] = new JArray(Branches.Select(branch => branch.ToJson())),
    };

    public void UpdateMainSource(JObject root) => MainSource = CopyMainSource(root);

    private static JObject CopyMainSource(JObject root) => new(root.Properties()
        .Where(property => property.Name is not (RootKey or "sharpFaiBranches"))
        .Select(property => property.DeepClone()));
}
