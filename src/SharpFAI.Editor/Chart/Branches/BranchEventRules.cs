namespace SharpFAI.Editor.Chart.Branches;

internal static class BranchEventRules
{
    public static bool AllowsFirstFloorEvent(bool isBranchDocument, bool catalogAllows, string type) =>
        catalogAllows || isBranchDocument && type == "SetSpeed";
}
