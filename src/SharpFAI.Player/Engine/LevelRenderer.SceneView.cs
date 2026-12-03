using OpenTK.Mathematics;

namespace SharpFAI.Player.Engine;

public sealed unsafe partial class LevelRenderer
{
    internal readonly record struct SceneTile(OfficialFloorMeshBaker.Shape Shape, Vector2d Center,
        Vector2 Scale, float Rotation);

    internal void CollectSceneTiles(FloorRegion region, int focus, int limit, List<int> result)
    {
        result.Clear();
        if (_visibleFloorIndex is { } index)
            index.SelectNearby(region, focus, limit, result);
        else
            for (int i = 0; i < _floors.Count && result.Count < limit; i++)
                result.Add(i);
    }

    internal double FloorOverlaySweepDegrees(int index)
    {
        var floor = _floors[index];
        double previousAngle = index > 0 ? _floors[index - 1].angle : floor.angle;
        return SharpFAI.Util.LevelUtils.SweptDegrees(previousAngle, floor.angle, floor.isCW, floor.isMidspin);
    }

    internal bool TryGetFloorOverlayTile(int index, out SceneTile tile, out bool clockwise)
    {
        tile = default;
        clockwise = false;
        if ((uint)index >= (uint)_floors.Count) return false;
        var (transform, opacity) = DecorationParentState(index);
        if (opacity <= 0) return false;
        var floor = _floors[index];
        var remainder = _floorPositionRemainders?[index] ?? Vector2.Zero;
        tile = new(OfficialFloorMeshBaker.Shape.Create(floor, _trackStates[index].Material),
            new((double)floor.position.X + remainder.X + transform.Offset.X,
                (double)floor.position.Y + remainder.Y + transform.Offset.Y), transform.Scale, transform.Rotation);
        clockwise = floor.isCW;
        return true;
    }

    internal bool TryGetSceneTile(int index, out SceneTile tile)
    {
        tile = default;
        if ((uint)index >= (uint)_floors.Count) return false;
        var state = _trackStates[index];
        var floor = _floors[index];
        var transform = state.Transform;
        Vector2 remainder = _floorPositionRemainders?[index] ?? Vector2.Zero;
        tile = new(OfficialFloorMeshBaker.Shape.Create(floor, state.Material),
            new Vector2d((double)floor.position.X + remainder.X + transform.Offset.X,
                (double)floor.position.Y + remainder.Y + transform.Offset.Y),
            transform.Scale, transform.Rotation);
        return true;
    }
}
