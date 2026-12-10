using OpenTK.Mathematics;
using SharpFAI.Player.Engine.Events;
using Thrust.Graphics;

namespace SharpFAI.Player.Engine;

internal sealed partial class ImageDecorationTimeline
{
    private int _firstGridItem;
    private bool _runtimeGrid;

    internal void SetGridPlayback(bool playing)
    {
        if (FreeRoam is null || _runtimeGrid == playing) return;
        _runtimeGrid = playing;
        foreach (var region in FreeRoam.Regions) region.Playing = playing;
        for (int i = _firstGridItem; i < Items.Count; i++)
        {
            Items[i].InvalidateGrid();
            ChangedItems.Add(Items[i]);
        }
    }

    private void AddFreeRoamGrid(FreeRoamTimeline roam, float tileSize, CancellationToken token)
    {
        _firstGridItem = Items.Count;
        foreach (var region in roam.Regions)
        {
            token.ThrowIfCancellationRequested();
            for (int y = 0; y < region.Height; y++)
            for (int x = 0; x < region.Width; x++)
            {
                var cell = region.CellAt(x, y);
                if ((cell & FreeRoamTimeline.Cell.Removed) != 0) continue;
                bool twirl = (cell & FreeRoamTimeline.Cell.Twirl) != 0;
                bool warning = (cell & FreeRoamTimeline.Cell.Warning) != 0;
                string sprite = (twirl, warning) switch
                {
                    (true, true) => "\0roam-both", (true, false) => "\0roam-twirl",
                    (false, true) => "\0roam-warning", _ => "\0roam-tile",
                };
                if (!Images.ContainsKey(sprite)) Images.Add(sprite, GridImage(twirl, warning));
                var source = new AddImageDecoration { Floor = region.Floor, RelativeTo = "Tile", Depth = 1 };
                var pose = InitialPose(source, sprite, Images, tileSize) with
                {
                    Position = region.PositionOf(new(x, y)),
                    TextureScale = new Vector2(tileSize * .82f * region.Radius / GridResolution),
                    Tint = warning ? new(1, .48f, .22f, 1) : twirl ? new(.65f, .55f, 1, 1) : new(.82f, .78f, .61f, 1),
                };
                Items.Add(new Item(source, pose, Vector2.One, Items.Count, tileSize) { Grid = region });
            }
        }
    }

    private const int GridResolution = 64;

    private static DecorationImage GridImage(bool twirl, bool warning)
    {
        byte[] pixels = new byte[GridResolution * GridResolution * 4];
        for (int y = 0; y < GridResolution; y++)
        for (int x = 0; x < GridResolution; x++)
        {
            // All distances use the same normalized square as the cell's hit area.
            Vector2 point = (new Vector2(x + .5f, y + .5f) / GridResolution - new Vector2(.5f)) * 2;
            Vector2 corner = Vector2.ComponentMax(Vector2.Abs(point) - new Vector2(.8f), Vector2.Zero);
            float edge = corner.Length - .19f;
            float coverage = Math.Clamp(.5f - edge * GridResolution / 2, 0, 1);
            float ink = Math.Clamp((edge + .085f) * GridResolution / 2 + .5f, .18f, 1);
            if (twirl)
            {
                float ring = MathF.Abs(point.Length - .47f);
                bool arrow = Segment(point, new(.08f, .46f), new(.32f, .45f)) < .055f ||
                    Segment(point, new(.32f, .45f), new(.22f, .25f)) < .055f;
                if (ring < .055f && !(point.X > .13f && point.Y > .12f) || arrow) ink = 1;
            }
            if (warning && (Segment(point, new(0, -.05f), new(0, .35f)) < .065f ||
                (point - new Vector2(0, -.26f)).Length < .074f)) ink = 1;
            int i = 4 * (y * GridResolution + x);
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = (byte)MathF.Round(255 * coverage * ink);
        }
        return new ImageDecoder.RgbaImage(GridResolution, GridResolution, pixels);

        static float Segment(Vector2 point, Vector2 a, Vector2 b)
        {
            var line = b - a;
            return (point - a - line * Math.Clamp(Vector2.Dot(point - a, line) / line.LengthSquared, 0, 1)).Length;
        }
    }
}
