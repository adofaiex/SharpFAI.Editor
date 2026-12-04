namespace SharpFAI.Editor.Overlays;

internal sealed class AntennaLabelLayout
{
    private byte[] _cells = [];
    private const float CellWidth = 12;
    private float _width, _rowHeight;
    private int _columns, _rows;

    public void Reset(float width, float height, float rowHeight)
    {
        _width = Math.Max(0, width);
        _rowHeight = rowHeight;
        _columns = (int)MathF.Ceiling(_width / CellWidth);
        _rows = Math.Max(0, (int)(height / rowHeight));
        int count = _columns * _rows;
        if (_cells.Length < count) Array.Resize(ref _cells, Math.Max(count, _cells.Length * 2));
        _cells.AsSpan(0, count).Clear();
    }

    public void Reserve(float x, float y, float width, float height)
    {
        var (left, right) = Columns(x, width);
        int top = Math.Clamp((int)MathF.Floor(y / _rowHeight), 0, _rows);
        int bottom = Math.Clamp((int)MathF.Ceiling((y + height) / _rowHeight), 0, _rows);
        for (int row = top; row < bottom; row++)
            Cells(row, left, right).Fill(1);
    }

    public bool TryPlace(float desiredX, float desiredY, float width, out float x, out float y)
    {
        x = y = 0;
        if (_rows == 0 || _width <= 0 || width <= 0) return false;
        width = Math.Min(width, _width);
        desiredX = Math.Clamp(desiredX, 0, _width - width);
        int preferred = Math.Clamp((int)MathF.Round(desiredY / _rowHeight), 0, _rows - 1);
        for (int distance = 0; distance < _rows; distance++)
        {
            int row = preferred - distance;
            if (!TryReserve(row, desiredX, width, out x))
            {
                row = preferred + distance;
                if (distance == 0 || !TryReserve(row, desiredX, width, out x)) continue;
            }
            y = row * _rowHeight;
            return true;
        }
        return false;
    }

    private (int Left, int Right) Columns(float x, float width) =>
        (Math.Clamp((int)MathF.Floor(x / CellWidth), 0, _columns),
         Math.Clamp((int)MathF.Ceiling((x + width) / CellWidth), 0, _columns));

    private Span<byte> Cells(int row, int left, int right) => _cells.AsSpan(row * _columns + left, right - left);

    private bool TryReserve(int row, float desiredX, float width, out float x)
    {
        x = desiredX;
        if ((uint)row >= (uint)_rows) return false;
        var (left, right) = Columns(x, width);
        var preferred = Cells(row, left, right);
        if (!preferred.Contains((byte)1))
        {
            preferred.Fill(1);
            return true;
        }

        var cells = Cells(row, 0, _columns);
        float best = float.PositiveInfinity;
        for (int first = 0; first < cells.Length;)
        {
            int skip = cells[first..].IndexOf((byte)0);
            if (skip < 0) break;
            first += skip;
            int run = cells[first..].IndexOf((byte)1);
            int end = run < 0 ? cells.Length : first + run;
            float min = first * CellWidth, max = Math.Min(_width, end * CellWidth) - width;
            if (max >= min)
            {
                float candidate = Math.Clamp(desiredX, min, max);
                float distance = Math.Abs(candidate - desiredX);
                if (distance < best)
                {
                    best = distance;
                    x = candidate;
                }
            }
            first = end + 1;
        }
        if (!float.IsFinite(best)) return false;
        (left, right) = Columns(x, width);
        Cells(row, left, right).Fill(1);
        return true;
    }
}
