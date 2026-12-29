using System.Globalization;
using SharpFAI.ModApi;

namespace SharpFAI.MagicShapeMultiply;

public sealed class MagicShapeMod : ISharpFaiMod
{
    private static readonly ToolWindowId WindowId = new("com.sharpfai.magic-shape-multiply/editor");
    private IToolWindowRegistry _windows = null!;

    public ValueTask ActivateAsync(IModContext context, CancellationToken cancellationToken)
    {
        var edits = context.GetRequiredService<IChartEdits>();
        _windows = context.GetRequiredService<IToolWindowRegistry>();
        _windows.Register(new(WindowId, "MagicShapeMultiply", UiHost.Editor, ToolWindowKind.Dockable,
            ToolWindowScope.Document, MinimumSize: new(380, 370)), () => new ShapeWindow(edits));
        return ValueTask.CompletedTask;
    }

    [MenuItem("Tools/MagicShapeMultiply", Shortcut = "Ctrl+M", SnapshotChart = false)]
    private async ValueTask Open(CancellationToken token) => await _windows.OpenAsync(WindowId, token);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class ShapeWindow(IChartEdits edits) : IToolWindow
{
    private Operation _mode;
    private Direction _direction;
    private bool _relative, _twirlFirst, _reverse, _manual, _toEnd, _preview = true;
    private int _correction;
    private string _bpm = "100", _factor = "1", _vertices = "4", _first = "", _last = "";
    private string? _status;
    private (ChartRevision Revision, int First, int Last, ShapeOptions Options)? _key;
    private ChartEditRequest? _plan;
    private string? _error;

    public IReadOnlyList<UiNode> Build(in ToolWindowContext context)
    {
        if (context.Command.Chart is not { } chart || context.Command.Playback.Mode != PlaybackMode.Edit)
        {
            _key = null;
            _plan = null;
            return [new UiText("请在编辑模式中打开谱面。")];
        }
        var nodes = new List<UiNode>
        {
            new UiChoice("mode", "操作", (int)_mode, ["固定打击 BPM", "整体变速", "按倍率改形", "创建魔法阵"]),
            new UiToggle("manual", "手动指定砖块范围", _manual),
        };
        bool create = _mode == Operation.Create;
        var range = chart.SelectedRange;
        if (_manual)
        {
            nodes.Add(new UiTextInput("first", "起始砖块", _first));
            nodes.Add(new UiToggle("toEnd", $"结束砖块设为终点（#{chart.LastFloor}）", _toEnd));
            if (!_toEnd) nodes.Add(new UiTextInput("last", "结束砖块", _last));
            int b = chart.LastFloor;
            range = int.TryParse(_first, out int a) && (_toEnd || int.TryParse(_last, out b))
                ? (Math.Min(a, b), Math.Max(a, b)) : null;
        }
        else if (range is { } selection)
        {
            _first = selection.First.ToString();
            _last = selection.Last.ToString();
            nodes.Add(new UiText($"选区  #{_first} – #{_last}   ·   {selection.Last - selection.First + 1} 块", true));
        }

        string input = _mode switch { Operation.Beat => _bpm, Operation.Create => _vertices, _ => _factor };
        nodes.Add(new UiTextInput("value." + _mode, _mode switch
        {
            Operation.Beat => "打击 BPM",
            Operation.Create => "顶点数",
            _ => "速度倍率"
        }, input));
        if (create)
        {
            nodes.Add(new UiToggle("reverse", "反向旋转", _reverse));
            nodes.Add(new UiToggle("preview", "在画布上预览", _preview));
        }
        else if (_mode == Operation.Reshape)
        {
            nodes.Add(new UiChoice("correction", "角度校正", _correction,
                ["关闭", "向后", "无方向", "向前"]));
            nodes.Add(new UiText("超过 360° 时，用暂停事件补足整圈。", true));
        }
        else
        {
            nodes.Add(new UiChoice("direction", "旋转方向", (int)_direction, ["保留原旋转", "内旋", "外旋", "清除旋转"]));
            nodes.Add(new UiChoice("format", "变速写法", _relative ? 1 : 0, ["BPM", "倍率"]));
            nodes.Add(new UiChoice("order", "事件优先显示", _twirlFirst ? 1 : 0, ["设定速度", "旋转"]));
            nodes.Add(new UiText("末块的出砖也会变速，后续砖块会继承速度。", true));
        }

        if (range is not { } r || !double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            _plan = null;
            _key = null;
            nodes.Add(new UiText(range is null ? "请选择砖块或指定范围。" : "请输入有效数值。"));
            return nodes;
        }
        var options = new ShapeOptions(_mode, value, _direction, _relative, _twirlFirst,
            _correction switch { 1 => "Backward", 2 => "None", 3 => "Forward", _ => null }, _reverse);
        var key = (chart.Revision, r.First, r.Last, options);
        if (_key != key)
        {
            _key = key;
            _plan = null;
            _error = null;
            try { _plan = ShapePlanner.Plan(chart, r.First, r.Last, options); }
            catch (InvalidDataException error) { _error = error.Message; }
        }
        if (_plan?.Operations is [InsertAngles insert])
        {
            nodes.Add(new UiText($"将在 #{insert.AfterFloor} 后新增 {insert.Angles.Count} 块。", true));
            if (_preview && insert.Angles.Count <= 4096)
                nodes.Add(new UiTrackPreview(chart.Revision, insert.AfterFloor, insert.Angles));
            else if (_preview)
                nodes.Add(new UiText("超过 4096 块，已隐藏预览。", true));
        }
        if (_error is not null) nodes.Add(new UiText(_error));
        else if (_plan?.Operations.Count == 0) nodes.Add(new UiText("当前设置无需修改。", true));
        nodes.Add(new UiButton("apply", create ? "创建魔法阵" : "应用到选区", _plan?.Operations.Count > 0));
        if (_status is not null) nodes.Add(new UiText(_status));
        return nodes;
    }

    public async ValueTask HandleAsync(UiAction action, CancellationToken token)
    {
        var value = action.Value.GetValueOrDefault();
        _status = null;
        switch (action.Id)
        {
            case "mode": _mode = (Operation)value.GetInt32(); break;
            case "manual": _manual = value.GetBoolean(); break;
            case "first": _first = value.GetString()!; break;
            case "toEnd": _toEnd = value.GetBoolean(); break;
            case "last":
                string last = value.GetString()!;
                if (last.Trim() == "终点") _toEnd = true;
                else _last = last;
                break;
            case "value.Beat": _bpm = value.GetString()!; break;
            case "value.Create": _vertices = value.GetString()!; break;
            case "value.Multiply" or "value.Reshape": _factor = value.GetString()!; break;
            case "direction": _direction = (Direction)value.GetInt32(); break;
            case "format": _relative = value.GetInt32() == 1; break;
            case "order": _twirlFirst = value.GetInt32() == 1; break;
            case "correction": _correction = value.GetInt32(); break;
            case "reverse": _reverse = value.GetBoolean(); break;
            case "preview": _preview = value.GetBoolean(); break;
            case "apply" when _plan is { } plan && _key is { } key:
                var result = await edits.CommitAsync(key.Revision, plan, token);
                if (result == EditResult.Applied && key.Options.Mode == Operation.Create) _preview = false;
                _status = result switch
                {
                    EditResult.Applied => "已应用，可用 Ctrl+Z 撤销。",
                    EditResult.RevisionConflict => "谱面已更新，请重新确认范围。",
                    _ => "无法应用，请检查事件冲突及数值。"
                };
                break;
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
