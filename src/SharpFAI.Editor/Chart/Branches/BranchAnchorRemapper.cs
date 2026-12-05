using Newtonsoft.Json.Linq;

namespace SharpFAI.Editor.Chart.Branches;

internal static class BranchAnchorRemapper
{
    public static int AnchorAfterInsert(int anchor, int floor, int count) =>
        anchor > floor ? anchor + count : anchor;

    public static (int Floor, bool Valid) AnchorAfterDelete(int anchor, int first, int last) =>
        anchor > last ? (anchor - (last - first + 1), true) :
        anchor < first ? (anchor, true) : (Math.Max(0, first - 1), false);

    public static void Insert(JObject root, int floor, int count)
    {
        if (count <= 0 || root[BranchWorkspaceData.RootKey] is not JObject authoring ||
            authoring["branches"] is not JArray branches)
            return;
        foreach (JObject branch in branches.OfType<JObject>())
        {
            int anchor = branch.Value<int?>("anchorFloor") ?? 0;
            int moved = AnchorAfterInsert(anchor, floor, count);
            if (moved != anchor)
                branch["anchorFloor"] = moved;
        }
    }

    public static void Delete(JObject root, int first, int last)
    {
        if (root[BranchWorkspaceData.RootKey] is not JObject authoring ||
            authoring["branches"] is not JArray branches)
            return;
        foreach (JObject branch in branches.OfType<JObject>())
        {
            int anchor = branch.Value<int?>("anchorFloor") ?? 0;
            var (moved, valid) = AnchorAfterDelete(anchor, first, last);
            if (moved != anchor || !valid)
                branch["anchorFloor"] = moved;
            if (!valid)
                branch["anchorValid"] = false;
        }
    }
}
