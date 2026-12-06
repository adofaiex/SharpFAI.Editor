using SharpFAI.Util;

namespace SharpFAI.Editor.Chart.Branches;

internal static class BranchEventRules
{
    public static bool AllowsEventType(bool isBranchDocument, string type) =>
        !isBranchDocument || FloorTimingEvents.Contains(type);

    public static bool AllowsFirstFloorEvent(bool isBranchDocument, bool catalogAllows, string type) =>
        AllowsEventType(isBranchDocument, type) && (catalogAllows || isBranchDocument && type == "SetSpeed");

    public static bool AllowsEventOnFloor(bool isBranchDocument, int floor, bool catalogAllows, string type) =>
        floor == 0 ? AllowsFirstFloorEvent(isBranchDocument, catalogAllows, type) : AllowsEventType(isBranchDocument, type);
}
